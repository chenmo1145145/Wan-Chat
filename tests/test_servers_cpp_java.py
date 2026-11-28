# -*- coding: utf-8 -*-
import re
"""
C++ / Java 服务器实测
1) C++ 服务器 + 协议客户端验证（注册/广播/列表/退出）
2) Java 服务器 + 协议客户端验证
3) 跨语言真实客户端：Java 服务器 + C++ 客户端 + Python 客户端互发
4) 跨语言真实客户端：C++ 服务器 + Java 客户端 + C++ 客户端互发
用法: python tests/test_servers_cpp_java.py
"""
import socket
import subprocess
import sys
import time
import os

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
GPP = r"D:\神秘的项目\devkit\w64devkit\bin\g++.exe"
JAVA = r"D:\神秘的项目\devkit\jdk-17.0.20.1+1\bin\java.exe"
CPP_SRV = os.path.join(ROOT, "cpp", "server.exe")
CPP_CLI = os.path.join(ROOT, "cpp", "client.exe")
JAVA_DIR = os.path.join(ROOT, "java")

procs = []
results = []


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


def check(name, cond):
    results.append((name, cond))
    print(("PASS " if cond else "FAIL ") + name)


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

    def expect(self, prefix, timeout=3.0):
        line = self.recv_line(timeout)
        assert line is not None, f"超时未收到消息，期望 {prefix!r}"
        assert line.startswith(prefix), f"期望 {prefix!r}，实际 {line!r}"
        return line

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

    def expect_list(self, nicks, exclude=None, timeout=3.0):
        """读取 LIST 行，验证包含指定昵称（顺序不限）。"""
        line = self.recv_line(timeout)
        assert line is not None, f"超时未收到 LIST 消息"
        assert line.startswith("LIST "), f"期望 LIST 行，实际 {line!r}"
        parts = line[5:].split(",")
        for n in nicks:
            assert n in parts, f"LIST {parts!r} 缺少 {n!r}"
        if exclude:
            for e in exclude:
                assert e not in parts, f"LIST {parts!r} 不应包含 {e!r}"
        return line


def protocol_test(server_args, tag):
    """对指定服务器跑一轮协议测试。"""
    spawn(server_args, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    time.sleep(1.2)
    port = int(server_args[-1]) if not isinstance(server_args[-1], str) or server_args[-1].isdigit() else 0
    # 从参数里找端口
    for a in server_args:
        if isinstance(a, str) and a.isdigit() and len(a) == 5:
            port = int(a)
            break
    a = MiniClient("127.0.0.1", port)
    a.send("HELLO alice")
    a.expect("WELCOME alice")
    a.expect_list(["alice"])

    b = MiniClient("127.0.0.1", port)
    b.send("HELLO bob")
    b.expect("WELCOME bob")
    b.expect_list(["alice", "bob"])
    a.expect("JOIN bob")
    a.expect_list(["alice", "bob"])

    b.send("SAY hello 中文测试")
    b.expect("YOURMSG ")                 # 发送者确认
    a.expect_say("bob", "hello 中文测试")

    b.send("WHO")
    b.expect_list(["alice", "bob"])

    b.send("BYE")
    b.expect("BYE")
    a.expect("QUIT bob")
    a.expect_list(["alice"], exclude=["bob"])

    c = MiniClient("127.0.0.1", port)
    c.send("HELLO alice")
    c.expect("ERR 昵称已被占用")
    c.send("BYE")

    a.send("BYE")
    a.expect("BYE")
    print(f"[{tag}] 协议全流程通过")


def real_client(tag, server_args, cli1_args, cli1_feed, cli2_args, cli2_feed):
    """两个真实客户端进程同时在线互发。"""
    spawn(server_args, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    time.sleep(1.2)
    p1 = spawn(cli1_args, stdin=subprocess.PIPE, stdout=subprocess.PIPE,
               stderr=subprocess.STDOUT, encoding="utf-8", errors="replace")
    p1.stdin.write(cli1_feed[0] + "\n")
    p1.stdin.flush()
    time.sleep(1.0)
    p2 = spawn(cli2_args, stdin=subprocess.PIPE, stdout=subprocess.PIPE,
               stderr=subprocess.STDOUT, encoding="utf-8", errors="replace")
    p2.stdin.write(cli2_feed[0] + "\n")
    p2.stdin.flush()
    time.sleep(1.0)
    p1.stdin.write(cli1_feed[1] + "\n")
    p1.stdin.flush()
    time.sleep(1.0)
    p2.stdin.write(cli2_feed[1] + "\n")
    p2.stdin.flush()
    time.sleep(1.0)
    p2.stdin.write(cli2_feed[2] + "\n")
    p2.stdin.flush()
    time.sleep(1.0)
    p1.stdin.write(cli1_feed[2] + "\n")
    p1.stdin.flush()
    p1.stdin.close()
    p2.stdin.close()
    out1, _ = p1.communicate(timeout=20)
    out2, _ = p2.communicate(timeout=20)
    def _safe(s):
        try:
            return s.encode(sys.stdout.encoding or "utf-8", "replace").decode(sys.stdout.encoding or "utf-8", "replace")
        except Exception:
            return s
    print(f"--- {tag}: 客户端1 输出 ---")
    print(_safe(out1))
    print(f"--- {tag}: 客户端2 输出 ---")
    print(_safe(out2))
    return out1, out2


def main():
    try:
        # 1. C++ 服务器协议测试
        protocol_test([CPP_SRV, "19101"], "C++ server")

        # 2. Java 服务器协议测试
        protocol_test([JAVA, "-Dfile.encoding=UTF-8", "-cp", JAVA_DIR, "Server", "19102"], "Java server")

        # 3. Java 服务器 + C++ 客户端 + Python 客户端（真实程序跨语言）
        py_cli = [sys.executable, os.path.join(ROOT, "python", "client.py"), "127.0.0.1", "19103"]
        cpp_cli = [CPP_CLI, "127.0.0.1", "19103"]
        out_py, out_cpp = real_client(
            "Java 服务器 + Python/C++ 客户端",
            [JAVA, "-Dfile.encoding=UTF-8", "-cp", JAVA_DIR, "Server", "19103"],
            py_cli, ["alice", "hello from python", "?quit"],
            cpp_cli, ["bob", "hello from cpp", "?quit"],
        )
        check("Python 客户端收到 C++ 客户端消息", re.search(r"SAY bob M\d+ hello from cpp", out_py) is not None)
        check("C++ 客户端收到 Python 客户端消息", re.search(r"SAY alice M\d+ hello from python", out_cpp) is not None)

        # 4. C++ 服务器 + Java 客户端 + C++ 客户端（真实程序跨语言）
        java_cli = [JAVA, "-Dfile.encoding=UTF-8", "-cp", JAVA_DIR, "Client", "127.0.0.1", "19104"]
        cpp_cli2 = [CPP_CLI, "127.0.0.1", "19104"]
        out_java, out_cpp2 = real_client(
            "C++ 服务器 + Java/C++ 客户端",
            [CPP_SRV, "19104"],
            java_cli, ["carol", "hello from java", "?quit"],
            cpp_cli2, ["dave", "hello from cpp again", "?quit"],
        )
        check("Java 客户端收到 C++ 客户端消息", re.search(r"SAY dave M\d+ hello from cpp again", out_java) is not None)
        check("C++ 客户端收到 Java 客户端消息", re.search(r"SAY carol M\d+ hello from java", out_cpp2) is not None)

        print("=" * 40)
        all_ok = all(c for _, c in results)
        for name, cond in results:
            print(("PASS " if cond else "FAIL ") + name)
        print("CPP-JAVA-RESULT:", "ALL PASSED" if all_ok else "FAILED")
        return 0 if all_ok else 1
    finally:
        cleanup()


if __name__ == "__main__":
    sys.exit(main())
