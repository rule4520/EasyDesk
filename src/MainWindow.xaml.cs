using System.ComponentModel;
using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace EasyDesk;

public partial class MainWindow : Window
{
    private readonly Vault vault;
    private readonly Sessions sessions;
    private readonly Server server;
    private readonly DispatcherTimer clock = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly Forms.NotifyIcon tray = new();
    private bool busy, quitting, closed, desired, awake;
    private WindowActions? actions;
    private int ticks;
    private readonly StartPreference startup;
    private readonly bool preview;
    private bool loggedIn;
    private readonly Queue<DateTime> attempts = new();
    private static Visibility ShowIf(bool b) => b ? Visibility.Visible : Visibility.Collapsed;

    internal MainWindow(string path, bool hidden, bool previewOnly = false, IDesktop? testDesktop = null)
    {
        preview=previewOnly;
        vault = new Vault(path);
        startup = new StartPreference(previewOnly ? Path.Combine(path, "test-startup") :
            Environment.GetFolderPath(Environment.SpecialFolder.Startup), Environment.ProcessPath!);
        var desktop = testDesktop ?? new WindowsDesktop();
        sessions = new Sessions(vault, desktop);
        server = new Server(vault, sessions, desktop, path);
        InitializeComponent();
        Machine.Text = Environment.MachineName;
        using var data = typeof(MainWindow).Assembly.GetManifestResourceStream("EasyDesk.app.ico")!;
        using var icon = new System.Drawing.Icon(data,64,64);
        Logo.Source = FirstLogo.Source = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty,
            BitmapSizeOptions.FromWidthAndHeight(64, 64));
        tray.Icon = (System.Drawing.Icon)icon.Clone();
        Setup();
        if (previewOnly) return;
        sessions.Changed += () => Dispatcher.BeginInvoke(new Action(RefreshAll));
        sessions.Computers.Updated += () => Dispatcher.BeginInvoke(new Action(UpdateMachines));
        SourceInitialized += (_,_) => SetWindowDisplayAffinity(new WindowInteropHelper(this).Handle, 0x11);
        Loaded += async (_,_) =>
        {
            actions=new WindowActions(this,false,tray,()=>SetHost(false));
            if (CanResumeOwner)
            {
                if (vault.Current.ResumeAtLogon && startup.Enabled && !vault.Current.RememberOwner)
                    vault.Update(c=>c with { RememberOwner=true });
                await EnterDashboard(hidden&&startup.Enabled);
            }
            else FirstUser.Focus();
        };
        Closing += OnClosing;
        clock.Tick += Tick;
    }

    internal bool CanResumeOwner => vault.Current.Owner!=null &&
        (vault.Current.RememberOwner || (vault.Current.ResumeAtLogon && startup.Enabled));

    internal void Setup()
    {
        var cfg = vault.Current;
        Welcome.Visibility = ShowIf(!loggedIn);
        Dashboard.Visibility = ShowIf(loggedIn);
        if (!loggedIn) { RegistrationMode(false); return; }
        AllowLan.IsChecked = cfg.Lan; AllowTail.IsChecked = cfg.PrivateNet;
        AllowWan.IsChecked = cfg.Internet;
        AllowTail.Visibility = ShowIf(cfg.PrivateNet);
        Awake.IsChecked = cfg.KeepAwake;
        Port.Text = cfg.Port.ToString();
        OwnerName.Text = cfg.Owner?.Name;
        UpdateStartup();
        RefreshAll();
        BindRoutes();
    }
    private async Task EnterDashboard(bool fromWindows)
    {
        if(quitting||loggedIn||vault.Current.Owner==null)return;
        loggedIn=true;
        FirstPassword.Clear();FirstUser.Clear();FirstError.Text="";
        Setup();
        Navigate(Home,new RoutedEventArgs());
        if(preview)return;
        clock.Start();
        if(!vault.Current.HostPaused)await SetRunning(true);
        else Note("已记住登录，本机远程已暂停。");
        if (fromWindows && server.Running && !quitting)
        {
            Hide();
            tray.ShowBalloonTip(3500,"轻连远程已启动","此电脑可通过已授权账号连接。双击托盘图标打开主机窗口。",Forms.ToolTipIcon.Info);
        }
    }

    private async void OnClosing(object? sender, CancelEventArgs e)
    {
        if (closed) return;
        e.Cancel = true;
        if (quitting) return;
        if(actions!=null&&!actions.ShouldExit())return;
        quitting = true;
        CloseViewers();
        link?.Dispose();
        clock.Stop();
        await Task.Yield();
        while (busy) await Task.Delay(80);
        actions?.Dispose();
        Power(false);
        try { await server.Stop(); }
        finally { closed = true; Close(); }
    }

    internal void Restore()
    {
        if (quitting) return;
        if(actions!=null){actions.Restore();return;}
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }
    private void MinimizeToTray(object sender, RoutedEventArgs e)=>actions?.Fold();

    private async void Tick(object? sender, EventArgs e)
    {
        sessions.Sweep();
        Power(server.Running && vault.Current.KeepAwake &&
            Forms.SystemInformation.PowerStatus.PowerLineStatus == Forms.PowerLineStatus.Online);
        if (++ticks % 10 != 0 || busy || !desired || quitting) return;
        try
        {
            if (!server.Running || !Route.List(vault.Current).SequenceEqual(server.Routes)) await SetRunning(true);
        }
        catch (NetworkInformationException) { Note("网络状态暂时不可用，稍后自动重试。", true); }
    }
    [DllImport("kernel32.dll")] private static extern uint SetThreadExecutionState(uint flags);
    [DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(IntPtr window, uint affinity);
    private void Power(bool on)
    {
        if (on != awake && SetThreadExecutionState(on ? 0x80000001 : 0x80000000) != 0) awake = on;
    }

    private bool registering;
    private void SwitchRegistration(object sender,RoutedEventArgs e)
    {
        RegistrationMode(!registering);
        FirstUser.Focus();
    }
    private void RegistrationMode(bool enabled)
    {
        registering=enabled;
        bool first=vault.Current.Owner is null;
        FirstError.Text=""; FirstPassword.Clear(); FirstConfirm.Clear();
        ConfirmPanel.Visibility=ShowIf(enabled);
        FirstTitle.Text=enabled ? (first ? "注册主人账号" : "申请朋友账号") : "账号登录";
        FirstHint.Text=enabled
            ? (first ? "此账号将管理本机。请设置 10 至 128 个字符的独立密码。" :
                "请使用至少 10 个字符的独立密码。主人批准后，可在其他设备登录，默认仅观看。")
            : (first ? "首次使用，请在这台电脑上注册主人账号。" :
                "此处仅供主人登录。登录后会记住账号，并允许同一主人账号的设备远程控制本机。");
        LoginButton.Content=enabled ? (first ? "创建主人账号" : "提交申请") : "登录";
        RegisterButton.Content=enabled ? "返回登录" : "注册账号";
    }

    private async void LoginOwner(object sender, RoutedEventArgs e)
    {
        if(loggedIn || !Welcome.IsEnabled || quitting)return;
        string name = FirstUser.Text.Trim(), password = FirstPassword.Password;
        if (name.Length==0 || password.Length==0){FirstError.Text="请输入账号和密码。";return;}
        if(registering && password!=FirstConfirm.Password){FirstError.Text="两次输入的密码不一致。";return;}
        if(!registering && vault.Current.Owner is null){FirstError.Text="请先点击下方的注册账号。";return;}
        while(attempts.TryPeek(out var t) && t<DateTime.UtcNow.AddMinutes(-1))attempts.Dequeue();
        if(attempts.Count>=8){FirstError.Text="尝试次数较多，请稍后再试。";return;}
        attempts.Enqueue(DateTime.UtcNow);
        Welcome.IsEnabled=false;
        LoginButton.Content=registering ? "提交中…" : "登录中…";
        try
        {
            var owner=vault.Current.Owner;
            if(registering)
            {
                if(owner==null)await Task.Run(()=>vault.RegisterOwner(name,password));
                else await Task.Run(()=>vault.Submit(Account.Create(name,password,false,false)));
                RegistrationMode(false);
                FirstError.Text=owner==null ? "主人账号已创建，请输入密码登录。" :
                    "申请已提交。请联系主人核实账号，已有账号不会被覆盖。";
                FirstPassword.Focus();
                return;
            }
            if(owner==null || !await Task.Run(()=>owner.Matches(password)) ||
                !owner.Name.Equals(name,StringComparison.OrdinalIgnoreCase))
            {
                FirstError.Text="账号或密码不正确。";FirstPassword.Clear();return;
            }
            attempts.Clear();
            vault.Update(c=>c with { RememberOwner=true,HostPaused=false });
            await EnterDashboard(false);
        }
        catch(Exception ex){FirstError.Text=ex.GetBaseException().Message;}
        finally{
            LoginButton.Content=registering ? (vault.Current.Owner is null ? "创建主人账号" : "提交申请") : "登录";
            Welcome.IsEnabled=true;
        }
    }

    private async void SignOut(object sender,RoutedEventArgs e)
    {
        if(busy || quitting || !loggedIn)return;
        if (vault.Current.ResumeAtLogon || startup.Enabled)
        {
            if(MessageBox.Show(this,"退出登录将停止远程连接并关闭开机启动。继续吗？","退出登录",MessageBoxButton.OKCancel)!=MessageBoxResult.OK)return;
            try{SetStartup(false);}catch(Exception err){ Note(err.GetBaseException().Message,true);return; }
        }
        try{vault.Update(c=>c with { RememberOwner=false,HostPaused=false,ResumeAtLogon=false });}
        catch(Exception err){Note(err.GetBaseException().Message,true);return;}
        clock.Stop();
        await SetRunning(false);
        loggedIn=false; Setup();Title="轻连远程";
        FirstUser.Focus();
    }

    private void UpdateStartup()
    {
        bool on = startup.Enabled && vault.Current.ResumeAtLogon;
        AutoStart.Content = on ? "已开启  ✓" : "开启";
        AutoStart.ToolTip = on ? "点击关闭开机启动" : "点击开启开机启动";
        AutoStart.Style = on ? (Style)FindResource("Main") : (Style)FindResource(typeof(Button));
    }
    private void SetStartup(bool value)
    {
        if(value)
        {
            startup.Set(true);
            try { vault.Update(c=>c with { ResumeAtLogon=true }); }
            catch { startup.Set(false);throw; }
        }
        else
        {
            vault.Update(c=>c with { ResumeAtLogon=false });
            startup.Set(false);
        }
    }
    private void ToggleStartup(object sender,RoutedEventArgs e)
    {
        if(!loggedIn || quitting)return;
        try
        {
            bool enable = !(startup.Enabled && vault.Current.ResumeAtLogon);
            SetStartup(enable);
            Note(enable ? (vault.Current.HostPaused ? "已开启开机启动。当前远程已暂停，请点击「开启远程」恢复可连接状态。" : "已开启。登录 Windows 后将自动启动并恢复远程连接。") : "已关闭开机启动。");
        }
        catch (Exception err){Note("无法修改开机启动。"+err.GetBaseException().Message,true);}
        finally {UpdateStartup();}
    }
    private void Note(string text, bool warning=false)
    {
        Alert.Text = text;
        Alert.Foreground = warning ? Brushes.Firebrick : (Brush)FindResource("Blue");
    }
    private void Navigate(object sender, RoutedEventArgs e)
    {
        var nav = (Button)sender;
        var list = new[] { Home, RemoteMachines, Friends, Connections, Prefs };
        var pages = new[] { HomePage, MachinePage, FriendPage, LogPage, SettingsPage };
        for (int i=0; i<list.Length; i++)
        {
            list[i].Tag = list[i] == nav ? "on" : null;
            pages[i].Visibility = ShowIf(list[i] == nav);
        }
        PageTitle.Text = ((TextBlock)((StackPanel)nav.Content).Children[1]).Text;
        Note("");
        RefreshAll();
    }

    private async void ToggleServer(object sender, RoutedEventArgs e) => await SetHost(!desired && !server.Running);
    private async Task SetHost(bool enabled)
    {
        if(busy || quitting || !loggedIn)return;
        try{vault.Update(c=>c with {HostPaused=!enabled});}
        catch(Exception err){if(!enabled)await SetRunning(false);Note(err.GetBaseException().Message,true);return;}
        await SetRunning(enabled);
    }
    private async Task SetRunning(bool enabled)
    {
        if (busy || quitting || !loggedIn) return;
        desired = enabled;
        busy = true;
        Toggle.IsEnabled = SavePrefs.IsEnabled = false;
        State.Text = enabled ? "正在开启" : "正在停止";
        Note("");
        try
        {
            CloseViewers();
            link?.Dispose(); link = null;
            if (server.Running) await server.Stop();
            if (enabled)
            {
                var routes = Route.List(vault.Current);
                if (routes.Length == 0) { Note("等待网络连接，有可用地址后将重试。", true); return; }
                await Task.Run(() => server.Start(routes, HostIdentity.Id));
            }
            else { Power(false); Note("远程连接已停止。"); }
        }
        catch (Exception ex)
        {
            desired = enabled && (ex is IOException or NetworkInformationException or System.Net.Sockets.SocketException);
            Note((desired ? "网络暂未就绪，将自动重试。" : "请检查网络或更换端口。") + ex.GetBaseException().Message, true);
            if (!IsVisible) Restore();
        }
        finally
        {
            busy = false;
            Toggle.IsEnabled = SavePrefs.IsEnabled = true;
            RefreshAll();
            BindRoutes();
            if (!quitting) ConnectInternet();
        }
    }

    internal void BindRoutes()
    {
        RouteTip.Text = !server.Running ? "远程已停止。" :
            server.Routes.Any(r => !IPAddress.IsLoopback(r.Address))
            ? "同一网络下自动查找并连接本机。" : "当前只允许异地连接。";
    }
    internal Server Host => server;
    internal Sessions Visitors => sessions;
    private void Explain(object sender, RoutedEventArgs e)
    {
        MessageBox.Show(this,"电脑登录后保持轻连运行，手机或其他电脑打开同一版轻连，登录同一账号即可连接。\n\n应用优先在同一网络寻找主机。允许异地连接时，PeerJS 公共服务用于交换设备连接信息，必要时可能中继加密数据。请在出门前确认异地连接已就绪。\n\n朋友可在登录页申请注册。请在「朋友账号」核实申请人并批准，或为其建立独立账号。","如何连接");
    }
}
