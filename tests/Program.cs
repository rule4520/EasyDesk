using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using EasyDesk;
using D = System.Drawing;

internal sealed class TestDesktop : IDesktop
{
    public bool Available { get; set; } = true;
    public int CursorX = 100;
    public int Calls;
    public List<string> Commands = new();
    public List<Command> Events = new();
    public Display[] Displays() => [new(0,1280,720,true), new(1,720,1280,false)];
    public D.Bitmap Capture(int screen,int maximum)
    {
        if (!Available) throw new InvalidOperationException();
        var image = new D.Bitmap(screen==0?1280:720, screen==0?720:1280, D.Imaging.PixelFormat.Format32bppRgb);
        using var g = D.Graphics.FromImage(image);
        using var b = new D.Drawing2D.LinearGradientBrush(new D.Rectangle(0,0,image.Width,image.Height),
            D.Color.FromArgb(63,110,236), D.Color.FromArgb(123,213,222), 55f);
        g.FillRectangle(b,0,0,image.Width,image.Height);
        using var font = new D.Font("Microsoft YaHei UI",34,D.FontStyle.Bold);
        g.DrawString("轻连 · 测试桌面",font,D.Brushes.White,100,140);
        g.FillEllipse(D.Brushes.Gold,CursorX,260,32,32);
        return image;
    }
    public bool Apply(InputState state,Command[] items)
    {
        Calls++;
        lock(Commands)
        foreach (var item in items)
        {
            Events.Add(item with {Text = null});
            Commands.Add(item.Kind + (item.Kind=="text" ? ":"+item.Text : ""));
            if (item.Kind == "down") CursorX = (int)(item.X*1230);
        }
        return Available;
    }
    public void Release(InputState state){}
}

internal static partial class Program
{
    static readonly string PathRoot = Path.Combine(Environment.CurrentDirectory, ".test-" + Guid.NewGuid().ToString("N"));
    static int checks;
    static void Check(bool ok, string title)
    {
        if (!ok) throw new Exception("FAIL " + title);
        Console.WriteLine("PASS " + title);
        checks++;
    }
    static void Render(MainWindow view, string name)
    {
        var root = (FrameworkElement)view.Content;
        root.Measure(new Size(928,632));root.Arrange(new Rect(0,0,928,632));root.UpdateLayout();
        var image = new RenderTargetBitmap(928,632,96,96,PixelFormats.Pbgra32);
        image.Render(root);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(image));
        using var file = File.Create(Path.Combine(PathRoot,name+".png"));png.Save(file);
    }
    static void RenderChoice(ChoiceWindow win,string fileName)
    {
        var panel=(System.Windows.FrameworkElement)win.Content;
        panel.Measure(new System.Windows.Size(540,double.PositiveInfinity));
        int h=(int)Math.Ceiling(panel.DesiredSize.Height);
        panel.Arrange(new System.Windows.Rect(0,0,540,h));panel.UpdateLayout();
        var draw=new DrawingVisual();
        using(var dc=draw.RenderOpen()){
            dc.DrawRectangle(win.Background,null,new Rect(0,0,540,h));
            dc.DrawRectangle(new VisualBrush(panel),null,new Rect(32,27,476,h-51));
        }
        var image=new RenderTargetBitmap(540,h,96,96,PixelFormats.Pbgra32);image.Render(draw);
        var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(image));
        using var file=File.Create(Path.Combine(PathRoot,fileName+".png"));png.Save(file);
    }
    static int Port()
    {
        using var listener = new TcpListener(IPAddress.Loopback,0);listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
    static void PumpUntil(Func<bool> check)
    {
        DateTime timeout = DateTime.UtcNow.AddSeconds(6);
        while (!check() && DateTime.UtcNow < timeout)
        {
            Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.Background, new Action(() => {}));
            Thread.Sleep(20);
        }
        if (!check()) throw new Exception("UI event timed out");
    }
    static void Click(Button button)=>button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    [STAThread]
    static void Main(string[] args)
    {
        Console.InputEncoding=Console.OutputEncoding=new UTF8Encoding(false);
        Directory.CreateDirectory(PathRoot);
        Console.WriteLine("TEST_DIR="+PathRoot);
        var initial = new Vault(PathRoot);
        Check(initial.Current.Owner is null,"no default account");
        var app = new Application();
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        if(args.Contains("--window-actions")){CheckWindowActions();return;}
        if(args.Contains("--windows-lab")){
            MultiLab(args[Array.IndexOf(args,"--windows-lab")+1],args.Contains("--cafe"));return;
        }
        var signupPath=Path.Combine(PathRoot,"signup");
        var first = new MainWindow(signupPath,false,true,new TestDesktop());
        Render(first,"welcome");
        var entry=new ChoiceWindow();
        var closeCafe=new ChoiceWindow(true,true);
        var closePersonal=new ChoiceWindow(true,false);
        RenderChoice(entry,"mode");RenderChoice(closeCafe,"closing");RenderChoice(closePersonal,"closePrivate");
        var publicPref=new CloseOptions(PathRoot,true);var personalPref=new CloseOptions(PathRoot,false);
        Check(publicPref.Read()==CloseChoice.Ask&&personalPref.Read()==CloseChoice.Ask,"close preference defaults to asking");
        publicPref.Save(CloseChoice.Exit);personalPref.Save(CloseChoice.Tray);
        Check(new CloseOptions(PathRoot,true).Read()==CloseChoice.Exit&&new CloseOptions(PathRoot,false).Read()==CloseChoice.Tray,"remember exit vs tray separately by computer mode");
        publicPref.Save(CloseChoice.Ask);Check(publicPref.Read()==CloseChoice.Ask,"reset to choose on next close");
        var secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(14));
        Click(first.RegisterButton);
        Check(first.ConfirmPanel.Visibility==Visibility.Visible,"owner registration form");
        Render(first,"register");
        first.FirstUser.Text="example-owner";
        first.FirstPassword.Password=secret;
        first.FirstConfirm.Password="mismatch";
        Click(first.LoginButton);
        Check(!File.Exists(Path.Combine(signupPath,"profile.dat")) && !first.Host.Running,"password confirmation required");
        first.FirstConfirm.Password=secret;
        Click(first.LoginButton);PumpUntil(()=>first.Welcome.IsEnabled);
        var provisioned=new Vault(signupPath);
        Check(provisioned.Current.Owner?.Name=="example-owner" && !first.Host.Running && !first.CanResumeOwner,
            "first owner registered locally with no listening or saved login");
        try {provisioned.RegisterOwner("replacement",secret);throw new Exception("owner was replaced");}
        catch(ArgumentException){Check(provisioned.Current.Owner?.Name=="example-owner","second owner refused");}
        var owner = Account.Create("test-owner",secret,true,true);
        var viewer = Account.Create("测试朋友",secret,false,false);
        initial.Update(c => c with {Port = Port(), Accounts = [owner,viewer]});
        Check(!Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(PathRoot,"profile.dat"))).Contains(secret),"password not in profile");
        var stored = new Vault(PathRoot);
        Check(stored.Current.Owner!.Matches(secret),"local vault reopens");
        if(args.Contains("--signal-test")){
            // Explicit optional check uses public PeerJS and only the synthetic in-memory TestDesktop.
            stored.Update(cfg=>cfg with { Internet=true,PrivateNet=false,Lan=false });
            var demo = new TestDesktop();
            var visitors = new Sessions(stored,demo);
            var testServer = new Server(stored,visitors,demo,PathRoot);
            var local = new Route(IPAddress.Loopback,8,false,"本机测试");
            Task.Run(()=>testServer.Start([local])).GetAwaiter().GetResult();
            using var source=new System.Windows.Interop.HwndSource(new System.Windows.Interop.HwndSourceParameters("EasyDesk Lab"){
                Width=80,Height=80,WindowStyle=0});
            using var bridge = new DeviceBridge(testServer,visitors,state=>Console.WriteLine("State "+state))
                {DataFolder=Path.Combine(PathRoot,"WebViewLab")};
            var setup=bridge.LaunchHost(source.Handle);
            PumpUntil(()=>setup.IsCompleted);setup.GetAwaiter().GetResult();
            File.WriteAllText(Path.Combine(PathRoot,"device.json"),JsonSerializer.Serialize(new {
                pin=testServer.HostPin,secret }));
            Console.WriteLine("READY");
            using var extraStop=new CancellationTokenSource();
            Task? extra=null;
            if(args.Contains("--multi")){
                var publisher=Task.Run(()=>visitors.SignInAsync(new Login(owner.Name,secret),"simulation")).GetAwaiter().GetResult().Session!;
                visitors.Computers.Share(publisher,"书房测试机");
                extra=Task.Run(async()=>{
                    using var screen=new SharedScreen(new TestDesktop());
                    while(!extraStop.IsCancellationRequested){
                        visitors.Resolve(publisher.Token,publisher.Ip);
                        var op=await visitors.Computers.Next(publisher,extraStop.Token);
                        if(op!=null)visitors.Computers.Answer(publisher,new DesktopResult(op.Number,await screen.Execute(op)));
                    }
                });
            }
            var until=DateTime.UtcNow.AddMinutes(15);
            int prev=-1;
            while(DateTime.UtcNow<until&&!File.Exists(Path.Combine(PathRoot,"complete"))){
                Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.Background,new Action(()=>{}));
                visitors.Sweep();
                if(prev!=demo.Calls){
                    lock(demo.Commands){
                        File.WriteAllText(Path.Combine(PathRoot,"capture.txt"),string.Join(",",demo.Commands));
                        if(args.Contains("--control-test"))
                            File.WriteAllText(Path.Combine(PathRoot,"keys.json"),JsonSerializer.Serialize(demo.Events,LinkCodec.Json));
                    }
                    prev=demo.Calls;
                }
                Thread.Sleep(25);
            }
            extraStop.Cancel();extra?.GetAwaiter().GetResult();
            bridge.Dispose();
            Task.Run(()=>testServer.Stop()).GetAwaiter().GetResult();
            return;
        }
        if(args.Contains("--android")||args.Contains("--rtc")){
            Task.Run(()=>DeviceLab(stored,secret,args.Contains("--rtc"))).GetAwaiter().GetResult();
            return;
        }
        var w = new MainWindow(PathRoot,false,true,new TestDesktop());
        w.Machine.Text="我的工作电脑";
        Check(w.Welcome.Visibility==Visibility.Visible && !w.Host.Running,"explicit local login before listening");
        w.FirstUser.Text=owner.Name;w.FirstPassword.Password="wrong";Click(w.LoginButton);PumpUntil(()=>w.Welcome.IsEnabled);
        Check(w.Dashboard.Visibility==Visibility.Collapsed && w.FirstError.Text.Length>0,"wrong password keeps dashboard locked");
        w.FirstPassword.Password=secret;Click(w.LoginButton);PumpUntil(()=>w.Welcome.IsEnabled);
        Check(w.Welcome.Visibility==Visibility.Collapsed&&w.Dashboard.Visibility==Visibility.Visible,"account-only local login");
        Check(new MainWindow(PathRoot,false,true,new TestDesktop()).CanResumeOwner, "primary remembers explicit successful login");
        string testStartup=Path.Combine(PathRoot,"test-startup");
        var preference = new StartPreference(testStartup,Environment.ProcessPath!);
        Check(!preference.Enabled && !stored.Current.ResumeAtLogon,"autostart off by default");
        Click(w.AutoStart);
        Check(preference.Enabled && new Vault(PathRoot).Current.ResumeAtLogon && Directory.GetFiles(testStartup,"*.lnk").Length==1,"user toggle writes a single shortcut to sandbox");
        Click(w.AutoStart);
        Check(!preference.Enabled && !new Vault(PathRoot).Current.ResumeAtLogon && Directory.GetFiles(testStartup,"*.lnk").Length==0,"user toggle removes its own shortcut");

        Task.Run(()=>w.Host.Start([new Route(IPAddress.Loopback,8,false,"本机测试 · 模拟桌面")])).GetAwaiter().GetResult();
        w.RefreshAll(); w.BindRoutes();
        Check(w.FindName("Qr")==null && w.FindName("RegisterButton") is Button && w.FindName("AddInvite")==null,"registration available without pairing or access-code UI");
        Render(w,"home");
        var a=Task.Run(()=>w.Visitors.SignInAsync(new Login(owner.Name,secret),"lab-one")).GetAwaiter().GetResult().Session!;
        var b=Task.Run(()=>w.Visitors.SignInAsync(new Login(owner.Name,secret),"lab-two")).GetAwaiter().GetResult().Session!;
        Check(w.Visitors.Computers.Share(a,"书房电脑")&&w.Visitors.Computers.Share(b,"工作室电脑"),"two authorized Windows devices");
        Click(w.RemoteMachines);Render(w,"machines");
        Check(w.MachineList.Children.Count==3,"list includes two choices and this PC");
        if(args.Contains("--windows-view"))CheckNativeSelection(w,a);
        w.Visitors.EndWhere(_=>true);
        Check(w.Visitors.Computers.List(null).Length==1,"stale devices removed on sign out");
        Click(w.Friends); Render(w,"friends");
        Click(w.AddFriend);Render(w,"edit");
        w.EditUser.Text="另一个朋友";w.VerifyPassword.Password="bad";w.NewPassword.Password=secret;
        Click(w.Submit);PumpUntil(()=>w.Overlay.IsEnabled);
        Check(w.EditError.Text.Length>0 && new Vault(PathRoot).Current.Accounts.Length==2,"owner verification for new accounts");
        w.VerifyPassword.Password=secret;Click(w.Submit);PumpUntil(()=>w.Overlay.IsEnabled);
        Check(new Vault(PathRoot).Current.Find("另一个朋友")?.Control==false,"UI add viewer by default");
        int SubmitRequest(string name)=>Task.Run(()=>w.Visitors.RequestRegistrationAsync(new(name,secret))).GetAwaiter().GetResult();
        void ChooseReview(string label)
        {
            w.RefreshAll();
            var panel=w.PendingList.Children.OfType<DockPanel>().Single();
            Click(panel.Children.OfType<Button>().Single(b=>(string)b.Content==label));
        }
        Check(SubmitRequest("新朋友")==202 && new Vault(PathRoot).Current.Find("新朋友")==null,"registration needs approval");
        ChooseReview("批准");Render(w,"approve");
        w.VerifyPassword.Password="wrong";Click(w.Submit);PumpUntil(()=>w.Overlay.IsEnabled);
        Check(new Vault(PathRoot).Current.Find("新朋友")==null,"incorrect owner password cannot approve");
        w.VerifyPassword.Password=secret;Click(w.Submit);PumpUntil(()=>w.Overlay.IsEnabled);
        Check(new Vault(PathRoot).Current.Find("新朋友") is {Owner:false,Control:false},"approval defaults to view-only");
        Check(SubmitRequest("取消申请")==202,"second request");
        ChooseReview("拒绝");w.VerifyPassword.Password=secret;Click(w.Submit);PumpUntil(()=>w.Overlay.IsEnabled);
        var afterReview=new Vault(PathRoot).Current;
        Check(afterReview.Requests.Length==0 && afterReview.Find("取消申请")==null,"rejection removes only the request");
        Click(w.Prefs);Render(w,"settings");
        Task.Run(()=>w.Host.Stop()).GetAwaiter().GetResult();
        var active = Route.List(stored.Current);
        Console.WriteLine("Configured routes LAN="+active.Count(r=>!r.PrivateNet)+", Tailscale="+active.Count(r=>r.PrivateNet));
        Task.Run(() => Run(stored,secret,args)).GetAwaiter().GetResult();
        Console.WriteLine("TOTAL "+checks);
    }

    static void CheckNativeSelection(MainWindow w,Visit publisher)
    {
        T WaitForUi<T>(Task<T> work){
            PumpUntil(()=>work.IsCompleted);
            return work.GetAwaiter().GetResult();
        }
        var machine=w.Visitors.Computers.List(null).Single(x=>x.Id==publisher.ViewId);
        using var source=new System.Windows.Interop.HwndSource(new System.Windows.Interop.HwndSourceParameters("View Test"){WindowStyle=0,Width=960,Height=660});
        var env=WaitForUi(Microsoft.Web.WebView2.Core.CoreWebView2Environment.CreateAsync(null,Path.Combine(PathRoot,"NativeTest")));
        var chrome=WaitForUi(env.CreateCoreWebView2ControllerAsync(source.Handle));
        chrome.Bounds=new D.Rectangle(0,0,960,660);chrome.IsVisible=true;
        using var link=new DeviceBridge(){Viewing=new LocalViewer(w.Visitors.Computers,machine)};
        var dummy=new TestDesktop();
        using var screen=new SharedScreen(dummy);
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var worker=Task.Run(async ()=>{
            while(!stop.IsCancellationRequested){
                var job=await w.Visitors.Computers.Next(publisher,stop.Token);
                if(job!=null){
                    var reply=await screen.Execute(job);
                    w.Visitors.Computers.Answer(publisher,new DesktopResult(job.Number,reply));
                }
            }
        });
        try{
            link.Configure(chrome.CoreWebView2);
            bool connected=false;
            for(int i=0;i<70&&!connected;i++){
                var state=WaitForUi(chrome.CoreWebView2.ExecuteScriptAsync("document.querySelector('#desk')?.width"));
                connected=state=="1280";Thread.Sleep(45);
            }
            Check(connected,"Windows embedded viewer selected a shared desktop");
            WaitForUi(chrome.CoreWebView2.ExecuteScriptAsync("document.querySelector('#rclick').click()"));
            PumpUntil(()=>dummy.Calls>1);
            Check(dummy.Commands.Contains("down")&&dummy.Commands.Contains("up"),"Windows viewer delivers only to selected host");
        }
        finally{stop.Cancel();worker.GetAwaiter().GetResult();chrome.Close();}
    }

    static async Task DeviceLab(Vault vault,string secret,bool rtc)
    {
        var fake = new TestDesktop();
        var sessions = new Sessions(vault,fake);
        vault.Update(cfg=>cfg with { Internet=rtc });
        var server=new Server(vault,sessions,fake,PathRoot);
        var route=new Route(IPAddress.Loopback,8,false,"模拟设备");
        await server.Start([route]);
        string pin=server.HostPin;
        var info=Path.Combine(PathRoot,"device.json");
        File.WriteAllText(info,JsonSerializer.Serialize(new {pin,port=vault.Current.Port,secret}));
        Console.WriteLine("READY");
        if(rtc)
        {
            while(await Console.In.ReadLineAsync() is string line){
                if(line=="STOP")break;
                var msg=JsonSerializer.Deserialize<LinkRequest>(line,LinkCodec.Json)!;
                object result=msg.Op switch{
                    "register"=>new {pin=server.HostPin},
                    "prove"=>server.Prove(msg.Info),
                    _=>await server.Remote(msg,CancellationToken.None)
                };
                Console.WriteLine(JsonSerializer.Serialize(new {id=msg.Id,value=result},LinkCodec.Json));
            }
        }else{
            int last=-1;
            for(int i=0;i<1200&&!File.Exists(Path.Combine(PathRoot,"complete"));i++){
                if(last!=fake.Calls){
                    last=fake.Calls;
                    lock(fake.Commands) File.WriteAllText(Path.Combine(PathRoot,"capture.txt"),string.Join(",",fake.Commands));
                }
                await Task.Delay(500);
            }
        }
        await server.Stop();
    }

    static async Task Run(Vault vault,string password,string[] args)
    {
        var route = new Route(IPAddress.Parse("192.168.2.7"),24,false,"LAN");
        Check(route.Allows(IPAddress.Parse("192.168.2.31"))&&!route.Allows(IPAddress.Parse("192.168.20.31"))
            &&!route.Allows(IPAddress.Parse("8.8.8.8")),"LAN subnet restriction");
        Check(new Route(IPAddress.Parse("100.70.0.4"),32,true,"private").Allows(IPAddress.Parse("100.72.30.5")),"Tailscale address rules");
        var dummyId=Convert.ToHexString(RandomNumberGenerator.GetBytes(22))[..43];
        using(var finder=LocalDiscovery.Start(Route.List(vault.Current),dummyId,vault.Current.Port)){
            if (finder!=null){
                var found=await LocalDiscovery.Find(dummyId,CancellationToken.None);
                Check(found.EndsWith(":"+vault.Current.Port),"private LAN discovery");
                Check((await LocalDiscovery.Find(new string('0',43),CancellationToken.None))=="","no unrelated device returned");
            }
        }
        var fake=new TestDesktop();
        var sessions=new Sessions(vault,fake);
        var server=new Server(vault,sessions,fake,PathRoot);
        var loop = new Route(IPAddress.Loopback,8,false,"loopback");
        await server.Start([loop]);
        string url=loop.Url(vault.Current.Port);
        Console.WriteLine(url);
        var hash=server.Fingerprint;
        var handler=new HttpClientHandler { UseProxy=false, ServerCertificateCustomValidationCallback=
            (_,cert,_,_)=>cert?.GetCertHashString(HashAlgorithmName.SHA256)==hash };
        using var client=new HttpClient(handler){BaseAddress=new Uri(url),Timeout=TimeSpan.FromSeconds(8)};
        var html=await client.GetStringAsync("/");
        Check(html.Contains("轻连远程")&&html.Contains("账号登录"),"TLS and embedded page");
        async Task<HttpResponseMessage> Post(string path,object obj,string? token=null,string? origin=null)
        {
            var req=new HttpRequestMessage(HttpMethod.Post,"/api/"+path){Content=JsonContent.Create(obj)};
            req.Headers.Add("Origin",origin??url);
            if(token!=null)req.Headers.Add("Authorization","Bearer "+token);
            return await client.SendAsync(req);
        }
        async Task<string> Login(object login)
        {
            var r=await Post("login",login);
            r.EnsureSuccessStatusCode();
            return (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString()!;
        }
        var account=new {name="test-owner",password};
        var apply=new {name="signup-visitor",password,owner=true,control=true};
        Check(html.Contains("注册账号") && html.Contains("禁止商用"),"registration and use notice");
        Check((int)(await Post("signup",apply,null,"https://example.org")).StatusCode==403,"cross-origin registration blocked");
        Check((int)(await Post("signup",new {name="bad name",password})).StatusCode==400,"invalid signup denied");
        Check((int)(await Post("signup",apply)).StatusCode==202 && sessions.Online.Length==0,"application cannot start a session");
        Check((int)(await Post("login",apply)).StatusCode==401,"pending account cannot sign in");
        var candidate=vault.Current.Requests.Single();
        Check(!candidate.Candidate.Owner && !candidate.Candidate.Control,"privilege fields ignored");
        Check(!Encoding.UTF8.GetString(Vault.Unseal(File.ReadAllBytes(Path.Combine(PathRoot,"profile.dat")))).Contains(password),
            "no plaintext registration password in serialized profile");
        Check((int)(await Post("signup",new {name="TEST-OWNER",password=password+"different"})).StatusCode==202 &&
            (int)(await Post("signup",new {name="SIGNUP-VISITOR",password=password+"another"})).StatusCode==202 &&
            vault.Current.Requests.Single().Id==candidate.Id && vault.Current.Owner!.Matches(password),"duplicates cannot replace credentials");
        vault.Review(candidate.Id,true);
        var registered=await Login(apply);
        Check((int)(await Post("input",new[]{new Command("down",0,.2,.4)},registered)).StatusCode==403 &&
            (int)(await Post("share",new {name="test"},registered)).StatusCode==403,"new friend cannot control or publish");
        await Post("logout",new{},registered);
        for(int i=0;i<4;i++)await Post("signup",new {name="x",password});
        Check((int)(await Post("signup",apply)).StatusCode==429,"signup requests are rate-limited separately");
        Check((int)(await Post("login",account,null,"https://example.org")).StatusCode==403,"cross-origin blocked");
        Check((int)(await Post("frame",new{})).StatusCode==401,"anonymous capture denied");
        Check((int)(await Post("login",new {name="test-owner",password="123"})).StatusCode==401,"bad password");
        var token=await Login(account);
        var pic=await Post("frame",new {screen=0,quality=1,since=0},token);
        Check(pic.IsSuccessStatusCode&&pic.Headers.GetValues("X-Frame").Single()=="1,1280,720,0,0","first full frame");
        var content=await pic.Content.ReadAsByteArrayAsync();
        Check(content[0]==0xff&&content[1]==0xd8,"JPEG");
        var batch=new[]{new Command("down",0,.2,.4)};
        Check((await Post("input",batch,token)).IsSuccessStatusCode&&fake.Calls==1,"controller input accepted by simulated desktop");
        var diff=await Post("frame",new {screen=0,quality=1,since=1},token);
        Check(diff.Headers.GetValues("X-Frame").Single().StartsWith("2,1280,720,96,256") && (await diff.Content.ReadAsByteArrayAsync()).Length<content.Length,"differential update");
        Check((int)(await Post("frame",new {screen=0,quality=1,since=2},token)).StatusCode==204,"unchanged screen sends no image");
        var sync=await Post("frame",new {screen=0,quality=1,since=1},token);
        Check(sync.Headers.GetValues("X-Frame").Single()=="3,1280,720,0,0","missing frame recovery");
        fake.Available=false;
        Check((int)(await Post("frame",new {screen=0},token)).StatusCode==423,"locked desktop paused");
        fake.Available=true;
        var read=await Login(new {name="测试朋友",password});
        Check((int)(await Post("input",batch,read)).StatusCode==403 && fake.Calls==1,"viewer cannot inject input");
        Check((await Post("frame",new {screen=1,quality=0},read)).IsSuccessStatusCode,"second display on watch-only account");
        var shared=await Login(account);
        Check((int)(await Post("share",new {name="无授权"},read)).StatusCode==403,"viewer cannot publish");
        Check((await Post("share",new {name="工作电脑"},shared)).IsSuccessStatusCode,"opt in secondary host");
        var all=(await (await Post("devices",new {},token)).Content.ReadFromJsonAsync<Computer[]>())!;
        Check(all.Length==2 && all[0].Main && all[1].Name=="工作电脑" && !all[1].Self,"owner can list online computer");
        var key=all[1].Id;
        Check((await (await Post("devices",new{},read)).Content.ReadFromJsonAsync<Computer[]>())!.Length==1,"viewer cannot list additional computers");
        var screenRequest=new DesktopRequest(key,"displays","{}");
        Check((int)(await Post("remote",screenRequest,read)).StatusCode==403,"viewer cannot use secondary");
        Check((int)(await Post("remote",screenRequest,shared)).StatusCode==400,"cannot select own computer");
        var second=new TestDesktop();
        using var sharedScreen=new SharedScreen(second);
        async Task<HttpResponseMessage> ControlRemote(string kind,object body)
        {
            var pending=Post("remote",new DesktopRequest(key,kind,JsonSerializer.Serialize(body)),token);
            var query=await (await Post("work",new{},shared)).Content.ReadFromJsonAsync<DesktopJob>();
            var reply=await sharedScreen.Execute(query!);
            var accept=await Post("report",new DesktopResult(query!.Number,reply),shared);
            accept.EnsureSuccessStatusCode();
            return await pending;
        }
        Check((await ControlRemote("displays",new {})).IsSuccessStatusCode,"secondary monitor discovery");
        var secondaryFrame=await ControlRemote("frame",new FrameOptions(0,1,0));
        Check((await secondaryFrame.Content.ReadAsByteArrayAsync()).Length>1000&&secondaryFrame.Headers.GetValues("X-Frame").Any(),"secondary full frame");
        Check((await ControlRemote("input",batch)).IsSuccessStatusCode&&second.Calls==1&&fake.Calls==1,"input reaches only selected computer");
        Check((await ControlRemote("leave",new {})).IsSuccessStatusCode,"release secondary desktop");
        Check((await Post("share",new{name=(string?)null},shared)).IsSuccessStatusCode,"stop sharing");
        Check((int)(await Post("remote",screenRequest,token)).StatusCode==410,"cannot connect after stop");
        sessions.EndWhere(v=>v.Token==read);
        Check((int)(await Post("frame",new {},read)).StatusCode==401,"revocation closes session");
        Check((int)(await Post("login",new {code="obsolete-example"})).StatusCode==401,"legacy code login rejected");
        var controller=await Login(account);
        string deviceHome=Path.Combine(PathRoot,"device-keys");
        string deviceId;
        using(var first=new WindowsLogin(deviceHome,server.HostPin)){
            var enroll=first.Prepare();
            var response=await Post("login",new {name="test-owner",password,device=enroll});
            var auth=await response.Content.ReadFromJsonAsync<JsonElement>();
            var grant=auth.GetProperty("grant").Deserialize<DeviceGrant>(LinkCodec.Json)!;
            Check(!first.Accept(grant with {Owner=false}),"tampered sharing grant rejected");
            Check(first.Accept(grant)&&first.VerifiedOwner,"server-authorized Windows enrollment");
            deviceId=grant.Id;
            first.SetPaused(true);
        }
        using(var restored=new WindowsLogin(deviceHome,server.HostPin)){
            Check(restored.Remembered&&restored.Paused&&!restored.VerifiedOwner,"saved device reloads paused without granting before verification");
            var ask=await Post("challenge",new {id=deviceId});
            var nonce=(await ask.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("challenge").GetString()!;
            var proof=restored.Prove(nonce);
            var valid=await Post("resume",proof);
            var auth=await valid.Content.ReadFromJsonAsync<JsonElement>();
            Check(valid.IsSuccessStatusCode && restored.Accept(auth.GetProperty("grant").Deserialize<DeviceGrant>(LinkCodec.Json)!),"passwordless device login");
            Check((int)(await Post("resume",proof)).StatusCode==401,"device proof replay rejected");
            Check(vault.Current.Devices.Count(d=>d.Id==deviceId)==1,"reconnect replaces duplicate device");
            string liveToken=auth.GetProperty("token").GetString()!;
            sessions.Revoke(deviceId);
            Check((int)(await Post("devices",new{},liveToken)).StatusCode==401 &&
                (int)(await Post("challenge",new{id=deviceId})).StatusCode==401,"revoke disconnects and disables saved key");
            restored.Forget();
            using var cleared=new WindowsLogin(deviceHome,server.HostPin);
            Check(!cleared.Remembered,"explicit logout clears private key");
        }
        using var phone=ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var enrollPhone=new Enrollment(Convert.ToBase64String(phone.ExportSubjectPublicKeyInfo()),"实验手机","Android",DeviceAuth.Random());
        var phoneToken=await Login(new {name="test-owner",password,device=enrollPhone});
        async Task<TemporaryRequest> BeginCafe(){
            var r=await Post("temporaryStart",new{label="CAFE-PC"});
            return (await r.Content.ReadFromJsonAsync<TemporaryRequest>())!;
        }
        Approval Authorize(TemporaryRequest info,string targetId,bool control,params string[] more){
            var a=new Approval(info.Id,[targetId,..more],control,"");
            var signature=phone.SignData(Sessions.ApprovalText(server.HostPin,a),HashAlgorithmName.SHA256,DSASignatureFormat.Rfc3279DerSequence);
            return a with {Signature=Convert.ToBase64String(signature)};
        }
        var request=await BeginCafe();
        Check((int)(await Post("temporaryPoll",request)).StatusCode==202,"no access before phone approval");
        Check((int)(await Post("approvals",new{},controller)).StatusCode==403,"ordinary session cannot approve temporary sign-in");
        var signed=Authorize(request,"main",false);
        Check((int)(await Post("approve",signed with {Control=true},phoneToken)).StatusCode==403,"phone approval cannot be upgraded");
        Check((await Post("approve",signed,phoneToken)).IsSuccessStatusCode,"phone approval verified");
        Check((int)(await Post("temporaryPoll",request with {Secret=DeviceAuth.Random()})).StatusCode==410,"wrong polling secret rejected");
        var cafeResult=await Post("temporaryPoll",request);
        var cafeToken=(await cafeResult.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString()!;
        Check((int)(await Post("temporaryPoll",request)).StatusCode==410,"temporary request single use");
        Check((await Post("frame",new FrameOptions(0,1,0),cafeToken)).IsSuccessStatusCode && (int)(await Post("input",batch,cafeToken)).StatusCode==403,"cafe view-only enforced");
        var restricted=await (await Post("devices",new{},cafeToken)).Content.ReadFromJsonAsync<Computer[]>();
        Check(restricted?.Length==1&&restricted[0].Main,"only approved device appears in public list");
        foreach(var op in new[]{"share","remote","approvals","work","report","forget"})
            Check((int)(await Post(op,new{},cafeToken)).StatusCode==403,"cafe denies "+op);
        Check((await Post("reject",new{id=request.Id},phoneToken)).IsSuccessStatusCode&&
            (int)(await Post("frame",new{},cafeToken)).StatusCode==401,"phone stops active public session");
        var secondTicket=await BeginCafe();
        Check((await Post("approve",Authorize(secondTicket,"main",true),phoneToken)).IsSuccessStatusCode,"temporary control authorized");
        string approvedToken=(await (await Post("temporaryPoll",secondTicket)).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString()!;
        Check((await Post("input",batch,approvedToken)).IsSuccessStatusCode,"temporary control works");
        var longVisit=sessions.Online.Single(v=>v.Token==approvedToken);
        var originalStart=longVisit.Started;
        typeof(Visit).GetField("<Started>k__BackingField",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.SetValue(longVisit,originalStart.AddDays(-3));
        for(int i=0;i<5;i++){longVisit.Last=DateTime.UtcNow.AddSeconds(-40);sessions.Sweep();
            (await Post("devices",new{},approvedToken)).EnsureSuccessStatusCode();}
        Check((await Post("input",batch,approvedToken)).IsSuccessStatusCode,"no cap or user-input idle timeout for connected public session");
        Check((await Post("share",new {name="实验电脑"},shared)).IsSuccessStatusCode,"secondary listed for scoped temporary access");
        var multiple=await BeginCafe();
        var batchGrant=Authorize(multiple,"main",true,key);
        Check((int)(await Post("approve",batchGrant with{Targets=["main"]},phoneToken)).StatusCode==403,"tampering with selected computers rejected");
        Check((int)(await Post("approve",Authorize(multiple,"main",true,"main"),phoneToken)).StatusCode==403,"duplicate IDs rejected");
        Check((await Post("approve",batchGrant,phoneToken)).IsSuccessStatusCode,"one phone authorization for multiple PCs");
        var group=(await (await Post("temporaryPoll",multiple)).Content.ReadFromJsonAsync<JsonElement>())!;
        var groupToken=group.GetProperty("token").GetString()!;
        Check(group.GetProperty("devices").GetArrayLength()==2&&!group.TryGetProperty("limit",out _),"no duration on authorized group");
        var serveJob=Post("remote",new DesktopRequest(key,"displays","{}"),groupToken);
        var received=(await (await Post("work",new{},shared)).Content.ReadFromJsonAsync<DesktopJob>())!;
        var detail=await sharedScreen.Execute(received);
        (await Post("report",new DesktopResult(received.Number,detail),shared)).EnsureSuccessStatusCode();
        Check((await serveJob).IsSuccessStatusCode&&(await Post("frame",new{},groupToken)).IsSuccessStatusCode,"same session reaches both selected targets");
        Check((await Post("reject",new{id=multiple.Id,target=key},phoneToken)).IsSuccessStatusCode,"revoke only secondary");
        Check((int)(await Post("remote",new DesktopRequest(key,"input","[]"),groupToken)).StatusCode==403&&
            (await Post("input",batch,groupToken)).IsSuccessStatusCode,"one target revoked while remaining active");
        Check((await Post("reject",new{id=multiple.Id},phoneToken)).IsSuccessStatusCode&&
            (int)(await Post("devices",new{},groupToken)).StatusCode==401,"revoke all remaining computers");
        var selected=await BeginCafe();
        Check((await Post("approve",Authorize(selected,key,false),phoneToken)).IsSuccessStatusCode,"select a single secondary target");
        var oneTarget=(await (await Post("temporaryPoll",selected)).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString()!;
        Check((int)(await Post("frame",new{},oneTarget)).StatusCode==403,"temporary secondary grant cannot see main");
        Check((int)(await Post("remote",new DesktopRequest(Guid.NewGuid().ToString("N"),"displays","{}"),oneTarget)).StatusCode==403,"temporary secondary grant cannot switch target");
        Check((int)(await Post("remote",new DesktopRequest(key,"input","[]"),oneTarget)).StatusCode==403,"temporary secondary view-only cannot control");
        Check((await Post("forget",new{},phoneToken)).IsSuccessStatusCode && vault.Current.Devices.Length==0,"no permanent enrollment on public PC");

        Check((int)(await Post("remote",new DesktopRequest(key,"displays","{}"),oneTarget)).StatusCode==401,"revoking phone also closes delegated temporary access");
        Check(sessions.Resolve(controller,"192.168.0.24")==null,"session bound to original peer");
        sessions.Online.Single(v=>v.Token==controller).Last=DateTime.UtcNow.AddMinutes(-2);
        sessions.Sweep();
        Check((int)(await Post("input",batch,controller)).StatusCode==401,"abandoned session released");
        await Post("logout",new{},token);
        Check((int)(await Post("input",batch,token)).StatusCode==401,"logout revokes access");
        for(int i=0;i<8;i++) await Post("login",new {code="invalid"});
        Check((int)(await Post("login",account)).StatusCode==429,"login throttling");
        await server.Stop();
        Check(!server.Running&&sessions.Online.Length==0,"stop closes all sessions");
        sessions=new Sessions(vault,fake);
        server=new Server(vault,sessions,fake,PathRoot);
        await server.Start([loop]);
        Check(hash==server.Fingerprint,"protected certificate reused");
        if(args.Contains("--browser"))
        {
            var info=Path.Combine(PathRoot,"browser.json");
            File.WriteAllText(info,JsonSerializer.Serialize(new {url,password}));
            Console.WriteLine("READY");
            for(int i=0;i<240 && !File.Exists(Path.Combine(PathRoot,"complete"));i++)await Task.Delay(500);
            lock(fake.Commands)Console.WriteLine("Captured test events: "+string.Join(",",fake.Commands.Take(32)));
            Check(fake.Commands.Contains("text:你好，轻连") && fake.Commands.Contains("down") && fake.Commands.Contains("up"),"browser control events");
        }
        await server.Stop();
    }
}
