using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Interop;
using System.Windows.Threading;
using EasyDesk;
using Microsoft.Web.WebView2.Core;

internal static partial class Program
{
    private static T Ui<T>(Task<T> task)
    {
        var end=DateTime.UtcNow.AddSeconds(20);
        while(!task.IsCompleted&&DateTime.UtcNow<end)
        {
            Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.Background,new Action(()=>{}));
            Thread.Sleep(10);
        }
        if(!task.IsCompleted)throw new TimeoutException("WebView2");
        return task.GetAwaiter().GetResult();
    }
    private static void MultiLab(string lab,bool cafe)
    {
        using var source=new HwndSource(new HwndSourceParameters("UI test"){Width=1024,Height=720,WindowStyle=0});
        var folder=Path.Combine(PathRoot,"Web");
        var env=Ui(CoreWebView2Environment.CreateAsync(null,folder));
        var settings=JsonDocument.Parse(File.ReadAllText(Path.Combine(lab,"device.json"))).RootElement;
        string pin=settings.GetProperty("pin").GetString()!;
        string password=settings.GetProperty("secret").GetString()!;
        var station=new TestDesktop();
        (CoreWebView2Controller,DeviceBridge) Open(string name)
        {
            var ctrl=Ui(env.CreateCoreWebView2ControllerAsync(source.Handle));
            ctrl.Bounds=new System.Drawing.Rectangle(0,0,1024,690);ctrl.IsVisible=true;
            var bridge=new DeviceBridge(){
                LoginFolder=Path.Combine(PathRoot,name),LoginHost=pin,ScreenFactory=()=>station,PublicOnly=cafe,
                Startup=new StartPreference(Path.Combine(PathRoot,"Startup-"+name),Environment.ProcessPath!)
            };
            bridge.Configure(ctrl.CoreWebView2);
            return (ctrl,bridge);
        }
        string Js(CoreWebView2Controller c,string script)=>Ui(c.CoreWebView2.ExecuteScriptAsync(script));
        void Until(CoreWebView2Controller c,string expression,string description)
        {
            DateTime end=DateTime.UtcNow.AddSeconds(cafe?121:36);
            while(DateTime.UtcNow<end){
                if(Js(c,expression)=="true"){Check(true,description);return;}
                Thread.Sleep(95);
            }
            Console.WriteLine(Js(c,"[document.querySelector('#notice')?.textContent,document.querySelector('#listError')?.textContent,document.querySelector('#restoreHint')?.textContent]"));
            throw new Exception("Timed out "+description);
        }
        void Shot(CoreWebView2Controller ctrl,string file)
        {
            using var stream=File.Create(Path.Combine(PathRoot,file+".png"));
            var t=ctrl.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,stream);
            PumpUntil(()=>t.IsCompleted);t.GetAwaiter().GetResult();
        }
        void Enter(CoreWebView2Controller c)
        {
            Until(c,"document.querySelector('#login')?.hidden===false && document.querySelector('#publicPanel')?.hidden===true && document.querySelector('#restoring')?.hidden===true","safe computer enters private sign-in");
            Js(c,"document.getElementById('username').value='test-owner';document.getElementById('password').value="+JsonSerializer.Serialize(password)+";document.getElementById('signIn').click();");
            Until(c,"document.querySelector('#allowPC')?.classList.contains('sharing')===true","Windows signed enrollment and automatic publishing");
        }
        try
        {
            if(cafe)
            {
                var (publicPage,client)=Open("public");
                Until(publicPage,"document.querySelector('#publicPanel')?.hidden===false&&document.querySelector('#login')?.hidden===true","public computer skips saved logins");
                Shot(publicPage,"public-mode");
                Js(publicPage,"document.getElementById('beginPublic').click()");
                Until(publicPage,"!!document.getElementById('matchWords')?.textContent","public challenge ready");
                Shot(publicPage,"public-request");
                Until(publicPage,"typeof account!=='undefined'&&account?.temporary===true&&account.devices.length===2","one request approved for two computers");
                Shot(publicPage,"public-active");
                var allowed=JsonSerializer.Deserialize<Computer[]>(Js(publicPage,"account.devices"),LinkCodec.Json)!;
                var main=client.Children.ForTarget(allowed.Single(c=>c.Main));
                var other=client.Children.ForTarget(allowed.Single(c=>!c.Main));
                var displays=Ui(Task.WhenAll(main.Request("displays","{}",CancellationToken.None),other.Request("displays","{}",CancellationToken.None)));
                Check(displays.All(x=>x.Status==200),"public session sees both displays");
                var publicFrames=Ui(Task.WhenAll(main.Request("frame","{}",CancellationToken.None),other.Request("frame","{}",CancellationToken.None)));
                Check(publicFrames.All(x=>x.Status==200&&x.Data.Length>500),"received two authorized frames");
                Check(Ui(main.Request("input","[{\"kind\":\"release\"}]",CancellationToken.None)).Status==403,"public view only controlless");
                Check(!File.Exists(Path.Combine(PathRoot,"public",pin+".bin")),"temporary mode did not save login");
                Console.WriteLine("REVOKE ONE");
                Until(publicPage,"account?.devices?.length===1","one target remains");
                var remaining=JsonSerializer.Deserialize<Computer[]>(Js(publicPage,"account.devices"),LinkCodec.Json)![0];
                var live=remaining.Main?main:other;
                var removed=remaining.Main?other:main;
                Check(Ui(removed.Request("displays","{}",CancellationToken.None)).Status!=200,"revoked viewer no longer receives desktop");
                Check(Ui(live.Request("displays","{}",CancellationToken.None)).Status==200,"unrevoked desktop still works");
                Shot(publicPage,"public-one");
                Console.WriteLine("REVOKE ALL");
                Until(publicPage,"!document.querySelector('#publicPanel').hidden && !account","all revoked and returned to public page");
                client.Dispose();publicPage.Close();return;
            }
            var (first,one)=Open("one");
            Enter(first);
            Js(first,"document.getElementById('bootToggle').click()");
            Until(first,"document.getElementById('bootToggle').getAttribute('aria-pressed')==='true'","secondary startup enabled in isolated folder");
            Check(one.Startup.Enabled,"startup link verified");
            one.Dispose();first.Close();
            var (resumed,sender)=Open("one");
            Until(resumed,"document.querySelector('#allowPC')?.classList.contains('sharing')===true","cold start reconnects without password or confirmation");
            Check(Js(resumed,"document.getElementById('bootToggle').getAttribute('aria-pressed')")== "\"true\"","auto-start preference persists");
            var (second,controller)=Open("two");
            Enter(second);
            Until(second,"document.querySelectorAll('.computerRow button').length>=2","two simultaneous remote choices, local excluded");
            var targets=JsonSerializer.Deserialize<Computer[]>(Js(second,"account.devices"),LinkCodec.Json)!.Where(c=>!c.Self).ToArray();
            var a=controller.Children.ForTarget(targets.Single(c=>c.Main));
            var b=controller.Children.ForTarget(targets.First(c=>!c.Main&&c.Name==Environment.MachineName));
            Task<LinkReply[]> Both(string kind,string data)=>Task.WhenAll(a.Request(kind,data,CancellationToken.None),b.Request(kind,data,CancellationToken.None));
            var monitors=Ui(Both("displays","{}"));
            Check(monitors.All(m=>m.Status==200),"both viewer channels live");
            var frames=Ui(Both("frame","{\"screen\":0,\"quality\":1,\"since\":0}"));
            Check(frames.All(m=>m.Status==200&&m.Data.Length>1000),"two simultaneous full frames over real WebRTC");
            int down=station.Commands.Count(c=>c=="down");
            Ui(a.Request("input","[{\"kind\":\"down\",\"x\":0.5,\"y\":0.5},{\"kind\":\"up\",\"x\":0.5,\"y\":0.5}]",CancellationToken.None));
            Check(station.Commands.Count(c=>c=="down")==down,"click in first window isolated from second");
            Ui(b.Request("input","[{\"kind\":\"down\",\"x\":0.4,\"y\":0.3},{\"kind\":\"up\",\"x\":0.4,\"y\":0.3}]",CancellationToken.None));
            Check(station.Commands.Count(c=>c=="down")==down+1,"second viewer routes input to selected Windows device");
            Shot(second,"trusted-windows");
            var w1=new ControllerWindow(a);var w2=new ControllerWindow(b);
            WindowLayout.Arrange([w1,w2]);
            Check(w1.Left+w1.Width<=w2.Left+1,"tiled desktop windows do not overlap");
            w1.Close();w2.Close();
            Js(resumed,"document.getElementById('allowPC').click()");
            Until(resumed,"document.querySelector('#allowPC')?.textContent==='恢复远程'","pause sharing");
            sender.Dispose();resumed.Close();
            var (paused,third)=Open("one");
            Until(paused,"document.querySelector('#allowPC')?.textContent==='恢复远程'","pause survives restart");
            Js(paused,"document.getElementById('logoff').click()");
            Until(paused,"document.querySelector('#login')?.hidden===false && document.querySelector('#publicPanel')?.hidden===true && document.querySelector('#restoring')?.hidden===true","explicit logout returns to safe computer login");
            Check(!third.Startup.Enabled,"explicit logout disables secondary startup");
            third.Dispose();paused.Close();
            controller.Dispose();second.Close();
        }
        finally {Console.WriteLine("WINDOWS TEST CLOSE");}
    }
}
