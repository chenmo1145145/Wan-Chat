# -*- coding: utf-8 -*-
"""
bore 隧道 + 聊天程序 端到端验证
启动: bore server（中继）→ python 聊天服务器 → bore local（隧道）
然后两个客户端通过隧道端口互发消息，验证 NAT 穿透链路。
用法: python tests/test_bore_tunnel.py
"""
import re
import socket
import subprocess
import sys
import time
import os

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
BORE = os.path.join(ROOT, "tools", "bore.exe")
CHAT_PORT = 19004
BORE_PORT = 7835  # bore server 固定默认端口

procs = []


def spawn(args, **kw):
    p = subprocess.Popen(args, **kw)
    procs.append(p)
    return p


def cleanup():
    for p in reversed(procs):
        try:
            p.terminate()
            p.wait(timeout=5)
        except Exception:
            try:
                p.kill()
            except Exception:
                pass


def read_bore_port(proc, timeout=20):
    """从 bore local 日志输出中解析中继分配的隧道端口（格式: listening at IP:PORT）。"""
    assert proc.stdout is not None
    end = time.time() + timeout
    while time.time() < end:
        line = proc.stdout.readline().decode("utf-8", "replace").rstrip()
        if not line:
            time.sleep(0.1)
            continue
        print("[bore local]", line)
        m = re.search(r"listening at \S+:(\d+)", line)
        if m:
            return int(m.group(1))
    return None


class MiniClient:
    def __init__(self, host, port):
        self.sock = socket.create_connection((host, port), timeout=10)
        self.buf = b""

    def send(self, line):
        self.sock.sendall((line + "\n").encode("utf-8"))

    def recv_line(self, timeout=3.0):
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

    def expect_say(self, sender, text, timeout=3.0):
        while True:
            line = self.recv_line(timeout)
            assert line is not None, "timeout waiting SAY from " + sender
            if not line.startswith("YOURMSG "):
                break
        prefix = "SAY " + sender + " "
        assert line.startswith(prefix), "expected SAY from %s, got %r" % (sender, line)
        body = line[len(prefix):]
        parts = body.split(" ", 1)
        assert len(parts) == 2 and parts[0].startswith("M") and parts[1] == text, "bad SAY line: %r" % line
        return line

    def expect(self, prefix, timeout=3.0):
        line = self.recv_line(timeout)
        assert line is not None, f"超时未收到消息，期望 {prefix!r}"
        assert line.startswith(prefix), f"期望 {prefix!r}，实际 {line!r}"
        return line


def main():
    try:
        # 1. bore 中继服务器（模拟公网中继机，默认监听 7835）
        spawn([BORE, "server"], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        time.sleep(1.0)

        # 2. Python 聊天服务器
        spawn([sys.executable, os.path.join(ROOT, "python", "server.py"), str(CHAT_PORT)],
              cwd=os.path.join(ROOT, "python"),
              stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        time.sleep(1.0)

        # 3. 建立隧道：本地 19004 → 中继（--to 只传主机，服务器端口固定 7835）
        local = spawn([BORE, "local", str(CHAT_PORT), "--to", "127.0.0.1"],
                      stdout=subprocess.PIPE, stderr=subprocess.STDOUT)
        tunnel_port = read_bore_port(local)
        assert tunnel_port is not None, "未能从 bore local 输出解析隧道端口"
        print(f"[tunnel] 聊天服务器已通过 bore 暴露于 127.0.0.1:{tunnel_port}")

        # 4. 两个客户端经隧道互发消息
        a = MiniClient("127.0.0.1", tunnel_port)
        a.send("HELLO alice")
        a.expect("WELCOME alice")
        a.expect("LIST alice")

        b = MiniClient("127.0.0.1", tunnel_port)
        b.send("HELLO bob")
        b.expect("WELCOME bob")
        b.expect("LIST alice,bob")
        a.expect("JOIN bob")
        a.expect("LIST alice,bob")

        b.send("SAY 隧道消息：hello via bore")
        a.expect_say("bob", "隧道消息：hello via bore")

        b.send("BYE")
        a.expect("QUIT bob")
        a.expect("LIST alice")
        a.send("BYE")

        print("BORE-TUNNEL-RESULT: ALL PASSED [OK] (隧道建立/跨连接注册/消息转发/上下线广播全部通过)")
        return 0
    finally:
        cleanup()


if __name__ == "__main__":
    sys.exit(main())
