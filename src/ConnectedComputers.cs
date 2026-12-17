using System.Collections.Concurrent;
using System.Threading.Channels;

namespace EasyDesk;

internal sealed record Computer(string Id,string Name,bool Main=false,bool Self=false);
internal sealed record ShareRequest(string? Name);
internal sealed record DesktopRequest(string Id,string Kind,string Data);
internal sealed record DesktopJob(long Number,string Viewer,string Kind,string Data);
internal sealed record DesktopResult(long Number,LinkReply Reply);

// Only an authenticated owner can publish a Windows computer for this session.
// Only desktop events go over this queue. Authorization tokens never enter it.
internal sealed class ConnectedComputers
{
    private sealed class Station(Visit participant,string name)
    {
        public Visit Host { get; }=participant;
        public string Name { get; }=name;
        public readonly Channel<DesktopJob> Queue=Channel.CreateBounded<DesktopJob>(30);
        public readonly ConcurrentDictionary<long,TaskCompletionSource<LinkReply>> Waiting=new();
        public readonly CancellationTokenSource Stop=new();
        public long LastPoll=Environment.TickCount64;
        public void Close()
        {
            Stop.Cancel();
            Queue.Writer.TryComplete();
            foreach(var task in Waiting.Values)task.TrySetResult(new(410));
        }
    }
    private readonly ConcurrentDictionary<string,Station> entries=new();
    private long number;
    public event Action? Updated;
    public Computer[] List(Visit? who)
    {
        var result=new List<Computer>{new("main",Environment.MachineName,true,who is null)};
        if(who==null||who.Owner)
            result.AddRange(entries.Values.Where(s=>!s.Host.Stop.IsCancellationRequested&&Environment.TickCount64-Interlocked.Read(ref s.LastPoll)<15000)
                .OrderBy(s=>s.Name).Select(s=>new Computer(s.Host.ViewId,s.Name,false,s.Host==who)));
        return result.ToArray();
    }
    public bool Share(Visit v,string? name)
    {
        if(!v.Owner||v.Stop.IsCancellationRequested||v.Device?.Platform=="Android")return false;
        if(name==null){Remove(v);return true;}
        name=(v.Device?.Label??name).Trim();
        if(name.Length is <1 or >64 || name.Any(char.IsControl))return false;
        if(entries.TryGetValue(v.ViewId,out var same) && same.Host==v)return true;
        if(!entries.TryAdd(v.ViewId,new Station(v,name)))return false;
        if(v.Stop.IsCancellationRequested){Remove(v);return false;}
        Updated?.Invoke();
        return true;
    }
    public void Remove(Visit v)
    {
        if(entries.TryRemove(v.ViewId,out var old)){old.Close();Updated?.Invoke();}
    }
    public void Sweep()
    {
        foreach(var s in entries.Values)
            if(Environment.TickCount64-Interlocked.Read(ref s.LastPoll)>15000)Remove(s.Host);
    }
    public async Task<DesktopJob?> Next(Visit host,CancellationToken ct)
    {
        if(!entries.TryGetValue(host.ViewId,out var station)||station.Host!=host)
            throw new InvalidOperationException("设备未共享");
        Interlocked.Exchange(ref station.LastPoll,Environment.TickCount64);
        using var wait=CancellationTokenSource.CreateLinkedTokenSource(ct,station.Stop.Token,host.Stop.Token);
        wait.CancelAfter(1600);
        try
        {
            while(await station.Queue.Reader.WaitToReadAsync(wait.Token))
                if(station.Queue.Reader.TryRead(out var job)&&station.Waiting.ContainsKey(job.Number))return job;
        }
        catch(OperationCanceledException){}
        return null;
    }
    public bool Answer(Visit host,DesktopResult answer)
    {
        if(!entries.TryGetValue(host.ViewId,out var station)||station.Host!=host||
            !station.Waiting.TryGetValue(answer.Number,out var promise))return false;
        var reply=answer.Reply;
        if(reply==null || reply.Status is not (200 or 204 or 400 or 410 or 423 or 503) ||
            reply.Data is not {Length:<=12582912} || reply.Frame is not {Length:<=90} ||
            reply.Frame.Any(c=>!char.IsAsciiDigit(c)&&c!=','))return false;
        return promise.TrySetResult(reply);
    }
    public async Task<LinkReply> Send(string viewer,DesktopRequest request,CancellationToken ct)
    {
        if(ct.IsCancellationRequested)return new(410);
        if(request.Id is not {Length:32} || request.Id==viewer||request.Kind is not ("frame" or "input" or "displays" or "leave") ||
            request.Data is not {Length:<=32768})return new(400);
        if(!entries.TryGetValue(request.Id,out var station)||station.Host.Stop.IsCancellationRequested||
            Environment.TickCount64-Interlocked.Read(ref station.LastPoll)>15000)return new(410);
        var promise=new TaskCompletionSource<LinkReply>(TaskCreationOptions.RunContinuationsAsynchronously);
        long id=Interlocked.Increment(ref number);
        if(!station.Waiting.TryAdd(id,promise))return new(503);
        try{
            if(!station.Queue.Writer.TryWrite(new(id,viewer,request.Kind,request.Data)))return new(503);
            using var wait=CancellationTokenSource.CreateLinkedTokenSource(ct,station.Stop.Token);
            wait.CancelAfter(8200);
            return await promise.Task.WaitAsync(wait.Token);
        }
        catch(OperationCanceledException){return new(station.Stop.IsCancellationRequested?410:503);}
        finally{station.Waiting.TryRemove(id,out _);}
    }
}

// This object is only created after the Windows user explicitly accepts local sharing.
internal sealed class SharedScreen(IDesktop desktop) : IDisposable
{
    private readonly object gate=new();
    private readonly Dictionary<string,Visit> viewers=[];
    private bool closed;
    public void Sweep()
    {
        lock(gate){
            foreach(var entry in viewers.ToArray()){
                var age=DateTime.UtcNow-entry.Value.Last;
                if(age>TimeSpan.FromSeconds(4))desktop.Release(entry.Value.Input);
                if(age>TimeSpan.FromSeconds(12))Remove(entry.Key);
            }
        }
    }
    private void Remove(string key)
    {
        if(!viewers.Remove(key,out var session))return;
        session.Stop.Cancel();
        desktop.Release(session.Input);
    }
    public async Task<LinkReply> Execute(DesktopJob job)
    {
        if(job.Viewer is not {Length:32}||job.Data is not {Length:<=32768})return new(400);
        Visit v;
        lock(gate)
        {
            if(closed)return new(410);
            if(job.Kind=="leave"){Remove(job.Viewer);return new(204);}
            if(job.Kind=="displays")
            {
                if(!viewers.ContainsKey(job.Viewer))viewers.Add(job.Viewer,new Visit("","主人","主机",true,true));
                return new(200,Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(desktop.Displays(),LinkCodec.Json)));
            }
            if(!viewers.TryGetValue(job.Viewer,out v!))return new(410);
            v.Last=DateTime.UtcNow;
            if(job.Kind=="input")
            {
                var commands=JsonSerializer.Deserialize<Command[]>(job.Data,LinkCodec.Json);
                if(commands==null||commands.Length is 0 or >96)return new(400);
                return new(desktop.Apply(v.Input,commands)?204:423);
            }
        }
        if(job.Kind!="frame")return new(400);
        var opt=JsonSerializer.Deserialize<FrameOptions>(job.Data,LinkCodec.Json);
        if(opt==null||opt.Screen is <0 or >64||opt.Quality is <0 or >3)return new(400);
        if(!await v.FrameLock.WaitAsync(0))return new(503);
        try{
            long delay=v.Buffer.NextCapture-Environment.TickCount64;
            if(delay>0)await Task.Delay((int)delay,v.Stop.Token);
            v.Stop.Token.ThrowIfCancellationRequested();
            var frame=v.Buffer.Read(desktop,opt);
            if(v.Stop.IsCancellationRequested)return new(410);
            v.Buffer.NextCapture=Environment.TickCount64+(frame==null?95:32);
            if(frame==null)return new(204);
            return new(200,Convert.ToBase64String(frame.Data),$"{frame.Id},{frame.Width},{frame.Height},{frame.X},{frame.Y}");
        }
        catch(OperationCanceledException){return new(410);}
        catch(InvalidOperationException){return new(423);}
        catch(ExternalException){return new(423);}
        finally{v.FrameLock.Release();}
    }
    public void Dispose()
    {
        lock(gate){closed=true;foreach(string id in viewers.Keys.ToArray())Remove(id);}
    }
}
internal sealed record LocalViewer(ConnectedComputers Directory,Computer Target) : IRemoteViewer
{
    public string Id {get;}=Guid.NewGuid().ToString("N");
    public Task<LinkReply> Request(string kind,string data,CancellationToken token)=>
        Directory.Send(Id,new DesktopRequest(Target.Id,kind,data),token);
}
