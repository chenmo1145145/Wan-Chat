# -*- coding: utf-8 -*-
"""
bore.pub 公共中继实测（真实广域网 / NAT 穿透）
启动本地聊天服务器 → bore local 连公共中继 bore.pub → 客户端连公网地址验证收发。
用法: python tests/test_bore_pub.py
"""
import re
import socket
import subprocess
import sys
import time
import os

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
BORE = os.path.join(ROOT, "tools", "bore.exe")
CHAT_PORT = 19006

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


def read_listening(proc, timeout=30):
    """解析 bore local 输出中的 listening at HOST:PORT。"""
    assert proc.stdout is not None
    end = time.time() + timeout
    while time.time() < end:
        line = proc.stdout.readline().decode("utf-8", "replace").rstrip()
        if not line:
            time.sleep(0.2)
            continue
        print("[bore local]", line)
        m = re.search(r"listening at (\S+):(\d+)", line)
        if m:
            return m.group(1), int(m.group(2))
        if "Error" in line or "error" in line:
            return None, None
    return None, None


class MiniClient:
    def __init__(self, host, port, timeout=15):
        self.sock = socket.create_connection((host, port), timeout=timeout)
        self.buf = b""

    def send(self, line):
        self.sock.sendall((line + "\n").encode("utf-8"))

    def recv_line(self, timeout=5.0):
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

    def expect_say(self, sender, text, timeout=15.0):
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

    def expect(self, prefix, timeout=5.0):
        line = self.recv_line(timeout)
        assert line is not None, f"超时未收到消息，期望 {prefix!r}"
        assert line.startswith(prefix), f"期望 {prefix!r}，实际 {line!r}"
        return line


def main():
    try:
        # 本地聊天服务器
        spawn([sys.executable, os.path.join(ROOT, "python", "server.py"), str(CHAT_PORT)],
              cwd=os.path.join(ROOT, "python"),
              stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        time.sleep(1.0)

        # 连接公共中继 bore.pub
        print("[*] 正在连接公共中继 bore.pub ...")
        local = spawn([BORE, "local", str(CHAT_PORT), "--to", "bore.pub"],
                      stdout=subprocess.PIPE, stderr=subprocess.STDOUT)
        host, port = read_listening(local)
        assert host and port, "未能通过 bore.pub 建立隧道（可能网络受限或中继不可达）"
        print(f"[*] 公网地址: {host}:{port}")

        # 两个客户端通过公网地址互发
        a = MiniClient(host, port)
        a.send("HELLO alice")
        a.expect("WELCOME alice")
        a.expect("LIST ")
        print(f"[*] 客户端 alice 已通过公网 {host}:{port} 注册成功")

        b = MiniClient(host, port)
        b.send("HELLO bob")
        b.expect("WELCOME bob")
        b.expect("LIST ")
        a.expect("JOIN bob")
        a.expect("LIST ")

        b.send("SAY 广域网测试：hello from internet")
        a.expect_say("bob", "广域网测试：hello from internet", timeout=20.0)
        print("[*] 公网消息转发成功（bob → alice 经 bore.pub）")

        b.send("BYE")
        a.expect("QUIT bob")
        a.send("BYE")
        print("BORE-PUB-RESULT: ALL PASSED [OK] (bore.pub 公网中继 + NAT 穿透 + 消息收发全部通过)")
        return 0
    finally:
        cleanup()


if __name__ == "__main__":
    sys.exit(main())
