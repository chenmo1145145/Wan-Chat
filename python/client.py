# -*- coding: utf-8 -*-
"""
WAN Chat Python 客户端
用法: python client.py [服务器IP] [端口]   默认 127.0.0.1:9000
命令: 直接输入文字发送（广播）；?who 查看在线；?quit 退出
"""
import socket
import sys
import threading


def receiver(sock):
    """接收线程：持续打印服务器消息。"""
    buf = b""
    while True:
        try:
            data = sock.recv(4096)
        except OSError:
            break
        if not data:
            break
        buf += data
        while b"\n" in buf:
            raw, buf = buf.split(b"\n", 1)
            line = raw.decode("utf-8", "replace").strip("\r")
            if line:
                print("\r[服务器] " + line)
                print("> ", end="", flush=True)


def main():
    host = sys.argv[1] if len(sys.argv) > 1 else "127.0.0.1"
    port = int(sys.argv[2]) if len(sys.argv) > 2 else 9000

    sock = socket.create_connection((host, port), timeout=10)
    print(f"已连接 {host}:{port}")

    nick = ""
    while not nick or " " in nick:
        nick = input("输入昵称（不能含空格）: ").strip()
    sock.sendall(f"HELLO {nick}\n".encode("utf-8"))

    threading.Thread(target=receiver, args=(sock,), daemon=True).start()

    try:
        while True:
            text = input("> ").strip()
            if not text:
                continue
            if text == "?quit":
                sock.sendall(b"BYE\n")
                break
            elif text == "?who":
                sock.sendall(b"WHO\n")
            elif text.startswith("?recall "):
                mid = text[len("?recall "):].strip()
                if mid:
                    sock.sendall(f"RECALL {mid}\n".encode("utf-8"))
                else:
                    print("用法: ?recall <消息ID>（ID 见 [服务器] SAY 行中的 M 编号）")
            else:
                if "\n" in text or "\r" in text:
                    print("消息不能包含换行")
                    continue
                sock.sendall(f"SAY {text}\n".encode("utf-8"))
    except (KeyboardInterrupt, EOFError):
        try:
            sock.sendall(b"BYE\n")
        except OSError:
            pass
    finally:
        try:
            sock.close()
        except OSError:
            pass
    print("已退出聊天。")


if __name__ == "__main__":
    main()
