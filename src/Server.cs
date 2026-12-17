using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace EasyDesk;

internal sealed record Route(IPAddress Address, int Prefix, bool PrivateNet, string Label)
{
    public string Url(int port) => $"https://{Address}:{port}";
    internal static bool IsPrivate(IPAddress ip) => ip.AddressFamily == AddressFamily.InterNetwork && Lan(ip.GetAddressBytes());
    private static bool Lan(byte[] b) => b[0] == 10 || b[0] == 172 && b[1] is >= 16 and <= 31 ||
        b[0] == 192 && b[1] == 168;
    private static bool Tail(byte[] b) => b[0] == 100 && b[1] is >= 64 and <= 127;
    public static Route[] List(Settings cfg)
    {
        var result = new List<Route>();
        foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (adapter.OperationalStatus != OperationalStatus.Up ||
                adapter.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
            bool tail = (adapter.Name + " " + adapter.Description).Contains("Tailscale", StringComparison.OrdinalIgnoreCase);
            var props = adapter.GetIPProperties();
            foreach (var ip in props.UnicastAddresses)
            {
                if (ip.Address.AddressFamily != AddressFamily.InterNetwork ||
                    ip.DuplicateAddressDetectionState != DuplicateAddressDetectionState.Preferred) continue;
                var bytes = ip.Address.GetAddressBytes();
                if (tail && cfg.PrivateNet && Tail(bytes))
                    result.Add(new Route(ip.Address, ip.PrefixLength, true, "异地连接 · Tailscale"));
                else if (!tail && cfg.Lan && Lan(bytes) && ip.PrefixLength is > 0 and <= 32)
                    result.Add(new Route(ip.Address, ip.PrefixLength, false, "同一网络 · " + adapter.Name));
            }
        }
        if (result.Count == 0 && cfg.Internet)
            result.Add(new Route(IPAddress.Loopback, 8, false, "异地直连"));
        return result.DistinctBy(r => r.Address).OrderBy(r => r.PrivateNet)
            .ThenBy(r => r.Label).ThenBy(r => r.Address.ToString()).ToArray();
    }

    public bool Allows(IPAddress peer)
    {
        if (peer.AddressFamily != AddressFamily.InterNetwork) return false;
        if (IPAddress.IsLoopback(Address)) return IPAddress.IsLoopback(peer);
        if (IPAddress.IsLoopback(peer)) return true;
        if (PrivateNet) return Tail(peer.GetAddressBytes());
        return Lan(peer.GetAddressBytes()) && new System.Net.IPNetwork(
            NetworkAddress(Address, Prefix), Prefix).Contains(peer);
    }

    private static IPAddress NetworkAddress(IPAddress address, int prefix)
    {
        var bytes = address.GetAddressBytes();
        for (int i = 0; i < 4; i++) bytes[i] &= (byte)(255 << Math.Clamp(8 + i * 8 - prefix, 0, 8));
        return new IPAddress(bytes);
    }
}

internal sealed class Server(Vault vault, Sessions sessions, IDesktop desktop, string directory)
{
    private WebApplication? app;
    private LocalDiscovery? discovery;
    private X509Certificate2? cert;
    public Route[] Routes { get; private set; } = [];
    public string Fingerprint => cert?.GetCertHashString(HashAlgorithmName.SHA256) ?? "";
    public string HostPin => cert == null ? "" : LinkCodec.Pin(cert);
    public object Prove(string challenge)
    {
        if (cert == null || !vault.Current.Internet || !LinkCodec.ValidProof(challenge))
            throw new InvalidOperationException();
        using var rsa = cert.GetRSAPrivateKey()!;
        byte[] sig = rsa.SignData(Encoding.UTF8.GetBytes("EasyDesk/2\n" + challenge), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return new { key = Convert.ToBase64String(rsa.ExportSubjectPublicKeyInfo()), sig = Convert.ToBase64String(sig) };
    }
    public bool Running => app is not null;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { MaxDepth = 6 };
    private readonly Dictionary<string, (byte[] Body, string Mime)> pages = new()
    {
        ["/"] = (Resource("index.html"), "text/html; charset=utf-8"),
        ["/ui.css"] = (Resource("ui.css"), "text/css; charset=utf-8"),
        ["/client.js"] = (Resource("client.js"), "text/javascript; charset=utf-8"),
        ["/brand.svg"] = (Resource("brand.svg"), "image/svg+xml")
    };

    private static byte[] Resource(string name)
    {
        using var data = typeof(Server).Assembly.GetManifestResourceStream("EasyDesk.web." + name)
            ?? throw new InvalidOperationException("缺少网页资源 " + name);
        using var memory = new MemoryStream();
        data.CopyTo(memory);
        return memory.ToArray();
    }

    internal X509Certificate2 Certificate(Route[] routes)
    {
        string names = string.Join(",", routes.Select(r => r.Address.ToString()).Order());
        string path = Path.Combine(directory, "https.dat");
        using var key = RSA.Create(2048);
        if (File.Exists(path))
        {
            var saved = JsonSerializer.Deserialize<Identity>(Vault.Unseal(File.ReadAllBytes(path)));
            if (saved != null)
            {
                using var existing = X509CertificateLoader.LoadPkcs12(saved.Pfx, "", X509KeyStorageFlags.EphemeralKeySet | X509KeyStorageFlags.Exportable);
                if (saved.Names == names && existing.NotAfter > DateTime.Now.AddDays(7))
                    return X509CertificateLoader.LoadPkcs12(saved.Pfx, "", X509KeyStorageFlags.UserKeySet);
                // Preserve the pinned host key even after IP changes and certificate renewal.
                using var old = existing.GetRSAPrivateKey()!;
                key.ImportParameters(old.ExportParameters(true));
            }
        }
        var request = new CertificateRequest("CN=EasyDesk", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        foreach (var route in routes) san.AddIpAddress(route.Address);
        request.CertificateExtensions.Add(san.Build());
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature |
            X509KeyUsageFlags.KeyEncipherment, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, false));
        using var generated = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(360));
        byte[] pfx = generated.Export(X509ContentType.Pkcs12, "");
        Vault.Seal(path, JsonSerializer.SerializeToUtf8Bytes(new Identity(names, pfx)));
        return X509CertificateLoader.LoadPkcs12(pfx, "", X509KeyStorageFlags.UserKeySet);
    }
    private sealed record Identity(string Names, byte[] Pfx);

    public async Task Start(Route[] routes, string? expectedPin=null)
    {
        if (vault.Current.Owner is null) throw new InvalidOperationException("未配置主机账号。");
        if (routes.Length == 0) throw new InvalidOperationException("没有找到可用的网络地址。请连接 Wi-Fi、网线或 Tailscale。");
        if (Running) throw new InvalidOperationException("远程连接已在运行。");
        Routes = routes;
        int port = vault.Current.Port;
        var certificate = Certificate(routes);
        if(expectedPin!=null && LinkCodec.Pin(certificate)!=expectedPin)
        {
            certificate.Dispose();
            throw new InvalidOperationException("当前主机身份与本版应用不一致，请检查本机配置。");
        }
        cert=certificate;
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
            { Args = [], ContentRootPath = AppContext.BaseDirectory, EnvironmentName = "Production" });
        builder.Configuration.Sources.Clear();
        builder.Logging.ClearProviders();
        builder.WebHost.UseKestrel(options =>
        {
            options.AddServerHeader = false;
            options.Limits.MaxRequestBodySize = 32 * 1024;
            options.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(10);
            options.Limits.KeepAliveTimeout = TimeSpan.FromMinutes(2);
            foreach (var route in routes) options.Listen(route.Address, port, listen => listen.UseHttps(certificate));
        });
        var host = builder.Build();
        host.Run(Handle);
        try
        {
            await host.StartAsync();
            app = host;
            discovery = LocalDiscovery.Start(routes,HostPin,port);
            sessions.Begin();
        }
        catch
        {
            await host.DisposeAsync();
            cert.Dispose();
            cert = null;
            throw;
        }
    }

    public async Task Stop()
    {
        sessions.EndWhere(_ => true, true);
        discovery?.Dispose();
        discovery = null;
        var host = app;
        app = null;
        if (host is not null)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            try { await host.StopAsync(timeout.Token); }
            catch (OperationCanceledException) { }
            finally { await host.DisposeAsync(); }
        }
        cert?.Dispose();
        cert = null;
        Routes = [];
    }

    private async Task Handle(HttpContext ctx)
    {
        var req = ctx.Request;
        var res = ctx.Response;
        var connection = ctx.Connection;
        var route = Routes.FirstOrDefault(r => r.Address.Equals(connection.LocalIpAddress));
        if (!req.IsHttps || route is null || connection.RemoteIpAddress is not { } peer || !route.Allows(peer) ||
            req.Host.Value != $"{route.Address}:{connection.LocalPort}")
        { res.StatusCode = 403; return; }
        res.Headers.CacheControl = "no-store";
        res.Headers["X-Content-Type-Options"] = "nosniff";
        res.Headers["X-Frame-Options"] = "DENY";
        res.Headers["Referrer-Policy"] = "no-referrer";
        res.Headers["Cross-Origin-Resource-Policy"] = "same-origin";
        res.Headers["Content-Security-Policy"] = "default-src 'none'; script-src 'self'; img-src 'self' blob:; style-src 'self' 'unsafe-inline'; connect-src 'self'; base-uri 'none'; form-action 'self'; frame-ancestors 'none'";
        string path = req.Path.Value ?? "";
        if (req.Method == "GET" && pages.TryGetValue(path, out var page))
        {
            res.ContentType = page.Mime;
            await res.Body.WriteAsync(page.Body, ctx.RequestAborted);
            return;
        }
        if (req.Method != "POST" || !path.StartsWith("/api/", StringComparison.Ordinal))
        { res.StatusCode = 404; return; }
        if (req.Headers.Origin.ToString() != "https://" + req.Host.Value || !req.HasJsonContentType())
        { res.StatusCode = 403; return; }
        if (path == "/api/ping") { res.StatusCode = 204; return; }
        await Api(ctx, peer.ToString());
    }

    internal async Task<LinkReply> Remote(LinkRequest packet, CancellationToken ct)
    {
        if (app == null || !vault.Current.Internet || !LinkCodec.ValidRequest(packet) ||
            !LinkCodec.ValidChannel(packet.Channel)) return new(403);
        var ctx = new DefaultHttpContext();
        ctx.RequestServices = app.Services;
        ctx.RequestAborted = ct;
        ctx.Request.Method = "POST";
        ctx.Request.Path = "/api/" + packet.Op;
        ctx.Request.ContentType = "application/json";
        ctx.Request.Headers.Authorization = "Bearer " + packet.Token;
        using var request = new MemoryStream(Encoding.UTF8.GetBytes(packet.Body));
        ctx.Request.ContentLength = request.Length;
        ctx.Request.Body = request;
        using var output = new MemoryStream();
        ctx.Response.Body = output;
        await Api(ctx, "直连/" + packet.Channel);
        return new(ctx.Response.StatusCode, Convert.ToBase64String(output.ToArray()), ctx.Response.Headers["X-Frame"].ToString());
    }

    private async Task Api(HttpContext ctx, string ip)
    {
        var req = ctx.Request;
        var res = ctx.Response;
        var path = req.Path.Value;
        try
        {
            if(path=="/api/signup"){
                var request=await req.ReadFromJsonAsync<Signup>(Json,ctx.RequestAborted);
                res.StatusCode=request==null ? 400 : await sessions.RequestRegistrationAsync(request);
                return;
            }
            if(path=="/api/temporaryStart"){
                var query=await req.ReadFromJsonAsync<TemporaryStart>(Json,ctx.RequestAborted);
                var offer=query==null?null:sessions.RequestTemporary(query.Label,ip);
                if(offer==null){res.StatusCode=429;return;}
                await res.WriteAsJsonAsync(offer,ctx.RequestAborted);return;
            }
            if(path=="/api/temporaryPoll"){
                var query=await req.ReadFromJsonAsync<TemporaryPoll>(Json,ctx.RequestAborted);
                if(query==null){res.StatusCode=400;return;}
                var (entry,code)=sessions.PollTemporary(query,ip);
                if(entry==null){res.StatusCode=code;return;}
                var scope=entry.Temporary!;
                await res.WriteAsJsonAsync(new {entry.Token,entry.Name,entry.Control,owner=false,
                    temporary=true,devices=scope.Targets},ctx.RequestAborted);
                return;
            }
            if(path=="/api/challenge")
            {
                var query=await req.ReadFromJsonAsync<DeviceQuery>(Json,ctx.RequestAborted);
                var challenge=query==null?null:sessions.Challenge(query.Id,ip);
                if(challenge==null){res.StatusCode=401;return;}
                await res.WriteAsJsonAsync(new { challenge },ctx.RequestAborted);
                return;
            }
            if (path is "/api/login" or "/api/resume")
            {
                Visit? signedIn;
                string? nonce;
                if(path=="/api/login"){
                    var login=await req.ReadFromJsonAsync<Login>(Json,ctx.RequestAborted);
                    if(login==null){res.StatusCode=400;return;}
                    var (v,status)=await sessions.SignInAsync(login,ip);
                    if(v==null){res.StatusCode=status;return;}
                    signedIn=v;nonce=login.Device?.Nonce;
                }else{
                    var proof=await req.ReadFromJsonAsync<LoginProof>(Json,ctx.RequestAborted);
                    if(proof==null){res.StatusCode=400;return;}
                    signedIn=sessions.Resume(proof,ip,HostPin);
                    if(signedIn==null){res.StatusCode=401;return;}
                    nonce=proof.Nonce;
                }
                var grant=signedIn.Device!=null && nonce!=null && cert!=null
                    ?DeviceAuth.Grant(cert,signedIn.Device,nonce,signedIn.Owner):null;
                await res.WriteAsJsonAsync(new { signedIn.Token, signedIn.Name, signedIn.Control, machine = Environment.MachineName,
                    displays = desktop.Displays(), signedIn.Owner, devices = sessions.Computers.List(signedIn),grant },ctx.RequestAborted);
                return;
            }
            string auth = req.Headers.Authorization.ToString();
            var visit = auth.StartsWith("Bearer ", StringComparison.Ordinal) ? sessions.Resolve(auth[7..], ip) : null;
            if (visit is null) { res.StatusCode = 401; return; }
            if(visit.Temporary is { } scopeLimit && path!="/api/logout"){
                bool allowed=path is "/api/devices" or "/api/remote" ||
                    (!scopeLimit.Access("main").IsCancellationRequested && path is "/api/displays" or "/api/input" or "/api/frame");
                if(!allowed){res.StatusCode=403;return;}
            }
            if(path=="/api/approvals"){
                var items=sessions.TemporaryList(visit);
                if(items==null){res.StatusCode=403;return;}
                await res.WriteAsJsonAsync(items,ctx.RequestAborted);return;
            }
            if(path=="/api/approve"){
                var approval=await req.ReadFromJsonAsync<Approval>(Json,ctx.RequestAborted);
                res.StatusCode=approval!=null&&sessions.Approve(visit,approval,HostPin)?204:403;return;
            }
            if(path=="/api/reject"){
                var rejected=await req.ReadFromJsonAsync<Revocation>(Json,ctx.RequestAborted);
                res.StatusCode=rejected!=null&&sessions.CancelTemporary(visit,rejected.Id,rejected.Target)?204:403;return;
            }
            if(path=="/api/forget"){
                if(visit.Device!=null)sessions.Revoke(visit.Device.Id);
                else sessions.EndWhere(s=>s==visit);
                res.StatusCode=204;return;
            }
            if(path=="/api/devices"){
                await res.WriteAsJsonAsync(visit.Temporary?.Targets??sessions.Computers.List(visit),ctx.RequestAborted);
                return;
            }
            if(path is "/api/share" or "/api/work" or "/api/report" or "/api/remote")
            {
                if(!visit.Owner && visit.Temporary==null){res.StatusCode=403;return;}
                using var validity=CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted,visit.Stop.Token);
                if(path=="/api/share")
                {
                    var share=await req.ReadFromJsonAsync<ShareRequest>(Json,validity.Token);
                    res.StatusCode=share!=null&&sessions.Computers.Share(visit,share.Name)?204:400;
                    return;
                }
                if(path=="/api/work")
                {
                    DesktopJob? task;
                    try{task=await sessions.Computers.Next(visit,validity.Token);}
                    catch(InvalidOperationException){res.StatusCode=410;return;}
                    if(task==null){res.StatusCode=204;return;}
                    await res.WriteAsJsonAsync(task,validity.Token);
                    return;
                }
                if(path=="/api/report")
                {
                    var limit=ctx.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>();
                    if(limit is {IsReadOnly:false})limit.MaxRequestBodySize=14*1024*1024;
                    var result=await req.ReadFromJsonAsync<DesktopResult>(Json,validity.Token);
                    res.StatusCode=result!=null&&sessions.Computers.Answer(visit,result)?204:409;
                    return;
                }
                var work=await req.ReadFromJsonAsync<DesktopRequest>(Json,validity.Token);
                if(work==null){res.StatusCode=400;return;}
                var permission=visit.Temporary?.Access(work.Id)??CancellationToken.None;
                if(visit.Temporary!=null && (permission.IsCancellationRequested||work.Id=="main"||(!visit.Control&&work.Kind=="input")))
                {res.StatusCode=403;return;}
                using var active=CancellationTokenSource.CreateLinkedTokenSource(validity.Token,permission);
                var answer=await sessions.Computers.Send(visit.ViewId,work,active.Token);
                if(active.IsCancellationRequested){res.StatusCode=410;return;}
                res.StatusCode=answer.Status;
                if(answer.Status!=200)return;
                if(answer.Frame.Length>0){res.Headers["X-Frame"]=answer.Frame;res.ContentType="image/jpeg";}
                else res.ContentType="application/json";
                try{await res.Body.WriteAsync(Convert.FromBase64String(answer.Data),active.Token);}
                catch(FormatException){res.StatusCode=502;}
                return;
            }
            switch (path)
            {
                case "/api/frame":
                    var options = await req.ReadFromJsonAsync<FrameOptions>(Json, ctx.RequestAborted);
                    if (options is null || options.Screen is < 0 or > 64 || options.Quality is < 0 or > 3)
                    { res.StatusCode = 400; break; }
                    await Picture(ctx, visit, options);
                    break;
                case "/api/input":
                    if (!visit.Control) { res.StatusCode = 403; break; }
                    var batch = await req.ReadFromJsonAsync<Command[]>(Json, ctx.RequestAborted);
                    if (batch is null || batch.Length is 0 or > 96) { res.StatusCode = 400; break; }
                    res.StatusCode = sessions.Send(visit, batch) ? 204 : 423;
                    break;
                case "/api/displays":
                    await res.WriteAsJsonAsync(desktop.Displays(), ctx.RequestAborted);
                    break;
                case "/api/logout":
                    sessions.EndWhere(v => v == visit);
                    res.StatusCode = 204;
                    break;
                default: res.StatusCode = 404; break;
            }
        }
        catch (OperationCanceledException) { if (!res.HasStarted) res.StatusCode = 401; }
        catch (JsonException) { res.StatusCode = 400; }
        catch (BadHttpRequestException e) { if (!res.HasStarted) res.StatusCode = e.StatusCode; }
        catch (IOException) { if (!res.HasStarted) res.StatusCode = 503; }
    }

    private async Task Picture(HttpContext ctx, Visit v, FrameOptions options)
    {
        var res = ctx.Response;
        if (!await v.FrameLock.WaitAsync(0)) { res.StatusCode = 409; return; }
        using var until = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted, v.Stop.Token,
            v.Temporary?.Access("main")??CancellationToken.None);
        var ct = until.Token;
        try
        {
            long deadline = Environment.TickCount64 + 900;
            for (int attempt = 0; ; ++attempt)
            {
                long delay = v.Buffer.NextCapture - Environment.TickCount64;
                if (delay > 0)
                {
                    if (delay <= 46) await Task.Delay((int)delay, ct);
                    else if (await v.Activity.WaitAsync((int)delay, ct)) await Task.Delay(16, ct);
                }
                ct.ThrowIfCancellationRequested();
                v.Buffer.NextCapture = Environment.TickCount64 + Math.Min(175, 46 + attempt * 18);
                var frame = v.Buffer.Read(desktop, options);
                ct.ThrowIfCancellationRequested();
                if (frame is not null)
                {
                    res.ContentType = "image/jpeg";
                    res.Headers["X-Frame"] = $"{frame.Id},{frame.Width},{frame.Height},{frame.X},{frame.Y}";
                    await res.Body.WriteAsync(frame.Data, ct);
                    return;
                }
                if (Environment.TickCount64 >= deadline) { res.StatusCode = 204; return; }
            }
        }
        catch (InvalidOperationException) { if (!res.HasStarted) res.StatusCode = 423; }
        catch (ExternalException) { if (!res.HasStarted) res.StatusCode = 423; }
        finally { v.FrameLock.Release(); }
    }
}
