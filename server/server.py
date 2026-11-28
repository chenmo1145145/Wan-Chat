# -*- coding: utf-8 -*-
"""
WAN Chat Broker 服务器（Python 版）
多线程 TCP 服务器：接收客户端注册、转发消息、维护在线列表。
协议见 README.md，默认监听 0.0.0.0:9000。

发送模型：每个连接一条发送队列 + 一个独立写线程。
  - 业务线程只把「一条消息 / 一整个文件（头行+数据）」入队，从不阻塞写；
    慢客户端或假死客户端不会拖住其他客户端，也不会卡住广播。
  - 队列有上限（条数 + 字节数），消费不过来的客户端会被断开，避免内存无限增长。
  - FILE 的头行与二进制数据是同一个队列单元，绝不与别的消息交错。
用法: python server.py [端口]
"""
import socket
import sys
import threading
import time
from collections import deque

MAX_QUEUE_MSGS = 32
MAX_QUEUE_BYTES = 300 * 1024 * 1024

clients = {}            # {socket: Client}（连接一建立就登记，HELLO 后 nick 才有值）
clients_lock = threading.Lock()
sent_ids = {}           # {socket: set} 该连接已发送的消息 ID（用于撤回权限校验）
msg_counter = 0
msg_counter_lock = threading.Lock()


def next_msg_id():
    """分配全局唯一消息 ID。"""
    global msg_counter
    with msg_counter_lock:
        msg_counter += 1
        return "M%d" % msg_counter


class Client:
    """一个连接 = 一条待发队列 + 一个写线程（队列与 inflight 由同一把条件变量保护）。"""

    def __init__(self, conn):
        self.conn = conn
        self.nick = None
        self.q = deque()
        self.qbytes = 0
        self.inflight = 0            # 写线程正在发送的消息单元数（受 cv 保护）
        self.closed = False
        self.cv = threading.Condition()
        self.writer = threading.Thread(target=self._writer, daemon=True)
        self.writer.start()

    def send_parts(self, parts):
        """入队一个消息单元（bytes 元组）。不做任何网络写。"""
        total = sum(len(p) for p in parts)
        overflow = False
        with self.cv:
            if self.closed:
                return
            if len(self.q) >= MAX_QUEUE_MSGS or self.qbytes + total > MAX_QUEUE_BYTES:
                self.closed = True          # 队列满 / 积压过多：判定为慢客户端
                self.q.clear()
                self.qbytes = 0
                overflow = True
            else:
                self.q.append(parts)
                self.qbytes += total
                self.cv.notify()
        if overflow:
            self.drop()

    def _writer(self):
        while True:
            with self.cv:
                while not self.closed and not self.q:
                    self.cv.wait()
                if self.closed:
                    return
                item = self.q.popleft()      # 出队与 inflight 自增在同一临界区，
                self.qbytes -= sum(len(p) for p in item)   # 避免 drain 误判「已发完」
                self.inflight += 1
            try:
                for part in item:
                    self.conn.sendall(part)
            except OSError:
                self.drop()
                return
            with self.cv:
                self.inflight -= 1
                self.cv.notify_all()

    def drain(self, timeout=2.0):
        """等待已入队数据写完（用于 BYE 收尾）。"""
        end = time.time() + timeout
        with self.cv:
            while not self.closed and (self.q or self.inflight):
                left = end - time.time()
                if left <= 0:
                    return False
                self.cv.wait(left)
        return True

    def drop(self):
        """断开该连接：丢弃待发数据、中断阻塞写、唤醒写线程。"""
        with self.cv:
            self.closed = True
            self.q.clear()
            self.qbytes = 0
            self.cv.notify_all()
        try:
            self.conn.shutdown(socket.SHUT_RDWR)
        except OSError:
            pass


def send_line(conn, line: str):
    """向单个客户端排队发送一行（UTF-8 + \\n）。"""
    with clients_lock:
        c = clients.get(conn)
    if c is not None:
        c.send_parts(((line + "\n").encode("utf-8"),))


def broadcast(line: str, exclude=None):
    """向所有已注册客户端（可排除一个）广播一行。"""
    with clients_lock:
        targets = [c for s, c in clients.items() if s is not exclude and c.nick is not None]
    parts = (line + "\n").encode("utf-8")
    for c in targets:
        c.send_parts((parts,))


def broadcast_nick_list():
    """向所有客户端推送当前在线列表。"""
    with clients_lock:
        nicks = [c.nick for c in clients.values() if c.nick is not None]
    broadcast("LIST " + ",".join(nicks))


def handle(conn, addr):
    c = Client(conn)
    with clients_lock:
        clients[conn] = c
    nick = None
    try:
        conn.settimeout(None)
        buf = b""
        while True:
            data = conn.recv(4096)
            if not data:
                break
            buf += data
            while b"\n" in buf:
                raw, buf = buf.split(b"\n", 1)
                line = raw.decode("utf-8", "replace").strip("\r")
                if not line:
                    continue
                parts = line.split(" ", 1)
                cmd = parts[0].upper()

                if cmd == "HELLO":
                    if nick is not None:
                        send_line(conn, "ERR 已注册过昵称")
                        continue
                    name = (parts[1].strip() if len(parts) > 1 else "").strip()
                    if not name:
                        send_line(conn, "ERR 昵称不能为空")
                        continue
                    with clients_lock:
                        taken = any(cl.nick == name for cl in clients.values())
                        if not taken:
                            c.nick = name
                            sent_ids[conn] = set()
                    if taken:
                        send_line(conn, "ERR 昵称已被占用")
                        continue
                    nick = name
                    send_line(conn, "WELCOME " + name)
                    broadcast("JOIN " + name, exclude=conn)
                    broadcast_nick_list()

                elif cmd == "WHO":
                    if nick is None:
                        send_line(conn, "ERR 请先 HELLO 注册昵称")
                        continue
                    with clients_lock:
                        nicks = [cl.nick for cl in clients.values() if cl.nick is not None]
                    send_line(conn, "LIST " + ",".join(nicks))

                elif cmd == "SAY":
                    if nick is None:
                        send_line(conn, "ERR 请先 HELLO 注册昵称")
                        continue
                    text = parts[1].strip() if len(parts) > 1 else ""
                    if not text:
                        send_line(conn, "ERR 消息不能为空")
                        continue
                    mid = next_msg_id()
                    with clients_lock:
                        sent_ids[conn].add(mid)
                    send_line(conn, "YOURMSG " + mid)          # 发送者确认（用于关联本地气泡与撤回）
                    broadcast(f"SAY {nick} {mid} {text}", exclude=conn)

                elif cmd == "FILE":
                    if nick is None:
                        send_line(conn, "ERR 请先 HELLO 注册昵称")
                        continue
                    if len(parts) < 2:
                        send_line(conn, "ERR 用法: FILE <文件名> <字节数>")
                        continue
                    meta = parts[1].rsplit(" ", 1)
                    if len(meta) != 2:
                        send_line(conn, "ERR 用法: FILE <文件名> <字节数>")
                        continue
                    fname, size_s = meta
                    try:
                        size = int(size_s)
                    except ValueError:
                        send_line(conn, "ERR 文件大小无效")
                        continue
                    if size < 0 or size > 200 * 1024 * 1024:
                        send_line(conn, "ERR 文件过大（上限 200MB）")
                        continue
                    mid = next_msg_id()
                    with clients_lock:
                        sent_ids[conn].add(mid)
                    send_line(conn, "YOURMSG " + mid)
                    # 精确读取 size 字节二进制（buf 可能已含同包到达的数据）
                    data = buf[:size]
                    buf = buf[size:]
                    need = size - len(data)
                    while need > 0:
                        chunk = conn.recv(min(65536, need))
                        if not chunk:
                            raise OSError("对端关闭")
                        data += chunk
                        need -= len(chunk)
                    # 头行+数据作为一个队列单元：所有接收端共享同一份 data，不逐端拷贝
                    with clients_lock:
                        targets = [cl for s, cl in clients.items()
                                   if s is not conn and cl.nick is not None]
                    unit = (("FILE %s %s %s %d\n" % (nick, fname, mid, size)).encode("utf-8"), data)
                    for cl in targets:
                        cl.send_parts(unit)

                elif cmd == "RECALL":
                    if nick is None:
                        send_line(conn, "ERR 请先 HELLO 注册昵称")
                        continue
                    mid = parts[1].strip() if len(parts) > 1 else ""
                    with clients_lock:
                        mine = mid in sent_ids.get(conn, set())
                        if mine:
                            sent_ids[conn].discard(mid)
                    if not mine:
                        send_line(conn, "ERR 无权撤回该消息（ID 不存在或不属于你）")
                        continue
                    # 广播给所有人（含发送者）：发送者本地气泡也标记为已撤回
                    broadcast(f"RECALL {nick} {mid}")

                elif cmd == "BYE":
                    send_line(conn, "BYE")
                    c.drain(2.0)      # 发出 BYE 后再断开
                    return  # 直接结束本连接处理，触发 finally 广播下线通知

                else:
                    send_line(conn, "ERR 未知命令")
    except OSError:
        pass
    finally:
        with clients_lock:
            if conn in clients:
                left = clients.pop(conn).nick
                sent_ids.pop(conn, None)
            else:
                left = nick
        c.drop()
        if left:
            broadcast("QUIT " + left, exclude=conn)
            broadcast_nick_list()
        try:
            conn.close()
        except OSError:
            pass


def main():
    # 只有输出被重定向（控制面板日志 / 管道）时才强制 UTF-8 + 行缓冲；
    # 直接在 cmd 窗口运行时保持系统默认编码（中文 Windows 为 GBK），避免控制台乱码。
    if not sys.stdout.isatty():
        try:
            sys.stdout.reconfigure(encoding="utf-8", line_buffering=True)
            sys.stderr.reconfigure(encoding="utf-8", line_buffering=True)
        except (AttributeError, ValueError):
            pass
    port = int(sys.argv[1]) if len(sys.argv) > 1 else 9000
    server = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
    server.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
    server.bind(("0.0.0.0", port))
    server.listen(64)
    print(f"[Broker] 监听 0.0.0.0:{port}，等待客户端连接…", flush=True)
    while True:
        conn, addr = server.accept()
        threading.Thread(target=handle, args=(conn, addr), daemon=True).start()


if __name__ == "__main__":
    main()
