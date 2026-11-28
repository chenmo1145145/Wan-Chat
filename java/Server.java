import java.io.*;
import java.net.*;
import java.nio.charset.StandardCharsets;
import java.util.*;
import java.util.concurrent.*;
import java.util.concurrent.atomic.*;

public class Server {

    private static final int MAX_QUEUE_MSGS = 32;
    private static final long MAX_QUEUE_BYTES = 300L * 1024 * 1024;

    private static final Map<Socket, Client> clients = new ConcurrentHashMap<>();
    private static final Map<Socket, Set<String>> sentIds = new ConcurrentHashMap<>();
    private static final AtomicInteger msgCounter = new AtomicInteger(0);

    /** 只负责从 socket 读：行协议 + 精确读二进制块。 */
    static class Reader {
        final InputStream in;
        byte[] buf = new byte[65536];
        int len = 0;
        Reader(InputStream in) { this.in = in; }

        String readLine() throws IOException {
            while (true) {
                int nl = -1;
                for (int i = 0; i < len; i++) { if (buf[i] == '\n') { nl = i; break; } }
                if (nl >= 0) {
                    String s = new String(buf, 0, nl, StandardCharsets.UTF_8);
                    if (s.endsWith("\r")) s = s.substring(0, s.length() - 1);
                    System.arraycopy(buf, nl + 1, buf, 0, len - nl - 1);
                    len = len - nl - 1;
                    return s;
                }
                if (len == buf.length) {
                    byte[] nb = new byte[buf.length * 2];
                    System.arraycopy(buf, 0, nb, 0, len);
                    buf = nb;
                }
                int n = in.read(buf, len, buf.length - len);
                if (n <= 0) return null;
                len += n;
            }
        }

        byte[] readBytes(long size) throws IOException {
            if (size > Integer.MAX_VALUE) throw new IOException("too large");
            byte[] data = new byte[(int) size];
            int got = Math.min(len, (int) size);
            System.arraycopy(buf, 0, data, 0, got);
            System.arraycopy(buf, got, buf, 0, len - got);
            len -= got;
            while (got < (int) size) {
                int n = in.read(data, got, (int) size - got);
                if (n <= 0) throw new IOException("eof");
                got += n;
            }
            return data;
        }
    }

    /**
     * 一个连接 = 一条待发队列 + 一个写线程。
     * 业务线程只入队、绝不阻塞写；慢客户端不会拖住其他人，也不会卡住广播。
     */
    static class Client {
        final Socket sock;
        final OutputStream out;
        volatile String nick;
        final ArrayDeque<byte[][]> q = new ArrayDeque<>();
        long qbytes = 0;
        boolean closed = false;
        final Object done = new Object();
        int inflight = 0;                 // 受 done 保护

        Client(Socket s) throws IOException {
            sock = s;
            out = s.getOutputStream();
            Thread t = new Thread(this::writeLoop, "writer-" + s.getPort());
            t.setDaemon(true);
            t.start();
        }

        static long sizeOf(byte[][] unit) {
            long n = 0;
            for (byte[] p : unit) n += p.length;
            return n;
        }

        /** 入队一个消息单元（若干连续片段）。不做网络写。 */
        void send(byte[][] unit) {
            long size = sizeOf(unit);
            boolean overflow = false;
            synchronized (done) {
                if (closed) return;
                if (q.size() >= MAX_QUEUE_MSGS || qbytes + size > MAX_QUEUE_BYTES) {
                    closed = true;          // 队列满 / 积压过多：判定为慢客户端
                    q.clear();
                    qbytes = 0;
                    overflow = true;
                } else {
                    q.addLast(unit);
                    qbytes += size;
                    done.notify();
                }
            }
            if (overflow) close();
        }

        void writeLoop() {
            try {
                while (true) {
                    byte[][] unit;
                    synchronized (done) {
                        while (!closed && q.isEmpty()) done.wait();
                        if (closed) return;
                        unit = q.pollFirst();       // 出队与 inflight++ 在同一临界区内，
                        qbytes -= sizeOf(unit);     // 避免 drain 误判「已发完」
                        inflight++;
                    }
                    for (byte[] p : unit) out.write(p);
                    out.flush();
                    synchronized (done) {
                        inflight--;
                        done.notifyAll();
                    }
                }
            } catch (IOException | InterruptedException e) {
                close();
            }
        }

        /** 等待已入队数据写完（BYE 收尾用）。 */
        boolean drain(long millis) {
            long end = System.currentTimeMillis() + millis;
            synchronized (done) {
                while (!closed && (!q.isEmpty() || inflight > 0)) {
                    long left = end - System.currentTimeMillis();
                    if (left <= 0) return false;
                    try { done.wait(left); } catch (InterruptedException e) { return false; }
                }
            }
            return true;
        }

        void close() {
            synchronized (done) {
                closed = true;
                done.notifyAll();
            }
            try { sock.close(); } catch (IOException ignored) {}
        }
    }

    private static void sendLine(Socket sock, String line) {
        Client c = clients.get(sock);
        if (c != null) c.send(new byte[][]{ (line + "\n").getBytes(StandardCharsets.UTF_8) });
    }

    private static void broadcast(String line, Socket exclude) {
        byte[] data = (line + "\n").getBytes(StandardCharsets.UTF_8);
        for (Client c : clients.values()) {
            if (c.sock != exclude && c.nick != null) c.send(new byte[][]{ data });
        }
    }

    private static void broadcastNickList() {
        List<String> nicks = new ArrayList<>();
        for (Client c : clients.values()) if (c.nick != null) nicks.add(c.nick);
        broadcast("LIST " + String.join(",", nicks), null);
    }

    private static void handleClient(Socket sock) {
        Client c = null;
        String nick = null;
        try {
            sock.setSoTimeout(0);
            c = new Client(sock);
            clients.put(sock, c);
            sentIds.put(sock, ConcurrentHashMap.newKeySet());
            Reader r = new Reader(sock.getInputStream());

            String line;
            while ((line = r.readLine()) != null) {
                if (line.isEmpty()) continue;
                int sp = line.indexOf(' ');
                String cmd = (sp < 0 ? line : line.substring(0, sp)).toUpperCase(Locale.ROOT);
                String rest = sp < 0 ? "" : line.substring(sp + 1);

                if (cmd.equals("HELLO")) {
                    if (nick != null) { sendLine(sock, "ERR 已注册过昵称"); continue; }
                    String name = rest.trim();
                    if (name.isEmpty()) { sendLine(sock, "ERR 昵称不能为空"); continue; }
                    boolean taken;
                    synchronized (clients) {
                        taken = false;
                        for (Client cl : clients.values()) {
                            if (name.equals(cl.nick)) { taken = true; break; }
                        }
                        if (!taken) c.nick = name;
                    }
                    if (taken) { sendLine(sock, "ERR 昵称已被占用"); continue; }
                    nick = name;
                    sendLine(sock, "WELCOME " + name);
                    broadcast("JOIN " + name, sock);
                    broadcastNickList();
                } else if (cmd.equals("SAY")) {
                    if (nick == null) { sendLine(sock, "ERR 请先 HELLO 注册昵称"); continue; }
                    String text = rest.trim();
                    if (text.isEmpty()) { sendLine(sock, "ERR 消息不能为空"); continue; }
                    String mid = "M" + msgCounter.incrementAndGet();
                    sentIds.get(sock).add(mid);
                    sendLine(sock, "YOURMSG " + mid);
                    broadcast("SAY " + nick + " " + mid + " " + text, sock);
                } else if (cmd.equals("FILE")) {
                    if (nick == null) { sendLine(sock, "ERR 请先 HELLO 注册昵称"); continue; }
                    int lastSp = rest.lastIndexOf(' ');
                    if (lastSp < 0) { sendLine(sock, "ERR 用法: FILE <文件名> <字节数>"); continue; }
                    String fname = rest.substring(0, lastSp);
                    long size;
                    try { size = Long.parseLong(rest.substring(lastSp + 1)); }
                    catch (NumberFormatException e) { sendLine(sock, "ERR 文件大小无效"); continue; }
                    if (size < 0 || size > 200L * 1024 * 1024) {
                        sendLine(sock, "ERR 文件过大（上限 200MB）"); continue;
                    }
                    byte[] data;
                    try { data = r.readBytes(size); }
                    catch (IOException e) { break; }
                    String fmid = "M" + msgCounter.incrementAndGet();
                    sentIds.get(sock).add(fmid);
                    sendLine(sock, "YOURMSG " + fmid);

                    byte[] head = ("FILE " + nick + " " + fname + " " + fmid + " " + size + "\n")
                            .getBytes(StandardCharsets.UTF_8);
                    // 头行 + 数据是一个单元，所有接收端共享同一份 data，不逐端拷贝
                    byte[][] unit = new byte[][]{ head, data };
                    for (Client target : clients.values()) {
                        if (target.sock != sock && target.nick != null) target.send(unit);
                    }
                } else if (cmd.equals("RECALL")) {
                    if (nick == null) { sendLine(sock, "ERR 请先 HELLO 注册昵称"); continue; }
                    String rmid = rest.trim();
                    Set<String> mine = sentIds.get(sock);
                    if (rmid.isEmpty() || mine == null || !mine.remove(rmid)) {
                        sendLine(sock, "ERR 无权撤回该消息（ID 不存在或不属于你）"); continue;
                    }
                    broadcast("RECALL " + nick + " " + rmid, null);
                } else if (cmd.equals("WHO")) {
                    if (nick == null) { sendLine(sock, "ERR 请先 HELLO 注册昵称"); continue; }
                    List<String> nicks = new ArrayList<>();
                    for (Client cl : clients.values()) if (cl.nick != null) nicks.add(cl.nick);
                    sendLine(sock, "LIST " + String.join(",", nicks));
                } else if (cmd.equals("BYE")) {
                    sendLine(sock, "BYE");
                    if (c != null) c.drain(2000);      // 发出 BYE 后再断开
                    break;
                } else {
                    sendLine(sock, "ERR 未知命令");
                }
            }
        } catch (IOException ignored) {
        } finally {
            Client removed = clients.remove(sock);
            String left = removed != null ? removed.nick : nick;
            sentIds.remove(sock);
            if (removed != null) removed.close();
            if (left != null) {
                broadcast("QUIT " + left, sock);
                broadcastNickList();
            }
            try { sock.close(); } catch (IOException ignored) {}
        }
    }

    /** 输出被重定向到管道/日志时用 UTF-8（控制台仍保持系统默认编码，避免 cmd 下乱码）。 */
    private static void setupStdout() {
        if (System.console() != null) return;
        try {
            System.setOut(new PrintStream(new FileOutputStream(FileDescriptor.out), true, "UTF-8"));
            System.setErr(new PrintStream(new FileOutputStream(FileDescriptor.err), true, "UTF-8"));
        } catch (Exception ignored) {
        }
    }

    public static void main(String[] args) throws Exception {
        setupStdout();
        int port = args.length > 0 ? Integer.parseInt(args[0]) : 9000;
        try (ServerSocket server = new ServerSocket()) {
            server.setReuseAddress(true);
            server.bind(new InetSocketAddress("0.0.0.0", port));
            System.out.println("[Broker] 监听 0.0.0.0:" + port + "，等待客户端连接…");
            while (true) {
                Socket conn = server.accept();
                new Thread(() -> handleClient(conn), "handler").start();
            }
        }
    }
}
