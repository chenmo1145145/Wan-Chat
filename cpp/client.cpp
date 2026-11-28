// WAN Chat C++ 客户端（Windows Winsock / Linux POSIX 双平台）
// 编译:
//   Windows (MinGW):  g++ client.cpp -o client.exe -lws2_32 -std=c++17
//   Windows (MSVC):   cl /EHsc client.cpp /link ws2_32.lib
//   Linux/macOS:      g++ client.cpp -o client -std=c++17 -pthread
// 用法: client [服务器IP] [端口]    默认 127.0.0.1:9000
// 命令: 直接输入文字发送（广播）；?who 查看在线；?quit 退出
#include <iostream>
#include <string>
#include <thread>
#include <atomic>
#include <cstring>
#include <cstdlib>

#ifdef _WIN32
  #define WIN32_LEAN_AND_MEAN
  #include <winsock2.h>
  #include <ws2tcpip.h>
  #include <windows.h>
  #pragma comment(lib, "ws2_32.lib")
  using SOCKET_T = SOCKET;
  #define CLOSESOCK closesocket
  #define SOCKERRNO (WSAGetLastError())
  inline void init_sockets() {
    WSADATA wsa;
    WSAStartup(MAKEWORD(2, 2), &wsa);
  }
#else
  #include <sys/socket.h>
  #include <netinet/in.h>
  #include <arpa/inet.h>
  #include <unistd.h>
  #include <netdb.h>
  using SOCKET_T = int;
  #define CLOSESOCK ::close
  #define SOCKERRNO errno
  inline void init_sockets() {}
#endif

static std::atomic<bool> done{false};

// 接收线程：持续读取服务器消息并打印
static void receiver(SOCKET_T sock) {
    std::string buf;
    char chunk[4096];
    while (!done) {
        int n = (int)recv(sock, chunk, sizeof(chunk), 0);
        if (n <= 0) break;
        buf.append(chunk, (size_t)n);
        size_t pos;
        while ((pos = buf.find('\n')) != std::string::npos) {
            std::string line = buf.substr(0, pos);
            buf.erase(0, pos + 1);
            if (!line.empty() && line.back() == '\r') line.pop_back();
            if (!line.empty())
                std::cout << "\r[服务器] " << line << "\n> " << std::flush;
        }
    }
    done = true;
}

int main(int argc, char* argv[]) {
#ifdef _WIN32
    SetConsoleOutputCP(65001);
    SetConsoleCP(65001);
#endif
    init_sockets();

    const char* host = argc > 1 ? argv[1] : "127.0.0.1";
    int port = argc > 2 ? std::atoi(argv[2]) : 9000;

    SOCKET_T sock = socket(AF_INET, SOCK_STREAM, 0);
    if (sock == INVALID_SOCKET) {
        std::cerr << "创建套接字失败" << std::endl;
        return 1;
    }

    // 解析服务器地址（支持 IP 与域名，如 bore.pub）
    struct addrinfo hints{};
    struct addrinfo* res = nullptr;
    hints.ai_family = AF_INET;          // IPv4
    hints.ai_socktype = SOCK_STREAM;
    std::string portstr = std::to_string(port);
    int rc = getaddrinfo(host, portstr.c_str(), &hints, &res);
    if (rc != 0 || res == nullptr) {
        std::cerr << "无法解析服务器地址: " << host << std::endl;
        return 1;
    }
    if (connect(sock, res->ai_addr, (int)res->ai_addrlen) != 0) {
        std::cerr << "连接服务器失败 (错误码 " << SOCKERRNO << ")" << std::endl;
        freeaddrinfo(res);
        return 1;
    }
    freeaddrinfo(res);
    std::cout << "已连接 " << host << ":" << port << std::endl;

    std::string nick;
    while (nick.empty()) {
        std::cout << "输入昵称（不能含空格）: ";
        std::getline(std::cin, nick);
        if (!nick.empty() && nick.find(' ') != std::string::npos) {
            std::cout << "昵称不能含空格，请重新输入" << std::endl;
            nick.clear();
        }
    }
    std::string hello = "HELLO " + nick + "\n";
    send(sock, hello.c_str(), (int)hello.size(), 0);

    std::thread recv_thread(receiver, sock);
    recv_thread.detach();

    std::string line;
    while (!done && std::getline(std::cin, line)) {
        if (line == "?quit") {
            send(sock, "BYE\n", 4, 0);
            break;
        } else if (line == "?who") {
            send(sock, "WHO\n", 4, 0);
        } else if (line.rfind("?recall ", 0) == 0) {
            std::string mid = line.substr(8);
            if (!mid.empty()) {
                std::string rc = "RECALL " + mid + "\n";
                send(sock, rc.c_str(), (int)rc.size(), 0);
            } else {
                std::cout << "用法: ?recall <消息ID>（ID 见 [服务器] SAY 行中的 M 编号）" << std::endl;
            }
        } else if (!line.empty()) {
            if (line.find('\n') != std::string::npos || line.find('\r') != std::string::npos) {
                std::cout << "消息不能包含换行" << std::endl;
                continue;
            }
            std::string msg = "SAY " + line + "\n";
            send(sock, msg.c_str(), (int)msg.size(), 0);
        }
    }
    done = true;
    CLOSESOCK(sock);
#ifdef _WIN32
    WSACleanup();
#endif
    std::cout << "已退出聊天。" << std::endl;
    return 0;
}
