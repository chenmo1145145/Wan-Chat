// Wan Chat 统一控制面板 —— Windows 原生版（C# / WPF / .NET Framework 4.8）
// 编译: csc /nologo /target:winexe /out:ControlPanel.exe /optimize+ /main:WanChatPanel.Program
//       /r:PresentationFramework.dll /r:PresentationCore.dll /r:WindowsBase.dll /r:System.Xaml.dll
//       /r:System.dll /r:System.Core.dll ControlPanel.cs
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace WanChatPanel
{
    // ============================================================ 进程管理
    public class Service
    {
        public string Name { get; private set; }
        public string Title { get; private set; }
        public int Port { get; private set; }
        private readonly string _exe;
        private readonly string _args;
        private readonly string _cwd;
        private readonly string _logDir;
        private Process _proc;
        private DateTime _startedAt;
        private FileStream _logStream;
        private readonly object _lock = new object();
        private readonly object _logLock = new object();

        public Service(string name, string title, string exe, string args, string cwd, string logDir, int port)
        {
            Name = name; Title = title; _exe = exe; _args = args; _cwd = cwd; _logDir = logDir; Port = port;
        }

        public string LogPath { get { return System.IO.Path.Combine(_logDir, Name + ".log"); } }

        public bool IsRunning()
        {
            lock (_lock) return _proc != null && !_proc.HasExited;
        }

        public int? Pid
        {
            get { lock (_lock) return (_proc != null && !_proc.HasExited) ? (int?)_proc.Id : null; }
        }

        public int UptimeSec
        {
            get { lock (_lock) return _proc != null && !_proc.HasExited ? (int)(DateTime.Now - _startedAt).TotalSeconds : 0; }
        }

        public string Start()
        {
            lock (_lock)
            {
                if (_proc != null && !_proc.HasExited) return "已在运行";
                try
                {
                    Directory.CreateDirectory(_logDir);
                    RotateLogIfNeeded();
                    _logStream = new FileStream(LogPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                    var psi = new ProcessStartInfo
                    {
                        FileName = _exe,
                        Arguments = _args,
                        WorkingDirectory = _cwd,
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                    };
                    _proc = Process.Start(psi);
                    _startedAt = DateTime.Now;
                    var t1 = new Thread(() => Pump(_proc.StandardOutput.BaseStream)) { IsBackground = true };
                    var t2 = new Thread(() => Pump(_proc.StandardError.BaseStream)) { IsBackground = true };
                    t1.Start(); t2.Start();
                    WriteLine("启动 " + Name + " (pid=" + _proc.Id + ")");
                    return "已启动 (pid=" + _proc.Id + ")";
                }
                catch (Exception e)
                {
                    try { if (_logStream != null) _logStream.Dispose(); } catch { }
                    return "启动失败: " + e.Message;
                }
            }
        }

        private void Pump(Stream s)
        {
            var buf = new byte[4096];
            try
            {
                int n;
                while ((n = s.Read(buf, 0, buf.Length)) > 0)
                {
                    lock (_logLock)
                    {
                        if (_logStream != null) { _logStream.Write(buf, 0, n); _logStream.Flush(); }
                    }
                }
            }
            catch { }
        }

        public string Stop()
        {
            Process p;
            lock (_lock)
            {
                p = _proc;
                if (p == null || p.HasExited) return "未在运行";
                _proc = null;
            }
            try
            {
                p.Kill();
                p.WaitForExit(6000);
            }
            catch { }
            lock (_lock)
            {
                try { if (_logStream != null) { _logStream.Dispose(); _logStream = null; } } catch { }
            }
            WriteLine("停止 " + Name + " (pid=" + p.Id + ")");
            return "已停止";
        }

        private void WriteLine(string text)
        {
            try
            {
                Directory.CreateDirectory(_logDir);
                File.AppendAllText(LogPath,
                    "[" + DateTime.Now.ToString("HH:mm:ss") + "] [panel] " + text + Environment.NewLine,
                    new UTF8Encoding(false));
            }
            catch { }
        }

        // 日志超过 8MB 时轮转到 <name>.log.1（只保留一份历史），避免面板越读越慢
        private void RotateLogIfNeeded()
        {
            try
            {
                if (!File.Exists(LogPath)) return;
                if (new FileInfo(LogPath).Length < 8L * 1024 * 1024) return;
                string bak = LogPath + ".1";
                try { if (File.Exists(bak)) File.Delete(bak); } catch { }
                File.Move(LogPath, bak);
            }
            catch { }
        }

        public static bool PortOpen(int port)
        {
            try
            {
                using (var c = new TcpClient())
                {
                    var ar = c.BeginConnect("127.0.0.1", port, null, null);
                    if (!ar.AsyncWaitHandle.WaitOne(800)) return false;
                    c.EndConnect(ar);
                    return true;
                }
            }
            catch { return false; }
        }

        // 读取日志增量：返回 (文本, 新字节offset)。UTF-8 优先，失败回退 GBK。
        // 用 FileShare.ReadWrite 打开，兼容本进程正在 Append 写的日志句柄。
        public Tuple<string, long> ReadLog(long offset, int limitChars)
        {
            string path = LogPath;
            if (!File.Exists(path)) return Tuple.Create("", 0L);
            byte[] buf;
            try
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    long total = fs.Length;
                    if (offset >= total) return Tuple.Create("", total);
                    fs.Seek(offset, SeekOrigin.Begin);
                    long remain = total - offset;
                    int cap = limitChars * 4;
                    int want = (int)(remain < cap ? remain : cap);
                    buf = new byte[want];
                    int n = 0;
                    while (n < want)
                    {
                        int r = fs.Read(buf, n, want - n);
                        if (r <= 0) break;
                        n += r;
                    }
                    if (n < want) Array.Resize(ref buf, n);
                }
            }
            catch { return Tuple.Create("", offset); }
            if (buf.Length == 0) return Tuple.Create("", offset);
            int cut = -1;
            for (int i = buf.Length - 1; i >= 0; i--)
            {
                if (buf[i] == (byte)'\n') { cut = i + 1; break; }
            }
            if (cut < 0) cut = buf.Length;
            string text;
            try { text = Encoding.UTF8.GetString(buf, 0, cut); }
            catch { text = Encoding.GetEncoding(936).GetString(buf, 0, cut); }
            return Tuple.Create(text, offset + cut);
        }
    }

    // ============================================================ bore 隧道
    public class Bore
    {
        public string PublicAddr { get; private set; }
        public string Target { get; private set; }
        public string Relay { get; private set; }
        public string FixedPort { get; private set; }
        public DateTime StartedAt { get; private set; }

        private Process _proc;
        private Process _serverProc;
        private readonly string _boreExe;
        private readonly string _logDir;
        private FileStream _logStream;
        private readonly object _lock = new object();
        private readonly object _logLock = new object();

        public Bore(string boreExe, string logDir)
        {
            _boreExe = boreExe; _logDir = logDir;
        }

        public string LogPath { get { return System.IO.Path.Combine(_logDir, "bore.log"); } }

        public bool IsRunning()
        {
            lock (_lock) return _proc != null && !_proc.HasExited;
        }

        public Tuple<bool, string> Start(int localPort, string relay, string fixedPort)
        {
            lock (_lock)
            {
                if (_proc != null && !_proc.HasExited) return Tuple.Create(false, "隧道已在运行");
                if (!Service.PortOpen(localPort))
                    return Tuple.Create(false, "目标服务未监听端口 " + localPort + "，请先启动服务器");
                try
                {
                    Directory.CreateDirectory(_logDir);
                    _logStream = new FileStream(LogPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                    PublicAddr = null; Target = ""; Relay = relay; FixedPort = fixedPort ?? ""; StartedAt = DateTime.Now;

                    string relayHost;
                    if (relay == "self")
                    {
                        _serverProc = StartBore("server");
                        Thread.Sleep(1200);
                        relayHost = "127.0.0.1";
                    }
                    else relayHost = relay;

                    string args = "local " + localPort + " --to " + relayHost;
                    if (!string.IsNullOrEmpty(FixedPort)) args += " --port " + FixedPort;
                    _proc = StartBore(args);
                    var t = new Thread(Watch) { IsBackground = true };
                    t.Start();
                    return Tuple.Create(true, "隧道已启动 -> " + relayHost);
                }
                catch (Exception e)
                {
                    try { if (_logStream != null) _logStream.Dispose(); } catch { }
                    return Tuple.Create(false, "启动失败: " + e.Message);
                }
            }
        }

        private Process StartBore(string args)
        {
            var psi = new ProcessStartInfo
            {
                FileName = _boreExe,
                Arguments = args,
                WorkingDirectory = System.IO.Path.GetDirectoryName(_boreExe),
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            var p = Process.Start(psi);
            var t1 = new Thread(() => Pump(p.StandardOutput.BaseStream)) { IsBackground = true };
            var t2 = new Thread(() => Pump(p.StandardError.BaseStream)) { IsBackground = true };
            t1.Start(); t2.Start();
            return p;
        }

        private void Pump(Stream s)
        {
            var buf = new byte[4096];
            try
            {
                int n;
                while ((n = s.Read(buf, 0, buf.Length)) > 0)
                {
                    lock (_logLock)
                    {
                        if (_logStream != null) { _logStream.Write(buf, 0, n); _logStream.Flush(); }
                    }
                }
            }
            catch { }
        }

        private void Watch()
        {
            long size = 0;
            try { if (File.Exists(LogPath)) size = new FileInfo(LogPath).Length; } catch { }
            var deadline = DateTime.Now.AddSeconds(45);
            while (DateTime.Now < deadline)
            {
                Process p;
                lock (_lock) p = _proc;
                if (p == null || p.HasExited) break;
                try
                {
                    var fi = new FileInfo(LogPath);
                    if (fi.Exists && fi.Length > size)
                    {
                        using (var fs = new FileStream(LogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                        {
                            fs.Seek(size, SeekOrigin.Begin);
                            var buf = new byte[fi.Length - size];
                            int n = fs.Read(buf, 0, buf.Length);
                            string text = Encoding.UTF8.GetString(buf, 0, n);
                            var m = Regex.Match(text, @"listening at (\S+):(\d+)");
                            if (m.Success && PublicAddr == null) PublicAddr = m.Groups[1].Value + ":" + m.Groups[2].Value;
                        }
                        size = fi.Length;
                    }
                }
                catch { }
                Thread.Sleep(400);
            }
        }

        public string Stop()
        {
            bool any = false;
            Process[] targets;
            lock (_lock)
            {
                targets = new[] { _proc, _serverProc };
                _proc = null; _serverProc = null;
            }
            foreach (var p in targets)
            {
                if (p != null && !p.HasExited)
                {
                    try { p.Kill(); p.WaitForExit(5000); } catch { }
                    any = true;
                }
            }
            lock (_lock)
            {
                try { if (_logStream != null) { _logStream.Dispose(); _logStream = null; } } catch { }
            }
            return any ? "隧道已停止" : "隧道未在运行";
        }
    }

    // ============================================================ UI 工具
    public static class UI
    {
        public static readonly Brush Text0 = Brushes.White;
        public static readonly Brush Text1 = Make("#C8CDD3");
        public static readonly Brush Text2 = Make("#8F959E");
        public static readonly Brush Accent = Make("#60CDFF");
        public static readonly Brush AccentHover = Make("#9CD9FF");
        public static readonly Brush Green = Make("#6CCB5F");
        public static readonly Brush Red = Make("#E74856");
        public static readonly Brush Warn = Make("#FFB900");
        public static readonly Brush CardBg = Make("#14FFFFFF");
        public static readonly Brush CardBorder = Make("#14FFFFFF");
        public static readonly Brush InputBg = Make("#0A000000");
        public static readonly Brush InputBorder = Make("#4DFFFFFF");

        public static SolidColorBrush Make(string hex)
        {
            return new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        }

        public static LinearGradientBrush Grad(string c1, string c2)
        {
            var b = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(1, 1),
            };
            b.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(c1), 0));
            b.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(c2), 1));
            return b;
        }

        // Fluent 风格按钮
        public static Button MakeButton(string text, Action onClick,
            bool primary = false, bool danger = false, int minWidth = 74)
        {
            var b = new Button
            {
                Content = text,
                MinWidth = minWidth,
                Height = 32,
                Padding = new Thickness(12, 0, 12, 0),
                FontSize = 13,
                FontWeight = FontWeights.Normal,
                Foreground = Text0,
                Cursor = Cursors.Hand,
                Background = primary ? Make("#1A60CDFF") : (danger ? Make("#1AE74856") : Make("#0FFFFFFF")),
                BorderBrush = primary ? Make("#4D60CDFF") : (danger ? Make("#4DE74856") : Make("#26FFFFFF")),
                BorderThickness = new Thickness(1),
            };
            b.Style = FluentButtonStyle(b.Background, b.BorderBrush);
            b.Click += (s, e) => onClick();
            return b;
        }

        private static Style FluentButtonStyle(Brush bg, Brush border)
        {
            var st = new Style(typeof(Button));
            st.Setters.Add(new Setter(Control.TemplateProperty, new ControlTemplate(typeof(Button))
            {
                VisualTree = BuildButtonVisual(),
            }));
            return st;
        }

        public static FrameworkElementFactory BuildButtonVisual()
        {
            var border = new FrameworkElementFactory(typeof(Border));
            border.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
            border.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            border.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
            border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
            var grid = new FrameworkElementFactory(typeof(Grid));
            var cp = new FrameworkElementFactory(typeof(ContentPresenter));
            cp.SetValue(ContentPresenter.ContentProperty, new TemplateBindingExtension(ContentPresenter.ContentProperty));
            cp.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            cp.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            grid.AppendChild(cp);
            border.AppendChild(grid);
            return border;
        }

        // 圆角卡片
        public static Border MakeCard()
        {
            var b = new Border
            {
                Background = CardBg,
                BorderBrush = CardBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(18, 14, 18, 14),
                SnapsToDevicePixels = true,
            };
            return b;
        }

        // 徽章
        public static Border MakeBadge(string text, string c1, string c2, string fg)
        {
            var b = new Border
            {
                Width = 34,
                Height = 34,
                CornerRadius = new CornerRadius(7),
                Background = Grad(c1, c2),
                Child = new TextBlock
                {
                    Text = text,
                    Foreground = (Brush)new BrushConverter().ConvertFromString(fg),
                    FontSize = 12,
                    FontWeight = FontWeights.Bold,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };
            return b;
        }

        public static Ellipse MakeDot()
        {
            var e = new Ellipse { Width = 9, Height = 9, Fill = Text2, Margin = new Thickness(8, 0, 6, 0) };
            return e;
        }

        // 元信息行
        public static Grid MakeMetaRow(string key, TextBlock val)
        {
            var g = new Grid { Margin = new Thickness(0, 1, 0, 1) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var k = new TextBlock { Text = key, Foreground = Text2, FontSize = 12 };
            val.FontSize = 12;
            val.Foreground = Text1;
            val.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetColumn(k, 0);
            Grid.SetColumn(val, 1);
            g.Children.Add(k);
            g.Children.Add(val);
            return g;
        }

        // 分段选择按钮（SegmentedControl 风格）
        public static List<Button> MakeSegmented(string[] options, Action<int> onSelect, int selected)
        {
            var list = new List<Button>();
            for (int i = 0; i < options.Length; i++) list.Add(null);
            return list;
        }
    }

    // ============================================================ 主窗口
    public partial class MainWindow : Window
    {
        private readonly string _root;
        private readonly string _logDir;
        private readonly string _boreExe;
        private readonly Service _svcPython, _svcCpp, _svcJava;
        private readonly Bore _bore;
        private readonly Dictionary<string, Service> _services = new Dictionary<string, Service>();

        // 控件引用
        private readonly Dictionary<string, Ellipse> _dots = new Dictionary<string, Ellipse>();
        private readonly Dictionary<string, TextBlock> _statusTexts = new Dictionary<string, TextBlock>();
        private readonly Dictionary<string, TextBlock> _pidVals = new Dictionary<string, TextBlock>();
        private readonly Dictionary<string, TextBlock> _upVals = new Dictionary<string, TextBlock>();
        private readonly Dictionary<string, TextBlock> _portVals = new Dictionary<string, TextBlock>();
        private readonly TextBlock _boreAddr = new TextBlock();
        private readonly TextBox _logBox = new TextBox();
        private Button _copyAddrBtn;
        private Button _btnBoreStart, _btnBoreStop;
        private TextBox _portBox;

        private int _segTarget = 0;     // 0=python 1=cpp 2=java
        private int _segRelay = 0;      // 0=bore.pub 1=自建
        private string _logTab = "python";
        private long _logOffset = 0;
        private long _boreOffset = 0;
        private int _logLines = 0;

        private readonly DispatcherTimer _statusTimer = new DispatcherTimer();
        private readonly DispatcherTimer _logTimer = new DispatcherTimer();
        private Border _toast;
        private DispatcherTimer _toastTimer;

        private string _javaExe;

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        public MainWindow()
        {
            _root = FindRoot();
            _logDir = System.IO.Path.Combine(_root, "control-panel", "logs");
            _boreExe = System.IO.Path.Combine(_root, "tools", "bore.exe");
            _javaExe = ResolveJava();

            _svcPython = new Service("python", "Python 服务器",
                ResolvePython(), "\"" + System.IO.Path.Combine(_root, "python", "server.py") + "\" 19001",
                System.IO.Path.Combine(_root, "python"), _logDir, 19001);
            _svcCpp = new Service("cpp", "C++ 服务器",
                System.IO.Path.Combine(_root, "cpp", "server.exe"), "19002",
                System.IO.Path.Combine(_root, "cpp"), _logDir, 19002);
            _svcJava = new Service("java", "Java 服务器",
                _javaExe, "-Dfile.encoding=UTF-8 -cp \"" + System.IO.Path.Combine(_root, "java") + "\" Server 19003",
                System.IO.Path.Combine(_root, "java"), _logDir, 19003);
            _services["python"] = _svcPython;
            _services["cpp"] = _svcCpp;
            _services["java"] = _svcJava;
            _bore = new Bore(_boreExe, _logDir);

            Title = "Wan Chat 控制面板";
            Width = 1280; Height = 860;
            MinWidth = 1024; MinHeight = 700;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.CanResize;
            Background = UI.Make("#1F1F23");
            FontFamily = new FontFamily("Segoe UI, Microsoft YaHei UI");

            var root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(48) });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var titleBar = BuildTitleBar();
            Grid.SetRow(titleBar, 0);
            root.Children.Add(titleBar);
            var content = BuildContent();
            Grid.SetRow(content, 1);
            root.Children.Add(content);

            // Toast 提示（右下角浮层）
            _toast = new Border
            {
                Background = UI.Make("#E52B2B31"),
                BorderBrush = UI.Make("#26FFFFFF"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(16, 10, 16, 10),
                Visibility = Visibility.Collapsed,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 24, 24),
                Child = new TextBlock
                {
                    Foreground = UI.Text0,
                    FontSize = 13,
                    TextWrapping = TextWrapping.Wrap,
                    MaxWidth = 460,
                },
            };
            Grid.SetRow(_toast, 1);
            root.Children.Add(_toast);

            Content = root;
            SourceInitialized += OnSourceInitialized;

            _statusTimer.Interval = TimeSpan.FromMilliseconds(1500);
            _statusTimer.Tick += (s, e) => RefreshStatus();
            _logTimer.Interval = TimeSpan.FromMilliseconds(1200);
            _logTimer.Tick += (s, e) => RefreshLog();
            _statusTimer.Start();
            _logTimer.Start();
            Loaded += (s, e) => { RefreshStatus(); RefreshLog(); };
        }

        private string FindRoot()
        {
            // 本 exe 位于 <root>/control-panel/ControlPanel.exe
            return Directory.GetParent(System.IO.Path.GetDirectoryName(System.Reflection.Assembly.GetExecutingAssembly().Location)).FullName;
        }

        private string ResolveJava()
        {
            var cands = new[]
            {
                System.IO.Path.Combine(_root, "runtime", "jre", "bin", "java.exe"),
                System.IO.Path.Combine(_root, "..", "devkit", "jdk-17.0.20.1+1", "bin", "java.exe"),
                @"D:\神秘的项目\devkit\jdk-17.0.20.1+1\bin\java.exe",
            };
            foreach (var c in cands)
                if (File.Exists(c)) return c;
            return "java";
        }

        private string ResolvePython()
        {
            var bundled = System.IO.Path.Combine(_root, "runtime", "python", "python.exe");
            if (File.Exists(bundled)) return bundled;
            return "python";
        }

        private void OnSourceInitialized(object sender, EventArgs e)
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            int mica = 2, attr = 38;
            DwmSetWindowAttribute(hwnd, attr, ref mica, 4);
            int dark = 1;
            DwmSetWindowAttribute(hwnd, 20, ref dark, 4); // 沉浸式深色
        }

        // ------------------------------------------------ 标题栏
        private Grid BuildTitleBar()
        {
            var bar = new Grid { Background = UI.Make("#19191D"), Height = 48 };
            // 仅标题栏空白区域可拖动窗口
            bar.MouseLeftButtonDown += (s, e) =>
            {
                object o = e.OriginalSource;
                if (!(o is Button) && !(o is TextBox))
                    DragMove();
            };
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
            var icon = new TextBlock
            {
                Text = "\uE768",
                FontFamily = new FontFamily("Segoe MDL2 Assets"),
                FontSize = 16,
                Foreground = UI.Accent,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0),
            };
            var title = new TextBlock
            {
                Text = "Wan Chat 控制面板",
                FontSize = 15,
                FontWeight = FontWeights.SemiBold,
                Foreground = UI.Text0,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var sub = new TextBlock
            {
                Text = "  ·  统一管理 Python / C++ / Java 服务器 与 bore 隧道",
                FontSize = 11.5,
                Foreground = UI.Text2,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(10, 2, 0, 0),
            };
            left.Children.Add(icon);
            left.Children.Add(title);
            left.Children.Add(sub);

            var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            var btnAllStart = UI.MakeButton("全部启动", () => StartAll(), primary: true, minWidth: 84);
            var btnAllStop = UI.MakeButton("全部停止", () => StopAll(), danger: true, minWidth: 84);
            btnAllStart.Margin = new Thickness(0, 0, 8, 0);
            btnAllStop.Margin = new Thickness(0, 0, 12, 0);

            var btnMin = MakeWinButton("\uE921", () => WindowState = WindowState.Minimized);
            var btnClose = MakeWinButton("\uE8BB", () => Close(), close: true);
            right.Children.Add(btnAllStart);
            right.Children.Add(btnAllStop);
            right.Children.Add(btnMin);
            right.Children.Add(btnClose);

            Grid.SetColumn(left, 0);
            Grid.SetColumn(right, 1);
            bar.Children.Add(left);
            bar.Children.Add(right);
            return bar;
        }

        private Button MakeWinButton(string glyph, Action onClick, bool close = false)
        {
            var b = new Button
            {
                Content = glyph,
                FontFamily = new FontFamily("Segoe MDL2 Assets"),
                FontSize = 10,
                Width = 44,
                Height = 48,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Foreground = UI.Text1,
                Cursor = Cursors.Hand,
            };
            b.Style = MakeWinButtonStyle(close);
            b.Click += (s, e) => onClick();
            return b;
        }

        private Style MakeWinButtonStyle(bool close)
        {
            var st = new Style(typeof(Button));
            st.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
            var tpl = new ControlTemplate(typeof(Button))
            {
                VisualTree = BuildWinButtonVisual(),
            };
            st.Setters.Add(new Setter(Control.TemplateProperty, tpl));
            if (close)
            {
                var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
                hover.Setters.Add(new Setter(Control.BackgroundProperty, UI.Red));
                hover.Setters.Add(new Setter(Control.ForegroundProperty, Brushes.White));
                st.Triggers.Add(hover);
            }
            else
            {
                var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
                hover.Setters.Add(new Setter(Control.BackgroundProperty, UI.Make("#1FFFFFFF")));
                st.Triggers.Add(hover);
            }
            return st;
        }

        private FrameworkElementFactory BuildWinButtonVisual()
        {
            var b = new FrameworkElementFactory(typeof(Border));
            b.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
            var cp = new FrameworkElementFactory(typeof(ContentPresenter));
            cp.SetValue(ContentPresenter.ContentProperty, new TemplateBindingExtension(ContentPresenter.ContentProperty));
            cp.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            cp.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            b.AppendChild(cp);
            return b;
        }

        // ------------------------------------------------ 内容区
        private ScrollViewer BuildContent()
        {
            var sv = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(24, 18, 24, 18) };
            var stack = new StackPanel();

            // 服务卡片行
            var row = new Grid { Margin = new Thickness(0, 0, 0, 14) };
            for (int i = 0; i < 3; i++)
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var cardPy = BuildServiceCard("python");
            var cardCpp = BuildServiceCard("cpp");
            var cardJava = BuildServiceCard("java");
            cardPy.Margin = new Thickness(0, 0, 7, 0);
            cardJava.Margin = new Thickness(7, 0, 0, 0);
            Grid.SetColumn(cardPy, 0); Grid.SetColumn(cardCpp, 1); Grid.SetColumn(cardJava, 2);
            row.Children.Add(cardPy);
            row.Children.Add(cardCpp);
            row.Children.Add(cardJava);

            stack.Children.Add(row);
            stack.Children.Add(BuildBoreCard());
            stack.Children.Add(BuildLogCard());

            sv.Content = stack;
            return sv;
        }

        private Border BuildServiceCard(string name)
        {
            var svc = _services[name];
            var card = UI.MakeCard();
            var sp = new StackPanel();

            // 头部
            var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
            Border badge;
            if (name == "python") badge = UI.MakeBadge("Py", "#4B8BBE", "#306998", "#FFD43B");
            else if (name == "cpp") badge = UI.MakeBadge("C++", "#00599C", "#00467F", "#8EC6FF");
            else badge = UI.MakeBadge("Ja", "#E76F00", "#B85D00", "#FFE2C0");
            var t = new TextBlock { Text = svc.Title, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = UI.Text0, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
            var dot = UI.MakeDot();
            var st = new TextBlock { FontSize = 12, Foreground = UI.Text2, VerticalAlignment = VerticalAlignment.Center, MinWidth = 44 };
            head.Children.Add(badge);
            head.Children.Add(t);
            head.Children.Add(dot);
            head.Children.Add(st);
            _dots[name] = dot;
            _statusTexts[name] = st;

            // 元信息
            var meta = new Grid { Margin = new Thickness(0, 0, 0, 12) };
            meta.RowDefinitions.Add(new RowDefinition { Height = new GridLength(22) });
            meta.RowDefinitions.Add(new RowDefinition { Height = new GridLength(22) });
            meta.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            meta.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var portVal = new TextBlock();
            var pidVal = new TextBlock();
            var upVal = new TextBlock();
            var poVal = new TextBlock();
            _portVals[name] = portVal;
            _pidVals[name] = pidVal;
            _upVals[name] = upVal;
            var r1 = UI.MakeMetaRow("监听端口", portVal);
            var r2 = UI.MakeMetaRow("进程 PID", pidVal);
            var r3 = UI.MakeMetaRow("运行时长", upVal);
            var r4 = UI.MakeMetaRow("端口占用", poVal);
            r1.Margin = new Thickness(0, 1, 8, 1);
            r3.Margin = new Thickness(0, 1, 8, 1);
            Grid.SetRow(r1, 0); Grid.SetColumn(r1, 0);
            Grid.SetRow(r2, 0); Grid.SetColumn(r2, 1);
            Grid.SetRow(r3, 1); Grid.SetColumn(r3, 0);
            Grid.SetRow(r4, 1); Grid.SetColumn(r4, 1);
            meta.Children.Add(r1); meta.Children.Add(r2);
            meta.Children.Add(r3); meta.Children.Add(r4);
            sp.Children.Add(head);
            sp.Children.Add(meta);

            // 按钮
            var btns = new StackPanel { Orientation = Orientation.Horizontal };
            var btnStart = UI.MakeButton("启动", () => DoStart(name));
            var btnStop = UI.MakeButton("停止", () => DoStop(name));
            var btnRestart = UI.MakeButton("重启", () => DoRestart(name));
            btnStart.Margin = new Thickness(0, 0, 6, 0);
            btnStop.Margin = new Thickness(0, 0, 6, 0);
            btnRestart.Margin = new Thickness(0);
            btns.Children.Add(btnStart);
            btns.Children.Add(btnStop);
            btns.Children.Add(btnRestart);

            sp.Children.Add(btns);
            card.Child = sp;
            return card;
        }

        private Border BuildBoreCard()
        {
            var card = UI.MakeCard();
            card.Margin = new Thickness(0, 0, 0, 14);
            var sp = new StackPanel();

            var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12) };
            head.Children.Add(UI.MakeBadge("\uE8A7", "#3A8DB0", "#256E8C", "#AEF0FF"));
            var t = new TextBlock { Text = "bore 隧道（NAT 穿透）", FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = UI.Text0, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
            var dot = UI.MakeDot();
            var st = new TextBlock { FontSize = 12, Foreground = UI.Text2, VerticalAlignment = VerticalAlignment.Center, MinWidth = 44 };
            head.Children.Add(t);
            head.Children.Add(dot);
            head.Children.Add(st);
            _dots["bore"] = dot;
            _statusTexts["bore"] = st;

            // 配置行：目标服务 / 中继 / 固定端口
            var cfg = new Grid { Margin = new Thickness(0, 0, 0, 12) };
            for (int i = 0; i < 3; i++)
                cfg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var segTarget = BuildSegmented(new[] { "Python :19001", "C++ :19002", "Java :19003" }, i => _segTarget = i, 0);
            var segRelay = BuildSegmented(new[] { "bore.pub 公共中继", "自建中继 (本地)" }, i => _segRelay = i, 0);

            var portBox = new TextBox
            {
                Height = 30,
                VerticalContentAlignment = VerticalAlignment.Center,
                FontSize = 13,
                Background = UI.InputBg,
                BorderBrush = UI.InputBorder,
                BorderThickness = new Thickness(1),
                Foreground = UI.Text0,
                CaretBrush = UI.Accent,
                Padding = new Thickness(10, 0, 10, 0),
            };
            _portBox = portBox;

            var colTarget = MakeCfgCol("目标服务", segTarget);
            var colRelay = MakeCfgCol("中继", segRelay);
            var colPort = MakeCfgCol("固定端口（可选）", portBox);
            colTarget.Margin = new Thickness(0, 0, 8, 0);
            colRelay.Margin = new Thickness(0, 0, 8, 0);
            Grid.SetColumn(colTarget, 0);
            Grid.SetColumn(colRelay, 1);
            Grid.SetColumn(colPort, 2);
            cfg.Children.Add(colTarget);
            cfg.Children.Add(colRelay);
            cfg.Children.Add(colPort);

            // 公网地址行
            var addrRow = new Border
            {
                Background = UI.Make("#0A000000"),
                BorderBrush = UI.CardBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 8, 12, 8),
                Margin = new Thickness(0, 0, 0, 12),
            };
            var addrGrid = new Grid();
            addrGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            addrGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            addrGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var lbl = new TextBlock { Text = "公网地址", Foreground = UI.Text2, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0) };
            _boreAddr.Text = "—";
            _boreAddr.FontFamily = new FontFamily("Cascadia Mono, Consolas");
            _boreAddr.FontSize = 13;
            _boreAddr.Foreground = UI.Text1;
            _boreAddr.VerticalAlignment = VerticalAlignment.Center;
            _copyAddrBtn = UI.MakeButton("复制", () => CopyAddr(), minWidth: 52);
            Grid.SetColumn(lbl, 0);
            Grid.SetColumn(_boreAddr, 1);
            Grid.SetColumn(_copyAddrBtn, 2);
            addrGrid.Children.Add(lbl);
            addrGrid.Children.Add(_boreAddr);
            addrGrid.Children.Add(_copyAddrBtn);
            addrRow.Child = addrGrid;

            // 按钮
            var btns = new StackPanel { Orientation = Orientation.Horizontal };
            _btnBoreStart = UI.MakeButton("启动隧道", () => BoreStart(), minWidth: 90);
            _btnBoreStop = UI.MakeButton("停止隧道", () => BoreStop(), minWidth: 90);
            _btnBoreStart.Margin = new Thickness(0, 0, 6, 0);
            btns.Children.Add(_btnBoreStart);
            btns.Children.Add(_btnBoreStop);

            sp.Children.Add(head);
            sp.Children.Add(cfg);
            sp.Children.Add(addrRow);
            sp.Children.Add(btns);
            card.Child = sp;
            return card;
        }

        private Grid MakeCfgCol(string label, UIElement ctrl)
        {
            var g = new Grid();
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var l = new TextBlock { Text = label, Foreground = UI.Text2, FontSize = 11, Margin = new Thickness(0, 0, 0, 5) };
            Grid.SetRow(l, 0);
            Grid.SetRow(ctrl, 1);
            g.Children.Add(l);
            g.Children.Add(ctrl);
            return g;
        }

        // 分段选择按钮
        private UIElement BuildSegmented(string[] options, Action<int> onSelect, int selected)
        {
            var host = new Grid { Height = 32 };
            for (int i = 0; i < options.Length; i++)
                host.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            for (int i = 0; i < options.Length; i++)
            {
                int idx = i;
                var b = new Button
                {
                    Content = options[i],
                    FontSize = 12,
                    Height = 30,
                    Cursor = Cursors.Hand,
                    Background = i == selected ? UI.Make("#2660CDFF") : UI.Make("#0FFFFFFF"),
                    Foreground = i == selected ? UI.AccentHover : UI.Text1,
                    BorderBrush = UI.Make("#26FFFFFF"),
                    BorderThickness = new Thickness(1),
                };
                var tpl = new ControlTemplate(typeof(Button))
                {
                    VisualTree = UI.BuildButtonVisual(),
                };
                var style = new Style(typeof(Button));
                style.Setters.Add(new Setter(Control.TemplateProperty, tpl));
                var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
                hover.Setters.Add(new Setter(Control.BackgroundProperty, UI.Make("#1AFFFFFF")));
                style.Triggers.Add(hover);
                b.Style = style;
                b.Click += (s, e) =>
                {
                    onSelect(idx);
                    // 更新同组按钮外观
                    var hostGrid = (Grid)b.Parent;
                    for (int j = 0; j < hostGrid.Children.Count; j++)
                    {
                        var ob = hostGrid.Children[j] as Button;
                        if (ob != null)
                        {
                            ob.Background = j == idx ? UI.Make("#2660CDFF") : UI.Make("#0FFFFFFF");
                            ob.Foreground = j == idx ? UI.AccentHover : UI.Text1;
                        }
                    }
                };
                Grid.SetColumn(b, i);
                host.Children.Add(b);
            }
            return host;
        }

        private Border BuildLogCard()
        {
            var card = UI.MakeCard();
            var sp = new StackPanel();

            var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
            var t = new TextBlock { Text = "实时日志", FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = UI.Text0, VerticalAlignment = VerticalAlignment.Center };
            head.Children.Add(t);

            // 日志 tab
            var tabs = BuildLogTabs();
            tabs.Margin = new Thickness(14, 0, 0, 0);
            head.Children.Add(tabs);

            var btnClear = UI.MakeButton("清空视图", () => ClearLog(), minWidth: 72);
            btnClear.Margin = new Thickness(0, 0, 0, 0);
            var headGrid = new Grid();
            headGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            headGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var clearWrap = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            clearWrap.Children.Add(btnClear);
            Grid.SetColumn(head, 0);
            Grid.SetColumn(clearWrap, 1);
            headGrid.Children.Add(head);
            headGrid.Children.Add(clearWrap);

            _logBox.IsReadOnly = true;
            _logBox.FontFamily = new FontFamily("Cascadia Mono, Consolas, Microsoft YaHei UI");
            _logBox.FontSize = 12;
            _logBox.Background = UI.Make("#0A000000");
            _logBox.BorderBrush = UI.CardBorder;
            _logBox.BorderThickness = new Thickness(1);
            _logBox.Foreground = UI.Make("#CFD6DD");
            _logBox.Height = 250;
            _logBox.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            _logBox.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            _logBox.TextWrapping = TextWrapping.Wrap;
            _logBox.Padding = new Thickness(12, 8, 12, 8);
            _logBox.Text = "暂无日志 —— 启动某个服务后，这里会实时显示服务器输出。";

            sp.Children.Add(headGrid);
            sp.Children.Add(_logBox);
            card.Child = sp;
            return card;
        }

        private FrameworkElement BuildLogTabs()
        {
            var host = new Grid();
            string[] names = { "python", "cpp", "java", "bore" };
            string[] labels = { "Python", "C++", "Java", "隧道" };
            for (int i = 0; i < names.Length; i++)
                host.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            for (int i = 0; i < names.Length; i++)
            {
                int idx = i;
                var b = new Button
                {
                    Content = labels[i],
                    FontSize = 12,
                    Height = 28,
                    MinWidth = 56,
                    Cursor = Cursors.Hand,
                    Margin = new Thickness(0, 0, 4, 0),
                    Background = i == 0 ? UI.Make("#2660CDFF") : Brushes.Transparent,
                    Foreground = i == 0 ? UI.AccentHover : UI.Text1,
                    BorderThickness = new Thickness(0),
                };
                b.Style = MakeTabStyle();
                b.Click += (s, e) =>
                {
                    _logTab = names[idx];
                    _logOffset = 0;
                    _logLines = 0;
                    _logBox.Clear();
                    if (_logTab == "bore") RefreshLog();
                    var hostGrid = (Grid)b.Parent;
                    for (int j = 0; j < hostGrid.Children.Count; j++)
                    {
                        var ob = hostGrid.Children[j] as Button;
                        if (ob != null)
                        {
                            ob.Background = j == idx ? UI.Make("#2660CDFF") : Brushes.Transparent;
                            ob.Foreground = j == idx ? UI.AccentHover : UI.Text1;
                        }
                    }
                };
                Grid.SetColumn(b, i);
                host.Children.Add(b);
            }
            return host;
        }

        private Style MakeTabStyle()
        {
            var st = new Style(typeof(Button));
            var tpl = new ControlTemplate(typeof(Button))
            {
                VisualTree = BuildTabVisual(),
            };
            st.Setters.Add(new Setter(Control.TemplateProperty, tpl));
            var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hover.Setters.Add(new Setter(Control.BackgroundProperty, UI.Make("#14FFFFFF")));
            st.Triggers.Add(hover);
            return st;
        }

        private FrameworkElementFactory BuildTabVisual()
        {
            var b = new FrameworkElementFactory(typeof(Border));
            b.SetValue(Border.CornerRadiusProperty, new CornerRadius(5));
            b.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
            var cp = new FrameworkElementFactory(typeof(ContentPresenter));
            cp.SetValue(ContentPresenter.ContentProperty, new TemplateBindingExtension(ContentPresenter.ContentProperty));
            cp.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            cp.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            b.AppendChild(cp);
            return b;
        }

        // ------------------------------------------------ 动作
        private void DoStart(string name) { ShowToast(_services[name].Start()); RefreshStatus(); }
        private void DoStop(string name) { ShowToast(_services[name].Stop()); RefreshStatus(); }
        private void DoRestart(string name)
        {
            _services[name].Stop();
            Thread.Sleep(500);
            ShowToast(_services[name].Start());
            RefreshStatus();
        }

        private void StartAll()
        {
            foreach (var n in new[] { "python", "cpp", "java" })
                _services[n].Start();
            ShowToast("已请求启动全部服务");
            RefreshStatus();
        }

        private void StopAll()
        {
            foreach (var n in new[] { "java", "cpp", "python" })
                _services[n].Stop();
            _bore.Stop();
            ShowToast("已请求停止全部服务与隧道");
            RefreshStatus();
        }

        private void BoreStart()
        {
            string target = _segTarget == 0 ? "python" : (_segTarget == 1 ? "cpp" : "java");
            string relay = _segRelay == 0 ? "bore.pub" : "self";
            string fixedPort = _portBox != null ? _portBox.Text.Trim() : "";
            var r = _bore.Start(_services[target].Port, relay, fixedPort);
            ShowToast(r.Item2, r.Item1);
            RefreshStatus();
        }

        private void BoreStop()
        {
            var r = _bore.Stop();
            ShowToast(r);
            RefreshStatus();
        }

        private void CopyAddr()
        {
            string addr = _boreAddr.Text;
            if (string.IsNullOrEmpty(addr) || addr == "—" || addr.Contains("建立中"))
            {
                ShowToast("尚无可用公网地址", false);
                return;
            }
            try
            {
                Clipboard.SetText(addr);
                ShowToast("已复制：" + addr);
            }
            catch { ShowToast("复制失败", false); }
        }

        // ------------------------------------------------ 刷新
        private void RefreshStatus()
        {
            foreach (var name in new[] { "python", "cpp", "java" })
            {
                var svc = _services[name];
                bool running = svc.IsRunning();
                SetDot(name, running);
                int? pid = svc.Pid;
                if (_pidVals.ContainsKey(name)) _pidVals[name].Text = pid.HasValue ? pid.Value.ToString() : "—";
                if (_upVals.ContainsKey(name))
                {
                    int s = svc.UptimeSec;
                    _upVals[name].Text = s > 0 ? FmtUptime(s) : "—";
                }
                if (_portVals.ContainsKey(name)) _portVals[name].Text = svc.Port.ToString();
            }
            // bore
            bool br = _bore.IsRunning();
            SetDot("bore", br);
            if (_btnBoreStart != null) { _btnBoreStart.IsEnabled = !br; _btnBoreStop.IsEnabled = br; }
            if (br)
            {
                string a = _bore.PublicAddr;
                if (!string.IsNullOrEmpty(a)) { _boreAddr.Text = a; _boreAddr.Foreground = UI.AccentHover; }
                else { _boreAddr.Text = "隧道建立中…"; _boreAddr.Foreground = UI.Warn; }
            }
            else { _boreAddr.Text = "—"; _boreAddr.Foreground = UI.Text1; }
        }

        private void SetDot(string name, bool running)
        {
            if (!_dots.ContainsKey(name) || !_statusTexts.ContainsKey(name)) return;
            _dots[name].Fill = running ? UI.Green : UI.Text2;
            _statusTexts[name].Text = running ? "运行中" : "已停止";
            _statusTexts[name].Foreground = running ? UI.Green : UI.Text2;
        }

        private static string FmtUptime(int sec)
        {
            int h = sec / 3600, m = (sec % 3600) / 60, s = sec % 60;
            if (h > 0) return h + "时" + m.ToString("00") + "分";
            return m + "分" + s.ToString("00") + "秒";
        }

        private void RefreshLog()
        {
            try
            {
                if (_logTab == "bore")
                {
                    string text = ReadBoreLog();
                    if (!string.IsNullOrEmpty(text)) AppendLog(text);
                }
                else
                {
                    var svc = _services[_logTab];
                    var t = svc.ReadLog(_logOffset, 150);
                    _logOffset = t.Item2;
                    if (!string.IsNullOrEmpty(t.Item1)) AppendLog(t.Item1);
                }
            }
            catch { }
        }

        private string ReadBoreLog()
        {
            string path = _bore.LogPath;
            if (!File.Exists(path)) return "";
            try
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    long total = fs.Length;
                    if (_boreOffset >= total) return "";
                    fs.Seek(_boreOffset, SeekOrigin.Begin);
                    var buf = new byte[total - _boreOffset];
                    int n = fs.Read(buf, 0, buf.Length);
                    _boreOffset = total;
                    try { return Encoding.UTF8.GetString(buf, 0, n); }
                    catch { return Encoding.GetEncoding(936).GetString(buf, 0, n); }
                }
            }
            catch { return ""; }
        }

        private void AppendLog(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            if (_logLines == 0) _logBox.Clear();
            _logBox.AppendText(text.EndsWith("\n") ? text : text + "\n");
            _logLines++;
            if (_logBox.Text.Length > 400000)
            {
                _logBox.Text = _logBox.Text.Substring(_logBox.Text.Length / 2);
                _logLines = 1;
            }
            _logBox.ScrollToEnd();
        }

        private void ClearLog()
        {
            _logOffset = 0;
            _logLines = 0;
            _logBox.Clear();
            if (_logTab == "bore") RefreshLog();
        }

        // ------------------------------------------------ Toast
        private void ShowToast(string msg, bool ok = true)
        {
            if (_toast == null) return;
            var tb = _toast.Child as TextBlock;
            tb.Text = msg;
            _toast.Background = UI.Make(ok ? "#E52B2B31" : "#E578282E");
            _toast.Opacity = 1;
            _toast.Visibility = Visibility.Visible;
            if (_toastTimer == null)
            {
                _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2600) };
                _toastTimer.Tick += (s, e) => { _toastTimer.Stop(); _toast.Visibility = Visibility.Collapsed; };
            }
            _toastTimer.Stop();
            _toastTimer.Start();
        }
    }

    public static class Program
    {
        [STAThread]
        public static void Main()
        {
            try
            {
                var app = new Application();
                app.DispatcherUnhandledException += (s, e) =>
                {
                    LogCrash("Dispatcher", e.Exception);
                    e.Handled = true;
                };
                AppDomain.CurrentDomain.UnhandledException += (s, e) =>
                    LogCrash("AppDomain", e.ExceptionObject as Exception);
                app.ShutdownMode = ShutdownMode.OnMainWindowClose;
                var w = new MainWindow();
                app.Run(w);
            }
            catch (Exception ex)
            {
                LogCrash("Main", ex);
            }
        }

        private static void LogCrash(string where, Exception ex)
        {
            try
            {
                string dir = System.IO.Path.GetDirectoryName(
                    System.Reflection.Assembly.GetExecutingAssembly().Location);
                System.IO.File.AppendAllText(
                    System.IO.Path.Combine(dir, "crash.log"),
                    "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "] " + where + ": " +
                    (ex != null ? ex.ToString() : "null") + Environment.NewLine + Environment.NewLine);
            }
            catch { }
        }
    }
}
