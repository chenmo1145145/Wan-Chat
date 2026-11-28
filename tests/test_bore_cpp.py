# -*- coding: utf-8 -*-
"""
bore 隧道 + C++ 服务器 端到端验证
启动: bore server → C++ 聊天服务器 → bore local（隧道）→ 客户端经隧道互发。
用法: python tests/test_bore_cpp.py
"""
import re
import socket
import subprocess
import sys
import time
import os

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
BORE = os.path.join(ROOT, "tools", "bore.exe")
CPP_SRV = os.path.join(ROOT, "cpp", "server.exe")
CHAT_PORT = 19005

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
        spawn([BORE, "server"], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        time.sleep(1.0)
        spawn([CPP_SRV, str(CHAT_PORT)], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        time.sleep(1.0)
        local = spawn([BORE, "local", str(CHAT_PORT), "--to", "127.0.0.1"],
                      stdout=subprocess.PIPE, stderr=subprocess.STDOUT)
        tunnel_port = read_bore_port(local)
        assert tunnel_port is not None, "未能解析隧道端口"
        print(f"[tunnel] C++ 聊天服务器已通过 bore 暴露于 127.0.0.1:{tunnel_port}")

        a = MiniClient("127.0.0.1", tunnel_port)
        a.send("HELLO alice")
        a.expect("WELCOME alice")
        a.expect("LIST ")          # 注册后的在线列表推送

        b = MiniClient("127.0.0.1", tunnel_port)
        b.send("HELLO bob")
        b.expect("WELCOME bob")
        b.expect("LIST ")          # bob 收到在线列表
        a.expect("JOIN bob")       # a 收到 bob 上线通知
        a.expect("LIST ")          # a 收到更新后的列表

        b.send("SAY C++ 服务器经 bore 隧道消息")
        a.expect_say("bob", "C++ 服务器经 bore 隧道消息")
        b.send("BYE")
        a.expect("QUIT bob")
        a.send("BYE")
        print("BORE-CPP-RESULT: ALL PASSED [OK] (bore 隧道 + C++ 服务器 全链路通过)")
        return 0
    finally:
        cleanup()


if __name__ == "__main__":
    sys.exit(main())
