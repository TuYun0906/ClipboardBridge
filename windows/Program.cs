using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Forms = System.Windows.Forms;

internal sealed class Program : IDisposable
{
    private const string StartupKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string StartupName = "ClipBridge";
    private const int Port = 47832;
    private readonly Application app;
    private readonly string settingsPath;
    private readonly string historyPageSizePath;
    internal int HistoryPageSize { get; private set; }
    private readonly Identity identity;
    private readonly MainWindow window;
    private Forms.NotifyIcon tray;
    private readonly Icon trayIcon;
    private WindowsClipboard clipboard;
    private readonly TaskScheduler encoding = new ConcurrentExclusiveSchedulerPair().ExclusiveScheduler;
    private volatile ISyncConnection connection;
    private readonly TaskCompletionSource<bool> started = new TaskCompletionSource<bool>();
    private IPAddress address;
    private bool disposed;
    private int historyUpdateQueued;
    private volatile int captureVersion;
    private readonly System.Windows.Threading.DispatcherTimer feedbackTimer =
        new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
    private bool exiting;
    internal bool Exiting { get { return exiting; } }
    internal ClipHistory History { get; private set; }
    internal event Action HistoryChanged;
    internal System.Windows.Media.ImageSource WindowIcon
    {
        get { return Imaging.CreateBitmapSourceFromHIcon(trayIcon.Handle, Int32Rect.Empty,
            System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions()); }
    }

    internal bool Automatic { get; private set; }
    internal bool CompressImages { get; private set; }
    internal bool PublicMode { get; private set; }
    internal string RemoteAddress { get; private set; }
    internal string RemoteCode { get; private set; }
    internal bool ClientMode { get; private set; }
    internal bool ShowWindow { get; private set; }
    internal string AddressText { get { return address == null ? "暂无可用地址" : address.ToString(); } }
    internal string Status { get; private set; }
    internal string Feedback { get; private set; }
    internal string Devices { get; private set; }
    internal event Action DevicesChanged;
    private static readonly string DeviceName = Wire.DeviceName(Environment.MachineName);

    private void SetDevices(string names)
    {
        Devices = names;
        if (DevicesChanged != null) DevicesChanged();
    }

    internal void RefreshHistory()
    {
        SetFeedback(connection != null && connection.RefreshHistory()
            ? "已请求刷新在线设备的记录" : "请先连接支持刷新的设备");
    }

    private void SetFeedback(string value)
    {
        if (disposed) return;
        feedbackTimer.Stop();
        Feedback = value;
        window.RefreshStatus();
        if (!String.IsNullOrEmpty(value) && !value.StartsWith("正在", StringComparison.Ordinal)) feedbackTimer.Start();
    }

    [STAThread]
    private static void Main(string[] args)
    {
        // Keep WPF from creating a long-lived D3D9 device. NVIDIA Advanced Optimus
        // treats processes with a DX9 rendering context as blockers for dynamic
        // display-mode switching, even while the app is minimized to the tray.
        // This must run before any Window, Visual, or other WPF rendering object
        // is created.
        RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
        bool first;
        using (var mutex = new Mutex(true, @"Local\ClipBridge.Clipboard", out first))
        {
            if (!first)
            {
                MessageBox.Show("跨设备剪贴板已在运行，可从系统托盘打开。", "跨设备剪贴板");
                return;
            }
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            try
            {
                string directory = Path.Combine(Environment.GetFolderPath(
                    Environment.SpecialFolder.LocalApplicationData), "ClipBridge");
                bool startHidden = args.Contains("--startup");
                using (var program = new Program(app, directory, startHidden))
                {
                    program.Start();
                    if (!startHidden) InheritStartup();
                    app.Run();
                }
            }
            catch (Exception error)
            {
                MessageBox.Show(error.Message, "剪贴板无法启动", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }

    internal Program(Application app, string directory, bool startHidden = false)
    {
        this.app = app;
        settingsPath = Path.Combine(directory, "settings.txt");
        historyPageSizePath = Path.Combine(directory, "history-page-size.txt");
        int size;
        HistoryPageSize = File.Exists(historyPageSizePath) && Int32.TryParse(File.ReadAllText(historyPageSizePath), out size) &&
            size >= 1 && size <= 100 ? size : 50;
        identity = Identity.Open(Path.Combine(directory, "identity.bin"));
        string options = File.Exists(settingsPath) ? File.ReadAllText(settingsPath) : "001";
        string[] lines = options.Replace("\r", "").Split('\n');
        ClientMode = lines.Length >= 4 && lines[1] == "client";
        RemoteAddress = lines.Length >= 4 ? lines[2] : "";
        string encoded = lines.Length >= 4 ? lines[3] : "";
        RemoteCode = encoded == "" ? "" : ReadRemoteCode(encoded);
        Automatic = options.Length > 0 && options[0] == '1';
        PublicMode = options.Length > 1 && options[1] == '1';
        ShowWindow = !startHidden;
        History = new ClipHistory(Path.Combine(directory, "history"), true);
        History.SaveImages = lines[0].Length > 3 && lines[0][3] == '1';
        CompressImages = lines[0].Length > 4 && lines[0][4] == '1';
        using (var stream = typeof(Program).Assembly.GetManifestResourceStream("Clipboard.ico"))
        using (var icon = new Icon(stream, 32, 32)) trayIcon = (Icon)icon.Clone();

        window = new MainWindow(this);
        feedbackTimer.Tick += (s, e) => SetFeedback(null);
    }

    private void Start()
    {
        clipboard = new WindowsClipboard(content => CaptureAutomatic(content), Automatic);
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("显示窗口", null, delegate { SetVisible(true); });
        menu.Items.Add("退出", null, delegate { exiting = true; app.Shutdown(); });
        tray = new Forms.NotifyIcon
        {
            Text = "跨设备剪贴板", Icon = trayIcon, ContextMenuStrip = menu, Visible = true
        };
        tray.MouseClick += (sender, args) => { if (args.Button == Forms.MouseButtons.Left) SetVisible(true); };
        if (ShowWindow) window.Show();
        SetStatus("正在读取历史记录…");
        History.Ready.ContinueWith(task => app.Dispatcher.BeginInvoke(new Action(() =>
        {
            if (disposed) return;
            if (task.IsFaulted)
            {
                System.Diagnostics.Trace.WriteLine(task.Exception.GetBaseException().GetType().Name);
                started.TrySetResult(false);
                SetStatus("无法读取历史记录，请检查文件权限");
                return;
            }
            NetworkChange.NetworkAddressChanged += NetworkChanged;
            try { Listen(false); }
            finally { started.TrySetResult(true); }
        })));
    }

    private static string ReadRemoteCode(string value)
    {
        try
        {
            var bytes = System.Security.Cryptography.ProtectedData.Unprotect(Convert.FromBase64String(value),
                null, System.Security.Cryptography.DataProtectionScope.CurrentUser);
            return System.Text.Encoding.UTF8.GetString(bytes);
        }
        catch (FormatException) { return ""; }
        catch (System.Security.Cryptography.CryptographicException) { return ""; }
    }

    internal void SaveSettings(bool automatic, bool publicMode, bool visible, bool saveImages = false,
        bool clientMode = false, string remoteAddress = "", string remoteCode = "", bool compressImages = false)
    {
        bool changed = PublicMode != publicMode || ClientMode != clientMode ||
            RemoteAddress != remoteAddress || RemoteCode != remoteCode;
        ClientMode = clientMode;
        RemoteAddress = remoteAddress;
        RemoteCode = remoteCode;
        if (Automatic != automatic)
        {
            captureVersion++;
            if (clipboard != null) clipboard.SetEnabled(automatic);
            Automatic = automatic;
        }
        CompressImages = compressImages;
        PublicMode = publicMode;
        History.SaveImages = saveImages;
        SetVisible(visible);
        if (changed && History.Ready.Status == TaskStatus.RanToCompletion) Listen(true);
        try
        {
            string encoded = RemoteCode == "" ? "" : Convert.ToBase64String(
                System.Security.Cryptography.ProtectedData.Protect(System.Text.Encoding.UTF8.GetBytes(RemoteCode),
                    null, System.Security.Cryptography.DataProtectionScope.CurrentUser));
            File.WriteAllText(settingsPath, (Automatic ? "1" : "0") + (PublicMode ? "1" : "0") +
                "1" + (History.SaveImages ? "1" : "0") + (CompressImages ? "1" : "0") + "\n" + (ClientMode ? "client" : "host") +
                "\n" + RemoteAddress + "\n" + encoded);
        }
        catch (IOException) { SetStatus("无法保存设置"); }
        catch (UnauthorizedAccessException) { SetStatus("无法保存设置"); }
        catch (System.Security.Cryptography.CryptographicException) { SetStatus("无法保存连接设置"); }
    }

    internal void SetHistoryPageSize(int size)
    {
        HistoryPageSize = size;
        try { File.WriteAllText(historyPageSizePath, size.ToString(System.Globalization.CultureInfo.InvariantCulture)); }
        catch (IOException) { SetStatus("无法保存每页条数"); }
        catch (UnauthorizedAccessException) { SetStatus("无法保存每页条数"); }
    }

    internal void SetVisible(bool visible)
    {
        ShowWindow = visible;
        if (!visible) { window.Hide(); return; }
        if (!window.IsVisible) window.Show();
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.Activate();
    }

    internal static bool StartWithWindows
    {
        get
        {
            using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(StartupKey))
                return key != null && !String.IsNullOrWhiteSpace(key.GetValue(StartupName) as string);
        }
    }

    private static string StartupCommand
    {
        get { return "\"" + System.Reflection.Assembly.GetExecutingAssembly().Location + "\" --startup"; }
    }

    private static void InheritStartup()
    {
        try
        {
            using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(StartupKey, true))
            {
                if (key == null) return;
                string previous = key.GetValue(StartupName) as string;
                if (!String.IsNullOrWhiteSpace(previous) &&
                    !String.Equals(previous, StartupCommand, StringComparison.OrdinalIgnoreCase))
                    key.SetValue(StartupName, StartupCommand, Microsoft.Win32.RegistryValueKind.String);
            }
        }
        catch (Exception error)
        {
            if (!(error is IOException) && !(error is UnauthorizedAccessException) &&
                !(error is System.Security.SecurityException)) throw;
            MessageBox.Show(error.Message, "无法继承开机自启设置", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    internal static void SaveStartup(bool enabled)
    {
        using (var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(StartupKey))
        {
            if (enabled) key.SetValue(StartupName, StartupCommand, Microsoft.Win32.RegistryValueKind.String);
            else key.DeleteValue(StartupName, false);
        }
    }

    internal void DeleteHistory(string key)
    {
        Task.Factory.StartNew(() => Record(ClipHistory.Tombstone(key), true),
            CancellationToken.None, TaskCreationOptions.None, encoding);
    }

    private int copyRequest;

    internal async void CopyHistory(ClipHistory.Entry entry)
    {
        int request = ++copyRequest;
        uint before = WindowsClipboard.GetClipboardSequenceNumber();
        try
        {
            DataObject data = entry.Kind == Wire.Text ? WindowsClipboard.InternalText(entry.Text) :
                await Task.Run(() => WindowsClipboard.ToClipboardData(ClipHistory.Read(entry.Path)));
            if (disposed || request != copyRequest) return;
            if (WindowsClipboard.GetClipboardSequenceNumber() != before)
            {
                SetFeedback("剪贴板已有新内容，请重新复制");
                return;
            }
            Clipboard.SetDataObject(data, false);
            SetFeedback("已复制");
        }
        catch (Exception error)
        {
            if (request == copyRequest) SetFeedback("复制失败：" + error.Message);
        }
    }

    internal Task<bool> EditHistory(string key, string text)
    {
        return Task.Factory.StartNew(() =>
        {
            Frame[] changes = History.Edit(key, WindowsClipboard.ToFrame(text));
            ISyncConnection target = connection;
            PublishHistory(changes, target == null ? (Action<Frame>)null : target.Publish);
            return changes.Length != 0;
        }, CancellationToken.None, TaskCreationOptions.None, encoding);
    }

    private void Record(Frame frame, bool local, Action<Frame> relay = null)
    {
        try
        {
            ISyncConnection target = connection;
            PublishHistory(History.Apply(frame, local), local && target != null ? target.Publish : relay);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private void PublishHistory(Frame[] changes, Action<Frame> publish)
    {
        if (publish != null)
            foreach (Frame change in changes) publish(change);
        if (changes.Length == 0 || Interlocked.Exchange(ref historyUpdateQueued, 1) != 0) return;
        app.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() =>
        {
            Interlocked.Exchange(ref historyUpdateQueued, 0);
            if (!disposed && HistoryChanged != null) HistoryChanged();
        }));
    }

    internal bool CopyPairingCode()
    {
        try
        {
            Clipboard.SetDataObject(WindowsClipboard.InternalText(identity.PairingCode), false);
            return true;
        }
        catch (ExternalException) { MessageBox.Show("剪贴板正忙，请稍后重试。", "剪贴板"); return false; }
    }

    internal void Send(object content) { SendMany(new[] { content }, false); }

    internal void SendMany(object[] contents, bool images)
    {
        if (contents.Length == 0) return;
        int remaining = contents.Length, delivered = 0;
        SetFeedback(images ? "正在发送图片…" : "正在发送文字…");
        foreach (object content in contents)
            QueueContent(content, success => app.Dispatcher.BeginInvoke(new Action(() =>
            {
                if (success) delivered++;
                if (--remaining != 0) return;
                SetFeedback(!images ? (delivered == 1 ? "发送文字成功" : "文字发送失败") :
                    delivered == contents.Length ? "已发送 " + delivered + " 张图片" :
                    "已发送 " + delivered + " 张图片，" + (contents.Length - delivered) + " 张失败");
            })));
    }

    internal Task CaptureAutomatic(object content)
    {
        // Local history is replayed to peers. Manual-only mode must not capture it either.
        return Automatic ? QueueContent(content) : Task.CompletedTask;
    }

    private Task QueueContent(object content, Action<bool> complete = null)
    {
        int version = captureVersion;
        bool starting = !started.Task.IsCompleted;
        ISyncConnection target = connection;
        bool compress = CompressImages;
        return Task.Factory.StartNew(delegate
        {
            try
            {
                if (complete == null && version != captureVersion) return;
                Frame frame = WindowsClipboard.ToFrame(content, compress).WithSource(DeviceName);
                // Preserve a copy made while the history index is loading. Only the encoding queue waits.
                if (starting && started.Task.Result) target = connection;
                if (complete == null && version != captureVersion) return;
                if (target != null)
                {
                    if (frame.Kind == Wire.Image && History.SaveImages)
                        frame = new Frame(frame.Kind, frame.Id, frame.Data, true).WithSource(frame.Source);
                    frame.Completion = complete;
                    target.Submit(frame);
                }
                else if (complete != null) complete(false);
                Record(frame, true);
            }
            catch (Exception error)
            {
                if (complete != null) complete(false);
                else app.Dispatcher.BeginInvoke(new Action(() => SetFeedback("发送失败：" + error.Message)));
            }
        }, CancellationToken.None, TaskCreationOptions.None, encoding);
    }

    private void Receive(Frame frame, Action<Frame> relay)
    {
        if (frame.Kind >= Wire.HistoryText)
        {
            if (frame.Kind == Wire.HistoryText || frame.Kind == Wire.HistoryImage)
                frame = new Frame(frame.Kind == Wire.HistoryText ? Wire.Text : Wire.Image, frame.Id, frame.Data).WithSource(frame.Source);
            Record(frame, false, relay);
            return;
        }
        DataObject value;
        try { value = WindowsClipboard.ToClipboardData(frame); }
        catch (Exception error) { throw new IOException("Invalid clipboard payload", error); }
        for (int attempt = 0; attempt < 6; attempt++)
        {
            try
            {
                app.Dispatcher.Invoke(new Action(() =>
                {
                    frame.CheckDeadline();
                    Clipboard.SetDataObject(value, false);
                }));
                if (frame.Kind == Wire.Text) Record(frame, false, relay);
                else if (frame.SaveImage) Record(frame, false, relay == null ? (Action<Frame>)null : change =>
                {
                    if (change.Kind == Wire.Delete) relay(change);
                });
                return;
            }
            catch (ExternalException) { Thread.Sleep(45); }
            catch (InvalidOperationException error) { throw new IOException("Clipboard unavailable", error); }
            catch (TaskCanceledException error) { throw new IOException("Clipboard unavailable", error); }
        }
        throw new IOException("Clipboard is busy");
    }

    private void Listen(bool force)
    {
        IPAddress selected = SelectAddress(PublicMode);
        if (!force && (ClientMode || Equals(selected, address)) && connection != null) return;
        if (connection != null) connection.Dispose();
        connection = null;
        SetDevices("");
        if (ClientMode)
        {
            Uri endpoint;
            byte[] credentials;
            if (!SyncClient.TryEndpoint(RemoteAddress, out endpoint) || !SyncClient.TryPairing(RemoteCode, out credentials))
            {
                SetStatus("请在设置中填写 Android 地址和配对码");
                return;
            }
            SyncClient client = null;
            client = new SyncClient(endpoint, credentials, Receive, connected =>
                app.Dispatcher.BeginInvoke(new Action(delegate
                {
                    if (connection == client) SetStatus(connected ? "已连接到 Android 主机" : "正在连接 Android 主机…");
                })), History.Replay, History.ImageInventory);
            connection = client;
            client.ConfigureDevices(DeviceName, names => app.Dispatcher.BeginInvoke(new Action(() =>
            {
                if (connection == client && !disposed) SetDevices(names);
            })));
            SetStatus("正在连接 Android 主机…");
            client.Start();
            return;
        }
        address = selected;
        if (address == null && PublicMode)
        {
            SetStatus("等待 Tailscale 网络");
            return;
        }
        SyncServer next = null;
        try
        {
            next = new SyncServer(address ?? IPAddress.Loopback, Port, identity, Receive, connected =>
                app.Dispatcher.BeginInvoke(new Action(delegate
                {
                    if (connection == next) SetStatus(connected ? "已连接" : "等待手机连接");
                })), History.Replay, includeLoopback: !PublicMode, inventory: History.ImageInventory);
            connection = next;
            next.ConfigureDevices(DeviceName, names => app.Dispatcher.BeginInvoke(new Action(() =>
            {
                if (connection == next && !disposed) SetDevices(names);
            })));
            next.Start();
            SetStatus("等待手机连接");
        }
        catch (SocketException)
        {
            if (next != null) next.Dispose();
            connection = null;
            SetStatus("无法监听同步端口");
        }
    }

    private static IPAddress SelectAddress(bool publicMode)
    {
        var candidates = new List<Tuple<IPAddress, int>>();
        foreach (NetworkInterface adapter in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (adapter.OperationalStatus != OperationalStatus.Up ||
                adapter.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
            bool tailscale = (adapter.Name + " " + adapter.Description)
                .IndexOf("tailscale", StringComparison.OrdinalIgnoreCase) >= 0;
            if (tailscale != publicMode) continue;
            IPInterfaceProperties properties = adapter.GetIPProperties();
            int rank = properties.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork &&
                       !Equals(g.Address, IPAddress.Any)) ? 3 : 0;
            if (adapter.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ||
                adapter.NetworkInterfaceType == NetworkInterfaceType.Ethernet) rank++;
            foreach (UnicastIPAddressInformation item in properties.UnicastAddresses)
            {
                IPAddress ip = item.Address;
                if (ip.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(ip)) continue;
                byte[] bytes = ip.GetAddressBytes();
                if (bytes[0] == 169 && bytes[1] == 254) continue;
                candidates.Add(Tuple.Create(ip, rank));
            }
        }
        return candidates.OrderByDescending(value => value.Item2).Select(value => value.Item1).FirstOrDefault();
    }

    private void NetworkChanged(object sender, EventArgs args)
    {
        app.Dispatcher.BeginInvoke(new Action(delegate { if (!disposed) Listen(false); }));
    }

    private void SetStatus(string value)
    {
        Status = value;
        window.RefreshStatus();
    }

    public void Dispose()
    {
        disposed = true;
        started.TrySetResult(false);
        feedbackTimer.Stop();
        NetworkChange.NetworkAddressChanged -= NetworkChanged;
        if (connection != null) connection.Dispose();
        if (clipboard != null) clipboard.Dispose();
        if (tray != null)
        {
            tray.Visible = false;
            tray.ContextMenuStrip.Dispose();
            tray.Dispose();
        }
        trayIcon.Dispose();
        identity.Dispose();
    }
}
