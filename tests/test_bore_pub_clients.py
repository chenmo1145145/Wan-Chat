# -*- coding: utf-8 -*-
"""
bore.pub 公网实测：C++ / Java 客户端
启动本地服务器 → bore local 连公共中继 bore.pub → C++ 客户端 + Java 客户端
经公网地址注册并互发消息。
用法: python tests/test_bore_pub_clients.py
"""
import re
import socket
import subprocess
import sys
import time
import os

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
BORE = os.path.join(ROOT, "tools", "bore.exe")
CPP_CLI = os.path.join(ROOT, "cpp", "client.exe")
JAVA = r"D:\神秘的项目\devkit\jdk-17.0.20.1+1\bin\java.exe"
JAVA_DIR = os.path.join(ROOT, "java")
CHAT_PORT = 19007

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


def run_client(args, nick, msg, wait=0.0):
    """启动真实客户端：注册→发言→退出，返回 stdout。
    公网隧道（bore.pub）响应延迟较大，各阶段留足等待时间。"""
    if wait:
        time.sleep(wait)
    p = spawn(args, stdin=subprocess.PIPE, stdout=subprocess.PIPE,
              stderr=subprocess.STDOUT, encoding="utf-8", errors="replace")
    p.stdin.write(nick + "\n")
    p.stdin.flush()
    time.sleep(8)          # 等待注册响应（公网延迟可能数秒）
    p.stdin.write(msg + "\n")
    p.stdin.flush()
    time.sleep(6)          # 等待消息送达
    p.stdin.write("?quit\n")
    p.stdin.flush()
    p.stdin.close()
    out, _ = p.communicate(timeout=30)
    return out


def main():
    try:
        # 本地聊天服务器
        spawn([sys.executable, os.path.join(ROOT, "python", "server.py"), str(CHAT_PORT)],
              cwd=os.path.join(ROOT, "python"),
              stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        time.sleep(1.0)

        # 连公共中继 bore.pub
        print("[*] 连接公共中继 bore.pub ...")
        local = spawn([BORE, "local", str(CHAT_PORT), "--to", "bore.pub"],
                      stdout=subprocess.PIPE, stderr=subprocess.STDOUT)
        host, port = read_listening(local)
        assert host and port, "未能通过 bore.pub 建立隧道"
        public = f"{host}:{port}"
        print(f"[*] 公网地址: {public}")

        # C++ 与 Java 客户端并行启动、同时在线，交错发消息（公网延迟大，留足时间）
        p_cpp = spawn([CPP_CLI, host, str(port)], stdin=subprocess.PIPE,
                      stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                      encoding="utf-8", errors="replace")
        p_cpp.stdin.write("cppuser\n")
        p_cpp.stdin.flush()

        time.sleep(2.0)
        p_java = spawn([JAVA, "-cp", JAVA_DIR, "Client", host, str(port)],
                       stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                       stderr=subprocess.STDOUT, encoding="utf-8", errors="replace")
        p_java.stdin.write("javauser\n")
        p_java.stdin.flush()

        time.sleep(8)   # 等待双方公网注册完成（bore.pub 延迟可能数秒）
        p_cpp.stdin.write("hello from cpp over public net\n")
        p_cpp.stdin.flush()
        time.sleep(5)
        p_java.stdin.write("hello from java over public net\n")
        p_java.stdin.flush()
        time.sleep(5)
        p_java.stdin.write("?quit\n")
        p_java.stdin.flush()
        time.sleep(2)
        p_cpp.stdin.write("?quit\n")
        p_cpp.stdin.flush()
        p_cpp.stdin.close()
        p_java.stdin.close()
        out_cpp, _ = p_cpp.communicate(timeout=30)
        out_java, _ = p_java.communicate(timeout=30)

        def _safe(s):
            enc = sys.stdout.encoding or "utf-8"
            try:
                return s.encode(enc, "replace").decode(enc, "replace")
            except Exception:
                return s
        print("=== C++ 客户端输出 ===")
        print(_safe(out_cpp))
        print("=== Java 客户端输出 ===")
        print(_safe(out_java))

        ok = True
        checks = [
            ("C++ 客户端收到 Java 客户端公网消息",
             re.search(r"SAY javauser M\d+ hello from java over public net", out_cpp) is not None),
            ("Java 客户端收到 C++ 客户端公网消息",
             re.search(r"SAY cppuser M\d+ hello from cpp over public net", out_java) is not None),
            ("C++ 客户端公网注册成功", "WELCOME cppuser" in out_cpp),
            ("Java 客户端公网注册成功", "WELCOME javauser" in out_java),
        ]
        for name, passed in checks:
            print(("PASS " if passed else "FAIL ") + name)
            ok = ok and passed
        print("BORE-PUB-CLIENTS-RESULT:", "ALL PASSED" if ok else "FAILED")
        return 0 if ok else 1
    finally:
        cleanup()


if __name__ == "__main__":
    sys.exit(main())
