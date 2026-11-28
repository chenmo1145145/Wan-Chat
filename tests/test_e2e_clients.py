# -*- coding: utf-8 -*-
import re
"""
端到端验证：启动 Python 服务器，两个真实 client.py 客户端同时在线互发消息。
用法: python tests/test_e2e_clients.py
"""
import subprocess
import sys
import time
import os

PORT = 19003
ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
CLIENT = os.path.join(ROOT, "python", "client.py")


def spawn_client():
    return subprocess.Popen(
        [sys.executable, CLIENT, "127.0.0.1", str(PORT)],
        cwd=os.path.join(ROOT, "python"),
        stdin=subprocess.PIPE,
        stdout=subprocess.PIPE,
        stderr=subprocess.STDOUT,
        encoding="utf-8",
        errors="replace",
    )


server = subprocess.Popen(
    [sys.executable, os.path.join(ROOT, "python", "server.py"), str(PORT)],
    cwd=os.path.join(ROOT, "python"),
    stdout=subprocess.DEVNULL,
    stderr=subprocess.DEVNULL,
)
time.sleep(1.5)
p1 = p2 = None
try:
    # alice 上线
    p1 = spawn_client()
    p1.stdin.write("alice\n")
    p1.stdin.flush()
    time.sleep(0.8)

    # bob 上线
    p2 = spawn_client()
    p2.stdin.write("bob\n")
    p2.stdin.flush()
    time.sleep(0.8)

    # 双方都上线后：alice 发消息（bob 应收），bob 查列表并回消息（alice 应收）
    p1.stdin.write("hello from alice\n")
    p1.stdin.flush()
    time.sleep(0.8)
    p2.stdin.write("?who\n")
    p2.stdin.flush()
    time.sleep(0.8)
    p2.stdin.write("hello from bob\n")
    p2.stdin.flush()
    time.sleep(1.0)

    # bob 先退出，alice 随后退出
    p2.stdin.write("?quit\n")
    p2.stdin.flush()
    time.sleep(1.0)
    p1.stdin.write("?quit\n")
    p1.stdin.flush()
    p1.stdin.close()
    p2.stdin.close()

    out1, _ = p1.communicate(timeout=15)
    out2, _ = p2.communicate(timeout=15)
    p1 = p2 = None

    def _safe(s):
        enc = sys.stdout.encoding or "utf-8"
        try:
            return s.encode(enc, "replace").decode(enc, "replace")
        except Exception:
            return s
    print("=== alice 客户端输出 ===")
    print(_safe(out1))
    print("=== bob 客户端输出 ===")
    print(_safe(out2))

    # 断言关键消息
    ok = True
    checks = [
        ("alice 收到 bob 上线通知", "JOIN bob" in out1),
        ("alice 收到 bob 消息", re.search(r"SAY bob M\d+ hello from bob", out1) is not None),
        ("bob 收到 alice 消息", re.search(r"SAY alice M\d+ hello from alice", out2) is not None),
        ("bob 在线列表包含两人", "LIST alice,bob" in out2),
        ("alice 收到 bob 下线通知", "QUIT bob" in out1),
    ]
    for name, passed in checks:
        print(("PASS " if passed else "FAIL ") + name)
        ok = ok and passed
    print("E2E-RESULT:", "ALL PASSED" if ok else "FAILED")
    sys.exit(0 if ok else 1)
finally:
    if p1:
        p1.kill()
    if p2:
        p2.kill()
    server.terminate()
    try:
        server.wait(timeout=5)
    except subprocess.TimeoutExpired:
        server.kill()
