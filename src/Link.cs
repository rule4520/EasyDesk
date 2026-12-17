using System.Diagnostics;
using System.Net.Http;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;
using Microsoft.Web.WebView2.Core;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Web.WebView2.Wpf;

namespace EasyDesk;

internal sealed record LinkRequest(int Id, string Op, string Body = "{}", string Token = "", string Channel = "",
    string Url = "", string Pin = "", string Info = "");
internal sealed record LinkReply(int Status, string Data = "", string Frame = "");
internal static class LinkCodec
{
    public static string Pin(X509Certificate2 cert) => Convert.ToBase64String(SHA256.HashData(cert.PublicKey.ExportSubjectPublicKeyInfo()))
        .TrimEnd('=').Replace('+','-').Replace('/','_');
    public static bool ValidProof(string s) => s is { Length: 194 } && Regex.IsMatch(s, @"\A[0-9a-f]{64}/[0-9a-f]{64}/[0-9a-f]{64}\z");
    public static bool ValidChannel(string s) => s is { Length: 16 } && Regex.IsMatch(s, @"\A[0-9a-f]{16}\z");
    public static bool ValidRequest(LinkRequest r)
    {
        int max=r.Op=="report"?14*1024*1024:32768;
        return (r.Op is "ping" or "login" or "signup" or "challenge" or "resume" or "forget" or "temporaryStart" or "temporaryPoll" or "approvals" or "approve" or "reject" or "frame" or "input" or "displays" or "logout" or "devices" or "share" or "work" or "report" or "remote") &&
            r.Token is { Length: <= 64 } && r.Body!=null && r.Body.Length<=max && Encoding.UTF8.GetByteCount(r.Body)<=max;
    }
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web){ MaxDepth = 8 };
}

internal sealed class DeviceBridge : IDisposable
{
    private const string Root = "https://appassets.androidplatform.net/";
    private readonly Server? host;
    private readonly Action<string>? update;
    private readonly Sessions? sessions;
    private readonly CancellationTokenSource life = new();
    private CoreWebView2Controller? hidden;
    private CoreWebView2? web;
    private HttpClient? http;
    private string active = "";
    internal IRemoteViewer? Viewing {get;init;}
    private ViewerWindows? children;
    internal ViewerWindows Children=>children??=new ViewerWindows(packet=>{
        if(web!=null&&!life.IsCancellationRequested)web.PostWebMessageAsJson(JsonSerializer.Serialize(packet,LinkCodec.Json));
    });
    internal Window? ClientOwner {get;init;}
    internal bool PublicOnly {get;init;}
    private bool temporaryWindow;
    internal bool ViewerControl {get;init;}=true;
    internal bool IsTemporaryViewer {get;init;}
    private bool publicControl;
    private readonly System.Windows.Threading.DispatcherTimer heartbeat=new(){Interval=TimeSpan.FromSeconds(10)};
    private SharedScreen? sharing;
    internal string LoginFolder { get; init; }=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"EasyDeskCommunity","DevicesV5");
    internal string LoginHost { get; init; }=HostIdentity.Id;
    internal StartPreference Startup { get; init; }=new StartPreference(Environment.GetFolderPath(Environment.SpecialFolder.Startup),Environment.ProcessPath!);
    internal Func<IDesktop> ScreenFactory {get;init;}=()=>new WindowsDesktop();
    private WindowsLogin? identity;
    private WindowsLogin Identity=>identity??=new WindowsLogin(LoginFolder,LoginHost);
    private readonly System.Windows.Threading.DispatcherTimer watch=new(){Interval=TimeSpan.FromSeconds(2)};
    private long lastPoll;
    private void StopSharing()
    {
        watch.Stop();
        sharing?.Dispose();
        sharing=null;
        if(ClientOwner!=null&&Viewing==null)ClientOwner.Title="轻连远程";
    }

    private readonly Dictionary<string,byte[]> assets = [];
    private readonly SemaphoreSlim signing = new(2);
    private readonly SemaphoreSlim inbound = new(24);
    internal string DataFolder {get;init;} = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "EasyDeskCommunity", "Browser5");
    public DeviceBridge(Server? server = null, Sessions? visitors = null, Action<string>? changed = null)
    {
        host=server;update=changed;sessions=visitors;
        heartbeat.Tick+=(_,_)=>{
            try{if(web!=null&&!life.IsCancellationRequested)web.PostWebMessageAsJson("{\"type\":\"heartbeat\"}");}catch(COMException){}
        };
        watch.Tick+=(_,_)=>{
            if(Environment.TickCount64-lastPoll>14000)StopSharing();
            else sharing?.Sweep();
        };
        foreach (var area in new[]{"web","linked"})
        {
            var assembly=typeof(DeviceBridge).Assembly;
            var prefix="EasyDesk."+area+".";
            foreach (var item in assembly.GetManifestResourceNames().Where(s=>s.StartsWith(prefix,StringComparison.Ordinal)))
            {
                using var src=assembly.GetManifestResourceStream(item)!;
                using var dst=new MemoryStream();src.CopyTo(dst);
                assets[item[prefix.Length..]]=dst.ToArray();
            }
        }
        assets["index.html"]=Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(assets["index.html"]).Replace(
            "<script defer src=\"/client.js\"></script>",
            "<link rel=\"stylesheet\" href=\"/link.css\"><script defer src=\"/peerjs.min.js\"></script><script defer src=\"/rtc.js\"></script><script defer src=\"/link.js\"></script><script defer src=\"/client.js\"></script>"));
    }

    public async Task LaunchHost(IntPtr handle)
    {
        var env=await CoreWebView2Environment.CreateAsync(null,DataFolder);
        if (life.IsCancellationRequested) return;
        var controller=await env.CreateCoreWebView2ControllerAsync(handle);
        if(life.IsCancellationRequested){controller.Close();return;}
        hidden=controller;
        hidden.IsVisible=false;
        Configure(controller.CoreWebView2);
    }

    public async Task LaunchClient(WebView2 view)
    {
        var env=await CoreWebView2Environment.CreateAsync(null,DataFolder);
        if (life.IsCancellationRequested) return;
        await view.EnsureCoreWebView2Async(env);
        if (!life.IsCancellationRequested) Configure(view.CoreWebView2);
    }

    internal void Configure(CoreWebView2 browser)
    {
        web=browser;
        if(host==null&&Viewing==null)heartbeat.Start();
        string url=Root+(host==null?"index.html":"host.html");
        web.Settings.AreDevToolsEnabled=false;
        web.Settings.IsStatusBarEnabled=false;
        web.Settings.AreDefaultContextMenusEnabled=false;
        web.Settings.AreHostObjectsAllowed=false;
        web.Settings.AreBrowserAcceleratorKeysEnabled=false;
        web.Settings.IsPasswordAutosaveEnabled=false;
        web.Settings.IsGeneralAutofillEnabled=false;
        web.Settings.IsZoomControlEnabled=false;
        web.NewWindowRequested+=(_,e)=> e.Handled=true;
        web.PermissionRequested+=(_,e)=> e.State=CoreWebView2PermissionState.Deny;
        web.NavigationStarting+=(_,e)=> { if(e.Uri!=url)e.Cancel=true; };
        web.AddWebResourceRequestedFilter(Root+"*",CoreWebView2WebResourceContext.All);
        web.WebResourceRequested+=(_,e)=>
        {
            string file=new Uri(e.Request.Uri).AbsolutePath.TrimStart('/');
            if(!assets.TryGetValue(file,out var bytes))
            {
                e.Response=browser.Environment.CreateWebResourceResponse(null,404,"Not Found","");return;
            }
            string mime=Path.GetExtension(file) switch {
                ".css"=>"text/css", ".js"=>"text/javascript", ".svg"=>"image/svg+xml", _=>"text/html"};
            e.Response=browser.Environment.CreateWebResourceResponse(new MemoryStream(bytes),200,"OK",
                "Content-Type: "+mime+"; charset=utf-8\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\nContent-Security-Policy: default-src 'self'; script-src 'self'; connect-src 'self' https://0.peerjs.com wss://0.peerjs.com; img-src 'self' blob:; style-src 'self' 'unsafe-inline'; frame-src 'none'; form-action 'none'; base-uri 'none'");
        };
        web.WebMessageReceived+=async (_,e)=>
        {
            if(e.Source!=url || life.IsCancellationRequested)return;
            int id=0;
            try
            {
                string packet=e.TryGetWebMessageAsString();
                if(packet.Length>15*1024*1024)return;
                var msg=JsonSerializer.Deserialize<LinkRequest>(packet,LinkCodec.Json);
                if(msg==null)return;
                id=msg.Id;
                if(host!=null)
                {
                    if(msg.Op=="register"){Reply(id,new {pin=host.HostPin});return;}
                    if(msg.Op=="state")
                    {
                        update?.Invoke(msg.Info switch {
                            "ready"=>"异地直连已就绪", "wait"=>"正在连接异地服务", "busy"=>"设备编号已在线，稍后重试",
                            _=>"异地服务暂不可用，正在重试" });return;
                    }
                    if(msg.Op=="gone" && LinkCodec.ValidChannel(msg.Channel))
                    {
                        if(sessions!.Online.Any(v=>v.Ip=="直连/"+msg.Channel))
                            sessions.EndWhere(v=>v.Ip=="直连/"+msg.Channel);
                        return;
                    }
                    if(msg.Op=="prove")
                    {
                        if(!signing.Wait(0)){Reply(id,new {error=true});return;}
                        try{Reply(id,await Task.Run(()=>host.Prove(msg.Info)));} finally{signing.Release();}
                        return;
                    }
                    if(!inbound.Wait(0)){Reply(id,new LinkReply(429));return;}
                    try { Reply(id,await Task.Run(()=>host.Remote(msg,life.Token))); }
                    finally { inbound.Release(); }
                }
                else
                {
                    if(msg.Op=="environment")
                    {
                        Reply(id,new {name=Environment.MachineName,target=Viewing?.Target,publicOnly=PublicOnly,viewerControl=ViewerControl,temporaryViewer=IsTemporaryViewer});return;
                    }
                    if(Viewing!=null)
                    {
                        if(msg.Op=="closeViewer"){if(ClientOwner is { } owner)_=owner.Dispatcher.InvokeAsync(owner.Close);return;}
                        if(msg.Op=="view"){
                            if(msg.Info=="input"&&!ViewerControl){Reply(id,new LinkReply(403));return;}
                            var selected=Viewing;
                            Reply(id,await selected.Request(msg.Info,msg.Body,life.Token));
                        }
                        return;
                    }
                    if(msg.Op=="cafeState"&&PublicOnly){
                        temporaryWindow=msg.Info is "view" or "control";
                        publicControl=msg.Info=="control";
                        if(ClientOwner!=null)ClientOwner.Title=temporaryWindow?"轻连远程 · 网吧授权中":"轻连远程 · 网吧电脑";
                        if(!temporaryWindow){await Task.Yield();children?.Close();}
                        Reply(id,new {ok=true});return;
                    }
                    if(PublicOnly&&msg.Op=="savedDevice"){Reply(id,new{saved=false});return;}
                    if(PublicOnly&&msg.Op is not ("identity" or "discover" or "ping" or "temporaryStart" or "temporaryPoll" or "displays" or "frame" or "input" or "remote" or "logout" or "devices" or "viewerReply" or "openViewer" or "tile" or "viewerSet"))
                    {Reply(id,new LinkReply(403));return;}
                    if(msg.Op=="viewerSet")
                    {
                        var ids=JsonSerializer.Deserialize<string[]>(msg.Body,LinkCodec.Json);
                        await Task.Yield();
                        if(ids!=null)children?.Restrict(ids.ToHashSet(StringComparer.Ordinal));
                        return;
                    }
                    if(msg.Op=="viewerReply"){children?.Deliver(msg.Info,msg.Body);return;}
                    if(msg.Op=="openViewer")
                    {
                        var target=JsonSerializer.Deserialize<Computer>(msg.Body,LinkCodec.Json);
                        await Task.Yield();
                        bool allowed=PublicOnly?temporaryWindow:Identity.VerifiedOwner;
                        Reply(id,new {opened=allowed && !life.IsCancellationRequested && target!=null && Children.Open(target,!PublicOnly||publicControl,PublicOnly)});
                        return;
                    }
                    if(msg.Op=="tile"){Children.Arrange();Reply(id,new {ok=true});return;}
                    if(msg.Op=="savedDevice")
                    {
                        Reply(id,new {saved=Identity.Remembered,device=Identity.Remembered?Identity.Id:""});return;
                    }
                    if(msg.Op=="newDevice"){Reply(id,Identity.Prepare());return;}
                    if(msg.Op=="deviceProof"){Reply(id,Identity.Prove(msg.Info));return;}
                    if(msg.Op=="acceptLogin")
                    {
                        var grant=JsonSerializer.Deserialize<DeviceGrant>(msg.Body,LinkCodec.Json);
                        bool ok=grant!=null&&Identity.Accept(grant);
                        Reply(id,new {saved=ok,owner=ok&&Identity.VerifiedOwner,paused=Identity.Paused,autostart=Startup.Enabled});
                        return;
                    }
                    if(msg.Op=="forgetDevice")
                    {
                        StopSharing();Identity.Forget();
                        await Task.Yield();children?.Close();
                        if(Startup.Enabled)Startup.Set(false);
                        Reply(id,new{cleared=true});return;
                    }
                    if(msg.Op=="startup")
                    {
                        if(!Identity.VerifiedOwner){Reply(id,new{error=true});return;}
                        Startup.Set(msg.Info=="on");
                        Reply(id,new{autostart=Startup.Enabled});return;
                    }
                    if(msg.Op=="publish")
                    {
                        if(life.IsCancellationRequested||!Identity.VerifiedOwner||!Identity.Remembered||
                            (Identity.Paused&&msg.Info!="resume"))
                        {Reply(id,new {enabled=false});return;}
                        if(Identity.Paused)Identity.SetPaused(false);
                        sharing??=new SharedScreen(ScreenFactory());
                        if(ClientOwner!=null)ClientOwner.Title="轻连远程 · 本机可被同账号设备控制";
                        lastPoll=Environment.TickCount64;
                        watch.Start();
                        Reply(id,new {enabled=true,name=Environment.MachineName});return;
                    }
                    if(msg.Op=="unpublish")
                    {
                        StopSharing();
                        if(msg.Info=="pause")Identity.SetPaused(true);
                        if(msg.Info=="end"){Identity.ClearAccess();await Task.Yield();children?.Close();}
                        Reply(id,new {enabled=false});return;
                    }
                    if(msg.Op=="monitor"){lastPoll=Environment.TickCount64;Reply(id,new {enabled=sharing!=null});return;}
                    if(msg.Op=="serve")
                    {
                        var source=sharing;
                        if(source==null){Reply(id,new LinkReply(410));return;}
                        var job=JsonSerializer.Deserialize<DesktopJob>(msg.Body,LinkCodec.Json);
                        if(job==null){Reply(id,new LinkReply(400));return;}
                        Reply(id,await Task.Run(()=>source.Execute(job)));return;
                    }
                    if(msg.Op=="identity"){Reply(id,new {pin=LoginHost});return;}
                    if(msg.Op=="discover"){Reply(id,new {url=await LocalDiscovery.Find(LoginHost,life.Token)});return;}
                    if(msg.Pin!=LoginHost){Reply(id,new LinkReply(403));return;}
                    Reply(id,await Direct(msg));
                }
            }
            catch(Exception){Reply(id,new LinkReply(599));}
        };
        web.Navigate(url);
    }
    private void Reply(int id,object value)
    {
        if(life.IsCancellationRequested||web==null)return;
        try{web.PostWebMessageAsJson(JsonSerializer.Serialize(new {id,value},LinkCodec.Json));}catch(COMException){}
    }

    private async Task<LinkReply> Direct(LinkRequest msg)
    {
        if(!LinkCodec.ValidRequest(msg)||!Uri.TryCreate(msg.Url,UriKind.Absolute,out var dst)||
            dst.Scheme!="https"||!IPAddress.TryParse(dst.Host,out var ip)||!Route.IsPrivate(ip)||dst.Port<1024||
            msg.Url!=$"https://{ip}:{dst.Port}"||msg.Pin.Length!=43)return new(400);
        if(http==null||active!=msg.Url+msg.Pin)
        {
            http?.Dispose();
            var handler=new HttpClientHandler{UseProxy=false,AllowAutoRedirect=false,UseCookies=false,
                ServerCertificateCustomValidationCallback=(_,cert,_,_)=>cert!=null&&LinkCodec.Pin(cert)==msg.Pin};
            http=new HttpClient(handler){BaseAddress=dst,Timeout=TimeSpan.FromSeconds(12),MaxResponseContentBufferSize=12*1024*1024};
            active=msg.Url+msg.Pin;
        }
        using var req=new HttpRequestMessage(HttpMethod.Post,"/api/"+msg.Op);
        req.Headers.Add("Origin",msg.Url);
        if(msg.Token.Length>0)req.Headers.Add("Authorization","Bearer "+msg.Token);
        req.Content=new StringContent(msg.Body,Encoding.UTF8,"application/json");
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(life.Token);
        if(msg.Op=="ping")timeout.CancelAfter(1800);
        using var res=await http.SendAsync(req,timeout.Token);
        return new((int)res.StatusCode,Convert.ToBase64String(await res.Content.ReadAsByteArrayAsync(timeout.Token)),
            res.Headers.TryGetValues("X-Frame",out var lines)?lines.First():"");
    }
    public void Dispose()
    {
        if(life.IsCancellationRequested)return;
        StopSharing();
        heartbeat.Stop();children?.Close();
        identity?.Dispose();
        if(Viewing!=null)_=Viewing.Request("leave","{}",CancellationToken.None);
        life.Cancel();http?.Dispose();hidden?.Close();web=null;
    }
}

internal sealed class ControllerWindow : Window
{
    private WindowActions? actions;
    internal void RestoreMain()=>actions?.Restore();
    public ControllerWindow(IRemoteViewer? viewer=null,bool atLogon=false,bool publicOnly=false,bool viewerControl=true,bool temporaryViewer=false)
    {
        Title="轻连远程";Width=1070;Height=720;MinWidth=455;MinHeight=520;
        WindowStartupLocation=WindowStartupLocation.CenterScreen;
        var content=new WebView2();
        if(viewer!=null)
        {
            Title="轻连 · "+viewer.Target.Name;
            MinHeight=260;MinWidth=355;
            Deactivated+=(_,_)=>{
                if(content.CoreWebView2!=null)_=content.CoreWebView2.ExecuteScriptAsync("window.dispatchEvent(new Event('blur'))");
            };
        }
        var client=new DeviceBridge(){Viewing=viewer,ClientOwner=this,PublicOnly=publicOnly,ViewerControl=viewerControl,IsTemporaryViewer=temporaryViewer};
        if(publicOnly)Title="轻连远程 · 网吧电脑";
        if(temporaryViewer)Title="网吧临时访问 · "+viewer!.Target.Name;
        Content=content;
        if(viewer==null&&atLogon&&!publicOnly&&client.Startup.Enabled){
            ShowActivated=false;
            Loaded+=(_,_)=>Dispatcher.BeginInvoke(new Action(()=>WindowState=WindowState.Minimized));
        }
        if(viewer==null)
        {
            bool finished=false,leaving=false;
            Loaded+=(_,_)=>actions=new WindowActions(this,publicOnly);
            Closing+=async (_,e)=>{
                if(finished)return;
                e.Cancel=true;
                if(leaving||actions==null||!actions.ShouldExit())return;
                leaving=true;
                await Task.Yield();
                try{
                    var view=content.CoreWebView2;
                    if(view!=null){
                        await view.ExecuteScriptAsync("window.leavingApp?.()").WaitAsync(TimeSpan.FromMilliseconds(650));
                        for(int i=0;i<20;i++){
                            await Task.Delay(75);
                            if(await view.ExecuteScriptAsync("window.leftApp===true").WaitAsync(TimeSpan.FromMilliseconds(350))=="true")break;
                        }
                    }
                }catch(Exception){}
                finished=true;Close();
            };
        }
        Closed+=(_,_)=>{actions?.Dispose();client.Dispose();content.Dispose();};
        Loaded+=async (_,_)=>{
            try{await client.LaunchClient(content);}
            catch(Exception ex){MessageBox.Show(this,"无法打开系统 WebView2 组件。"+ex.GetBaseException().Message,"轻连");Close();}
        };
    }
}
public partial class MainWindow
{
    private DeviceBridge? link;
    private async void ConnectInternet()
    {
        link?.Dispose();link=null;
        WanState.Text=!server.Running?"等待开启远程":"同一网络连接已就绪";
        WanState.Visibility=Visibility.Visible;
        if(!vault.Current.Internet||!server.Running)return;
        WanState.Text="正在连接异地服务";
        var bridge=link=new DeviceBridge(server,sessions,t=>WanState.Text=t);
        try{await bridge.LaunchHost(new WindowInteropHelper(this).Handle);}
        catch(Exception ex){if(link==bridge) WanState.Text="异地连接启动失败。"+ex.GetBaseException().Message;}
    }
}
