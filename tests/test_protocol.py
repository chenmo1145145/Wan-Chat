# -*- coding: utf-8 -*-
"""
WAN Chat 协议自动化测试
自动启动 Python 服务器，模拟两个客户端完成注册、广播、列表、退出全流程。
用法: python tests/test_protocol.py
"""
import socket
import subprocess
import sys
import time
import os

SERVER_PORT = 19000


class Client:
    """极简测试客户端：收发文本行。"""

    def __init__(self, sock):
        self.sock = sock
        self.buf = b""

    def send(self, line):
        self.sock.sendall((line + "\n").encode("utf-8"))

    def recv_line(self, timeout=2.0):
        self.sock.settimeout(timeout)
        end = time.time() + timeout
        while True:
            if b"\n" in self.buf:
                raw, self.buf = self.buf.split(b"\n", 1)
                return raw.decode("utf-8", "replace").strip("\r")
            if time.time() > end:
                return None
            data = self.sock.recv(4096)
            if not data:
                return None
            self.buf += data

    def expect(self, expected, timeout=2.0):
        """读取一行并断言前缀匹配，返回整行。"""
        line = self.recv_line(timeout)
        assert line is not None, f"超时未收到消息，期望以 {expected!r} 开头"
        assert line.startswith(expected), f"期望 {expected!r}，实际 {line!r}"
        return line

    def expect_say(self, sender, text, timeout=2.0):
        while True:
            line = self.recv_line(timeout)
            assert line is not None, 'timeout waiting for SAY from %s' % sender
            if not line.startswith('YOURMSG '):
                break
        assert line.startswith('SAY %s ' % sender), 'expected SAY from %s, got %r' % (sender, line)
        body = line[len('SAY %s ' % sender):]
        parts = body.split(' ', 1)
        assert len(parts) == 2 and parts[0].startswith('M') and parts[1] == text, 'unexpected SAY line: %r' % line
        return line


def connect(host, port):
    s = socket.create_connection((host, port), timeout=5)
    return Client(s)


def main():
    server_dir = os.path.join(os.path.dirname(__file__), "..", "python")
    server_path = os.path.join(server_dir, "server.py")
    proc = subprocess.Popen(
        [sys.executable, server_path, str(SERVER_PORT)],
        cwd=server_dir,
        stdout=subprocess.PIPE,
        stderr=subprocess.STDOUT,
    )
    time.sleep(1.5)  # 等待服务器就绪
    try:
        # 客户端 A: alice
        a = connect("127.0.0.1", SERVER_PORT)
        a.send("HELLO alice")
        a.expect("WELCOME alice")
        a.expect("LIST alice")            # 服务器推送在线列表

        # 客户端 B: bob
        b = connect("127.0.0.1", SERVER_PORT)
        b.send("HELLO bob")
        b.expect("WELCOME bob")
        b.expect("LIST alice,bob")

        # A 应收到 bob 上线通知
        a.expect("JOIN bob")
        a.expect("LIST alice,bob")

        # B 广播消息，A 应收到
        b.send("SAY 大家好，这是广域网聊天测试")
        a.expect_say("bob", "大家好，这是广域网聊天测试")

        # A 发送，B 应收到（中文与昵称混排）
        a.send("SAY hello from alice")
        a.expect("YOURMSG ")               # 发送者确认
        b.expect_say("alice", "hello from alice")

        # WHO 在线列表
        b.send("WHO")
        b.expect("LIST alice,bob")

        # B 退出，A 收到下线通知与最新列表
        b.send("BYE")
        b.expect("BYE")
        a.expect("QUIT bob")
        a.expect("LIST alice")

        # 昵称冲突检测
        c = connect("127.0.0.1", SERVER_PORT)
        c.send("HELLO alice")
        c.expect("ERR 昵称已被占用")
        c.send("BYE")

        # 未注册先发言 → 报错
        d = connect("127.0.0.1", SERVER_PORT)
        d.send("SAY 还没注册")
        d.expect("ERR 请先 HELLO 注册昵称")
        d.send("HELLO dave")
        d.expect("WELCOME dave")
        d.expect("LIST alice,dave")   # HELLO 成功后服务器推送在线列表
        d.send("BYE")
        d.expect("BYE")

        # A 排空 d 上线/下线期间积压的广播消息
        a.expect("JOIN dave")
        a.expect("LIST alice,dave")
        a.expect("QUIT dave")
        a.expect("LIST alice")

        a.send("BYE")
        a.expect("BYE")
        print("ALL TESTS PASSED [OK]  (all checks passed)")
        return 0
    finally:
        proc.terminate()
        try:
            proc.wait(timeout=5)
        except subprocess.TimeoutExpired:
            proc.kill()


if __name__ == "__main__":
    sys.exit(main())
