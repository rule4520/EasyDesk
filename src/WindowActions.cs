using System.Windows;
using Forms=System.Windows.Forms;

namespace EasyDesk;

internal sealed class WindowOptionFile(string directory,string filename)
{
    private readonly string path=Path.Combine(directory,filename);
    internal static string DefaultFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"EasyDeskCommunity","WindowOptions");
    public string Read()
    {
        try{return File.ReadAllText(path);}
        catch(Exception ex) when(ex is UnauthorizedAccessException or IOException){return "";}
    }
    public void Save(string value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string tmp=path+".new";
        File.WriteAllText(tmp,value);
        File.Move(tmp,path,true);
    }
}

internal sealed class CloseOptions(string directory,bool cafe)
{
    private readonly WindowOptionFile file=new(directory,cafe?"close-public.txt":"close-personal.txt");
    public CloseChoice Read()=>file.Read() switch {"tray"=>CloseChoice.Tray,"exit"=>CloseChoice.Exit,_=>CloseChoice.Ask};
    public void Save(CloseChoice choice)=>file.Save(choice switch{CloseChoice.Tray=>"tray",CloseChoice.Exit=>"exit",_=>"ask"});
}

internal enum LaunchMode { Ask, Cafe, Personal }

internal sealed class LaunchOptions(string directory)
{
    // Device mode is independent of login keys and the two close-button preferences.
    private readonly WindowOptionFile file=new(directory,"launch-mode.txt");
    public LaunchMode Read()=>file.Read() switch {"cafe"=>LaunchMode.Cafe,"personal"=>LaunchMode.Personal,_=>LaunchMode.Ask};
    public void Save(LaunchMode mode)=>file.Save(mode switch{LaunchMode.Cafe=>"cafe",LaunchMode.Personal=>"personal",_=>"ask"});

    public LaunchMode? Choose(bool forcePrompt,Func<bool> canAutoStart,out bool autoStart)
    {
        autoStart=false;
        var current=Read();
        if(!forcePrompt)
        {
            // Never load a private login when a public computer is remembered.
            if(current==LaunchMode.Cafe)return current;
            autoStart=canAutoStart();
            if(autoStart||current==LaunchMode.Personal)return LaunchMode.Personal;
        }
        var dialog=new ChoiceWindow();
        if(dialog.ShowDialog()!=true)return null;
        var selected=dialog.PickedFirst?LaunchMode.Cafe:LaunchMode.Personal;
        var next=dialog.Remember.IsChecked==true?selected:LaunchMode.Ask;
        if(next!=current)
        {
            try{Save(next);}
            catch(Exception e) when(e is UnauthorizedAccessException or IOException)
            {
                MessageBox.Show("本次会按所选环境启动。保存失败，下次仍会使用原来的设置。","轻连远程",MessageBoxButton.OK,MessageBoxImage.Warning);
            }
        }
        return selected;
    }
}

// Only the main application window owns a tray icon. Closing a viewer ends that viewer.
internal sealed class WindowActions : IDisposable
{
    private readonly Window window;
    private readonly bool cafe;
    private readonly CloseOptions options;
    private readonly Forms.NotifyIcon tray;
    private readonly List<(Window Window,WindowState State)> folded=[];
    private bool exiting,prompting,disposed;
    public bool Exiting=>exiting;
    public WindowActions(Window owner,bool publicMode,Forms.NotifyIcon? icon=null,Func<Task>? stop=null,string? optionsFolder=null)
    {
        window=owner;cafe=publicMode;
        optionsFolder??=WindowOptionFile.DefaultFolder;
        options=new CloseOptions(optionsFolder,cafe);
        var launch=new LaunchOptions(optionsFolder);
        tray=icon??new Forms.NotifyIcon();
        if(tray.Icon==null){
            using var stream=typeof(WindowActions).Assembly.GetManifestResourceStream("EasyDesk.app.ico")!;
            using var ico=new System.Drawing.Icon(stream,32,32);
            tray.Icon=(System.Drawing.Icon)ico.Clone();
        }
        tray.Text=cafe?"轻连远程 · 网吧电脑":"轻连远程 · 安全电脑";
        var menu=tray.ContextMenuStrip=new Forms.ContextMenuStrip();
        menu.Items.Add("打开轻连远程",null,(_,_)=>Restore());
        menu.Items.Add("收起到托盘",null,(_,_)=>Fold());
        if(stop!=null)menu.Items.Add("立即停止远程",null,async (_,_)=>await stop());
        menu.Items.Add("下次启动重新选择环境",null,(_,_)=>{
            try{
                launch.Save(LaunchMode.Ask);
                Notify("已清除启动选择。请从托盘退出轻连，下次手动打开时即可重新选择环境。");
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){
                MessageBox.Show("无法保存设置。请按住 Shift 重新打开轻连以选择环境。","轻连远程");
            }
        });
        menu.Items.Add("关闭时恢复每次询问",null,(_,_)=>{
            if(Save(CloseChoice.Ask))Notify("已恢复每次询问。下次点 × 时可以重新选择。");
        });
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(cafe?"结束授权并退出轻连":"退出轻连",null,(_,_)=>{
            exiting=true;
            window.Dispatcher.BeginInvoke(new Action(window.Close));
        });
        tray.DoubleClick+=(_,_)=>Restore();
        tray.Visible=true;
        if(Application.Current!=null)Application.Current.SessionEnding+=SessionEnding;
    }
    private void SessionEnding(object sender,SessionEndingCancelEventArgs e)=>exiting=true;
    private bool Save(CloseChoice value)
    {
        try{options.Save(value);return true;}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){
            MessageBox.Show("这次选择仍然生效，但无法保存偏好。","轻连远程");return false;
        }
    }
    public bool ShouldExit()
    {
        if(exiting||disposed)return true;
        if(prompting)return false;
        var action=options.Read();
        if(action==CloseChoice.Ask)
        {
            prompting=true;
            try{
                var dialog=new ChoiceWindow(true,cafe){Owner=window};
                if(dialog.ShowDialog()!=true)return false;
                action=dialog.PickedFirst?CloseChoice.Tray:CloseChoice.Exit;
                if(dialog.Remember.IsChecked==true)Save(action);
            }
            finally{prompting=false;}
        }
        if(action==CloseChoice.Tray){
            window.Dispatcher.BeginInvoke(new Action(Fold));
            return false;
        }
        exiting=true;
        return true;
    }
    public void Fold()
    {
        if(exiting||disposed)return;
        foreach(var w in Application.Current.Windows.OfType<Window>().Where(w=>w!=window&&w.IsVisible&&w is ControllerWindow).ToArray())
        {
            folded.Add((w,w.WindowState));w.Hide();
        }
        window.Hide();
        Notify(cafe?"已收起，网吧授权仍有效。离开前请右键托盘图标退出，或用手机撤销。":"轻连已收起，双击托盘图标可恢复，右键可更改关闭方式。");
    }
    public void Restore()
    {
        if(disposed||exiting)return;
        window.Show();
        if(window.WindowState==WindowState.Minimized)window.WindowState=WindowState.Normal;
        foreach(var (w,state) in folded.ToArray())
        {
            if(!Application.Current.Windows.OfType<Window>().Contains(w))continue;
            w.Show();w.WindowState=state;
        }
        folded.Clear();window.Activate();
    }
    private void Notify(string message)=>tray.ShowBalloonTip(3500,"轻连远程",message,Forms.ToolTipIcon.Info);
    public void Dispose()
    {
        if(disposed)return;
        disposed=true;
        if(Application.Current!=null)Application.Current.SessionEnding-=SessionEnding;
        tray.Visible=false;tray.ContextMenuStrip?.Dispose();tray.Dispose();
        folded.Clear();
    }
}
