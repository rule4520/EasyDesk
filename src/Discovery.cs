using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace EasyDesk;

internal static class HostIdentity
{
    public static string Id {get;} = Read();
    private static string Read()
    {
        using var file=typeof(HostIdentity).Assembly.GetManifestResourceStream("EasyDesk.host.id");
        if (file == null) return "";
        using var reader=new StreamReader(file);
        string value=reader.ReadToEnd().Trim();
        return Regex.IsMatch(value,@"\A[A-Za-z0-9_-]{43}\z") ? value : "";
    }
}

// The reply is an address hint only. The controller verifies the actual host key over TLS before login.
internal sealed class LocalDiscovery : IDisposable
{
    private const int Port=47537;
    private readonly UdpClient udp;
    private readonly CancellationTokenSource stop=new();
    private LocalDiscovery(UdpClient listener) => udp=listener;
    public static LocalDiscovery? Start(Route[] routes,string pin,int port)
    {
        var lan=routes.Where(r=>!r.PrivateNet&&!IPAddress.IsLoopback(r.Address)).ToArray();
        if(lan.Length==0 || pin.Length!=43)return null;
        try
        {
            var service=new LocalDiscovery(new UdpClient(new IPEndPoint(IPAddress.Any,Port)));
            _=service.Loop(lan,pin,port);
            return service;
        }
        catch(SocketException){return null;}
    }
    private async Task Loop(Route[] routes,string pin,int port)
    {
        string prefix="ED3?"+pin[..16]+"/";
        try
        {
            while(!stop.IsCancellationRequested)
            {
                var item=await udp.ReceiveAsync(stop.Token);
                if(item.Buffer.Length!=prefix.Length+16||item.RemoteEndPoint.Port<1024||
                    !routes.Any(r=>r.Allows(item.RemoteEndPoint.Address))) continue;
                var text=Encoding.ASCII.GetString(item.Buffer);
                if(!text.StartsWith(prefix,StringComparison.Ordinal)||!LinkCodec.ValidChannel(text[prefix.Length..]))continue;
                var reply=Encoding.ASCII.GetBytes("ED3!"+text[prefix.Length..]+"/"+port);
                await udp.SendAsync(reply,item.RemoteEndPoint,stop.Token);
            }
        }
        catch(OperationCanceledException){}
        catch(ObjectDisposedException){}
        catch(SocketException){}
    }
    public static async Task<string> Find(string pin,CancellationToken ct)
    {
        if(pin.Length!=43)return "";
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(900);
        try
        {
            using var socket=new UdpClient(0){EnableBroadcast=true};
            string nonce=Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));
            string prefix="ED3!"+nonce+"/";
            var query=Encoding.ASCII.GetBytes("ED3?"+pin[..16]+"/"+nonce);
            await socket.SendAsync(query,new IPEndPoint(IPAddress.Broadcast,Port),timeout.Token);
            while(true)
            {
                var got=await socket.ReceiveAsync(timeout.Token);
                if(got.RemoteEndPoint.Port!=Port || got.Buffer.Length>32)continue;
                string text=Encoding.ASCII.GetString(got.Buffer);
                if(text.StartsWith(prefix,StringComparison.Ordinal)&&int.TryParse(text[prefix.Length..],out int p)&&p is >=1024 and <=65535)
                {
                    var ip=got.RemoteEndPoint.Address;
                    if(Route.IsPrivate(ip))return $"https://{ip}:{p}";
                }
            }
        }
        catch(OperationCanceledException){return "";}
        catch(SocketException){return "";}
    }
    public void Dispose(){stop.Cancel();udp.Dispose();}
}
