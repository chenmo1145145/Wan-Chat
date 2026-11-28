# WAN Chat — Wide-Area Network Chat (Independent implementations in Python / C++ / Java)

**English** | [中文](README.md)

A wide-area chat program built on a **Broker (message relay server)** architecture:
clients connect to a central server (broker), and the server relays messages to all other
clients. **Each of the three languages ships a complete "client + server" pair**, sharing
one text protocol and **interoperable across languages** (e.g. a Python client can connect
to a Java server).
Python client ─┐        ┌? Python server (python/server.py)C++    client ─┼─? Broker ─? C++    server (cpp/server.cpp)Java   client ─┘        └? Java   server (java/Server.java)text复制下载
## Directory structure
wan-chat/├── README.md                # Chinese documentation├── README.en.md             # This file (English)├── python/                  # Python (stdlib only, no external dependencies)│   ├── server.py            # Broker server (multithreaded TCP)│   └── client.py            # Client├── cpp/                     # C++ (Windows Winsock / Linux POSIX)│   ├── server.cpp           # Broker server│   └── client.cpp           # Client├── java/                    # Java (JDK 8+)│   ├── Server.java          # Broker server│   └── Client.java          # Client├── server/                  # Synced copy of python/server.py├── devkit/                  # Local toolchain (w64devkit + Temurin JDK 17)│   ├── w64devkit/           # MinGW-w64 GCC 16.2 (g++)│   └── jdk-17.0.20.1+1/     # Temurin JDK 17 (java/javac)├── tools/                   # bore tunnel (Windows v0.5.2, verified)│   └── bore.exe└── tests/                   # Automated tests (Python)├── test_protocol.py     # Protocol: HELLO/SAY/WHO/BYE/LIST/ERR├── test_e2e_clients.py  # End-to-end: two real clients exchange messages├── test_bore_tunnel.py  # bore local relay + tunnel + two clients├── test_bore_cpp.py     # bore tunnel + C++ server├── test_bore_pub.py     # bore.pub public relay (real NAT traversal)├── test_bore_pub_clients.py  # bore.pub + C++ / Java clients├── test_servers_cpp_java.py  # C++/Java servers + cross-language clients├── test_file_recall_servers.py  # Three servers: 1→N / N→1 files + recall / permission└── test_slow_client.py       # Slow-client isolation: one stuck connection doesn't stall others├── control-panel/        # Unified control panel (Windows native GUI, C# / WPF / .NET Framework 4.8)│   ├── ControlPanel.cs   # Source (single file, pure code — no XAML)│   ├── ControlPanel.exe  # Build output (double-click to run)│   ├── logs/             # Per-service logs│   └── _deprecated_web/  # Deprecated web-based panel (archived)└── chat-gui/             # Apple-style chat client (Windows native GUI, C# / WPF / .NET 4.8, zero deps)├── ChatClient.cs     # Source (iMessage-style dark UI + file transfer: ?? button, auto-save, --send)└── ChatClient.exe    # Build output (double-click to run)text复制下载
> **ChatClient usage**: fill a single URL (e.g. `127.0.0.1:19001` or a bore tunnel address
> like `bore.pub:37138`; `http://` prefix is also accepted). Nickname is optional (auto-generated
> as "GuestXXXX"). The "Disconnect" button at the top right disconnects/reconnects at any time.

> The three servers are behaviorally identical (same protocol, same message format) and can
> be mixed freely, e.g. `python/client.py` → `cpp/server.exe`, or `java Server` → `cpp client`.

## Protocol

Line-based over TCP; every message ends with a newline, encoded as UTF-8. Text content must not
contain newlines. Broadcast SAY / FILE frames carry a server-assigned global message ID
(M1, M2, ...): SAY <nick> <ID> <text>, FILE <nick> <filename> <ID> <bytes>, used to locate the
message when recalling.

| Direction | Command | Meaning |
|---|---|---|
| client to server | HELLO <nick> | Register nickname (no spaces, must be unique) |
| client to server | SAY <text> | Broadcast a message |
| client to server | WHO | Request the online user list |
| client to server | BYE | Leave the chat |
| client to server | RECALL <msgID> | Recall a message/file you sent (server validates ownership) |
| server to client | WELCOME <nick> | Registration succeeded |
| server to client | ERR <reason> | Registration failed / malformed command / not registered |
| server to client | JOIN <nick> | Notify: a user came online |
| server to client | QUIT <nick> | Notify: a user went offline |
| server to client | SAY <nick> <ID> <text> | A user's message (with server-assigned ID) |
| server to client | LIST <nick1>,<nick2>,... | Online user list (pushed on join/leave) |
| server to client | BYE | Server acknowledges disconnect |
| server to client | YOURMSG <msgID> | Sender ack: the ID assigned to your message/file (for local recall linking) |
| server to client | RECALL <nick> <msgID> | A user recalled a message/file (sent to everyone, including the sender) |

### Send model (identical across all three servers)

Each connection has its own send queue plus a dedicated writer thread on the server:

- Business threads only enqueue; they never write to the socket directly. A slow or stuck
  client never blocks other clients' message flow, nor does it stall a broadcast.
- A FILE's header line and binary payload form a single queue unit, so they cannot be
  interleaved with other messages. The file bytes are shared across all recipients rather
  than copied per receiver.
- Per-connection backlog is capped at 32 messages / 300 MB. Clients that cannot keep up
  are disconnected to prevent unbounded memory growth.
- The C++ implementation additionally enforces a 30-second send timeout; truly dead
  connections are reclaimed.

## Running

### 1. Start a server (pick one language - all behave identically)

Python: python python/server.py [port]        (default 9000)
C++   : cpp/server.exe [port]                 (compile first)
Java  : java -cp java Server [port]           (compile first)

WAN deployment (bore tunnel / NAT traversal): run the chat server at home (behind NAT) and use
bore (a Rust TCP tunnel, Windows build bundled at tools/bore.exe) to expose the local port to the
internet so clients anywhere can connect. See the "bore tunnel" section below. Note: your cloud
provider's security group / firewall must allow the bore relay port.

### 2. Python client

python python/client.py [serverIP] [port]     (default 127.0.0.1:9000)

### 3. C++ client / server (compile)

Windows (MinGW-w64 / g++):

g++ cpp/server.cpp -o cpp/server.exe -lws2_32 -std=c++17 -O2 -static
g++ cpp/client.cpp -o cpp/client.exe -lws2_32 -std=c++17 -O2 -static
cpp/client.exe <serverIP> <port>

Windows (MSVC, Visual Studio Developer Command Prompt):

cl /EHsc cpp\server.cpp /link ws2_32.lib
cl /EHsc cpp\client.cpp /link ws2_32.lib
client.exe <serverIP> <port>

Linux / macOS:

g++ cpp/server.cpp -o cpp/server -std=c++17 -pthread
g++ cpp/client.cpp -o cpp/client -std=c++17 -pthread
./cpp/client <serverIP> <port>

### 4. Java client / server (compile)

javac -encoding UTF-8 java/Server.java
javac -encoding UTF-8 java/Client.java
java -cp java Client <serverIP> <port>

## Client usage

1. Enter a nickname and press Enter (no spaces; must be unique);
2. Type text and press Enter to broadcast to everyone in the room;
3. ?who lists online users; ?quit leaves; ?recall <msgID> recalls your message
   (the ID appears in the server SAY line).
## bore tunnel deployment (WAN / NAT traversal)

[bore](https://github.com/ekzhang/bore) is a modern Rust TCP tunnel: run `bore local` on your
machine and it exposes a local port to the internet through a remote relay, bypassing
NAT/firewalls. This repo bundles the Windows build at `tools/bore.exe` (v0.5.2, verified).
On other platforms, install via `cargo install bore-cli` or download from GitHub Releases.

### Mode A: public relay bore.pub (zero cost, fastest start)

Run the chat server on port 9000 locally, then:

    tools\bore.exe local 9000 --to bore.pub

Output looks like: `listening at bore.pub:34527`. Every client then connects to
`bore.pub:34527` — no public server needed.

### Mode B: self-hosted relay (recommended: controlled, password-protected)

1. On a public server (VPS), run the relay (listens on 0.0.0.0:7835 by default; open that
   port in the firewall):

       bore server --secret YOUR_PASSWORD

2. On your local machine, open the tunnel:

       tools\bore.exe local 9000 --to VPS_IP --secret YOUR_PASSWORD

   Output looks like: `listening at VPS_IP:43210`.

3. Clients connect to `VPS_IP:43210`.

Fixed public port (easier to remember):

       tools\bore.exe local 9000 --to VPS_IP --port 19000 --secret YOUR_PASSWORD

Then clients connect to `VPS_IP:19000`.

### Clients of all three languages over the tunnel

Just replace the server IP with the bore tunnel address:

    python python/client.py bore.pub 34527        # Python client
    cpp/client.exe bore.pub 34527                 # C++ client
    java -cp java Client bore.pub 34527           # Java client

## Unified control panel (native GUI)

`control-panel/` provides a modern Fluent Design (WinUI3-style) native Windows desktop panel
that starts/stops the three servers and the bore tunnel from one place, with live logs:

- Service management: start / stop / restart each of the Python, C++ and Java servers;
  live status, PID, uptime and port listening state
- bore tunnel: choose target service (Python/C++/Java) and relay (public `bore.pub` or a
  self-hosted `bore server`), optional fixed port; one-click tunnel with a copyable public address
- Global actions: Start All / Stop All
- Live logs: per-service tabbed log viewer (all three unify on UTF-8: the Python server enables
  UTF-8 + line buffering, the Java server starts with `-Dfile.encoding=UTF-8`, so Chinese logs
  are neither garbled nor missing lines)
- UI: dark Fluent style (cards, status dots, Mica backdrop, custom borderless title bar)

### How to run (no browser, no web page, no extra runtime)

Double-click `control-panel/ControlPanel.exe`.

The panel is written in C# + WPF + .NET Framework 4.8, which ships with Windows 10/11.
Double-click to run — no browser, Python or third-party runtime required. The entire UI is
built in code (no XAML), styled after WinUI3 / Fluent Design.

### Build it yourself (optional)

The panel source is the single file `ControlPanel.cs` (must be saved as UTF-8 with BOM).
Use the compiler that ships with Windows:

    "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe ^
      /out:ControlPanel.exe /optimize+ /main:WanChatPanel.Program ^
      /r:System.dll /r:System.Core.dll /r:System.Xaml.dll ^
      /r:"...\WPF\PresentationFramework.dll" /r:"...\WPF\PresentationCore.dll" /r:"...\WPF\WindowsBase.dll" ^
      ControlPanel.cs

(where `...\WPF\` is `C:\Windows\Microsoft.NET\Framework64\v4.0.30319\WPF\`.)

Fixed ports under panel management: Python 19001 / C++ 19002 / Java 19003 (so they do not
collide with manually started servers). Closing the panel window does not stop the servers
it started — use the panel's Stop or Stop All buttons.

> An earlier web-based panel (local HTTP + Edge window, `panel.py` / `web/`) has been
> deprecated because it did not meet the "native, no browser, no web page" requirement.
> It is archived under `control-panel/_deprecated_web/` and no longer used.

## Apple-style chat client (native GUI)

`chat-gui/` provides an iMessage-style native Windows chat client: dark frosted-glass UI,
online user list on the left (round avatars + presence dots), bubble message area on the
right (your messages as iOS-blue bubbles on the right, others as gray bubbles on the left),
and a pill-shaped input box at the bottom.

Double-click `chat-gui/ChatClient.exe`.

Usage:

1. The top input takes a single URL — a local address like `127.0.0.1:19001`, or a bore
   tunnel address like `bore.pub:xxxxx` (an `http://` prefix is also accepted). Click
   "Connect"; there is no separate server/port field.
2. Nickname is optional; leaving it blank auto-generates one (e.g. "Guest5108").
3. The left pane shows online members in real time (with join/leave notices); messages are
   sent and received as bubbles.
4. File transfer: the paperclip button left of the input sends a file (single file, up to
   200 MB). Received files are auto-saved to `Documents/WanChatDownloads/` (duplicate names
   get a numeric suffix), and the status bar shows the saved path.
5. Recall: right-click your own message/file bubble and choose Recall (the bubble turns gray
   with "Recalled", and the peer syncs). You can also type `/recall` in the input and press
   Enter to recall your most recent message/file. Files already saved locally are not
   deleted — only the display is recalled, to avoid destroying user data.
6. Press Enter to send; click "Disconnect" to leave.

Command-line quick send (no dialog; useful for scripts and automation):

    ChatClient.exe --send C:\path\file.bin

On start it connects to the chat room and sends the file as soon as the connection succeeds
(the window title shows "Sending: filename").

Also C# + WPF + .NET Framework 4.8, using the runtime that ships with Windows. Source is
`ChatClient.cs` (UTF-8 with BOM), compiled the same way as `ControlPanel.cs`.
## Verification status

| Area | Status |
|---|---|
| Python | Verified: automated protocol tests + end-to-end exchange between two real clients |
| C++ | Verified: builds with GCC 16.2; server protocol tests, cross-language interop, bore tunnel all pass |
| Java | Verified: builds with JDK 17; server protocol tests, cross-language interop all pass |
| bore tunnel | Verified: relay + tunnel + client registration, message exchange, join/leave broadcast |
| bore.pub public | Verified: local server exposed via the public relay at bore.pub:port, two clients over the internet |
| Public clients | Verified: C++ client + Java client online simultaneously through bore.pub |
| Cross-language interop | Verified: Java server + Python/C++ clients; C++ server + Java/C++ clients |
| Control panel | Verified via UI Automation: start/stop of all three services, status display, bore.pub tunnel, public address display, stop cleanup |
| ChatClient file transfer | Verified: `--send` of a 407900-byte binary, relayed by the server, auto-saved by the peer, SHA256 identical to the source |
| One-to-many / many-to-one | Verified: 1 sender to 3 receivers (messages + files, SHA256 equal); 3 senders to 1 receiver (concurrent messages and files all complete); stress test with 20+20 messages and 5 files |
| Recall | Verified: message and file recall broadcast (sender and receivers synced), unauthorized recall rejected, duplicate recall rejected; GUI bubbles turn to "Recalled" on both ends |
| Three-server files and recall | Verified: each of the Python / C++ / Java servers runs a 1 MB one-to-many file, a 512 KB many-to-one concurrent file, an 8 MB file, message and file recall, and unauthorized recall rejection |
| Slow-client isolation | Verified: with one completely stuck connection online, after broadcasting 32 MB to it, other clients still receive messages in milliseconds (all three servers) |

Reproduce (install the devkit toolchain first):

    python tests/test_protocol.py              # protocol layer
    python tests/test_e2e_clients.py           # two real clients end to end
    python tests/test_bore_tunnel.py           # bore tunnel + Python server
    python tests/test_bore_cpp.py              # bore tunnel + C++ server
    python tests/test_bore_pub.py              # bore.pub public relay
    python tests/test_bore_pub_clients.py      # bore.pub with C++ / Java clients
    python tests/test_servers_cpp_java.py      # C++/Java servers + cross-language clients
    python tests/test_file_recall_servers.py   # three servers: 1-to-N / N-to-1 files + recall
    python tests/test_slow_client.py           # slow-client isolation

Note: bore.pub is hosted overseas, so public-network latency can reach several seconds; the
public test scripts already allow generous wait times.

## Development toolchain (devkit)

`devkit/` contains MinGW-w64 GCC 16.2 (w64devkit) and Temurin JDK 17. It is not on the
user PATH, so either call the executables by absolute path or add those two directories to
your PATH:

    g++    -> <repo>\devkit\w64devkit\bin\g++.exe
    javac  -> <repo>\devkit\jdk-17.0.20.1+1\bin\javac.exe
    java   -> <repo>\devkit\jdk-17.0.20.1+1\bin\java.exe

C++ builds are covered above; Java build outputs are `java/*.class`.

## License

All source code in this repository is open source under the [MIT License](LICENSE).