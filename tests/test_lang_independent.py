# -*- coding: utf-8 -*-
"""
三套语言实现「各自独立」验证：Python / C++ / Java 分别用自己的 server + 自己的 client 端到端。
不涉及任何跨语言混用。验证：注册、互发消息、在线列表、退出。
用法: python tests/test_lang_independent.py
"""
import os
import re
import subprocess
import sys
import time

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
PY = sys.executable
DEVKIT_BIN = r"D:\神秘的项目\devkit\w64devkit\bin"
JDK_BIN = r"D:\神秘的项目\devkit\jdk-17.0.20.1+1\bin"
CPP_SRV = os.path.join(ROOT, "cpp", "server.exe")
CPP_CLI = os.path.join(ROOT, "cpp", "client.exe")
JAVA = os.path.join(JDK_BIN, "java.exe")
JAVA_DIR = os.path.join(ROOT, "java")
PY_SRV = os.path.join(ROOT, "python", "server.py")
PY_CLI = os.path.join(ROOT, "python", "client.py")

results = []


def child_env():
    env = dict(os.environ)
    env["PATH"] = DEVKIT_BIN + ";" + JDK_BIN + ";" + env.get("PATH", "")
    env["PYTHONIOENCODING"] = "utf-8"
    return env


def check(name, cond):
    results.append((name, cond))
    print(("PASS " if cond else "FAIL ") + name)


def safe(s):
    enc = sys.stdout.encoding or "utf-8"
    try:
        return s.encode(enc, "replace").decode(enc, "replace")
    except Exception:
        return s


def drive(tag, server_cmd, client_prefix, port, n1, n2, m1, m2):
    procs = []
    try:
        srv = subprocess.Popen(server_cmd, env=child_env(),
                               stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        procs.append(srv)
        time.sleep(1.6)
        p1 = subprocess.Popen(client_prefix + ["127.0.0.1", str(port)], env=child_env(),
                              stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                              stderr=subprocess.STDOUT, encoding="utf-8", errors="replace")
        p2 = subprocess.Popen(client_prefix + ["127.0.0.1", str(port)], env=child_env(),
                              stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                              stderr=subprocess.STDOUT, encoding="utf-8", errors="replace")
        procs += [p1, p2]
        p1.stdin.write(n1 + "\n"); p1.stdin.flush(); time.sleep(1.0)
        p2.stdin.write(n2 + "\n"); p2.stdin.flush(); time.sleep(1.3)
        p1.stdin.write(m1 + "\n"); p1.stdin.flush(); time.sleep(1.2)
        p2.stdin.write(m2 + "\n"); p2.stdin.flush(); time.sleep(1.2)
        p2.stdin.write("?quit\n"); p2.stdin.flush(); time.sleep(1.2)
        p1.stdin.write("?quit\n"); p1.stdin.flush(); time.sleep(0.6)
        p1.stdin.close(); p2.stdin.close()
        o1, _ = p1.communicate(timeout=25)
        o2, _ = p2.communicate(timeout=25)
        print("--- " + tag + " client1 ---")
        print(safe(o1))
        print("--- " + tag + " client2 ---")
        print(safe(o2))
        return o1, o2
    finally:
        for p in reversed(procs):
            try:
                p.terminate(); p.wait(timeout=5)
            except Exception:
                try: p.kill()
                except Exception: pass

def case_python():
    o1, o2 = drive(
        "Python", [PY, PY_SRV, "19201"], [PY, PY_CLI], 19201,
        "pyalice", "pybob",
        "hello from pyalice", "hello from pybob",
    )
    check("[Python] client1 收到 client2 消息",
          re.search(r"SAY pybob M\d+ hello from pybob", o1) is not None)
    check("[Python] client2 收到 client1 消息",
          re.search(r"SAY pyalice M\d+ hello from pyalice", o2) is not None)
    check("[Python] client1 上线列表含两人", re.search(r"LIST (pyalice,pybob|pybob,pyalice)", o1, re.M) is not None)
    check("[Python] client1 注册成功", "WELCOME pyalice" in o1)
    check("[Python] client1 收到下线通知", "QUIT pybob" in o1)


def case_cpp():
    o1, o2 = drive(
        "C++", [CPP_SRV, "19202"], [CPP_CLI], 19202,
        "cppuser1", "cppuser2",
        "hello from cppuser1", "hello from cppuser2",
    )
    check("[C++] client1 收到 client2 消息",
          re.search(r"SAY cppuser2 M\d+ hello from cppuser2", o1) is not None)
    check("[C++] client2 收到 client1 消息",
          re.search(r"SAY cppuser1 M\d+ hello from cppuser1", o2) is not None)
    check("[C++] client1 上线列表含两人", re.search(r"LIST (cppuser1,cppuser2|cppuser2,cppuser1)", o1, re.M) is not None)
    check("[C++] client1 注册成功", "WELCOME cppuser1" in o1)
    check("[C++] client1 收到下线通知", "QUIT cppuser2" in o1)


def case_java():
    o1, o2 = drive(
        "Java", [JAVA, "-Dfile.encoding=UTF-8", "-cp", JAVA_DIR, "Server", "19203"],
        [JAVA, "-Dfile.encoding=UTF-8", "-cp", JAVA_DIR, "Client"], 19203,
        "javauser1", "javauser2",
        "hello from javauser1", "hello from javauser2",
    )
    check("[Java] client1 收到 client2 消息",
          re.search(r"SAY javauser2 M\d+ hello from javauser2", o1) is not None)
    check("[Java] client2 收到 client1 消息",
          re.search(r"SAY javauser1 M\d+ hello from javauser1", o2) is not None)
    check("[Java] client1 上线列表含两人", re.search(r"LIST (javauser1,javauser2|javauser2,javauser1)", o1, re.M) is not None)
    check("[Java] client1 注册成功", "WELCOME javauser1" in o1)
    check("[Java] client1 收到下线通知", "QUIT javauser2" in o1)


def main():
    for fn in (case_python, case_cpp, case_java):
        try:
            fn()
        except Exception as e:
            check(fn.__name__ + " 执行异常", False)
            print("EXC:", type(e).__name__, e)
    print("=" * 44)
    ok = all(c for _, c in results)
    for name, cond in results:
        print(("PASS " if cond else "FAIL ") + name)
    print("INDEPENDENT-RESULT:", "ALL PASSED" if ok else "FAILED")
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())