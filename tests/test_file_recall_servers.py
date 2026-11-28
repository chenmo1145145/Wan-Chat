# -*- coding: utf-8 -*-
"""
三套服务器（Python / C++ / Java）的文件传输 + 撤回功能测试。
覆盖：一对多文件、多对一并发文件、消息撤回、无权撤回、文件撤回、大文件完整性。
用法: python tests/test_file_recall_servers.py [python|cpp|java]
不指定语言则依次跑三套。
"""
import hashlib
import os
import queue
import socket
import subprocess
import sys
import threading
import time

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
DEVKIT_BIN = r"D:\神秘的项目\devkit\w64devkit\bin"
JDK_BIN = r"D:\神秘的项目\devkit\jdk-17.0.20.1+1\bin"
JAVA = os.path.join(JDK_BIN, "java.exe")
JAVA_DIR = os.path.join(ROOT, "java")
PY_SRV = os.path.join(ROOT, "python", "server.py")
CPP_SRV = os.path.join(ROOT, "cpp", "server.exe")

results = []


def child_env():
    env = dict(os.environ)
    env["PATH"] = DEVKIT_BIN + ";" + JDK_BIN + ";" + env.get("PATH", "")
    env["PYTHONIOENCODING"] = "utf-8"
    return env


def check(name, cond, extra=""):
    results.append((name, cond))
    print(("PASS " if cond else "FAIL ") + name + ((" | " + str(extra)) if (extra and not cond) else ""))


def wait_port(port, timeout=12):
    end = time.time() + timeout
    while time.time() < end:
        try:
            s = socket.create_connection(("127.0.0.1", port), timeout=0.5)
            s.close()
            return True
        except OSError:
            time.sleep(0.15)
    return False


class Peer:
    """带后台读取线程的测试客户端：解析行事件与 FILE 二进制事件。"""

    def __init__(self, port, nick):
        self.nick = nick
        self.sock = socket.create_connection(("127.0.0.1", port), timeout=20)
        self.sock.settimeout(120)   # 大文件/慢链路留足时间；超时由 wait() 控制
        self.buf = b""
        self.events = queue.Queue()
        self.pending = []          # 已读到但尚未被 wait 消费的事件
        self.errors = []
        self.t = threading.Thread(target=self._read_loop, daemon=True)
        self.t.start()
        self.send("HELLO " + nick)

    def send(self, text):
        self.sock.sendall((text + "\n").encode("utf-8"))

    def send_file(self, fname, data, head_only=False):
        self.sock.sendall(("FILE %s %d\n" % (fname, len(data))).encode("utf-8"))
        if not head_only:
            self.sock.sendall(data)

    def _fill(self):
        chunk = self.sock.recv(65536)
        if not chunk:
            raise ConnectionError("server closed")
        self.buf += chunk

    def _recv_exact(self, n):
        while len(self.buf) < n:
            self._fill()
        out, self.buf = self.buf[:n], self.buf[n:]
        return out

    def _readline(self):
        while b"\n" not in self.buf:
            self._fill()
        line, self.buf = self.buf.split(b"\n", 1)
        return line.rstrip(b"\r").decode("utf-8", "replace")

    def _read_loop(self):
        try:
            while True:
                line = self._readline()
                if line.startswith("FILE "):
                    parts = line.split(" ")
                    if len(parts) == 5:
                        sender, fname, mid, size = parts[1], parts[2], parts[3], int(parts[4])
                        data = self._recv_exact(size)
                        self.events.put(("FILE", sender, fname, mid, data))
                        continue
                self.events.put(("LINE", line))
        except Exception as e:  # noqa: BLE001
            self.errors.append(repr(e))
            self.events.put(("EOF", repr(e)))

    def wait(self, pred, timeout=20, label=""):
        # 先看缓存里是否已有匹配事件（避免把先到的事件丢掉）
        for i, ev in enumerate(self.pending):
            if pred(ev):
                return self.pending.pop(i)
        end = time.time() + timeout
        seen = []
        while time.time() < end:
            try:
                ev = self.events.get(timeout=0.2)
            except queue.Empty:
                continue
            seen.append(ev)
            if pred(ev):
                return ev
            self.pending.append(ev)
        raise AssertionError("等待超时 %s，收到: %r，连接错误: %r" % (label, seen[-6:], self.errors))

    def close(self):
        try:
            self.send("BYE")
        except OSError:
            pass
        try:
            self.sock.close()
        except OSError:
            pass


def sha(b):
    return hashlib.sha256(b).hexdigest()


def payload(nbytes, seed):
    rnd = __import__("random").Random(seed)
    return bytes(rnd.getrandbits(8) for _ in range(nbytes))


def run_case(tag, server_cmd, port):
    print("\n=== %s 服务器 (port %d) ===" % (tag, port))
    srv = subprocess.Popen(server_cmd, env=child_env(),
                           stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    peers = []
    try:
        if not wait_port(port):
            check("[%s] 服务器启动" % tag, False, "端口未监听")
            return
        a = Peer(port, "alice" + tag)
        b = Peer(port, "bob" + tag)
        c = Peer(port, "carol" + tag)
        peers = [a, b, c]
        a.wait(lambda e: e[1].startswith("WELCOME alice"), 10, "WELCOME")
        b.wait(lambda e: e[1].startswith("WELCOME bob"), 10, "WELCOME")
        c.wait(lambda e: e[1].startswith("WELCOME carol"), 10, "WELCOME")
        c.wait(lambda e: e[1] == "LIST " + ",".join(["alice" + tag, "bob" + tag, "carol" + tag]) or
               e[1].startswith("LIST ") and all(n in e[1] for n in ["alice" + tag, "bob" + tag, "carol" + tag]),
               10, "LIST")
        check("[%s] 三人注册上线" % tag, True)

        # 1) SAY 广播 + 发送者确认
        a.send("SAY hello-everyone")
        y = a.wait(lambda e: e[1].startswith("YOURMSG "), 10, "YOURMSG")
        mid_say = y[1].split(" ", 1)[1]
        ev_b = b.wait(lambda e: e[1].startswith("SAY alice" + tag + " " + mid_say + " "), 10, "SAY")
        ev_c = c.wait(lambda e: e[1].startswith("SAY alice" + tag + " " + mid_say + " "), 10, "SAY")
        check("[%s] SAY 一对多送达" % tag,
              ev_b[1].endswith("hello-everyone") and ev_c[1].endswith("hello-everyone"))

        # 2) 撤回消息
        a.send("RECALL " + mid_say)
        rb = b.wait(lambda e: e[1] == "RECALL alice" + tag + " " + mid_say, 10, "RECALL")
        rc = c.wait(lambda e: e[1] == "RECALL alice" + tag + " " + mid_say, 10, "RECALL")
        check("[%s] 消息撤回广播" % tag, rb and rc)

        # 3) 无权撤回别人的消息
        b.send("RECALL " + mid_say)
        err = b.wait(lambda e: e[1].startswith("ERR "), 10, "ERR")
        check("[%s] 无权撤回被拒绝" % tag, "无权" in err[1], err[1])

        # 4) 一对多文件（1MB，含 \n 与 \r 的二进制）
        data1 = payload(1024 * 1024, 7)
        a.send_file("big-one.bin", data1)
        fy = a.wait(lambda e: e[1].startswith("YOURMSG "), 10, "FILE YOURMSG")
        mid_file = fy[1].split(" ", 1)[1]
        fb = b.wait(lambda e: e[0] == "FILE" and e[3] == mid_file, 25, "FILE@bob")
        fc = c.wait(lambda e: e[0] == "FILE" and e[3] == mid_file, 25, "FILE@carol")
        check("[%s] 一对多文件 bob 完整" % tag, sha(fb[4]) == sha(data1), "len=%d/%d" % (len(fb[4]), len(data1)))
        check("[%s] 一对多文件 carol 完整" % tag, sha(fc[4]) == sha(data1), "len=%d/%d" % (len(fc[4]), len(data1)))

        # 5) 文件撤回
        a.send("RECALL " + mid_file)
        b.wait(lambda e: e[1] == "RECALL alice" + tag + " " + mid_file, 10, "RECALL FILE")
        check("[%s] 文件撤回广播" % tag, True)

        # 6) 多对一并发：alice 与 carol 同时各发 512KB 给 bob
        d2 = payload(512 * 1024, 11)
        d3 = payload(512 * 1024, 13)

        def send_a():
            a.send_file("from-alice.bin", d2)

        def send_c():
            c.send_file("from-carol.bin", d3)

        t1 = threading.Thread(target=send_a)
        t2 = threading.Thread(target=send_c)
        t1.start(); t2.start(); t1.join(); t2.join()
        y1 = a.wait(lambda e: e[1].startswith("YOURMSG "), 10, "YOURMSG a")
        y2 = c.wait(lambda e: e[1].startswith("YOURMSG "), 10, "YOURMSG c")
        m2 = y1[1].split(" ", 1)[1]
        m3 = y2[1].split(" ", 1)[1]
        got2 = b.wait(lambda e: e[0] == "FILE" and e[3] == m2, 30, "FILE from alice")
        got3 = b.wait(lambda e: e[0] == "FILE" and e[3] == m3, 30, "FILE from carol")
        check("[%s] 多对一并发 alice 文件完整" % tag, sha(got2[4]) == sha(d2),
              "len=%d/%d" % (len(got2[4]), len(d2)))
        check("[%s] 多对一并发 carol 文件完整" % tag, sha(got3[4]) == sha(d3),
              "len=%d/%d" % (len(got3[4]), len(d3)))

        # 7) 8MB 大文件（检验 send 部分写/截断）
        big = payload(8 * 1024 * 1024, 17)
        a.send_file("huge.bin", big)
        yb = a.wait(lambda e: e[1].startswith("YOURMSG "), 15, "YOURMSG huge")
        mb = yb[1].split(" ", 1)[1]
        hb = b.wait(lambda e: e[0] == "FILE" and e[3] == mb, 60, "8MB@bob")
        check("[%s] 8MB 大文件完整" % tag, sha(hb[4]) == sha(big),
              "len=%d/%d" % (len(hb[4]), len(big)))

        check("[%s] 全程无连接异常" % tag, not any(p.errors for p in peers),
              "; ".join(str(p.errors) for p in peers if p.errors))
    except Exception as e:  # noqa: BLE001
        check("[%s] 测试执行" % tag, False, "%s: %s" % (type(e).__name__, e))
    finally:
        for p in peers:
            p.close()
        try:
            srv.terminate(); srv.wait(timeout=5)
        except Exception:  # noqa: BLE001
            try:
                srv.kill()
            except Exception:  # noqa: BLE001
                pass


def main():
    targets = sys.argv[1:] or ["python", "cpp", "java"]
    if "python" in targets:
        run_case("python", [sys.executable, PY_SRV, "19301"], 19301)
    if "cpp" in targets:
        run_case("cpp", [CPP_SRV, "19302"], 19302)
    if "java" in targets:
        run_case("java", [JAVA, "-Dfile.encoding=UTF-8", "-cp", JAVA_DIR, "Server", "19303"], 19303)

    print("=" * 48)
    ok = all(c for _, c in results)
    for name, cond in results:
        print(("PASS " if cond else "FAIL ") + name)
    print("FILE-RECALL-RESULT:", "ALL PASSED" if ok else "FAILED")
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())
