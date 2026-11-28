# WAN Chat — 广域网聊天程序（Python / C++ / Java 三语言各自独立实现）

[中文](README.md) | **English** ([README.en.md](README.en.md))

![languages](https://img.shields.io/badge/languages-Python%20%7C%20C%2B%2B%20%7C%20Java-blue)
![license](https://img.shields.io/badge/license-MIT-green)
![platform](https://img.shields.io/badge/platform-Windows%20%7C%20Linux%20%7C%20macOS-lightgrey)
![gui](https://img.shields.io/badge/GUI-WPF%20%C2%B7%20.NET%204.8-purple)

一个基于 **Broker（消息中转服务器）** 架构的广域网聊天程序。客户端连入中心服务器，消息由服务器转发给其他所有客户端。

**三种语言各自实现一套完整的「客户端 + 服务器」**，共用同一份文本协议，**跨语言互通**（例如 Python 客户端可以连入 Java 服务器）。另附两个 Windows 原生 GUI：统一控制面板（启停服务、管理隧道、查看日志）与苹果风格聊天客户端（气泡界面、文件传输、撤回）。

```
 Python 客户端 ---+        +--- Python 服务器（python/server.py）
 C++   客户端 ---+-- Broker --+--- C++   服务器（cpp/server.cpp）
 Java  客户端 ---+        +--- Java  服务器（java/Server.java）
```

## 目录

- [为什么要有这个项目](#为什么要有这个项目)
- [核心特性](#核心特性)
- [快速开始](#快速开始)
- [架构设计](#架构设计)
- [目录结构](#目录结构)
- [协议规范](#协议规范)
- [三语言实现对比](#三语言实现对比)
- [编译与运行](#编译与运行)
- [客户端使用](#客户端使用)
- [bore 隧道部署](#bore-隧道部署)
- [统一控制面板](#统一控制面板)
- [苹果风格聊天客户端](#苹果风格聊天客户端)
- [自动化测试](#自动化测试)
- [故障排查 FAQ](#故障排查-faq)
- [性能说明](#性能说明)
- [开发指南](#开发指南)
- [License](#license)

---

## 为什么要有这个项目

Socket 编程教程通常只给出「一个客户端 + 一个服务器」的最小示例：单线程、单连接、纯打印。但真实项目会遇到一堆教程不会提的问题：

- 服务器如何同时服务几十个客户端，且**一个卡死的连接不能拖慢所有人**？
- 广播消息时多个线程同时写同一个 socket，**字节流如何避免交错**？
- 传输二进制文件时，**头行和文件数据如何保证不会被别的消息插队**？
- 撤回一条消息，**如何保证只有发送者能撤自己的消息**？
- 同样的协议，**三种语言实现能否互通**？各自的线程模型差异在哪？
- 服务跑在家里 NAT 后面，**外部客户端怎么连进来**？

WAN Chat 把这些问题逐个做成了可运行的代码与可复现的测试。三种语言刻意保持「同一份协议、同一种行为」，但内部线程模型各按该语言的习惯编写——这是一份可以对照阅读的「分布式小系统三语言实现范本」。

## 核心特性

**协议与服务器**

- 基于 TCP 的行协议，UTF-8 编码，命令集精简（9 条），易实现、易调试
- 广播消息/文件携带服务器分配的全局唯一 ID（M1、M2…），支持撤回
- 撤回带归属校验：只能撤自己发的消息，越权撤回被拒绝
- 每连接独立发送队列 + 独立写线程：慢客户端不拖累他人，积压超限自动断开
- FILE 头行与二进制载荷作为同一队列单元原子写出，多发送者并发也不会错位
- 三语言服务器行为完全一致，可与任意语言的客户端混用

**客户端**

- 三种语言的命令行客户端，命令集一致（?who / ?quit / ?recall）
- Windows 原生 GUI 聊天客户端：iMessage 风格气泡、在线列表、文件传输（不超过 200MB）、撤回
- 支持 --send 参数免对话框直接发文件，方便脚本化

**工具与部署**

- 统一控制面板：一键启停三种服务器、管理 bore 隧道、实时查看日志
- 集成 bore 隧道支持：公共中继 bore.pub 零成本公网穿透，或自建中继带密码
- 全程零第三方依赖：Python 用标准库、C++ 用系统 socket、Java 用 JDK 自带类、GUI 用系统自带 .NET Framework 4.8

**工程质量**

- 10 个自动化测试脚本，覆盖协议层、端到端、跨语言、隧道、文件、撤回、慢客户端隔离
- 全部测试已实测通过，结果与复现命令见「自动化测试」一节

---

## 快速开始

### 场景一：本机双客户端互聊

```
bash
# 终端 1：启动服务器
python python/server.py 9000

# 终端 2：客户端 A
python python/client.py 127.0.0.1 9000
# 输入昵称 alice

# 终端 3：客户端 B
python python/client.py 127.0.0.1 9000
# 输入昵称 bob

# 在 alice 窗口输入 hello
# bob 窗口立刻显示 [服务器] SAY alice M1 hello
```

### 场景二：图形界面互聊

```
text
1. 双击 control-panel/ControlPanel.exe   -> 点「全部启动」
2. 双击 chat-gui/ChatClient.exe           -> 填 127.0.0.1:19001 -> 点「连接」
3. 再双击一次 ChatClient.exe              -> 填 127.0.0.1:19001 -> 点「连接」
4. 两个窗口即可互发消息、发文件（回形针按钮）、右键气泡撤回
```

### 场景三：跨地域聊天（NAT 穿透）

```
bash
# 本机：服务器 + 隧道
python python/server.py 9000
tools/bore.exe local 9000 --to bore.pub
# 输出：listening at bore.pub:34527

# 任何地点的朋友
python python/client.py bore.pub 34527
```

---

## 架构设计

### 整体拓扑

```
┌──────────┐   TCP    ┌──────────────┐   TCP    ┌──────────┐
│ Client A │?────────?│              │?────────?│ Client B │
└──────────┘          │    Broker    │          └──────────┘
                      │   (服务器)    │
┌──────────┐   TCP    │              │   TCP    ┌──────────┐
│ Client C │?────────?│              │?────────?│ Client D │
└──────────┘          └──────────────┘          └──────────┘
                             │
                             │ 可被 bore 隧道暴露到公网
                             ▼
                       bore.pub:PORT
                             ▲
                             │
                      ┌──────┴──────┐
                      │  远程客户端   │
                      └─────────────┘
```

Broker 只做三件事：**维护在线名单**、**转发广播**、**分配消息 ID**。它不存储历史消息，消息发出后立即转发给当前所有在线客户端——这让服务器保持极简，也让三语言实现的复杂度可控。

### 服务器端线程模型（三语言一致的设计）

每个客户端连接在服务器端对应**两条线程**：

```
读线程（业务线程）
  while (recv 一行):
      解析命令 -> 更新状态 -> 广播 = 入队

写线程（每连接专属）
  while (队列非空):
      出队一条 -> 写入 socket

          ▲
          │ 其他线程只 enqueue，不直接写 socket
          │
   ┌──────┴───────┐
   │ 发送队列(有界) │
   │ 32 条 / 300MB  │
   └──────────────┘
```

**为什么要这么设计？**

如果直接在业务线程里调用 send()，会遇到两个问题：

1. **广播阻塞**：A 发消息 → 遍历所有客户端逐个写 socket → 如果 C 的网络很慢，写 C 时就会阻塞，导致 A、B、D 全都收不到消息。
2. **并发交错**：B 和 D 同时发消息 → 两个线程同时往 A 的 socket 写 → 字节流可能交错，A 收到的是半截 B 的消息 + 半截 D 的消息。

拆成「入队 + 专属写线程」后：

- 业务线程只做内存入队（几乎零耗时），广播对所有人都是「尽快入队」，不等网络
- 每个 socket 只有一个写线程，写入天然串行，永不交错
- 某个客户端积压超过上限（说明它消费不过来），服务器主动断开它，保护内存

### 文件传输的特殊处理

文件传输是 FILE 头行 + 二进制载荷两段。如果分两次独立入队，中间的间隙可能被别的消息插进来，导致接收端解析错位（把别人的消息当成文件内容）。

因此三语言实现都把「头行 + 载荷」**打包成一个队列单元**，写线程一次性写完这一整个单元，中间不会插入其他消息。同时文件字节在所有接收端之间共享同一份内存，不逐端复制。

### 背压与慢客户端隔离

| 语言 | 背压上限 | 超时处理 |
|---|---|---|
| Python | 32 条 / 300 MB | 无（依赖积压上限触发断开） |
| C++ | 32 条 / 300 MB | 30 秒发送超时，彻底假死的连接回收 |
| Java | 32 条 / 300 MB | 无（依赖积压上限触发断开） |

tests/test_slow_client.py 专门验证这一点：一个完全不读数据的连接在线时，向它广播 32MB 之后，其他客户端发消息的到达延迟仍在毫秒级。

### 消息 ID 与撤回机制

服务器维护一个全局自增计数器，每条 SAY / FILE 分配一个 M<n> 编号：

```
客户端 B 发送 SAY hello
    |
    +-> 服务器分配 M7，记入 sent_ids[B] = {..., M7}
    |
    +-> 回给 B：YOURMSG M7        （B 本地关联气泡与 ID）
    |
    +-> 广播其他人：SAY bob M7 hello

客户端 B 发送 RECALL M7
    |
    +-> 服务器检查：M7 属于 sent_ids[B] ？
    |       是 -> 从集合移除，广播 RECALL bob M7
    |       否 -> 回 ERR 无权撤回该消息
    |
    +-> 所有人（含 B）收到 RECALL bob M7 -> 气泡标记为已撤回
```

sent_ids 是每连接一个集合，连接断开时一并清理，不会泄漏。

---

## 目录结构

```
wan-chat/
├── README.md                    # 中文说明（本文件）
├── README.en.md                 # 英文说明
├── LICENSE                      # MIT 许可证
├── .gitignore                   # 排除编译产物/日志/缓存
├── start.bat                    # Windows 交互式启动菜单
│
├── python/                      # Python 版（仅标准库）
│   ├── server.py                # Broker 服务器：多线程 TCP、独立写线程、背压
│   └── client.py                # 客户端：接收线程 + 主线程读输入
│
├── cpp/                         # C++ 版（Winsock / POSIX 双平台）
│   ├── server.cpp               # Broker 服务器：std::thread + 队列
│   └── client.cpp               # 客户端：getaddrinfo 解析域名，支持 bore.pub
│
├── java/                        # Java 版（JDK 8+）
│   ├── Server.java              # Broker 服务器：字节级 Conn 读取器、原子文件转发
│   └── Client.java              # 客户端：BufferedReader / PrintWriter
│
├── server/                      # Python 服务器的同步副本（与 python/server.py 内容一致）
│   └── server.py
│
├── control-panel/               # 统一控制面板（C# / WPF / .NET 4.8）
│   ├── ControlPanel.cs          # 源码：单文件、纯代码构建 UI（无 XAML）
│   ├── logs/                    # 按服务分文件的运行日志
│   └── _deprecated_web/         # 已废弃的网页版方案（仅归档）
│
├── chat-gui/                    # 苹果风格聊天客户端（C# / WPF / .NET 4.8）
│   └── ChatClient.cs            # 源码：iMessage 气泡 + 文件传输 + 撤回 + --send
│
├── installer/                   # 打包相关
│   └── IconGen.cs               # 图标生成工具源码
│
├── tools/                       # 隧道工具
│   └── bore.exe                 # bore v0.5.2（Windows 版）
│
└── tests/                       # 自动化测试（10 个脚本）
    ├── test_protocol.py             # 协议层：注册/广播/列表/退出/冲突/拦截
    ├── test_e2e_clients.py          # 端到端：两个真实客户端进程互发
    ├── test_servers_cpp_java.py     # C++/Java 服务器 + 跨语言客户端互通
    ├── test_lang_independent.py     # 三语言各自独立验证（本语言服务器+本语言客户端）
    ├── test_file_recall_servers.py  # 三套服务器：文件传输 + 撤回 + 越权拒绝
    ├── test_slow_client.py          # 慢客户端隔离：卡死连接不拖慢他人
    ├── test_bore_tunnel.py          # bore 本地中继 + 隧道 + 双客户端
    ├── test_bore_cpp.py             # bore 隧道 + C++ 服务器
    ├── test_bore_pub.py             # bore.pub 公共中继公网实测
    └── test_bore_pub_clients.py     # bore.pub 公网 + C++/Java 客户端
```

---

## 协议规范

### 基础约定

- **传输层**：TCP
- **编码**：UTF-8（无 BOM）
- **分帧**：每条消息以换行结尾（\r\n 也兼容，接收端自动去 \r）
- **限制**：单行文本不含换行；单文件不超过 200MB；昵称不含空格且不可重复

### 命令总表

| 方向 | 命令 | 含义 | 备注 |
|---|---|---|---|
| 客户端→服务器 | HELLO <昵称> | 注册昵称 | 每连接只能一次 |
| 客户端→服务器 | SAY <文本> | 广播一条消息 | 须先 HELLO |
| 客户端→服务器 | FILE <文件名> <字节数> | 发送文件，随后紧跟二进制载荷 | 须先 HELLO |
| 客户端→服务器 | WHO | 请求在线列表 | 返回一条 LIST |
| 客户端→服务器 | RECALL <消息ID> | 撤回自己发的消息/文件 | 服务器校验归属 |
| 客户端→服务器 | BYE | 主动退出 | 服务器回 BYE 后断开 |
| 服务器→客户端 | WELCOME <昵称> | 注册成功 | 紧跟一条 LIST |
| 服务器→客户端 | ERR <原因> | 任何失败 | 见下方错误表 |
| 服务器→客户端 | JOIN <昵称> | 有人上线（不含自己） | 广播给其他人 |
| 服务器→客户端 | QUIT <昵称> | 有人下线 | 广播给其他人 |
| 服务器→客户端 | SAY <昵称> <ID> <文本> | 收到某人消息 | 文本可含空格 |
| 服务器→客户端 | FILE <昵称> <文件名> <ID> <字节数> | 收到某文件的开头 | 紧跟二进制载荷 |
| 服务器→客户端 | LIST <昵称1>,<昵称2>,... | 当前在线名单 | 上线/下线后自动推送 |
| 服务器→客户端 | YOURMSG <ID> | 自己刚发的消息/文件被分配了 ID | 仅发给发送者 |
| 服务器→客户端 | RECALL <昵称> <ID> | 某人撤回了一条消息 | 广播给所有人（含发送者） |

### 错误返回表

| ERR 内容 | 触发条件 |
|---|---|
| 昵称不能为空 | HELLO 后无昵称 |
| 昵称已被占用 | 昵称与他人重复 |
| 已注册过昵称 | 同一连接重复 HELLO |
| 请先 HELLO 注册昵称 | 未注册就 SAY / FILE / WHO / RECALL |
| 消息不能为空 | SAY 后无内容 |
| 用法: FILE <文件名> <字节数> | FILE 参数格式错误 |
| 文件大小无效 | 字节数不是非负整数 |
| 文件过大（上限 200MB） | 超过上限 |
| 无权撤回该消息（ID 不存在或不属于你） | RECALL 的 ID 不属于发送者 |
| 未知命令 | 无法识别的命令 |

### 一次完整的会话示例

```
# 客户端 A（alice）连接
-> HELLO alice
<- WELCOME alice
<- LIST alice

# 客户端 B（bob）连接
-> HELLO bob
<- WELCOME bob
<- LIST alice,bob

# A 收到 bob 上线通知
<- JOIN bob
<- LIST alice,bob

# B 发消息
-> SAY 大家好
<- YOURMSG M1              （B 自己收到）
# A 收到
<- SAY bob M1 大家好

# A 查询在线
-> WHO
<- LIST alice,bob

# B 撤回刚才那条
-> RECALL M1
# 双方都收到
<- RECALL bob M1

# B 退出
-> BYE
<- BYE
# A 收到
<- QUIT bob
<- LIST alice
```

### 文件传输时序

```
发送方 A                   服务器                    接收方 B
   |                         |                         |
   +- FILE a.bin 104 ------->|                         |
   +- [104 字节二进制] ------>|                         |
   |                         +- YOURMSG M2 ----------->| (回给 A)
   |<- YOURMSG M2 -----------+                         |
   |                         +- FILE alice a.bin M2 104 ->|
   |                         +- [104 字节二进制] ------>|
   |                         |                         +- 自动保存到
   |                         |                         |  Documents/WanChatDownloads/
```

关键点：服务器精确读取字节数指定的二进制长度，读到多少转发多少，不与文本行混淆；头部行与载荷在同一临界区内写入，避免与其他广播交错。

---

## 三语言实现对比

三套实现遵循同一份协议，但内部按各自语言的惯用法编写，可横向对照阅读：

| 维度 | Python | C++ | Java |
|---|---|---|---|
| 并发模型 | threading.Thread 每连接两条 | std::thread + std::mutex + condition_variable | Thread + ConcurrentHashMap + synchronized |
| socket 读写 | socket.sendall / recv | send / recv（Winsock 或 POSIX） | InputStream / OutputStream |
| 行读取 | 手动 buffer 切换行 | 手动 std::string::find | 自定义 Conn 字节级读取器 |
| 文件二进制读取 | 从 buffer 切出 size 字节 | 同左，std::string 存二进制 | Conn.readBytes(long) 精确读取 |
| 发送同步 | 每连接 threading.Lock | 全局 send_mutex + 每连接队列 | 每连接 Object 锁 |
| 内存管理 | GC | RAII + 显式 clients.erase | GC + finally 清理 |
| 平台 | 全平台 | Windows Winsock / Linux POSIX 双套 ifdef | 全平台 |
| 依赖 | 标准库 | 系统 socket 库 | JDK 标准库 |
| 编译 | 无需编译 | g++ -std=c++17 或 MSVC | javac（JDK 8+） |

兼容性：三套实现的消息格式与状态机完全一致，可任意组合。例如 Java 服务器配 Python 客户端、C++ 服务器配 Java 客户端。tests/test_servers_cpp_java.py 覆盖了 4 种组合。

### 已知差异（不影响互通）

- C++ 版额外有 30 秒发送超时，能回收彻底假死的连接；Python/Java 依赖队列积压上限触发断开
- Java 版的 Conn 类是自己写的字节级读取器（不用 BufferedReader），因为 BufferedReader 无法精确读取二进制长度
- Python 版使用 SO_REUSEADDR，便于快速重启；另两版也各自设置了等价选项

---

## 编译与运行

### Python

无需编译，仅依赖标准库（Python 3.7+）。

```
bash
# 启动服务器（默认端口 9000）
python python/server.py
python python/server.py 19001          # 指定端口

# 启动客户端
python python/client.py                # 默认 127.0.0.1:9000
python python/client.py bore.pub 34527 # 指定地址与端口
```

### C++

需要支持 C++17 的编译器。Windows 用 MinGW-w64 或 MSVC，Linux/macOS 用 g++/clang++。

**Windows（MinGW-w64 / g++）**

```
bash
g++ cpp/server.cpp -o cpp/server.exe -lws2_32 -std=c++17 -O2 -static
g++ cpp/client.cpp -o cpp/client.exe -lws2_32 -std=c++17 -O2 -static
cpp/server.exe 9000
cpp/client.exe 127.0.0.1 9000
```

**Windows（MSVC，在 Visual Studio Developer Command Prompt 中）**

```
cmd
cl /EHsc cpp\server.cpp /link ws2_32.lib
cl /EHsc cpp\client.cpp /link ws2_32.lib
server.exe 9000
client.exe 127.0.0.1 9000
```

**Linux / macOS**

```
bash
g++ cpp/server.cpp -o cpp/server -std=c++17 -pthread -O2
g++ cpp/client.cpp -o cpp/client -std=c++17 -pthread -O2
./cpp/server 9000
./cpp/client 127.0.0.1 9000
```

说明：静态链接（-static）会让生成的 exe 不依赖 MinGW 运行库，可直接拷给别人运行；不需要的话去掉即可。客户端使用 getaddrinfo 解析地址，因此可以直接填域名（如 bore.pub）。

### Java

需要 JDK 8 或更高版本。

```
bash
javac -encoding UTF-8 java/Server.java
javac -encoding UTF-8 java/Client.java

java -cp java Server 9000
java -cp java Client 127.0.0.1 9000
```

注意：-encoding UTF-8 不可省略，否则源码中的中文错误提示在 GBK 环境下会被编译成乱码。Windows 控制台如果显示中文异常，可加 -Dfile.encoding=UTF-8 启动：

```
bash
java -Dfile.encoding=UTF-8 -cp java Server 19003
```

### 端口约定

| 用途 | 端口 |
|---|---|
| 手工运行默认 | 9000 |
| 控制面板 Python | 19001 |
| 控制面板 C++ | 19002 |
| 控制面板 Java | 19003 |

---

## 客户端使用

三种语言的命令行客户端命令完全一致：

| 输入 | 作用 |
|---|---|
| 任意文字 + 回车 | 广播给聊天室所有人 |
| ?who | 查看当前在线用户 |
| ?recall <消息ID> | 撤回自己发的某条消息/文件（ID 见 SAY 行中的 M 编号） |
| ?quit | 退出聊天 |

注意：昵称不能含空格，也不能与他人重复；消息内容不能包含换行。

---

## bore 隧道部署

聊天服务器通常跑在家里的 NAT 后面，外网客户端无法直连。bore 是一个 Rust 编写的 TCP 隧道工具：本地运行 bore local，通过远程中继把本地端口暴露到公网，从而绕过 NAT 与防火墙。

本仓库附带 Windows 版 tools/bore.exe（v0.5.2，已实测可用）。其他平台可用 cargo install bore-cli 安装，或从 GitHub Releases 下载。

### 模式 A：公共中继 bore.pub（零成本，最快上手）

```
bash
# 本地机器上，聊天服务器跑在 9000 端口
tools\bore.exe local 9000 --to bore.pub
# 输出类似: listening at bore.pub:34527
```

所有客户端直接连接 bore.pub:34527 即可跨地域聊天，无需任何公网服务器。

注意：公共中继位于海外，延迟可能有数秒；端口号每次随机，重启隧道后会变化。

### 模式 B：自建中继（推荐，可控、可加密码）

**第一步**：在公网服务器（VPS）上运行中继（默认监听 0.0.0.0:7835，防火墙需放行该端口）：

```
bash
bore server --secret 你的密码
```

**第二步**：在本地机器上建立隧道：

```
bash
tools\bore.exe local 9000 --to 公网服务器IP --secret 你的密码
# 输出类似: listening at 公网服务器IP:43210
```

**第三步**：客户端连接 公网服务器IP:43210 即可聊天。

**固定公网端口**（方便记住聊天室地址）：

```
bash
tools\bore.exe local 9000 --to 公网服务器IP --port 19000 --secret 你的密码
# 之后客户端连 公网服务器IP:19000
```

### 三种语言的客户端连隧道

无论哪种模式，把服务器地址换成 bore 输出的隧道地址即可：

```
bash
python python/client.py bore.pub 34527        # Python 客户端
cpp/client.exe bore.pub 34527                 # C++ 客户端
java -cp java Client bore.pub 34527           # Java 客户端
```

GUI 客户端（ChatClient）直接在网址框里填 bore.pub:34527 即可。

---

## 统一控制面板

control-panel/ 提供一个现代 Fluent Design（WinUI3 风格）的 Windows 原生桌面控制面板，用一条命令统一启停三种语言的服务器与 bore 隧道，并实时查看日志。

### 功能

- **服务管理**：Python / C++ / Java 三个服务器各自的启动、停止、一键重启；实时显示运行状态、PID、运行时长、端口监听情况
- **bore 隧道**：选择目标服务（Python/C++/Java）、中继（bore.pub 公共中继或本地自建 bore server）、可选固定端口；一键建立隧道并显示公网地址（可复制）
- **全局操作**：全部启动 / 全部停止
- **实时日志**：按服务分标签滚动显示服务器输出（三服务统一 UTF-8：Python 端开启 UTF-8 + 行缓冲，Java 端以 -Dfile.encoding=UTF-8 启动，中文日志不会乱码或缺行）
- **界面**：深色 Fluent 风格（卡片、状态灯、Mica 背景、无边框自绘标题栏）

### 运行方式

无需浏览器、无需网页、无需任何额外运行时：

```
text
双击 control-panel/ControlPanel.exe
```

面板基于 C# + WPF + .NET Framework 4.8 编写。.NET Framework 4.8 是 Windows 10/11 系统自带组件，双击 exe 即可运行，不依赖浏览器、Python 或任何第三方运行时。UI 全部由代码构建（无 XAML），风格复刻 WinUI3 / Fluent Design。

### 自行编译（可选）

面板源码为单文件 ControlPanel.cs（需 UTF-8 BOM 保存），使用系统自带编译器：

```
bat
"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe ^
  /out:ControlPanel.exe /optimize+ /main:WanChatPanel.Program ^
  /r:System.dll /r:System.Core.dll /r:System.Xaml.dll ^
  /r:"...\WPF\PresentationFramework.dll" /r:"...\WPF\PresentationCore.dll" /r:"...\WPF\WindowsBase.dll" ^
  ControlPanel.cs
```

（...\WPF\ 指 C:\Windows\Microsoft.NET\Framework64\v4.0.30319\WPF\。）

### 使用注意

- 面板管理下的固定端口：Python 19001 / C++ 19002 / Java 19003（与手工运行的 9000 互不冲突）
- 关闭面板窗口**不会**停止已启动的服务器进程，请用面板的「停止」或「全部停止」按钮统一管理
- 早期曾交付一个「本机 HTTP + Edge 窗口」的网页版控制面板（panel.py / web/），因不满足「纯原生、无浏览器、不要网页」的要求已废弃，文件归档于 control-panel/_deprecated_web/，不再使用

---

## 苹果风格聊天客户端

chat-gui/ 提供一个 iMessage 式苹果风格的聊天客户端（Windows 原生 GUI），深色毛玻璃界面：左侧在线用户列表（圆形头像 + 在线状态点），右侧气泡消息区（自己的消息为 iOS 蓝色气泡靠右，他人为灰色气泡靠左），底部胶囊输入框。

```
text
双击 chat-gui/ChatClient.exe
```

### 使用方法

1. 顶部输入框**只填一个网址**即可连接——本地地址 127.0.0.1:19001，或 bore 隧道公网地址 bore.pub:xxxxx（也支持 http:// 前缀写法）；点「连接」即可，无需分开填服务器和端口
2. 昵称可选填，**留空自动生成**（如「访客5108」）
3. 左侧实时显示在线成员（含上下线提示），消息以气泡形式收发
4. **文件传输**：输入框左侧回形针按钮选择文件发送（单文件不超过 200MB）；收到的文件自动保存到 文档/WanChatDownloads/（重名自动加序号），状态栏显示保存路径
5. **撤回**：右键自己的消息/文件气泡点「撤回」（气泡变灰显示已撤回，对方同步）；也可在输入框直接输入 /recall 回车，撤回自己最近一条消息/文件；已保存到本地的文件不会被删除（仅撤回显示，避免误删用户数据）
6. 支持 Enter 快捷发送；点「断开」退出聊天

### 命令行快速发送

免开对话框，适合脚本/自动化：

```
text
ChatClient.exe --send C:\path\file.bin
```

启动后连接聊天室，连接成功即自动发送该文件（窗口标题显示「待发送：文件名」）。

同样基于 C# + WPF + .NET Framework 4.8，系统自带运行时，双击即用。源码 ChatClient.cs（UTF-8 BOM），与 ControlPanel.cs 相同的 csc 编译方式。

---

## 自动化测试

### 验证情况

| 语言 | 状态 |
|---|---|
| Python | 已实测通过：协议自动化测试 + 双真实客户端端到端互发 |
| C++ | 已实测通过：GCC 16.2 编译成功；服务器协议测试、跨语言客户端互通、bore 隧道组合测试全部通过 |
| Java | 已实测通过：JDK 17 编译成功；服务器协议测试、跨语言客户端互通全部通过 |
| bore 隧道 | 已实测通过：中继 + 隧道 + 客户端注册/互发/上下线广播（Python 与 C++ 服务器均验证） |
| bore.pub 公网 | 已实测通过：本地服务器经公共中继暴露于 bore.pub:端口，双客户端公网注册/中文消息转发/上下线广播 |
| 公网客户端 | 已实测通过：C++ 客户端 + Java 客户端同时在线，经 bore.pub 公网注册、互发消息、上下线广播 |
| 跨语言互通 | 已实测通过：Java 服务器 + Python/C++ 客户端互发；C++ 服务器 + Java/C++ 客户端互发 |
| 三语言独立 | 已实测通过：Python / C++ / Java 各自用自己的服务器配自己的客户端，注册、互发、列表、上下线各 5 项断言全过 |
| 控制面板 | 已实测通过：三服务启停/状态显示、bore.pub 公网隧道 + 公网地址显示 + 公网客户端注册、停止清理全部通过 UI Automation 实测 |
| ChatClient 文件传输 | 已实测通过：--send 自动发送二进制文件 -> 服务器 FILE 中转 -> 对端自动保存到 文档/WanChatDownloads/，SHA256 与源文件完全一致 |
| 一对多 / 多对一 | 已实测通过：1 发 3 收（消息群发 + 文件群发，SHA256 全等）；3 发 1 收（并发消息 + 并发文件全部到达且完整）；20+20 消息 + 5 文件并发压力测试通过 |
| 撤回 | 已实测通过：消息/文件撤回广播（发送者+接收者同步标记）、越权撤回拒绝、重复撤回拒绝、多条连发撤回中间一条；GUI 端 A 发 -> B 收 -> A 撤回 -> B 端气泡变已撤回且原文消失 |
| 三服务器文件/撤回 | 已实测通过：Python / C++ / Java 三套服务器各自跑通 1MB 一对多文件（SHA256 全等）、512KB 多对一并发文件、8MB 大文件、消息与文件撤回、越权撤回拒绝 |
| 慢客户端隔离 | 已实测通过：一个完全不读数据的卡死连接在线时，向其广播 32MB 后，其他客户端发消息的到达延迟仍在毫秒级（三套服务器均验证） |

### 测试脚本

| 脚本 | 覆盖内容 |
|---|---|
| test_protocol.py | 协议层：注册/广播/列表/退出/昵称冲突/未注册拦截 |
| test_e2e_clients.py | 端到端：两个真实客户端进程互发 |
| test_lang_independent.py | 三语言各自独立（本语言服务器 + 本语言客户端） |
| test_servers_cpp_java.py | C++/Java 服务器协议 + 4 组跨语言客户端组合 |
| test_file_recall_servers.py | 三套服务器：一对多/多对一文件 + 消息/文件撤回 + 越权拒绝 |
| test_slow_client.py | 慢客户端隔离 |
| test_bore_tunnel.py | bore 本地中继 + 隧道 + 双客户端 |
| test_bore_cpp.py | bore 隧道 + C++ 服务器 |
| test_bore_pub.py | bore.pub 公共中继公网实测 |
| test_bore_pub_clients.py | bore.pub 公网 + C++/Java 客户端 |

### 复现命令

```
bash
python tests/test_protocol.py              # 协议层测试
python tests/test_e2e_clients.py           # 双真实客户端端到端测试
python tests/test_lang_independent.py      # 三语言各自独立
python tests/test_servers_cpp_java.py      # C++/Java 服务器 + 跨语言客户端
python tests/test_file_recall_servers.py   # 三套服务器：文件 + 撤回（可加 python|cpp|java 只跑一套）
python tests/test_slow_client.py           # 慢客户端隔离
python tests/test_bore_tunnel.py           # bore 隧道 + Python 服务器
python tests/test_bore_cpp.py              # bore 隧道 + C++ 服务器
python tests/test_bore_pub.py              # bore.pub 公共中继公网实测
python tests/test_bore_pub_clients.py      # bore.pub 公网 + C++/Java 客户端
```

提示：bore.pub 服务器位于海外，公网响应延迟可能达数秒，公网测试脚本已按此留足等待时间。

---

## 性能说明

以下数字来自本机回环测试（非公网），用于说明量级而非绝对性能：

| 指标 | 实测结果 |
|---|---|
| 消息转发延迟（回环） | 亚毫秒级 |
| 文件传输吞吐 | 8MB 文件三套服务器均正常完成，SHA256 一致 |
| 并发消息 | 20 发 20 收全部到达，无丢失无乱序 |
| 并发文件 | 5 个文件同时发送全部完整到达 |
| 慢客户端影响 | 向卡死连接广播 32MB 期间，其他客户端延迟仍在毫秒级 |

**影响性能的关键设计**：

1. 每连接独立写线程，广播不会因为某个慢客户端而阻塞
2. 文件字节在接收端之间共享，不逐端复制，内存占用与接收者数量无关
3. 队列有界（32 条 / 300MB），防止慢客户端拖垮服务器内存

**已知瓶颈**：

- 所有消息走单条 TCP 连接，超大文件会占用该连接带宽，期间其他消息延迟上升
- 服务器无消息持久化，客户端离线期间的消息不会补发
- 无 TLS，明文传输，仅适合内网或隧道场景

---

## 故障排查 FAQ

**Q：客户端连不上服务器？**

1. 确认服务器已启动：Windows 用 `netstat -ano | findstr :9000` 看端口是否在监听
2. 确认防火墙放行：Windows Defender 防火墙 → 高级设置 → 入站规则 → 新建规则 → 端口 → TCP 9000
3. 若是跨网络，确认是否用了 bore 隧道，以及隧道地址是否为最新（每次重启隧道端口会变）

**Q：中文显示成乱码？**

- Java 编译必须带 `-encoding UTF-8`，否则源码中的中文提示会编译成乱码
- Java 运行可加 `-Dfile.encoding=UTF-8` 避免控制台乱码
- Windows 控制台默认代码页是 GBK，可用 `chcp 65001` 切到 UTF-8
- PowerShell 里运行脚本时，注意 5.1 与 7+ 的默认编码不同

**Q：bore 隧道建立后连不上？**

1. 确认本地服务器确实在目标端口监听（例如 `python python/server.py 9000` 已在跑）
2. 确认输出里的 `listening at ...` 地址与你填的一致
3. 若用自建中继，确认 VPS 防火墙放行了中继端口（默认 7835）与隧道端口
4. bore.pub 位于海外，连接可能较慢，客户端超时设置要放宽

**Q：文件传输失败？**

1. 单文件上限 200MB，超出会被服务器拒绝
2. 接收端保存目录是 `文档/WanChatDownloads/`，确认有写权限
3. 若传输中途断开，对端会提示「文件接收失败（连接中断）」，重试即可
4. `--send` 参数的文件路径要带引号（路径含空格时）

**Q：撤回没反应？**

- 只能撤**自己**发的消息/文件，撤别人的会收到 `ERR 无权撤回该消息`
- 同一条消息只能撤一次，重复撤回会被拒绝
- GUI 里右键自己的气泡才有「撤回」菜单项

**Q：控制面板显示运行中但端口没监听？**

面板状态基于它自己启动的进程句柄。如果你手动在别处启动了服务，面板不会感知；请用面板的「全部停止」清理后，再用面板启动。

**Q：C++ 编译报错找不到 ws2_32？**

Windows 下必须加 `-lws2_32`（MinGW）或 `/link ws2_32.lib`（MSVC）。Linux/macOS 下改用 `-pthread`。

---

## 开发指南

### 修改协议时需要注意

改协议要同时改 **四处**，否则三端会不一致：

1. `python/server.py` — 服务器端解析与响应
2. `cpp/server.cpp` — C++ 服务器
3. `java/Server.java` — Java 服务器
4. `chat-gui/ChatClient.cs` 的 `HandleLine` — GUI 端的命令解析

改完后跑 `tests/test_servers_cpp_java.py` 与 `tests/test_lang_independent.py` 验证三端一致。

### 添加新命令的步骤

1. 在 README「命令总表」里加一行
2. 三套服务器各加一个分支（Python 的 `elif cmd == ...`、C++ 的 `else if (cmd == ...)`、Java 的 `else if (cmd.equals(...))`）
3. 客户端如需交互，对应加命令（`?xxx`）
4. GUI 如需展示，在 `HandleLine` 的 `switch` 里加 case
5. 加测试用例

### 代码风格

- Python：4 空格缩进，函数名小写下划线
- C++：4 空格缩进，大括号另起一行（现有风格）
- Java：4 空格缩进，类名大驼峰
- C#：4 空格缩进，私有字段下划线前缀

### 开发工具链（devkit）

`devkit/` 内含 MinGW-w64 GCC 16.2（w64devkit）与 Temurin JDK 17。**当前未加入用户级 PATH**，直接调用时请用绝对路径，或自行把下面两个目录加入用户 PATH：

```
text
g++    -> <repo>\devkit\w64devkit\bin\g++.exe
javac  -> <repo>\devkit\jdk-17.0.20.1+1\bin\javac.exe
java   -> <repo>\devkit\jdk-17.0.20.1+1\bin\java.exe
```

C++ 编译（两种平台命令见上文），Java 编译产物为 `java/*.class`。

---

## License

本仓库全部源代码开源，采用 [MIT License](LICENSE)。

