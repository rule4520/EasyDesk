using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Forms = System.Windows.Forms;

namespace EasyDesk;

public partial class MainWindow
{
    private readonly Dictionary<string,ControllerWindow> openViewers=[];
    private void PickComputer(object sender,RoutedEventArgs e)=>Navigate(RemoteMachines,e);
    private void RefreshMachines(object sender,RoutedEventArgs e)=>UpdateMachines();
    private void ArrangeWindows(object sender,RoutedEventArgs e)=>WindowLayout.Arrange(openViewers.Values);
    private void ConnectAll(object sender,RoutedEventArgs e)
    {
        foreach(var item in sessions.Computers.List(null).Where(c=>!c.Self))OpenMachine(item);
        WindowLayout.Arrange(openViewers.Values);
    }
    private void CloseViewers()
    {
        foreach(var viewer in openViewers.Values.ToArray())viewer.Close();
        openViewers.Clear();
    }
    private void UpdateMachines()
    {
        if(quitting||!loggedIn)return;
        MachineList.Children.Clear();
        var pcs=sessions.Computers.List(null);
        RemoteCount.Text="可连接电脑 · "+(pcs.Length-1);
        OpenAll.IsEnabled=pcs.Length>1;
        TileWindows.IsEnabled=openViewers.Count>0;
        foreach(var pc in pcs)
        {
            if(pc.Self){Row(MachineList,Machine.Text+"  ·  本机","账号主机");continue;}
            Row(MachineList,pc.Name,"在线  ·  Windows  ·  "+pc.Id[..6],SmallButton("进入桌面",()=>OpenMachine(pc)));
        }
        if(pcs.Length==1)MachineList.Children.Add(new TextBlock{Text="暂无其他在线电脑。",Style=(Style)FindResource("Hint"),Margin=new Thickness(0,14,0,5)});
        foreach(var p in openViewers.ToArray())
            if(!pcs.Any(c=>c.Id==p.Key))p.Value.Close();
    }
    private void OpenMachine(Computer pc)
    {
        if(!loggedIn||!server.Running||pc.Main||pc.Self)return;
        if(openViewers.TryGetValue(pc.Id,out var existing)){if(existing.WindowState==WindowState.Minimized)existing.WindowState=WindowState.Normal;existing.Activate();return;}
        var viewer=new ControllerWindow(new LocalViewer(sessions.Computers,pc));
        openViewers.Add(pc.Id,viewer);
        TileWindows.IsEnabled=true;
        viewer.Closed+=(_,_)=>{openViewers.Remove(pc.Id);TileWindows.IsEnabled=openViewers.Count>0;};
        viewer.Show();
    }
    private int priorCount;
    private Account? edited;
    private string action = "";
    internal void RefreshAll()
    {
        if (closed || quitting) return;
        UpdateMachines();
        var live = sessions.Online;
        State.Text = server.Running ? "远程已开启" : desired ? "等待网络" : "未开启";
        Dot.Fill = server.Running ? Brushes.MediumSeaGreen : Brushes.SlateGray;
        Toggle.Content = desired || server.Running ? "停止远程" : "开启远程";
        Toggle.Style = (Style)FindResource(desired || server.Running ? "Danger" : "Main");
        Count.Text = "在线设备 · " + live.Length;
        KickAll.IsEnabled = live.Length > 0;
        tray.Text = $"轻连远程 · {State.Text} · 在线 {live.Length}";
        Title = live.Length == 0 ? "轻连远程" : $"轻连远程 · {live.Length} 台设备正在访问";
        if (live.Length > priorCount && tray.Visible)
        {
            var v = live.Last();
            tray.ShowBalloonTip(5000,"有设备连接了你的桌面", $"{v.Name}  ·  {v.Ip}  ·  {Right(v.Control)}", Forms.ToolTipIcon.Info);
        }
        priorCount = live.Length;
        OnlineList.Children.Clear();
        if (live.Length == 0) OnlineList.Children.Add(new TextBlock { Text = "暂无设备连接", Style = (Style)FindResource("Hint") });
        foreach (var v in live)
            Row(OnlineList, v.Device?.Label ?? v.Name, $"{v.Ip}   ·   {Right(v.Control)}   ·   {v.Started:HH:mm} 连接",
                v.Device is { } known ? SmallButton("移除设备",()=>RemoveTrusted(known),true) : SmallButton("断开", () => sessions.EndWhere(s => s == v), true));
        PendingList.Children.Clear();
        foreach(var request in vault.Current.Requests.Where(r=>r.IsPending))
            Row(PendingList,request.Candidate.Name,$"{request.RequestedUtc.ToLocalTime():MM-dd HH:mm}  ·  待批准",
                SmallButton("批准",()=>ReviewRegistration(request,true)),
                SmallButton("拒绝",()=>ReviewRegistration(request,false),true));
        var total=PendingList.Children.Count;
        PendingCard.Visibility=ShowIf(total>0);
        FriendLabel.Text=total>0 ? $"朋友账号 ({total})" : "朋友账号";
        Accounts.Children.Clear();
        foreach (var a in vault.Current.Accounts)
        {
            var edit = SmallButton(a.Owner ? "修改密码" : "编辑", () => Editor("edit", a));
            if (a.Owner) Row(Accounts, a.Name, "主人   ·   可控制", edit);
            else Row(Accounts, a.Name, "朋友   ·   " + Right(a.Control), edit,
                SmallButton("撤销", () => Editor("remove", a), true));
        }
        KnownDevices.Children.Clear();
        foreach(var device in vault.Current.Devices)
        {
            bool active=live.Any(v=>v.Device?.Id==device.Id);
            Row(KnownDevices,device.Label+" · "+(active?"在线":"离线"),
                $"{device.Platform}   ·   {device.User}   ·   {device.LastLogin:MM-dd HH:mm}",
                SmallButton("移除设备",()=>RemoveTrusted(device),true));
        }
        if(KnownDevices.Children.Count==0)KnownDevices.Children.Add(new TextBlock {Text="尚无免密登录设备。",Style=(Style)FindResource("Hint")});
        LogList.Children.Clear();
        foreach (var item in vault.Current.History)
            Row(LogList, item.Name, $"{item.At:yyyy-MM-dd HH:mm:ss}   ·   {item.Address}   ·   {Right(item.Control)}");
        if (LogList.Children.Count == 0) LogList.Children.Add(new TextBlock { Text = "还没有登录记录。", Style = (Style)FindResource("Hint") });
    }

    private void RemoveTrusted(TrustedDevice device)
    {
        if(!loggedIn || MessageBox.Show(this,$"移除「{device.Label}」的登录授权并断开它的连接？","移除设备",
            MessageBoxButton.OKCancel,MessageBoxImage.Question,MessageBoxResult.Cancel)!=MessageBoxResult.OK)return;
        try{sessions.Revoke(device.Id);Note("已移除，下次需要重新登录。");}
        catch(Exception error){Note(error.GetBaseException().Message,true);}
    }

    private static string Right(bool control) => control ? "可控制" : "仅观看";
    private Button SmallButton(string title, Action clicked, bool danger=false)
    {
        var b = new Button { Content = title, Padding = new Thickness(12,6,12,6), Margin = new Thickness(8,0,0,0),
            VerticalAlignment = VerticalAlignment.Center };
        if (danger) b.Style = (Style)FindResource("Danger");
        b.Click += (_,_) => clicked();
        return b;
    }
    private void Row(Panel target, string name, string secondary, params Button[] buttons)
    {
        var panel = new DockPanel { Margin = new Thickness(0,9,0,8) };
        foreach (var b in buttons.Reverse()) { DockPanel.SetDock(b, Dock.Right); panel.Children.Add(b); }
        var lines = new StackPanel();
        lines.Children.Add(new TextBlock { Text = name, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        lines.Children.Add(new TextBlock { Text = secondary, Style = (Style)FindResource("Hint"), Margin = new Thickness(0,3,0,0) });
        panel.Children.Add(lines); target.Children.Add(panel);
    }
    private void DropAll(object sender, RoutedEventArgs e)
    {
        var live=sessions.Online;
        if(live.Any(v=>v.Device!=null)&&MessageBox.Show(this,"全部断开会同时撤销当前在线设备的免密登录。继续吗？",
            "全部断开",MessageBoxButton.OKCancel,MessageBoxImage.Question,MessageBoxResult.Cancel)!=MessageBoxResult.OK)return;
        try{
            foreach(var v in live)if(v.Device!=null)sessions.Revoke(v.Device.Id);
            sessions.EndWhere(s=>live.Contains(s));
        }catch(Exception error){Note(error.GetBaseException().Message,true);}
    }
    private Guid editingRequest;
    private void ReviewRegistration(Registration request,bool approve)
    {
        editingRequest=request.Id;
        Editor(approve ? "approve" : "reject",request.Candidate);
    }
    private void OpenEditor(object sender, RoutedEventArgs e) => Editor("add", null);
    private void Editor(string mode, Account? a)
    {
        action = mode; edited = a; EditError.Text = "";
        VerifyPassword.Clear(); NewPassword.Clear();
        EditTitle.Text = mode switch { "add" => "添加朋友",
            "approve" => "批准注册 · " + a?.Name, "reject" => "拒绝注册 · " + a?.Name,
            "remove" => "撤销账号 · " + a?.Name, _ => a!.Owner ? "修改主人密码" : "编辑朋友账号" };
        EditUser.Text = a?.Name ?? ""; EditUser.IsReadOnly = a != null;
        Control.IsChecked = a?.Control == true;
        UserFields.Visibility = ShowIf(mode is "add" or "edit");
        Control.Visibility = ShowIf((mode is "add" or "edit") && a?.Owner != true);
        NewLabel.Text = a != null ? a.Owner ? "新密码（至少 10 个字符）" : "新密码（留空保持不变）" : "朋友的密码（至少 10 个字符）";
        EditHelp.Text = mode == "remove" ? "这会移除该账号，并断开其全部连接。" :
            a?.Owner == true ? "修改后所有连接会立即断开，其他设备需使用新密码登录。" :
            "允许控制后，对方可以操作文件和软件。请只授权给信任的人。";
        if(mode=="approve")EditHelp.Text="批准后此账号可以观看整个主机桌面。请核实申请人身份后输入主人密码。";
        if(mode=="reject")EditHelp.Text="拒绝后将删除这条注册申请。";
        Submit.Content = mode switch { "approve"=>"批准注册", "reject"=>"拒绝注册", "remove"=>"确认撤销", _=>"保存" };
        Dashboard.IsEnabled = false;
        Overlay.Visibility = Visibility.Visible;
        if (mode == "add") EditUser.Focus(); else if (mode == "edit") NewPassword.Focus(); else VerifyPassword.Focus();
    }
    private void CancelEditor(object sender, RoutedEventArgs e)
    {
        Overlay.Visibility = Visibility.Collapsed; Dashboard.IsEnabled = true;
        NewPassword.Clear(); VerifyPassword.Clear(); EditUser.Clear();
    }
    private async void SaveEditor(object sender, RoutedEventArgs e)
    {
        if (!Overlay.IsEnabled) return;
        Overlay.IsEnabled = false;
        string master = VerifyPassword.Password, name = EditUser.Text, password = NewPassword.Password;
        bool control = Control.IsChecked == true;
        var owner = vault.Current.Owner!;
        try
        {
            if (!await Task.Run(() => owner.Matches(master))) throw new ArgumentException("主人密码不正确。");
            if (quitting) return;
            if(action is "approve" or "reject")
            {
                vault.Review(editingRequest,action=="approve");
                CancelEditor(sender,e); RefreshAll();
                Note(action=="approve" ? "已批准注册，当前权限为仅观看。" : "已拒绝注册申请。");
                return;
            }
            {
                var a = edited;
                if (action == "remove")
                    vault.Update(c => c with { Accounts = c.Accounts.Where(x => x != a).ToArray() });
                else
                {
                    var next = a is { Owner:false } && password == "" ? a with { Control = control }
                        : await Task.Run(() => Account.Create(name, password, a?.Owner == true, control));
                    if (quitting) return;
                    vault.Update(c => c with { Accounts = a is null ? [..c.Accounts, next] :
                        c.Accounts.Select(x => x == a ? next : x).ToArray() });
                }
                if (a != null)
                {
                    sessions.EndWhere(v => a.Owner || v.Name == a.Name);
                }
            }
            CancelEditor(sender,e);
            RefreshAll();
            Note("账号已更新。");
        }
        catch (Exception ex) { EditError.Text = ex.GetBaseException().Message; }
        finally { Overlay.IsEnabled = true; }
    }

    private async void SaveSettings(object sender, RoutedEventArgs e)
    {
        bool lan = AllowLan.IsChecked == true, tail = AllowTail.IsChecked == true;
        bool internet = AllowWan.IsChecked == true;
        if (!lan && !tail && !internet) { Note("请至少保留一种连接方式，也可以直接停止远程。", true); return; }
        if (!int.TryParse(Port.Text, out int port) || port is < 1024 or > 65535)
        { Note("端口范围是 1024 至 65535。", true); return; }
        var old = vault.Current;
        try
        {
            bool changed = lan != old.Lan || tail != old.PrivateNet || internet != old.Internet || port != old.Port;
            if (changed && sessions.Online.Length > 0 && MessageBox.Show(this, "应用网络更改会断开所有在线设备，要继续吗？",
                "保存网络设置", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
            vault.Update(c => c with { Lan = lan, PrivateNet = tail, Internet = internet, Port = port, KeepAwake = Awake.IsChecked == true });
            if (desired && changed) await SetRunning(true);
            if (!desired || server.Running) Note("已保存设置。");
        }
        catch (Exception ex) { Note(ex.GetBaseException().Message, true); }
    }
}
