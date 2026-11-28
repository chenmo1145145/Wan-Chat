# -*- coding: utf-8 -*-
"""
慢客户端隔离测试：一个连上后完全不读数据的客户端（模拟卡死的公网用户），
不应拖慢其他客户端的消息收发。

做法：
  1. 启动服务器；
  2. 连接 stalled 客户端并注册，此后不再 recv（内核接收缓冲区很快被填满）；
  3. alice 向所有人发一个 32MB 文件（服务器会先读入再转发），故意堵住 stalled；
  4. 紧接着 bob 发一条 SAY，测 alice 收到这条消息的延迟。
旧实现（全局/每连接阻塞写）下，步骤 3 会卡住广播，步骤 4 会超时；
队列 + 独立写线程实现下，延迟应在毫秒级。

用法: python tests/test_slow_client.py [python|cpp|java]
"""
import os
import socket
import subprocess
import sys
import time

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from test_file_recall_servers import (  # noqa: E402
    ROOT, JAVA, JAVA_DIR, PY_SRV, CPP_SRV, Peer, child_env, check, results, wait_port,
)

PROBE_LIMIT = 2.0   # 秒


def run_case(tag, server_cmd, port):
    print("\n=== %s 服务器 (port %d) ===" % (tag, port))
    srv = subprocess.Popen(server_cmd, env=child_env(),
                           stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    stalled = None
    peers = []
    try:
        if not wait_port(port):
            check("[%s] 服务器启动" % tag, False, "端口未监听")
            return
        stalled = socket.create_connection(("127.0.0.1", port), timeout=10)
        stalled.sendall(("HELLO stalled" + tag + "\n").encode("utf-8"))
        # 此后完全不读 —— 服务器写给它很快就会被 TCP 窗口卡住

        a = Peer(port, "alice" + tag)
        b = Peer(port, "bob" + tag)
        peers = [a, b]
        a.wait(lambda e: e[1].startswith("WELCOME alice"), 10, "WELCOME alice")
        b.wait(lambda e: e[1].startswith("WELCOME bob"), 10, "WELCOME bob")

        payload = os.urandom(32 * 1024 * 1024)
        t_file = time.time()
        a.send_file("stall-test.bin", payload)
        a.wait(lambda e: e[1].startswith("YOURMSG "), 40, "FILE YOURMSG")
        file_sec = time.time() - t_file
        print("[%s] 32MB 文件已被服务器接收并转发（%.2fs）" % (tag, file_sec))

        time.sleep(0.5)   # 让 stalled 的发送队列/写线程真正堵住

        t0 = time.time()
        b.send("SAY isolation-probe")
        ev = a.wait(lambda e: e[1].startswith("SAY bob" + tag + " ") and
                    e[1].endswith(" isolation-probe"), 8, "probe to alice")
        latency = time.time() - t0
        check("[%s] 卡死客户端在线时，其他客户端消息延迟 < %.0fs" % (tag, PROBE_LIMIT),
              latency < PROBE_LIMIT, "%.2fs" % latency)
        print("[%s] 探测消息延迟 %.3fs" % (tag, latency))
    except Exception as e:  # noqa: BLE001
        check("[%s] 慢客户端隔离测试" % tag, False, "%s: %s" % (type(e).__name__, e))
    finally:
        for p in peers:
            p.close()
        if stalled is not None:
            try:
                stalled.close()
            except OSError:
                pass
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
        run_case("python", [sys.executable, PY_SRV, "19401"], 19401)
    if "cpp" in targets:
        run_case("cpp", [CPP_SRV, "19402"], 19402)
    if "java" in targets:
        run_case("java", [JAVA, "-cp", JAVA_DIR, "Server", "19403"], 19403)

    print("=" * 48)
    ok = all(c for _, c in results)
    for name, cond in results:
        print(("PASS " if cond else "FAIL ") + name)
    print("SLOW-CLIENT-RESULT:", "ALL PASSED" if ok else "FAILED")
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())
