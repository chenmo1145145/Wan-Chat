// WAN Chat Broker 服务器（C++ 版，Windows Winsock / Linux POSIX 双平台）
// 多线程 TCP 服务器：接收客户端注册、转发消息、维护在线列表。
// 协议与 README.md 一致，与 Python / Java 版互通。
//
// 发送模型：每个连接一条发送队列 + 一个独立写线程。
//   - 业务线程只负责把「一条消息 / 一整个文件（头行+数据）」入队，从不做阻塞写；
//     某个客户端网络慢或假死时，不会拖住其他客户端的收发（广播也不会被它卡住）。
//   - 队列有上限（消息条数 + 字节数），慢到消费不完的客户端会被断开，避免内存无限增长。
//   - 消息在队列里保持入队顺序；FILE 的头行与二进制数据是同一个消息单元，绝不会交错。
//
// 编译:
//   Windows (MinGW):  g++ server.cpp -o server.exe -lws2_32 -std=c++17 -O2 -static
//   Windows (MSVC):   cl /EHsc server.cpp /link ws2_32.lib
//   Linux/macOS:      g++ server.cpp -o server -std=c++17 -pthread -O2
// 用法: server [端口]   默认 9000，监听 0.0.0.0
#include <iostream>
#include <string>
#include <thread>
#include <map>
#include <mutex>
#include <deque>
#include <vector>
#include <atomic>
#include <cctype>
#include <cstring>
#include <cstdlib>
#include <set>
#include <memory>
#include <condition_variable>
#include <chrono>

#ifdef _WIN32
  #define WIN32_LEAN_AND_MEAN
  #include <winsock2.h>
  #include <ws2tcpip.h>
  #include <windows.h>
  #pragma comment(lib, "ws2_32.lib")
  using SOCKET_T = SOCKET;
  #define CLOSESOCK closesocket
  #define INVALID_SOCK INVALID_SOCKET
  inline void init_sockets() {
    WSADATA wsa;
    WSAStartup(MAKEWORD(2, 2), &wsa);
  }
  inline void cleanup_sockets() { WSACleanup(); }
  inline void shutdown_both(SOCKET_T s) { shutdown(s, SD_BOTH); }
#else
  #include <sys/socket.h>
  #include <netinet/in.h>
  #include <arpa/inet.h>
  #include <unistd.h>
  #include <netdb.h>
  using SOCKET_T = int;
  #define CLOSESOCK ::close
  #define INVALID_SOCK (-1)
  inline void init_sockets() {}
  inline void cleanup_sockets() {}
  inline void shutdown_both(SOCKET_T s) { shutdown(s, SHUT_RDWR); }
#endif

static const size_t kMaxQueueMsgs = 32;                       // 每连接待发消息上限
static const size_t kMaxQueueBytes = (size_t)300 * 1024 * 1024; // 每连接待发字节上限

// 一条待发送消息：由若干连续片段组成，片段作为一个整体按顺序写出
struct OutMsg {
    std::vector<std::shared_ptr<const std::string>> parts;
    size_t bytes = 0;
};

struct Client {
    SOCKET_T sock = INVALID_SOCK;
    std::string nick;                 // 受 clients_mutex 保护
    std::mutex qmtx;
    std::condition_variable cv;
    std::deque<std::shared_ptr<OutMsg>> q;
    size_t qbytes = 0;
    size_t inflight = 0;              // 写线程正在发送的消息条数
    bool closed = false;              // 受 qmtx 保护
};

static std::map<SOCKET_T, std::shared_ptr<Client>> clients;   // {socket: Client}
static std::mutex clients_mutex;
static std::atomic<int> msg_counter{0};
static std::mutex sent_ids_mutex;
static std::map<SOCKET_T, std::set<std::string>> sent_ids;

static bool send_all(SOCKET_T conn, const void* data, size_t len) {
    const char* p = (const char*)data;
    size_t off = 0;
    while (off < len) {
        int chunk = (int)((len - off) > (1u << 30) ? (1u << 30) : (len - off));
        int n = (int)send(conn, p + off, chunk, 0);
        if (n <= 0) return false;
        off += (size_t)n;
    }
    return true;
}

static void mark_closed(const std::shared_ptr<Client>& c) {
    {
        std::lock_guard<std::mutex> lk(c->qmtx);
        c->closed = true;
        c->q.clear();
        c->qbytes = 0;
    }
    c->cv.notify_all();
    shutdown_both(c->sock);
}

static std::shared_ptr<Client> find_client(SOCKET_T conn) {
    std::lock_guard<std::mutex> lk(clients_mutex);
    auto it = clients.find(conn);
    return it == clients.end() ? nullptr : it->second;
}

// 入队：不做任何网络写。队列溢出说明该客户端消费能力跟不上 —— 直接断开它。
static void enqueue(const std::shared_ptr<Client>& c, const std::shared_ptr<OutMsg>& m) {
    bool overflow = false;
    {
        std::lock_guard<std::mutex> lk(c->qmtx);
        if (c->closed) return;
        if (c->q.size() >= kMaxQueueMsgs || c->qbytes + m->bytes > kMaxQueueBytes) {
            c->closed = true;
            c->q.clear();
            c->qbytes = 0;
            overflow = true;
        } else {
            c->q.push_back(m);
            c->qbytes += m->bytes;
        }
    }
    if (overflow) {
        c->cv.notify_all();
        shutdown_both(c->sock);        // 唤醒可能阻塞在 send 的写线程
    } else {
        c->cv.notify_one();
    }
}

static void writer_loop(std::shared_ptr<Client> c) {
    while (true) {
        std::shared_ptr<OutMsg> m;
        {
            std::unique_lock<std::mutex> lk(c->qmtx);
            c->cv.wait(lk, [&] { return c->closed || !c->q.empty(); });
            if (c->closed) return;
            m = c->q.front();
            c->q.pop_front();
            c->qbytes -= m->bytes;
            c->inflight++;
        }
        bool ok = true;
        for (auto& part : m->parts) {
            if (!send_all(c->sock, part->data(), part->size())) { ok = false; break; }
        }
        {
            std::lock_guard<std::mutex> lk(c->qmtx);
            c->inflight--;
        }
        c->cv.notify_all();
        if (!ok) { mark_closed(c); return; }
    }
}

// 等待该连接把已入队的数据写完（用于 BYE 这类需要「发完再断」的收尾）
static void wait_drained(const std::shared_ptr<Client>& c, int timeout_ms) {
    std::unique_lock<std::mutex> lk(c->qmtx);
    c->cv.wait_for(lk, std::chrono::milliseconds(timeout_ms),
                   [&] { return c->closed || (c->q.empty() && c->inflight == 0); });
}

static void send_line(SOCKET_T conn, const std::string& line) {
    std::shared_ptr<Client> c = find_client(conn);
    if (!c) return;
    auto m = std::make_shared<OutMsg>();
    auto s = std::make_shared<const std::string>(line + "\n");
    m->parts.push_back(s);
    m->bytes = s->size();
    enqueue(c, m);
}

// 同一份文件数据在所有接收端之间共享，不逐客户端拷贝
static void send_file(SOCKET_T conn, const std::shared_ptr<OutMsg>& fm) {
    std::shared_ptr<Client> c = find_client(conn);
    if (c) enqueue(c, fm);
}

static void broadcast(const std::string& line, SOCKET_T exclude = INVALID_SOCK) {
    std::vector<std::shared_ptr<Client>> targets;
    {
        std::lock_guard<std::mutex> lock(clients_mutex);
        for (auto& kv : clients)
            if (kv.first != exclude)
                targets.push_back(kv.second);
    }
    auto m = std::make_shared<OutMsg>();
    auto s = std::make_shared<const std::string>(line + "\n");
    m->parts.push_back(s);
    m->bytes = s->size();
    for (auto& c : targets) enqueue(c, m);
}

static void broadcast_nick_list() {
    std::vector<std::string> nicks;
    {
        std::lock_guard<std::mutex> lock(clients_mutex);
        for (auto& kv : clients) {
            if (!kv.second->nick.empty()) nicks.push_back(kv.second->nick);
        }
    }
    std::string line = "LIST ";
    for (size_t i = 0; i < nicks.size(); ++i) {
        if (i) line += ",";
        line += nicks[i];
    }
    broadcast(line);
}

static std::string trim_left(const std::string& s) {
    size_t b = s.find_first_not_of(" \t\r\n");
    return b == std::string::npos ? "" : s.substr(b);
}

static void handle_client(std::shared_ptr<Client> c) {
    SOCKET_T conn = c->sock;
    std::string nick;
    std::string buf;
    char chunk[4096];

    while (true) {
        int n = (int)recv(conn, chunk, sizeof(chunk), 0);
        if (n <= 0) break;                    // 对端关闭或出错
        buf.append(chunk, (size_t)n);

        size_t pos;
        while ((pos = buf.find('\n')) != std::string::npos) {
            std::string line = buf.substr(0, pos);
            buf.erase(0, pos + 1);
            if (!line.empty() && line.back() == '\r') line.pop_back();
            if (line.empty()) continue;

            size_t sp = line.find(' ');
            std::string cmd = (sp == std::string::npos) ? line : line.substr(0, sp);
            std::string rest = (sp == std::string::npos) ? "" : line.substr(sp + 1);
            for (auto& ch : cmd) ch = (char)::toupper((unsigned char)ch);

            if (cmd == "HELLO") {
                if (!nick.empty()) { send_line(conn, "ERR 已注册过昵称"); continue; }
                std::string name = rest;
                size_t b = name.find_first_not_of(" \t\r\n");
                size_t e = name.find_last_not_of(" \t\r\n");
                name = (b == std::string::npos) ? "" : name.substr(b, e - b + 1);
                if (name.empty()) { send_line(conn, "ERR 昵称不能为空"); continue; }
                bool taken = false;
                {
                    std::lock_guard<std::mutex> lock(clients_mutex);
                    for (auto& kv : clients)
                        if (kv.second->nick == name) { taken = true; break; }
                    if (!taken) c->nick = name;
                }
                if (taken) { send_line(conn, "ERR 昵称已被占用"); continue; }
                nick = name;
                send_line(conn, "WELCOME " + name);
                broadcast("JOIN " + name, conn);
                broadcast_nick_list();
            } else if (cmd == "SAY") {
                if (nick.empty()) { send_line(conn, "ERR 请先 HELLO 注册昵称"); continue; }
                std::string text = trim_left(rest);
                if (text.empty()) { send_line(conn, "ERR 消息不能为空"); continue; }
                int id = ++msg_counter;
                std::string mid = "M" + std::to_string(id);
                { std::lock_guard<std::mutex> lk(sent_ids_mutex); sent_ids[conn].insert(mid); }
                send_line(conn, "YOURMSG " + mid);
                broadcast("SAY " + nick + " " + mid + " " + text, conn);
            } else if (cmd == "FILE") {
                if (nick.empty()) { send_line(conn, "ERR 请先 HELLO 注册昵称"); continue; }
                size_t sp2 = rest.rfind(' ');
                if (sp2 == std::string::npos) { send_line(conn, "ERR 用法: FILE <文件名> <字节数>"); continue; }
                std::string fname = rest.substr(0, sp2);
                long long fsz = -1;
                try { fsz = std::stoll(rest.substr(sp2 + 1)); } catch (...) { fsz = -1; }
                if (fsz < 0) { send_line(conn, "ERR 文件大小无效"); continue; }
                if (fsz > 200LL * 1024 * 1024) { send_line(conn, "ERR 文件过大（上限 200MB）"); continue; }
                std::string data;
                size_t take = buf.size() < (size_t)fsz ? buf.size() : (size_t)fsz;
                data.append(buf, 0, take);
                buf.erase(0, take);
                long long need = fsz - (long long)take;
                while (need > 0) {
                    char fbuf[65536];
                    int want = (int)(need < (long long)sizeof(fbuf) ? need : (long long)sizeof(fbuf));
                    int n2 = (int)recv(conn, fbuf, want, 0);
                    if (n2 <= 0) goto out;
                    data.append(fbuf, (size_t)n2);
                    need -= n2;
                }
                int fid = ++msg_counter;
                std::string fmid = "M" + std::to_string(fid);
                { std::lock_guard<std::mutex> lk(sent_ids_mutex); sent_ids[conn].insert(fmid); }
                send_line(conn, "YOURMSG " + fmid);

                std::vector<SOCKET_T> ftargets;
                {
                    std::lock_guard<std::mutex> lock(clients_mutex);
                    for (auto& kv : clients) if (kv.first != conn) ftargets.push_back(kv.first);
                }
                // 头行 + 数据组成一个消息单元，整份数据只保留一份、被所有接收端共享
                auto fm = std::make_shared<OutMsg>();
                auto body = std::make_shared<const std::string>(std::move(data));
                fm->parts.push_back(std::make_shared<const std::string>(
                    "FILE " + nick + " " + fname + " " + fmid + " " + std::to_string(fsz) + "\n"));
                fm->parts.push_back(body);
                fm->bytes = fm->parts[0]->size() + body->size();
                for (SOCKET_T fc : ftargets) send_file(fc, fm);
            } else if (cmd == "RECALL") {
                if (nick.empty()) { send_line(conn, "ERR 请先 HELLO 注册昵称"); continue; }
                std::string rmid = trim_left(rest);
                bool mine = false;
                {
                    std::lock_guard<std::mutex> lk(sent_ids_mutex);
                    auto it = sent_ids.find(conn);
                    if (it != sent_ids.end()) {
                        auto f = it->second.find(rmid);
                        if (f != it->second.end()) { it->second.erase(f); mine = true; }
                    }
                }
                if (!mine) { send_line(conn, "ERR 无权撤回该消息（ID 不存在或不属于你）"); continue; }
                broadcast("RECALL " + nick + " " + rmid);
            } else if (cmd == "WHO") {
                if (nick.empty()) { send_line(conn, "ERR 请先 HELLO 注册昵称"); continue; }
                std::vector<std::string> nicks;
                {
                    std::lock_guard<std::mutex> lock(clients_mutex);
                    for (auto& kv : clients)
                        if (!kv.second->nick.empty()) nicks.push_back(kv.second->nick);
                }
                std::string line = "LIST ";
                for (size_t i = 0; i < nicks.size(); ++i) {
                    if (i) line += ",";
                    line += nicks[i];
                }
                send_line(conn, line);
            } else if (cmd == "BYE") {
                send_line(conn, "BYE");
                wait_drained(c, 2000);       // 发出 BYE 后再断开
                goto out;
            } else {
                send_line(conn, "ERR 未知命令");
            }
        }
    }

out:
    {
        std::lock_guard<std::mutex> lock(clients_mutex);
        auto it = clients.find(conn);
        if (it != clients.end()) {
            if (!it->second->nick.empty()) nick = it->second->nick;
            clients.erase(it);
        }
    }
    {
        std::lock_guard<std::mutex> lk(sent_ids_mutex);
        sent_ids.erase(conn);
    }
    mark_closed(c);
    CLOSESOCK(conn);
    if (!nick.empty()) {
        broadcast("QUIT " + nick, conn);
        broadcast_nick_list();
    }
}

int main(int argc, char* argv[]) {
#ifdef _WIN32
    SetConsoleOutputCP(65001);
    SetConsoleCP(65001);
#endif
    init_sockets();

    int port = argc > 1 ? std::atoi(argv[1]) : 9000;

    SOCKET_T server = socket(AF_INET, SOCK_STREAM, 0);
    if (server == INVALID_SOCK) {
        std::cerr << "创建套接字失败" << std::endl;
        return 1;
    }
    int opt = 1;
    setsockopt(server, SOL_SOCKET, SO_REUSEADDR, (const char*)&opt, sizeof(opt));

    sockaddr_in addr{};
    addr.sin_family = AF_INET;
    addr.sin_addr.s_addr = htonl(INADDR_ANY);
    addr.sin_port = htons((unsigned short)port);
    if (bind(server, (sockaddr*)&addr, sizeof(addr)) != 0) {
        std::cerr << "绑定端口失败: " << port << std::endl;
        return 1;
    }
    if (listen(server, 64) != 0) {
        std::cerr << "监听失败" << std::endl;
        return 1;
    }
    std::cout << "[Broker] 监听 0.0.0.0:" << port << "，等待客户端连接…" << std::endl;

    while (true) {
        sockaddr_in peer{};
#ifdef _WIN32
        int peer_len = sizeof(peer);
#else
        socklen_t peer_len = sizeof(peer);
#endif
        SOCKET_T conn = accept(server, (sockaddr*)&peer, &peer_len);
        if (conn == INVALID_SOCK) continue;
        // 写超时：写线程单次 send 最多阻塞 30 秒；超时即视为假死客户端并断开
#ifdef _WIN32
        DWORD snd_timeout = 30000;
        setsockopt(conn, SOL_SOCKET, SO_SNDTIMEO, (const char*)&snd_timeout, sizeof(snd_timeout));
#else
        timeval tv{};
        tv.tv_sec = 30;
        setsockopt(conn, SOL_SOCKET, SO_SNDTIMEO, &tv, sizeof(tv));
#endif
        auto c = std::make_shared<Client>();
        c->sock = conn;
        {
            std::lock_guard<std::mutex> lock(clients_mutex);
            clients[conn] = c;
        }
        std::thread(writer_loop, c).detach();
        std::thread(handle_client, c).detach();
    }

    cleanup_sockets();
    return 0;
}
