# WAN Chat — 广域网聊天程序（Python / C++ / Java 三语言各自独立实现）

[中文](README.md) | **English** ([README.en.md](README.en.md))

一个基于 **Broker（消息中转服务器）** 架构的广域网聊天程序：
客户端连入中心服务器（broker），消息由服务器转发给其他所有客户端。
**三种语言各自实现一套完整的「客户端 + 服务器」**，共用同一份文本协议，**跨语言互通**
（例如 Python 客户端可以连入 Java 服务器）。

```
 Python 客户端 ─┐        ┌► Python 服务器（python/server.py）
 C++   客户端 ──┼─► Broker ─► C++   服务器（cpp/server.cpp）
 Java  客户端 ──┘        └► Java  服务器（java/Server.java）
```

## 目录结构

```
wan-chat/
├── README.md                # 本说明
├── python/                  # Python 版（标准库，无需安装依赖）
│   ├── server.py            # Broker 服务器（多线程 TCP）
│   └── client.py            # 客户端
├── cpp/                     # C++ 版（Windows Winsock / Linux POSIX 双平台）
│   ├── server.cpp           # Broker 服务器
│   └── client.cpp           # 客户端
├── java/                    # Java 版（JDK 8+）
│   ├── Server.java          # Broker 服务器
│   └── Client.java          # 客户端
├── server/                  # Python 服务器的同步副本（内容与 python/server.py 一致）
├── devkit/                  # 本地开发工具链（已安装，需手动加入 PATH 或使用绝对路径）
│   ├── w64devkit/           # MinGW-w64 GCC 16.2（g++）
│   └── jdk-17.0.20.1+1/     # Temurin JDK 17（java/javac）
├── tools/                   # bore 隧道工具（Windows 版 v0.5.2，已实测可用）
│   └── bore.exe
└── tests/                   # 自动化测试（Python）
    ├── test_protocol.py     # 协议层测试：注册/广播/列表/退出/冲突/拦截
    ├── test_e2e_clients.py  # 端到端测试：两个真实客户端互发消息
    ├── test_bore_tunnel.py  # bore 隧道测试：中继 + 隧道 + 双客户端互发
    ├── test_bore_cpp.py     # bore 隧道 + C++ 服务器组合测试
    ├── test_bore_pub.py     # bore.pub 公共中继公网实测（真实 NAT 穿透）
    ├── test_bore_pub_clients.py  # bore.pub 公网实测：C++/Java 客户端互发
    ├── test_servers_cpp_java.py  # C++/Java 服务器协议测试 + 跨语言客户端互通
    ├── test_file_recall_servers.py  # 三套服务器的文件传输（一对多/多对一/8MB）+ 撤回/越权测试
    └── test_slow_client.py       # 慢客户端隔离：一个卡死连接不拖慢其他客户端
├── control-panel/        # 统一控制面板（Windows 原生 GUI，C# / WPF / .NET Framework 4.8）
│   ├── ControlPanel.cs   # 源码（单文件、纯代码构建 UI，无 XAML）
│   ├── ControlPanel.exe  # 编译产物（双击即运行，系统自带 .NET Framework 即可）
│   ├── logs/             # 各服务运行日志（按服务分文件）
│   └── _deprecated_web/  # 已废弃的网页版方案（panel.py/web/…，仅归档参考）
├── chat-gui/             # 苹果风格聊天客户端（Windows 原生 GUI，C# / WPF / .NET 4.8，零依赖）
│   ├── ChatClient.cs     # 源码（iMessage 式深色界面 + 文件传输：📎 按钮发送、自动保存接收、--send 参数）
│   └── ChatClient.exe    # 编译产物（双击即运行）
`

> **ChatClient 用法**：只填一个网址（W.0.0.1:19001\，或公网隧道地址如 \ore.pub:37138\，也支持 \http://\ 前缀），昵称可留空（自动生成「访客XXXX」）。顶部标题栏右侧「断开」按钮可随时断开重连。``

> 三套服务器行为完全一致（同一协议、同一消息格式），可任意混用：
> 例如 `python/python/client.py` 连 `cpp/cpp/server.exe`，或 `java Server` + `cpp client`。

## 协议规范

基于 TCP 的行协议，所有消息以 `\n` 结尾，UTF-8 编码，文本内容不允许含换行。
广播给接收方的 `SAY`/`FILE` 均携带服务器分配的全局唯一消息 ID（`M1`、`M2`…）：
`SAY <昵称> <ID> <文本>`、`FILE <昵称> <文件名> <ID> <字节数>`，供撤回时定位。

| 方向 | 命令 | 含义 |
|---|---|---|
| 客户端→服务器 | `HELLO <昵称>` | 注册昵称（昵称不含空格、不能重复） |
| 客户端→服务器 | `SAY <文本>` | 广播一条消息 |
| 客户端→服务器 | `WHO` | 请求在线用户列表 |
| 客户端→服务器 | `BYE` | 退出聊天 |
| 客户端→服务器 | `RECALL <消息ID>` | 撤回自己发送的消息/文件（服务器校验归属） |
| 服务器→客户端 | `WELCOME <昵称>` | 注册成功 |
| 服务器→客户端 | `ERR <原因>` | 注册失败 / 格式错误 / 未注册发言 |
| 服务器→客户端 | `JOIN <昵称>` | 提示其他用户：有人上线 |
| 服务器→客户端 | `QUIT <昵称>` | 提示其他用户：有人下线 |
| 服务器→客户端 | `SAY <昵称> <ID> <文本>` | 收到某用户的消息（带服务器分配的消息 ID） |
| 服务器→客户端 | `LIST <昵称1>,<昵称2>,…` | 在线用户列表（上线/下线后自动推送） |
| 服务器→客户端 | `BYE` | 服务器确认退出 |
| 服务器→客户端 | `YOURMSG <消息ID>` | 发送者确认：自己刚发消息/文件的服务器分配 ID（用于本地关联撤回） |
| 服务器→客户端 | `RECALL <昵称> <消息ID>` | 某用户撤回了一条消息/文件（所有人收到，含发送者） |

### 发送模型（三套服务器一致）

每个连接在服务器端都有**一条发送队列 + 一个独立写线程**：

- 业务线程只负责入队，不直接写 socket；某个客户端变慢或假死时，不会拖住其他客户端的
  消息收发，也不会让广播卡在它身上。
- `FILE` 的头行与二进制数据是**同一个队列单元**，不会与其他消息交错；同一份文件数据
  在所有接收端之间共享，不逐端复制。
- 每连接积压上限为 **32 条消息 / 300MB**，消费不过来的客户端会被断开，避免内存无限增长。
- C++ 版另外设置了 **30 秒发送超时**，彻底假死的连接会被回收。

## 运行方法

### 1. 启动服务器（三种语言任选其一，行为等价）

```bash
# Python
python python/server.py [端口]        # 默认 9000

# C++（先编译，见下）运行
cpp/server.exe [端口]

# Java（先编译，见下）运行
java -cp java Server [端口]
```

> **广域网部署（bore 隧道 / NAT 穿透）**：聊天服务器跑在自己家里（NAT 后），
> 用 **bore**（Rust 编写的 TCP 隧道工具，本仓库 `tools/bore.exe` 已附带 Windows 版）
> 把本地端口暴露到公网，任何地点的客户端都能连进来。详见下方「bore 隧道部署」。
> 注意：云服务商的安全组 / 防火墙需放行 bore 中继端口。

### 2. Python 客户端

```bash
python python/client.py [服务器IP] [端口]   # 默认 127.0.0.1:9000
```

### 3. C++ 客户端 / 服务器（编译）

Windows（MinGW-w64 / g++）：

```bash
g++ cpp/server.cpp -o cpp/server.exe -lws2_32 -std=c++17 -O2 -static
g++ cpp/client.cpp -o cpp/client.exe -lws2_32 -std=c++17 -O2 -static
cpp/client.exe <服务器IP> <端口>
```

Windows（MSVC，Visual Studio Developer Command Prompt）：

```cmd
cl /EHsc cpp\server.cpp /link ws2_32.lib
cl /EHsc cpp\client.cpp /link ws2_32.lib
client.exe <服务器IP> <端口>
```

Linux / macOS：

```bash
g++ cpp/server.cpp -o cpp/server -std=c++17 -pthread
g++ cpp/client.cpp -o cpp/client -std=c++17 -pthread
./cpp/client <服务器IP> <端口>
```

### 4. Java 客户端 / 服务器（编译）

```bash
javac -encoding UTF-8 java/Server.java
javac -encoding UTF-8 java/Client.java
java -cp java Client <服务器IP> <端口>
```

## 客户端使用

1. 启动后输入昵称回车（不能含空格，不能与他人重复）；
2. 直接输入文字回车即发送（广播给聊天室内所有人）；
3. `?who` 查看在线用户；`?quit` 退出；`?recall <消息ID>` 撤回自己发的那条消息（ID 见 `[服务器] SAY 昵称 M编号 文本` 行中的 M 编号）。

## bore 隧道部署（广域网 / NAT 穿透）

[bore](https://github.com/ekzhang/bore) 是一个 Rust 编写的现代化 TCP 隧道工具：
本地跑 `bore local`，通过远程中继把本地端口暴露到公网，绕过 NAT/防火墙。
本仓库已附带 Windows 版 `tools/bore.exe`（v0.5.2，经实测可用）。
其他平台可用 `cargo install bore-cli` 安装，或从 GitHub Releases 下载。

### 模式 A：公共中继 bore.pub（零成本，最快上手）

```bash
# 本地机器上，聊天服务器跑在 9000 端口：
tools\bore.exe local 9000 --to bore.pub
# 输出类似: listening at bore.pub:34527
```

所有客户端直接连接 `bore.pub:34527`（上面输出的地址）即可跨地域聊天，
无需任何公网服务器。

### 模式 B：自建中继（推荐，可控、可加密码）

1. **公网服务器（VPS）**上运行中继（默认监听 `0.0.0.0:7835`，防火墙放行该端口）：

```bash
bore server --secret 你的密码
```

2. **本地机器**上建立隧道：

```bash
tools\bore.exe local 9000 --to 公网服务器IP --secret 你的密码
# 输出类似: listening at 公网服务器IP:43210
```

3. 客户端连接 `公网服务器IP:43210`（上面输出的地址）即可聊天。

**固定公网端口**（方便记住聊天室地址）：

```bash
tools\bore.exe local 9000 --to 公网服务器IP --port 19000 --secret 你的密码
# 之后客户端连 公网服务器IP:19000
```

### 三种语言的客户端连隧道

无论哪种模式，把服务器 IP 换成 bore 输出的隧道地址即可：

```bash
python python/client.py bore.pub 34527        # Python 客户端
cpp/client.exe bore.pub 34527                 # C++ 客户端
java -cp java Client bore.pub 34527           # Java 客户端
```


## 统一控制面板（原生 GUI）

`control-panel/` 提供一个**现代 Fluent Design（WinUI3 风格）的 Windows 原生桌面控制面板**，
用一条命令统一启停三种语言的服务器与 bore 隧道，并实时查看日志：

- **服务管理**：Python / C++ / Java 三个服务器各自的启动、停止、一键重启；
  实时显示运行状态、PID、运行时长、端口监听情况
- **bore 隧道**：选择目标服务（Python/C++/Java）、中继（`bore.pub` 公共中继
  或本地自建 `bore server`）、可选固定端口；一键建立隧道并显示公网地址（可复制）
- **全局操作**：全部启动 / 全部停止
- **实时日志**：按服务分标签滚动显示服务器输出（三服务统一 UTF-8：Python 端开启
  UTF-8 + 行缓冲，Java 端以 `-Dfile.encoding=UTF-8` 启动，中文日志不会乱码或缺行）
- **界面**：深色 Fluent 风格（卡片、状态灯、Mica 背景、无边框自绘标题栏）

### 运行方式（无需浏览器、无需网页、无需任何额外运行时）

```text
双击 control-panel/ControlPanel.exe
```

面板基于 **C# + WPF + .NET Framework 4.8** 编写，.NET Framework 4.8 是 Windows
10/11 系统自带组件，**双击 exe 即可运行，不依赖浏览器、Python 或任何第三方运行时**。
UI 全部由代码构建（无 XAML），风格复刻 WinUI3 / Fluent Design。

### 自行编译（可选）

面板源码为单文件 `ControlPanel.cs`（需 UTF-8 BOM 保存），使用系统自带编译器：

```bat
"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe ^
  /out:ControlPanel.exe /optimize+ /main:WanChatPanel.Program ^
  /r:System.dll /r:System.Core.dll /r:System.Xaml.dll ^
  /r:"...\WPF\PresentationFramework.dll" /r:"...\WPF\PresentationCore.dll" /r:"...\WPF\WindowsBase.dll" ^
  ControlPanel.cs
```

（`...\WPF\` 指 `C:\Windows\Microsoft.NET\Framework64\v4.0.30319\WPF\`。）

面板管理下的固定端口：**Python 19001 / C++ 19002 / Java 19003**
（与手工运行不同，互不冲突）。关闭面板窗口不会停止已启动的服务器进程，
请用面板的「停止」或「全部停止」按钮统一管理。

> 早期曾交付一个「本机 HTTP + Edge 窗口」的网页版控制面板（`panel.py` / `web/`），
> 因不满足「纯原生、无浏览器、不要网页」的要求已废弃，文件归档于
> `control-panel/_deprecated_web/`，不再使用。


## 苹果风格聊天客户端（原生 GUI）

`chat-gui/` 提供一个 **iMessage 式苹果风格**的聊天客户端（Windows 原生 GUI），
深色毛玻璃界面：左侧在线用户列表（圆形头像 + 在线状态点），右侧气泡消息区
（自己的消息为 iOS 蓝色气泡靠右，他人为灰色气泡靠左），底部胶囊输入框。

```text
双击 chat-gui/ChatClient.exe
```

使用方法：

1. 顶部输入框**只填一个网址**即可连接——本地地址 `127.0.0.1:19001`，
   或 bore 隧道公网地址 `bore.pub:xxxxx`（也支持 `http://` 前缀写法）；
   点「连接」即可，无需分开填服务器和端口；
2. 昵称可选填，**留空自动生成**（如「访客5108」）；
3. 左侧实时显示在线成员（含上下线提示），消息以气泡形式收发；
4. **文件传输**：输入框左侧「📎」按钮选择文件发送（单文件 ≤ 200MB）；
   收到的文件自动保存到 `文档/WanChatDownloads/`（重名自动加序号），系统提示栏显示保存路径；
5. **撤回**：右键自己的消息/文件气泡点「撤回」（气泡变灰显示“已撤回”，对方同步）；
   也可在输入框直接输入 `/recall` 回车，撤回自己最近一条消息/文件；
   已保存到本地的文件不会被删除（仅撤回显示，避免误删用户数据）；
5. 支持 Enter 快捷发送；点「断开」退出聊天。

**命令行快速发送**（免开对话框，适合脚本/自动化）：

```text
ChatClient.exe --send C:\path\file.bin
```

启动后连接聊天室，连接成功即自动发送该文件（窗口标题显示「待发送：文件名」）。

同样基于 C# + WPF + .NET Framework 4.8，系统自带运行时，双击即用。
源码 `ChatClient.cs`（UTF-8 BOM），与 `ControlPanel.cs` 相同的 csc 编译方式。

## 验证情况

| 语言 | 状态 |
|---|---|
| Python | ✔ 已实测通过：协议自动化测试 + 双真实客户端端到端互发 |
| C++ | ✔ 已实测通过：g++ 16.2 编译成功；服务器协议测试、跨语言客户端互通、bore 隧道组合测试全部通过 |
| Java | ✔ 已实测通过：JDK 17 编译成功；服务器协议测试、跨语言客户端互通全部通过 |
| bore 隧道 | ✔ 已实测通过：中继 + 隧道 + 客户端注册/互发/上下线广播（Python 与 C++ 服务器均验证） |
| bore.pub 公网 | ✔ 已实测通过：本地服务器经公共中继暴露于 `bore.pub:端口`，双客户端公网注册/中文消息转发/上下线广播（`tests/test_bore_pub.py`） |
| 公网客户端 | ✔ 已实测通过：**C++ 客户端 + Java 客户端**同时在线，经 bore.pub 公网注册、互发消息、上下线广播（`tests/test_bore_pub_clients.py`） |
| 跨语言互通 | ✔ 已实测通过：Java 服务器 + Python/C++ 客户端互发；C++ 服务器 + Java/C++ 客户端互发 |
| 控制面板 | ✔ 已实测通过：Windows 原生 GUI（C#/WPF/.NET 4.8），三服务启停/状态显示、bore.pub 公网隧道 + 公网地址显示 + 公网客户端注册（`WELCOME`）、停止清理全部通过 UI Automation 实测（`control-panel/ControlPanel.exe`） |
| ChatClient 文件传输 | ✔ 已实测通过：`--send` 自动发送 407900 字节二进制文件 → 服务器 FILE 中转 → 对端自动保存到 `文档/WanChatDownloads/`，SHA256 与源文件完全一致（经 bore.pub 公网隧道） |
| 一对多 / 多对一 | ✔ 已实测通过：一对多（1 发 3 收：消息群发 + 文件群发，SHA256 全等）；多对一（3 发 1 收：并发消息 + 并发文件 3 份全部到达且完整）；20+20 消息 + 5 文件并发压力测试通过（协议层与 GUI 双验证） |
| 撤回 | ✔ 已实测通过：消息/文件撤回广播（发送者+接收者同步标记）、越权撤回拒绝、重复撤回拒绝、多条连发撤回中间一条；GUI 端 A 发消息/文件 → B 收到 → A 撤回 → B 端气泡变“已撤回”且原文消失；协议层经 bore.pub 公网隧道（18303 等）完整链路 ALL PASS（消息+文件撤回广播双方同步） |
| 三服务器文件/撤回 | ✔ 已实测通过（`tests/test_file_recall_servers.py`）：Python / C++ / Java 三套服务器各自跑通 1MB 一对多文件（SHA256 全等）、512KB 多对一并发文件、8MB 大文件、消息与文件撤回、越权撤回拒绝 |
| 慢客户端隔离 | ✔ 已实测通过（`tests/test_slow_client.py`）：一个完全不读数据的卡死连接在线时，向其广播 32MB 后，其他客户端发消息的到达延迟仍在毫秒级（三套服务器均验证） |


> 复现验证（需先安装 devkit 工具链，见下）：
> ```bash
> python tests/test_protocol.py              # 协议层测试
> python tests/test_e2e_clients.py           # 双真实客户端端到端测试
> python tests/test_bore_tunnel.py           # bore 隧道 + Python 服务器
> python tests/test_bore_cpp.py              # bore 隧道 + C++ 服务器
> python tests/test_bore_pub.py              # bore.pub 公共中继公网实测
> python tests/test_bore_pub_clients.py      # bore.pub 公网实测：C++/Java 客户端
> python tests/test_servers_cpp_java.py      # C++/Java 服务器 + 跨语言客户端
> python tests/test_file_recall_servers.py   # 三套服务器：一对多/多对一文件 + 撤回（可加 python|cpp|java 只跑一套）
> python tests/test_slow_client.py           # 慢客户端隔离（一个卡死连接不拖慢其他人）
> ```
>
> 提示：bore.pub 服务器位于海外，公网响应延迟可能达数秒，公网测试脚本已按此留足等待时间。

## 开发工具链（devkit，已安装）

`devkit/` 内含 MinGW-w64 GCC 16.2（w64devkit）与 Temurin JDK 17。**当前未加入用户级 PATH**，
直接调用时请用绝对路径（或自行把下面两个目录加入用户 PATH）：

```text
g++    -> D:\神秘的项目\devkit\w64devkit\bin\g++.exe
javac  -> D:\神秘的项目\devkit\jdk-17.0.20.1+1\bin\javac.exe
java   -> D:\神秘的项目\devkit\jdk-17.0.20.1+1\bin\java.exe
```

C++ 编译（两种平台命令见上文，已生成 `cpp/*.exe`），
Java 编译产物为 `java/*.class`。

## License

本仓库全部源代码开源，采用 [MIT License](LICENSE)。
