// Wan Chat — 苹果风格聊天客户端（全新精致版）
// 单文件 C# / WPF / .NET Framework 4.8，系统 csc 编译，无第三方依赖
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace WanChat.Client
{
    // ---------------- 颜色与字体常量（苹果深色色板） ----------------
    internal static class UI
    {
        public static readonly SolidColorBrush BgWin     = Hex("#1B1B1D");
        public static readonly SolidColorBrush BgCard    = Hex("#151517");
        public static readonly SolidColorBrush BgSide    = Hex("#1B1B1D");
        public static readonly SolidColorBrush BgMsg     = Hex("#101012");
        public static readonly SolidColorBrush BgInput   = Hex("#1E1E21");
        public static readonly SolidColorBrush BgField   = Hex("#26262A");
        public static readonly SolidColorBrush BgField2  = Hex("#1F1F23");
        public static readonly SolidColorBrush BgHover   = Hex("#26262A");
        public static readonly SolidColorBrush Line      = Hex("#2A2A2C");
        public static readonly SolidColorBrush Border    = Hex("#3A3A3C");
        public static readonly SolidColorBrush Text0     = Hex("#FFFFFF");
        public static readonly SolidColorBrush Text1     = Hex("#D1D1D6");
        public static readonly SolidColorBrush Text2     = Hex("#98989E");
        public static readonly SolidColorBrush Text3     = Hex("#636366");
        public static readonly SolidColorBrush Accent    = Hex("#0A84FF");
        public static readonly SolidColorBrush AccentLo  = Hex("#0A6FE0");
        public static readonly SolidColorBrush AccentHi  = Hex("#3A9BFF");
        public static readonly SolidColorBrush Green     = Hex("#30D158");
        public static readonly SolidColorBrush BubbleMe  = Hex("#0A84FF");
        public static readonly SolidColorBrush BubbleHe  = Hex("#2C2C2E");

        public static SolidColorBrush Hex(string c)
        {
            c = c.TrimStart('#');
            byte r = byte.Parse(c.Substring(0, 2), NumberStyles.HexNumber);
            byte g = byte.Parse(c.Substring(2, 2), NumberStyles.HexNumber);
            byte b = byte.Parse(c.Substring(4, 2), NumberStyles.HexNumber);
            return new SolidColorBrush(Color.FromRgb(r, g, b));
        }
    }

    // ---------------- 协议封装（原始流：文本行 + 二进制文件） ----------------
    internal class ChatProtocol
    {
        private TcpClient _client;
        private System.Net.Sockets.NetworkStream _stream;
        private System.IO.StreamWriter _writer;
        private readonly byte[] _fill = new byte[65536];
        private int _fillPos, _fillLen;
        internal volatile bool Connected;

        internal bool Connect(string host, int port, int timeoutMs)
        {
            try
            {
                _client = new TcpClient();
                var ar = _client.BeginConnect(host, port, null, null);
                if (!ar.AsyncWaitHandle.WaitOne(timeoutMs, false)) { _client.Close(); return false; }
                _client.EndConnect(ar);
                _stream = _client.GetStream();
                _writer = new System.IO.StreamWriter(_stream, new UTF8Encoding(false)) { AutoFlush = true };
                Connected = true;
                return true;
            }
            catch { return false; }
        }

        internal void Send(string line)
        {
            try { if (_writer != null) { _writer.WriteLine(line); _writer.Flush(); } } catch { }
        }

        internal void SendRaw(byte[] data)
        {
            try { if (_stream != null) { _stream.Write(data, 0, data.Length); _stream.Flush(); } } catch { }
        }

        private bool FillMore()
        {
            if (_fillPos == _fillLen) { _fillPos = 0; _fillLen = 0; }
            else if (_fillPos > 0)
            {
                Buffer.BlockCopy(_fill, _fillPos, _fill, 0, _fillLen - _fillPos);
                _fillLen -= _fillPos;
                _fillPos = 0;
            }
            try
            {
                int n = _stream.Read(_fill, _fillLen, _fill.Length - _fillLen);
                if (n <= 0) return false;
                _fillLen += n;
                return true;
            }
            catch { return false; }
        }

        internal string ReadLine()
        {
            while (true)
            {
                for (int i = _fillPos; i < _fillLen; i++)
                {
                    if (_fill[i] == 10)
                    {
                        string line = Encoding.UTF8.GetString(_fill, _fillPos, i - _fillPos).TrimEnd('\r');
                        _fillPos = i + 1;
                        return line;
                    }
                }
                if (!FillMore()) return null;
            }
        }

        internal bool ReadBytes(byte[] data, int len)
        {
            int got = 0;
            while (got < len)
            {
                int avail = _fillLen - _fillPos;
                if (avail > 0)
                {
                    int take = Math.Min(avail, len - got);
                    Buffer.BlockCopy(_fill, _fillPos, data, got, take);
                    _fillPos += take;
                    got += take;
                }
                else
                {
                    if (!FillMore()) return false;
                }
            }
            return true;
        }

        internal void Close()
        {
            try { _client.Close(); } catch { }
            Connected = false;
        }
    }

    // ---------------- 主窗口 ----------------
    internal class MainWindow : Window
    {
        private ChatProtocol _proto = new ChatProtocol();
        private bool _connected;
        private string _myNick = "";
        private readonly List<string> _users = new List<string>();
        private readonly Random _rnd = new Random();

        // 控件
        internal string PendingSendPath;   // --send 启动参数（连接成功后自动发送）

        private Grid _connectView, _chatView;
        private TextBox _urlBox, _nickBox, _inputBox;
        private Button _btnDisconnect;
        private Button _btnConnect, _btnSend, _btnFile;
        private StackPanel _userList, _msgPanel;
        private TextBlock _onlineLabel, _sideCount, _meName;
        private ScrollViewer _msgScroll;

        // 撤回支持：气泡 -> 标记动作；消息ID -> 标记动作；待确认（自己的消息）队列；文件状态更新
        private readonly Dictionary<System.Windows.FrameworkElement, Action> _rowMarks = new Dictionary<System.Windows.FrameworkElement, Action>();
        private readonly Dictionary<string, Action> _recallActions = new Dictionary<string, Action>();
        private readonly Queue<System.Windows.FrameworkElement> _pendingBubble = new Queue<System.Windows.FrameworkElement>();
        private readonly Dictionary<string, Action<string>> _fileStatus = new Dictionary<string, Action<string>>();
        private readonly List<string> _myIds = new List<string>();   // 自己已确认的消息 ID（/recall 用）

        // Mica / 圆角（DWM）
        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
        [DllImport("dwmapi.dll")]
        private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int value, int size);

        public MainWindow()
        {
            Title = "Wan Chat";
            Width = 560; Height = 800;
            MinWidth = 460; MinHeight = 620;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.CanResize;
            Background = UI.BgWin;
            FontFamily = new FontFamily("Segoe UI");
            FontSize = 14;
            Loaded += OnLoaded;

            var root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(44) });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            var titleBar = BuildTitleBar();
            var body = BuildBody();
            Grid.SetRow(titleBar, 0);
            Grid.SetRow(body, 1);
            root.Children.Add(titleBar);
            root.Children.Add(body);

            var holder = new Grid();
            holder.Children.Add(root);
            Content = holder;
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            var h = new WindowInteropHelper(this).Handle;
            TrySetRound(h);
            _urlBox.Focus();
        }

        private void TrySetMica(IntPtr h)
        {
            try
            {
                int backdrop = 2;
                DwmSetWindowAttribute(h, 38, ref backdrop, 4);
            }
            catch { }
        }

        private void TrySetRound(IntPtr h)
        {
            try
            {
                int pref = 2;
                DwmSetWindowAttribute(h, 33, ref pref, 4);
            }
            catch { }
        }

        // ---------------- 标题栏 ----------------
        private Grid BuildTitleBar()
        {
            var bar = new Grid { Background = Brushes.Transparent };
            var lbl = new TextBlock
            {
                Text = "Wan Chat",
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = UI.Text2,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(14, 0, 0, 0),
            };
            var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
            _btnDisconnect = new Button
            {
                Height = 26,
                Padding = new Thickness(12, 0, 12, 0),
                Background = UI.Hex("#2A2A2E"),
                BorderBrush = UI.Border,
                BorderThickness = new Thickness(1),
                Foreground = UI.Text1,
                FontSize = 12,
                Cursor = Cursors.Hand,
                Content = "断开",
                Visibility = Visibility.Collapsed,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0),
            };
            _btnDisconnect.MouseEnter += (s, e) => { _btnDisconnect.Background = UI.Hex("#3A3A3E"); };
            _btnDisconnect.MouseLeave += (s, e) => { _btnDisconnect.Background = UI.Hex("#2A2A2E"); };
            _btnDisconnect.Click += (s, e) => Disconnect();
            right.Children.Add(_btnDisconnect);
            right.Children.Add(MakeTitleButton("—", 0, () => { WindowState = WindowState.Minimized; }));
            right.Children.Add(MakeTitleButton("×", 1, () => { Close(); }));
            bar.Children.Add(lbl);
            bar.Children.Add(right);
            bar.MouseLeftButtonDown += (s, e) => { if (e.ButtonState == MouseButtonState.Pressed) { try { DragMove(); } catch { } } };
            return bar;
        }

        private Button MakeTitleButton(string glyph, int kind, Action act)
        {
            var btn = new Button
            {
                Width = 34, Height = 30,
                Background = Brushes.Transparent,
                BorderBrush = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                Focusable = false,
                Content = new TextBlock { Text = glyph, FontSize = 13, Foreground = UI.Text2, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            };
            btn.MouseEnter += (s, e) => { btn.Background = kind == 1 ? UI.Hex("#E81123") : UI.BgHover; ((TextBlock)btn.Content).Foreground = kind == 1 ? UI.Text0 : UI.Text1; };
            btn.MouseLeave += (s, e) => { btn.Background = Brushes.Transparent; ((TextBlock)btn.Content).Foreground = UI.Text2; };
            btn.Click += (s, e) => act();
            return btn;
        }

        // ---------------- 主体：连接页 + 聊天页 ----------------
        private Grid BuildBody()
        {
            var body = new Grid();
            body.Children.Add(BuildConnectView());
            body.Children.Add(BuildChatView());
            return body;
        }

        // 连接页（苹果登录卡片风格）
        private Grid BuildConnectView()
        {
            _connectView = new Grid();

            var card = new Border
            {
                Width = 340,
                Background = UI.BgCard,
                BorderBrush = UI.Line,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(24),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };

            var stack = new StackPanel { Margin = new Thickness(34, 34, 34, 30) };

            var logo = new Border
            {
                Width = 74, Height = 74,
                CornerRadius = new CornerRadius(37),
                Background = MakeGrad("#5E5CE6", "#0A84FF", 0),
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            logo.Child = new TextBlock
            {
                Text = "W",
                FontSize = 32, FontWeight = FontWeights.Bold,
                Foreground = UI.Text0,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            stack.Children.Add(logo);

            stack.Children.Add(new TextBlock
            {
                Text = "Wan Chat",
                FontSize = 26, FontWeight = FontWeights.SemiBold,
                Foreground = UI.Text0,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 16, 0, 4),
            });
            stack.Children.Add(new TextBlock
            {
                Text = "填入隧道网址，与朋友实时聊天",
                FontSize = 12.5,
                Foreground = UI.Text2,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 26),
            });

            stack.Children.Add(FieldLabel("网址"));
            _urlBox = MakeField("bore.pub:34527");
            stack.Children.Add(_urlBox);
            stack.Children.Add(new TextBlock { Text = "支持 127.0.0.1:19001 · bore.pub:端口 · http:// 前缀", FontSize = 10.5, Foreground = UI.Text3, Margin = new Thickness(4, 4, 0, 12) });

            stack.Children.Add(FieldLabel("昵称（可选）"));
            _nickBox = MakeField("");
            stack.Children.Add(_nickBox);
            stack.Children.Add(new TextBlock { Text = "留空自动生成，如「访客5108」", FontSize = 10.5, Foreground = UI.Text3, Margin = new Thickness(4, 4, 0, 20) });

            _btnConnect = new Button
            {
                Height = 46,
                Background = UI.Accent,
                BorderBrush = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Foreground = UI.Text0,
                FontSize = 15,
                FontWeight = FontWeights.SemiBold,
                Cursor = Cursors.Hand,
                Content = "连 接",
            };
            _btnConnect.MouseEnter += (s, e) => { _btnConnect.Background = UI.AccentHi; };
            _btnConnect.MouseLeave += (s, e) => { _btnConnect.Background = UI.Accent; };
            _btnConnect.Click += (s, e) => DoConnect();
            stack.Children.Add(_btnConnect);

            _connectView.Children.Add(card);
            card.Child = stack;
            return _connectView;
        }

        private TextBlock FieldLabel(string t)
        {
            return new TextBlock
            {
                Text = t,
                FontSize = 11,
                Foreground = UI.Text2,
                Margin = new Thickness(2, 0, 0, 5),
            };
        }

        private TextBox MakeField(string def)
        {
            return new TextBox
            {
                Text = def,
                FontSize = 14,
                Height = 44,
                VerticalContentAlignment = VerticalAlignment.Center,
                Background = UI.BgField2,
                BorderBrush = UI.Border,
                BorderThickness = new Thickness(1),
                Foreground = UI.Text0,
                CaretBrush = UI.Accent,
                Padding = new Thickness(14, 0, 14, 0),
            };
        }

        // 聊天页（苹果 Messages 风格）
        private Grid BuildChatView()
        {
            _chatView = new Grid { Visibility = Visibility.Collapsed };

            var side = new Grid { Background = UI.BgSide, Width = 182, HorizontalAlignment = HorizontalAlignment.Left };
            side.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            side.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            side.RowDefinitions.Add(new RowDefinition { Height = new GridLength(66) });

            _sideCount = new TextBlock
            {
                Text = "在线 0 人",
                FontSize = 11.5,
                Foreground = UI.Text3,
                Margin = new Thickness(16, 16, 0, 10),
            };
            _userList = new StackPanel { Margin = new Thickness(6, 0, 6, 0) };
            var scroller = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _userList, Background = Brushes.Transparent };

            var me = new Border
            {
                Background = UI.BgInput,
                BorderBrush = UI.Line,
                BorderThickness = new Thickness(0, 1, 0, 0),
            };
            var meGrid = new Grid { Margin = new Thickness(12, 0, 12, 0) };
            meGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });
            meGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var meAvatar = MakeAvatar("我", 36);
            _meName = new TextBlock { FontSize = 13.5, Foreground = UI.Text1, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
            Grid.SetColumn(meAvatar, 0); Grid.SetColumn(_meName, 1);
            meGrid.Children.Add(meAvatar); meGrid.Children.Add(_meName);
            me.Child = meGrid;
            Grid.SetRow(scroller, 1); Grid.SetRow(me, 2);
            side.Children.Add(_sideCount); side.Children.Add(scroller); side.Children.Add(me);

            // 消息列
            var msgCol = new Grid { Margin = new Thickness(182, 0, 0, 0) };
            msgCol.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            msgCol.RowDefinitions.Add(new RowDefinition { Height = new GridLength(66) });

            _msgPanel = new StackPanel { Margin = new Thickness(18, 14, 18, 14) };
            _msgScroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Background = UI.BgMsg,
                Content = _msgPanel,
                Padding = new Thickness(0),
            };

            var inputBar = new Grid { Background = UI.BgInput };
            var inputRow = new Grid { Margin = new Thickness(14, 12, 14, 12) };
            inputRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });
            inputRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            inputRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });

            _inputBox = new TextBox
            {
                FontSize = 14,
                Height = 40,
                VerticalContentAlignment = VerticalAlignment.Center,
                Background = UI.BgField,
                BorderBrush = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Foreground = UI.Text0,
                CaretBrush = UI.Accent,
                Padding = new Thickness(16, 0, 16, 0),
            };
            _inputBox.KeyDown += (s, e) => { if (e.Key == Key.Enter) { SendMessage(); e.Handled = true; } };

            _btnSend = new Button
            {
                Width = 40, Height = 40,
                Background = UI.Accent,
                BorderBrush = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                Margin = new Thickness(8, 0, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Right,
            };
            _btnSend.Content = MakeSendIcon();
            System.Windows.Automation.AutomationProperties.SetName(_btnSend, "发送");
            _btnSend.MouseEnter += (s, e) => { _btnSend.Background = UI.AccentHi; };
            _btnSend.MouseLeave += (s, e) => { _btnSend.Background = UI.Accent; };
            _btnSend.Click += (s, e) => SendMessage();

            _btnFile = new Button
            {
                Width = 40, Height = 40,
                Background = UI.BgField2,
                BorderBrush = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                Margin = new Thickness(0, 0, 8, 0),
                HorizontalAlignment = HorizontalAlignment.Left,
            };
            _btnFile.Content = new TextBlock { Text = "\U0001F4CE", FontSize = 17, Foreground = UI.Text1 };
            System.Windows.Automation.AutomationProperties.SetName(_btnFile, "文件");
            _btnFile.MouseEnter += (s, e) => { _btnFile.Background = UI.BgHover; };
            _btnFile.MouseLeave += (s, e) => { _btnFile.Background = UI.BgField2; };
            _btnFile.Click += (s, e) => SendFile();

            Grid.SetColumn(_btnFile, 0); Grid.SetColumn(_inputBox, 1); Grid.SetColumn(_btnSend, 2);
            inputRow.Children.Add(_btnFile); inputRow.Children.Add(_inputBox); inputRow.Children.Add(_btnSend);
            Grid.SetRow(_msgScroll, 0); Grid.SetRow(inputBar, 1);
            msgCol.Children.Add(_msgScroll); msgCol.Children.Add(inputBar);
            inputBar.Children.Add(inputRow);

            _chatView.Children.Add(side);
            _chatView.Children.Add(msgCol);
            return _chatView;
        }

        private Border MakeSendIcon()
        {
            var b = new Border { Background = Brushes.Transparent };
            var icon = new Path
            {
                Data = Geometry.Parse("M 6,13 L 14,13 M 10,5 L 14,13 L 6,13 Z"),
                Stroke = UI.Text0,
                StrokeThickness = 1.8,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                Fill = Brushes.Transparent,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            b.Child = icon;
            return b;
        }

        // ---------------- 辅助：渐变 / 头像 ----------------
        private LinearGradientBrush MakeGrad(string a, string b, double angle)
        {
            var g = new LinearGradientBrush();
            g.StartPoint = new Point(0, 0); g.EndPoint = new Point(1, 1);
            g.GradientStops.Add(new GradientStop(UI.Hex(a).Color, 0));
            g.GradientStops.Add(new GradientStop(UI.Hex(b).Color, 1));
            return g;
        }

        private readonly string[][] _avatarPalette =
        {
            new[] { "#FF375F", "#FF9F0A" },
            new[] { "#FF9F0A", "#FFD60A" },
            new[] { "#30D158", "#8AE06C" },
            new[] { "#64D2FF", "#0A84FF" },
            new[] { "#0A84FF", "#5E5CE6" },
            new[] { "#BF5AF2", "#FF375F" },
            new[] { "#5E5CE6", "#BF5AF2" },
            new[] { "#FF6482", "#FF9F0A" },
        };

        private Border MakeAvatar(string name, double size)
        {
            string ch = "?";
            if (name.Length > 0) ch = name.Substring(0, 1);
            int idx = Math.Abs(name.GetHashCode()) % _avatarPalette.Length;
            var p = _avatarPalette[idx];
            var b = new Border
            {
                Width = size, Height = size,
                CornerRadius = new CornerRadius(size / 2),
                Background = MakeGrad(p[0], p[1], 0),
            };
            b.Child = new TextBlock
            {
                Text = ch,
                FontSize = size * 0.42,
                FontWeight = FontWeights.SemiBold,
                Foreground = UI.Text0,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            return b;
        }

        // ---------------- 协议逻辑 ----------------
        private bool ParseAddress(string input, out string host, out int port)
        {
            host = ""; port = 0;
            string s = input.Trim();
            if (s.Length == 0) return false;
            if (s.StartsWith("http://")) s = s.Substring(7);
            else if (s.StartsWith("https://")) s = s.Substring(8);
            int slash = s.IndexOf('/');
            if (slash >= 0) s = s.Substring(0, slash);
            int colon = s.LastIndexOf(':');
            if (colon <= 0 || colon >= s.Length - 1) return false;
            host = s.Substring(0, colon);
            string ps = s.Substring(colon + 1);
            return int.TryParse(ps, out port) && port > 0 && host.Length > 0;
        }

        private void DoConnect()
        {
            if (_connected) return;
            string host; int port;
            if (!ParseAddress(_urlBox.Text, out host, out port))
            {
                return;
            }
            string nick = _nickBox.Text.Trim();
            if (nick.Length == 0) nick = "访客" + _rnd.Next(1000, 9999);
            if (nick.Contains(" ") || nick.Contains(",")) { return; }

            _btnConnect.IsEnabled = false;
            _btnConnect.Content = "连接中…";
            var t = new Thread(() =>
            {
                bool ok = _proto.Connect(host, port, 20000);
                Dispatcher.Invoke(new Action(() =>
                {
                    _btnConnect.IsEnabled = true;
                    _btnConnect.Content = "连 接";
                    if (!ok)
                    {
                        return;
                    }
                    _connected = true;
                    _myNick = nick;
                    _proto.Send("HELLO " + nick);
                    SwitchToChat();
                    SetSys("已连接 " + host + ":" + port);
                    var rt = new Thread(ReadLoop) { IsBackground = true };
                    rt.Start();
                    if (!string.IsNullOrEmpty(PendingSendPath))
                    {
                        string f = PendingSendPath;
                        PendingSendPath = null;
                        var st = new Thread(() => Dispatcher.Invoke(new Action(() => SendFileWithPath(f)))) { IsBackground = true };
                        st.Start();
                    }
                }));
            }) { IsBackground = true };
            t.Start();
        }

        private void SwitchToChat()
        {
            _connectView.Visibility = Visibility.Collapsed;
            _chatView.Visibility = Visibility.Visible;
            _btnDisconnect.Visibility = Visibility.Visible;
            _users.Clear();
            RebuildUsers();
            _sideCount.Text = "在线 0 人";
            _meName.Text = _myNick;
            _inputBox.Focus();
        }

        private void Disconnect()
        {
            if (!_connected) return;
            _proto.Send("BYE");
            _proto.Close();
            _connected = false;
            _btnDisconnect.Visibility = Visibility.Collapsed;
            _chatView.Visibility = Visibility.Collapsed;
            _connectView.Visibility = Visibility.Visible;
            _users.Clear();
            RebuildUsers();
            _msgPanel.Children.Clear();
            _urlBox.Focus();
        }

        private void SendMessage()
        {
            if (!_connected) return;
            string text = _inputBox.Text;
            if (text.Trim().Length == 0) return;
            if (text.Trim() == "/recall")
            {
                RecallLastMine();
                _inputBox.Clear();
                _inputBox.Focus();
                return;
            }
            _proto.Send("SAY " + text);
            AddBubble(_myNick, text.Trim());   // 本地立即显示（服务器不向发送者回显，YOURMSG 回来关联撤回 ID）
            _inputBox.Clear();
            _inputBox.Focus();
        }

        // 撤回自己最近一条已确认的消息/文件（/recall 命令）
        private void RecallLastMine()
        {
            for (int i = _myIds.Count - 1; i >= 0; i--)
            {
                Action a;
                if (_recallActions.TryGetValue(_myIds[i], out a))
                {
                    _proto.Send("RECALL " + _myIds[i]);
                    return;
                }
            }
            SetSys("没有可撤回的消息");
        }

        // ---------------- 文件传输 ----------------
        private void SendFile()
        {
            if (!_connected) return;
            var dlg = new OpenFileDialog { Title = "选择要发送的文件" };
            if (dlg.ShowDialog(this) != true) return;
            SendFileWithPath(dlg.FileName);
        }

        internal void SendFileWithPath(string path)
        {
            if (!_connected || string.IsNullOrEmpty(path)) return;
            try
            {
                var fi = new System.IO.FileInfo(path);
                long size = fi.Length;
                if (size <= 0 || size > 200L * 1024 * 1024)
                {
                    SetSys("文件大小需在 1B ~ 200MB 之间");
                    return;
                }
                byte[] data = System.IO.File.ReadAllBytes(path);
                _proto.Send("FILE " + fi.Name + " " + size);
                _proto.SendRaw(data);
                Action ignore;
                AddFileBubble(_myNick, fi.Name, size, "已发送", out ignore);
            }
            catch { SetSys("文件发送失败"); }
        }

        private static void ParseFileLine(string fl, out string who, out string fname, out string mid, out long size)
        {
            // FILE <who> <fname> <mid> <size>（fname 可含空格，mid/size 在尾部）
            who = ""; fname = ""; mid = ""; size = -1;
            string rest = fl.Substring(5);
            int lp = rest.LastIndexOf(' ');
            if (lp < 0) return;
            long sz;
            if (!long.TryParse(rest.Substring(lp + 1), out sz)) return;
            size = sz;
            string rest2 = rest.Substring(0, lp);
            int lp2 = rest2.LastIndexOf(' ');
            if (lp2 < 0) return;
            mid = rest2.Substring(lp2 + 1);
            string rest3 = rest2.Substring(0, lp2);
            int sp = rest3.IndexOf(' ');
            if (sp < 0) { who = rest3; return; }
            who = rest3.Substring(0, sp);
            fname = rest3.Substring(sp + 1);
        }

        private byte[] ReceiveFileData(string fl)
        {
            string who, fname, mid; long sz;
            ParseFileLine(fl, out who, out fname, out mid, out sz);
            if (sz <= 0 || sz > 200L * 1024 * 1024) return null;
            try
            {
                byte[] data = new byte[(int)sz];
                if (_proto.ReadBytes(data, (int)sz)) return data;
            }
            catch { }
            return null;
        }

        private string AutoSaveFile(string defName, byte[] data)
        {
            try
            {
                string dir = System.IO.Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "WanChatDownloads");
                if (!System.IO.Directory.Exists(dir)) System.IO.Directory.CreateDirectory(dir);
                string name = System.IO.Path.GetFileName(defName);
                if (string.IsNullOrEmpty(name)) name = "file.bin";
                string save = System.IO.Path.Combine(dir, name);
                int i = 1;
                while (System.IO.File.Exists(save))
                {
                    string ext = System.IO.Path.GetExtension(name);
                    string baseName = name.Substring(0, name.Length - ext.Length);
                    save = System.IO.Path.Combine(dir, baseName + " (" + i + ")" + ext);
                    i++;
                }
                System.IO.File.WriteAllBytes(save, data);
                return save;
            }
            catch { return null; }
        }

        private void HandleFileStart(string fl)
        {
            string who, nm, mid; long sz;
            ParseFileLine(fl, out who, out nm, out mid, out sz);
            Action mark;
            var row = AddFileBubble(who, nm, sz, "接收中…", out mark);
            row.Tag = mid;
            _recallActions[mid] = mark;
            _fileStatus[mid] = (st) =>
            {
                var sp2 = FindStatusText(row);
                if (sp2 != null) sp2.Text = st + " · " + (sz / 1024.0).ToString("0.#") + " KB";
            };
        }

        private void ReadLoop()
        {
            string line;
            while (_proto.Connected && (line = _proto.ReadLine()) != null)
            {
                if (line.StartsWith("FILE "))
                {
                    string fl = line;
                    string who, fname, mid; long sz;
                    ParseFileLine(fl, out who, out fname, out mid, out sz);
                    Dispatcher.Invoke(new Action(() => HandleFileStart(fl)));
                    byte[] data = ReceiveFileData(fl);
                    if (data != null)
                    {
                        string save = AutoSaveFile(fname, data);
                        if (save != null)
                        {
                            string midc = mid;
                            Dispatcher.Invoke(new Action(() =>
                            {
                                Action<string> up;
                                if (_fileStatus.TryGetValue(midc, out up)) up("已保存");
                                SetSys("已从 " + who + " 收到文件：" + save);
                            }));
                        }
                        else Dispatcher.Invoke(new Action(() => SetSys("文件保存失败")));
                    }
                    else Dispatcher.Invoke(new Action(() => SetSys("文件接收失败（连接中断）")));
                    continue;
                }
                string l = line;
                Dispatcher.Invoke(new Action(() => HandleLine(l)));
            }
            if (_connected)
            {
                Dispatcher.Invoke(new Action(() =>
                {
                    _connected = false;
                    SetSys("与服务器断开连接");
                    _btnDisconnect.Visibility = Visibility.Collapsed;
                    _chatView.Visibility = Visibility.Collapsed;
                    _connectView.Visibility = Visibility.Visible;
                    _users.Clear();
                    RebuildUsers();
                    _urlBox.Focus();
                }));
            }
        }

        private void HandleLine(string line)
        {
            int sp = line.IndexOf(' ');
            string cmd = sp < 0 ? line : line.Substring(0, sp);
            string rest = sp < 0 ? "" : line.Substring(sp + 1);
            switch (cmd)
            {
                case "WELCOME":
                    SetSys("欢迎，" + rest);
                    _proto.Send("WHO");
                    break;
                case "ERR":
                    SetSys("服务器：" + rest);
                    if (rest.Contains("重复") || rest.Contains("占用") || rest.Contains("已在"))
                    {
                        _connected = false;
                        _proto.Close();
                        _btnDisconnect.Visibility = Visibility.Collapsed;
                        _chatView.Visibility = Visibility.Collapsed;
                        _connectView.Visibility = Visibility.Visible;
                        _users.Clear();
                        RebuildUsers();
                        _urlBox.Focus();
                    }
                    break;
                case "JOIN":
                    AddUser(rest);
                    SetSys(rest + " 加入了聊天");
                    break;
                case "QUIT":
                    RemoveUser(rest);
                    SetSys(rest + " 离开了聊天");
                    break;
                case "LIST":
                    _users.Clear();
                    foreach (string n in rest.Split(','))
                    {
                        string t = n.Trim();
                        if (t.Length > 0) AddUser(t);
                    }
                    RebuildUsers();
                    break;
                case "SAY":
                    // SAY <who> <mid> <text>（text 可含空格）
                    {
                        int p1 = rest.IndexOf(' ');
                        if (p1 > 0)
                        {
                            int p2 = rest.IndexOf(' ', p1 + 1);
                            if (p2 > 0)
                            {
                                string who = rest.Substring(0, p1);
                                string mid = rest.Substring(p1 + 1, p2 - p1 - 1);
                                string msg = rest.Substring(p2 + 1);
                                if (who != _myNick)   // 自己的消息已在发送时本地显示
                                {
                                    var row = AddBubble(who, msg);
                                    row.Tag = mid;
                                    Action m;
                                    if (_rowMarks.TryGetValue(row, out m)) _recallActions[mid] = m;
                                }
                            }
                        }
                    }
                    break;
                case "RECALL":
                    // RECALL <who> <mid>：标记对应气泡为已撤回
                    {
                        int rp = rest.IndexOf(' ');
                        if (rp > 0)
                        {
                            string mid = rest.Substring(rp + 1);
                            Action a;
                            if (_recallActions.TryGetValue(mid, out a))
                            {
                                a();
                                _recallActions.Remove(mid);
                            }
                        }
                    }
                    break;
                case "YOURMSG":
                    // YOURMSG <mid>：把自己最近一条待确认气泡关联上服务器分配的消息 ID
                    if (_pendingBubble.Count > 0)
                    {
                        var row = _pendingBubble.Dequeue();
                        row.Tag = rest;
                        Action m;
                        if (_rowMarks.TryGetValue(row, out m)) _recallActions[rest] = m;
                        _myIds.Add(rest);
                    }
                    break;
            }
        }

        private void AddUser(string nick)
        {
            if (!_users.Contains(nick)) _users.Add(nick);
            RebuildUsers();
        }

        private void RemoveUser(string nick)
        {
            _users.Remove(nick);
            RebuildUsers();
        }

        private void RebuildUsers()
        {
            _userList.Children.Clear();
            _users.Sort(StringComparer.Ordinal);
            foreach (string n in _users)
            {
                _userList.Children.Add(MakeUserItem(n));
            }
            _sideCount.Text = "在线 " + _users.Count + " 人";
        }

        private Border MakeUserItem(string nick)
        {
            bool me = nick == _myNick;
            var row = new Grid { Height = 54 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(48) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var av = MakeAvatar(nick, 36);
            av.VerticalAlignment = VerticalAlignment.Center;
            var nameCol = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0) };
            var nm = new TextBlock { Text = me ? nick + "（我）" : nick, FontSize = 13.5, Foreground = UI.Text1 };
            var st = new TextBlock { Text = "在线", FontSize = 10.5, Foreground = UI.Green, Margin = new Thickness(0, 2, 0, 0) };
            nameCol.Children.Add(nm); nameCol.Children.Add(st);
            Grid.SetColumn(av, 0); Grid.SetColumn(nameCol, 1);
            row.Children.Add(av); row.Children.Add(nameCol);

            var wrap = new Border { Background = Brushes.Transparent, CornerRadius = new CornerRadius(10), Margin = new Thickness(0, 1, 0, 1) };
            wrap.Child = row;
            wrap.MouseEnter += (s, e) => wrap.Background = UI.BgHover;
            wrap.MouseLeave += (s, e) => wrap.Background = Brushes.Transparent;
            return wrap;
        }

        // ---------------- 气泡 ----------------
        private System.Windows.FrameworkElement AddBubble(string who, string msg)
        {
            bool me = who == _myNick;
            var row = new StackPanel { Margin = new Thickness(0, 3, 0, 3) };
            if (me) row.HorizontalAlignment = HorizontalAlignment.Right;
            else row.HorizontalAlignment = HorizontalAlignment.Left;

            var inner = new StackPanel { MaxWidth = 280 };
            if (!me)
            {
                inner.Children.Add(new TextBlock
                {
                    Text = who,
                    FontSize = 11,
                    Foreground = UI.Accent,
                    Margin = new Thickness(2, 0, 0, 3),
                    FontWeight = FontWeights.SemiBold,
                });
            }

            var bubble = new Border
            {
                Background = me ? UI.BubbleMe : UI.BubbleHe,
                CornerRadius = me ? new CornerRadius(18, 18, 4, 18) : new CornerRadius(18, 18, 18, 4),
                Padding = new Thickness(12, 8, 12, 8),
            };
            var content = new StackPanel { MaxWidth = 256 };
            var msgText = new TextBlock
            {
                Text = msg,
                FontSize = 14,
                Foreground = UI.Text0,
                TextWrapping = TextWrapping.Wrap,
            };
            var timeText = new TextBlock
            {
                Text = DateTime.Now.ToString("HH:mm"),
                FontSize = 9.5,
                Foreground = me ? UI.Hex("#B8FFFFFF") : UI.Text3,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(8, 3, 0, -2),
            };
            content.Children.Add(msgText);
            content.Children.Add(timeText);
            bubble.Child = content;
            inner.Children.Add(bubble);
            row.Children.Add(inner);
            _msgPanel.Children.Add(row);
            ScrollToBottom();

            var mark = new Action(() =>
            {
                msgText.Text = "消息已撤回";
                msgText.FontStyle = FontStyles.Italic;
                msgText.Foreground = UI.Text3;
                bubble.Background = UI.Hex("#26262B");
                timeText.Text = "已撤回 " + DateTime.Now.ToString("HH:mm");
            });
            _rowMarks[row] = mark;

            if (me)
            {
                var cm = new ContextMenu();
                var mi = new MenuItem { Header = "撤回" };
                mi.Click += (s, e) =>
                {
                    string id = row.Tag as string;
                    if (string.IsNullOrEmpty(id)) { SetSys("消息确认中，请稍候再撤回"); return; }
                    _proto.Send("RECALL " + id);
                };
                cm.Items.Add(mi);
                bubble.ContextMenu = cm;
                _pendingBubble.Enqueue(row);
            }
            return row;
        }

        // 文件气泡：who 名称 / 文件图标+名称+状态 / 时间
        private System.Windows.FrameworkElement AddFileBubble(string who, string fname, long size, string status, out Action mark)
        {
            bool me = who == _myNick;
            var row = new StackPanel { Margin = new Thickness(0, 3, 0, 3) };
            if (me) row.HorizontalAlignment = HorizontalAlignment.Right;
            else row.HorizontalAlignment = HorizontalAlignment.Left;

            var inner = new StackPanel { MaxWidth = 280 };
            if (!me)
            {
                inner.Children.Add(new TextBlock
                {
                    Text = who,
                    FontSize = 11,
                    Foreground = UI.Accent,
                    Margin = new Thickness(2, 0, 0, 3),
                    FontWeight = FontWeights.SemiBold,
                });
            }

            var bubble = new Border
            {
                Background = me ? UI.BubbleMe : UI.BubbleHe,
                CornerRadius = me ? new CornerRadius(18, 18, 4, 18) : new CornerRadius(18, 18, 18, 4),
                Padding = new Thickness(12, 8, 12, 8),
            };
            var content = new StackPanel { MaxWidth = 256 };
            var head = new StackPanel { Orientation = Orientation.Horizontal };
            head.Children.Add(new TextBlock { Text = "📎", FontSize = 18, Foreground = me ? UI.Hex("#D0FFFFFF") : UI.Accent, Margin = new Thickness(0, 0, 8, 0) });
            var nameText = new TextBlock
            {
                Text = fname,
                FontSize = 13,
                Foreground = UI.Text0,
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 220,
                VerticalAlignment = VerticalAlignment.Center,
            };
            head.Children.Add(nameText);
            var statusText = new TextBlock
            {
                Text = status + " · " + (size / 1024.0).ToString("0.#") + " KB",
                FontSize = 10.5,
                Foreground = me ? UI.Hex("#B8FFFFFF") : UI.Text2,
                Margin = new Thickness(2, 4, 0, 0),
            };
            var timeText = new TextBlock
            {
                Text = DateTime.Now.ToString("HH:mm"),
                FontSize = 9.5,
                Foreground = me ? UI.Hex("#B8FFFFFF") : UI.Text3,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(8, 3, 0, -2),
            };
            content.Children.Add(head);
            content.Children.Add(statusText);
            content.Children.Add(timeText);
            bubble.Child = content;
            inner.Children.Add(bubble);
            row.Children.Add(inner);
            _msgPanel.Children.Add(row);
            ScrollToBottom();

            mark = new Action(() =>
            {
                nameText.Text = "文件已撤回";
                nameText.FontStyle = FontStyles.Italic;
                nameText.Foreground = UI.Text3;
                statusText.Text = "";
                bubble.Background = UI.Hex("#26262B");
                timeText.Text = "已撤回 " + DateTime.Now.ToString("HH:mm");
            });
            _rowMarks[row] = mark;

            if (me)
            {
                var cm = new ContextMenu();
                var mi = new MenuItem { Header = "撤回" };
                mi.Click += (s, e) =>
                {
                    string id = row.Tag as string;
                    if (string.IsNullOrEmpty(id)) { SetSys("消息确认中，请稍候再撤回"); return; }
                    _proto.Send("RECALL " + id);
                };
                cm.Items.Add(mi);
                bubble.ContextMenu = cm;
                _pendingBubble.Enqueue(row);
            }
            return row;
        }

        // 找到文件气泡的状态 TextBlock（供保存后更新状态）
        private TextBlock FindStatusText(System.Windows.UIElement root)
        {
            var sp = root as StackPanel;
            if (sp == null) return null;
            foreach (var child in sp.Children)
            {
                var inner = child as StackPanel;
                if (inner == null) continue;
                foreach (var c2 in inner.Children)
                {
                    var b = c2 as Border;
                    if (b == null) continue;
                    var content = b.Child as StackPanel;
                    if (content == null) continue;
                    foreach (var c3 in content.Children)
                    {
                        var tb = c3 as TextBlock;
                        if (tb != null && tb.FontSize == 10.5) return tb;
                    }
                }
            }
            return null;
        }

        private void SetSys(string text)
        {
            var b = new Border
            {
                Background = UI.Hex("#1F1F23"),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(12, 5, 12, 5),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 8, 0, 8),
            };
            b.Child = new TextBlock
            {
                Text = text,
                FontSize = 11.5,
                Foreground = UI.Text2,
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            _msgPanel.Children.Add(b);
            ScrollToBottom();
        }

        private void ScrollToBottom()
        {
            Dispatcher.BeginInvoke(new Action(() => _msgScroll.ScrollToEnd()));
        }
    }

    // ---------------- 入口 ----------------
    public static class Program
    {
        [STAThread]
        public static void Main()
        {
            string sendPath = null;
            for (int i = 0; i < Environment.GetCommandLineArgs().Length - 1; i++)
            {
                if (Environment.GetCommandLineArgs()[i] == "--send")
                {
                    sendPath = Environment.GetCommandLineArgs()[i + 1];
                }
            }
            var w = new MainWindow();
            if (sendPath != null && System.IO.File.Exists(sendPath))
            {
                w.PendingSendPath = sendPath;
                w.Title = "Wan Chat（待发送：" + System.IO.Path.GetFileName(sendPath) + "）";
            }
            w.ShowDialog();
        }
    }
}
