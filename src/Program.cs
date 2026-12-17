using System.Windows;
using System.Windows.Threading;

namespace EasyDesk;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        using var mutex = new Mutex(true, @"Local\EasyDeskCommunity-App-v1", out var first);
        using var activate = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\EasyDeskCommunity-Restore-v1");
        if (!first) { activate.Set(); return; }
        try
        {
            var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
            var root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"EasyDeskCommunity");
            var path=Path.Combine(root,"AccountsV3");
            bool primary=File.Exists(Path.Combine(path,"https.dat")) || File.Exists(Path.Combine(path,"profile.dat"));
            var preference=new LaunchOptions(WindowOptionFile.DefaultFolder);
            bool CanAutoStart()
            {
                if(!args.Contains("--windows-logon") ||
                    !new StartPreference(Environment.GetFolderPath(Environment.SpecialFolder.Startup),Environment.ProcessPath!).Enabled)
                    return false;
                if(primary)return new Vault(path).Current.ResumeAtLogon;
                using var login=new WindowsLogin(Path.Combine(root,"DevicesV5"),HostIdentity.Id);
                return login.Remembered;
            }
            bool chooseAgain=System.Windows.Input.Keyboard.Modifiers.HasFlag(System.Windows.Input.ModifierKeys.Shift);
            var mode=preference.Choose(chooseAgain,CanAutoStart,out bool autorun);
            if(mode==null){app.Shutdown();return;}
            bool cafe=mode==LaunchMode.Cafe;
            Window window = primary&&!cafe ? new MainWindow(path,autorun) :
                new ControllerWindow(atLogon:autorun,publicOnly:cafe);
            app.MainWindow=window;
            app.ShutdownMode=ShutdownMode.OnMainWindowClose;
            var registration=ThreadPool.RegisterWaitForSingleObject(activate,(_,_)=>window.Dispatcher.BeginInvoke(
                DispatcherPriority.Normal,new Action(()=>{
                    if(window is MainWindow host)host.Restore();
                    else if(window is ControllerWindow client)client.RestoreMain();
                })),null,Timeout.Infinite,false);
            try { app.Run(window); }
            finally { registration.Unregister(null); }
        }
        catch (Exception ex)
        {
            MessageBox.Show("无法启动轻连。请使用配置主机的 Windows 用户登录，并检查本地数据目录。\n\n" +
                ex.GetBaseException().Message, "轻连远程", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
