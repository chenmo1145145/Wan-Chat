import java.io.*;
import java.net.*;

/**
 * WAN Chat Java 客户端
 * 编译: javac Client.java
 * 运行: java Client [服务器IP] [端口]   默认 127.0.0.1:9000
 * 命令: 直接输入文字发送（广播）；?who 查看在线；?quit 退出
 */
public class Client {

    private static volatile boolean done = false;

    /** 接收线程：持续读取服务器消息并打印 */
    static class Receiver extends Thread {
        private final BufferedReader in;
        Receiver(BufferedReader in) { this.in = in; }
        @Override
        public void run() {
            String line;
            try {
                while (!done && (line = in.readLine()) != null) {
                    System.out.print("\r[服务器] " + line + "\n> ");
                    System.out.flush();
                }
            } catch (IOException ignored) {
            }
            done = true;
        }
    }

    public static void main(String[] args) throws Exception {
        String host = args.length > 0 ? args[0] : "127.0.0.1";
        int port = args.length > 1 ? Integer.parseInt(args[1]) : 9000;

        try (Socket sock = new Socket()) {
            sock.connect(new InetSocketAddress(host, port), 10000);
            System.out.println("已连接 " + host + ":" + port);

            BufferedReader in = new BufferedReader(new InputStreamReader(sock.getInputStream(), "UTF-8"));
            PrintWriter out = new PrintWriter(new OutputStreamWriter(sock.getOutputStream(), "UTF-8"), true);

            // 注册昵称
            String nick = "";
            BufferedReader console = new BufferedReader(new InputStreamReader(System.in, "UTF-8"));
            while (nick.isEmpty() || nick.contains(" ")) {
                System.out.print("输入昵称（不能含空格）: ");
                System.out.flush();
                nick = console.readLine();
                if (nick != null) nick = nick.trim();
                if (nick != null && nick.contains(" ")) {
                    System.out.println("昵称不能含空格，请重新输入");
                    nick = "";
                }
            }
            out.println("HELLO " + nick);

            new Receiver(in).start();

            // 主线程读取控制台输入并发送
            String text;
            while (!done && (text = console.readLine()) != null) {
                text = text.trim();
                if (text.equals("?quit")) {
                    out.println("BYE");
                    break;
                } else if (text.equals("?who")) {
                    out.println("WHO");
                } else if (text.startsWith("?recall ")) {
                    String mid = text.substring(8).trim();
                    if (!mid.isEmpty()) {
                        out.println("RECALL " + mid);
                    } else {
                        System.out.println("用法: ?recall <消息ID>（ID 见 [服务器] SAY 行中的 M 编号）");
                    }
                } else if (!text.isEmpty()) {
                    if (text.contains("\n") || text.contains("\r")) {
                        System.out.println("消息不能包含换行");
                        continue;
                    }
                    out.println("SAY " + text);
                }
            }
            done = true;
            System.out.println("已退出聊天。");
        }
    }
}
