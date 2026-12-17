namespace EasyDesk;

internal sealed record TemporaryStart(string Label);
internal sealed record TemporaryRequest(string Id,string Secret,string Words);
internal sealed record TemporaryPoll(string Id,string Secret,bool Cancel=false);
internal sealed record Approval(string Id,string[] Targets,bool Control,string Signature);
internal sealed record Revocation(string Id,string? Target=null);
internal sealed record TemporaryInfo(string Id,string Label,string Words,string State,int? Seconds,Computer[] Targets,bool Control);

// A grant is an explicit snapshot. A later device sign-in never expands it.
internal sealed class TemporaryScope(string id,string label,string words,string device,Computer[] targets)
{
    public string Id {get;}=id;
    public string Label {get;}=label;
    public string Words {get;}=words;
    public string Device {get;}=device;
    private readonly Dictionary<string,(Computer Computer,CancellationTokenSource Stop)> permitted =
        targets.ToDictionary(t=>t.Id,t=>(t,new CancellationTokenSource()),StringComparer.Ordinal);
    public Computer[] Targets {get {lock(permitted)return permitted.Values.Select(item=>item.Computer).ToArray();}}
    public CancellationToken Access(string? target)
    {
        lock(permitted)return target!=null&&permitted.TryGetValue(target,out var entry)?entry.Stop.Token:new CancellationToken(true);
    }
    public void Cancel(string target)
    {
        CancellationTokenSource? stop=null;
        lock(permitted)if(permitted.Remove(target,out var item))stop=item.Stop;
        stop?.Cancel();
    }
}
internal sealed partial class Sessions
{
    private sealed class Pending(TemporaryRequest info,string label,string ip)
    {
        internal readonly TemporaryRequest Info=info;
        internal readonly string Label=label;
        internal readonly string Source=ip;
        // Only unclaimed requests expire. Accepted sessions have no usage or input timer.
        internal readonly long Deadline=Environment.TickCount64+120_000;
        internal Computer[]? Targets;
        internal string? Authority;
        internal bool Control;
    }
    private readonly Dictionary<string,Pending> pendingPublic=[];
    private readonly Queue<(long Time,string Source)> lastRequests=[];
    private static readonly string[] Words=["松树","灯塔","白云","蓝鲸","向日葵","河流","山谷","橙子","晴空","月亮","小鹿","星星","竹林","海风","雪山","银杏","雨滴","极光","青山","星河","小船","清晨","沙滩","苹果","青草","薄荷","枫叶","气球","彩虹","雏菊","海鸥"];
    private static string MakeWords()=>string.Join(" · ",RandomNumberGenerator.GetItems(Words,4));
    private bool ValidPhone(Visit v)=>v.Owner&&v.Device is {Platform:"Android"}&&sessions.ContainsKey(v.Token)&&
        vault.Current.Devices.Any(d=>d.Id==v.Device.Id&&d.User==v.Name);
    private void PurgePublic()
    {
        long now=Environment.TickCount64;
        foreach(var p in pendingPublic.Values.Where(r=>now>=r.Deadline).ToArray())pendingPublic.Remove(p.Info.Id);
        while(lastRequests.TryPeek(out var e)&&now-e.Time>120000)lastRequests.Dequeue();
    }
    public TemporaryRequest? RequestTemporary(string label,string ip)
    {
        if(string.IsNullOrWhiteSpace(label)||label.Length>48||label.Any(c=>!char.IsLetterOrDigit(c)&&c!='-'&&c!='_'&&c!='.'))return null;
        lock(gate){
            PurgePublic();
            if(!accepting||pendingPublic.Count>=10||lastRequests.Count>=20||lastRequests.Count(e=>e.Source==ip)>=4)return null;
            lastRequests.Enqueue((Environment.TickCount64,ip));
            var info=new TemporaryRequest(DeviceAuth.Random(),DeviceAuth.Random(),MakeWords());
            pendingPublic.Add(info.Id,new Pending(info,label,ip));
            return info;
        }
    }
    public TemporaryInfo[]? TemporaryList(Visit phone)
    {
        lock(gate){
            if(!ValidPhone(phone))return null;
            PurgePublic();
            static int Left(long deadline)=>(int)Math.Max(0,(deadline-Environment.TickCount64+999)/1000);
            var waiting=pendingPublic.Values.Select(p=>new TemporaryInfo(p.Info.Id,p.Label,p.Info.Words,p.Targets==null?"waiting":"approved",Left(p.Deadline),p.Targets??[],p.Control));
            var active=sessions.Values.Where(v=>v.Temporary!=null).Select(v=>new TemporaryInfo(v.Temporary!.Id,v.Temporary.Label,v.Temporary.Words,"active",null,v.Temporary.Targets,v.Control));
            return active.Concat(waiting).ToArray();
        }
    }
    public static byte[] ApprovalText(string pin,Approval a)=>Encoding.UTF8.GetBytes(
        $"EasyDesk-public-v6\n{pin}\n{a.Id}\n{string.Join(",",a.Targets.Order(StringComparer.Ordinal))}\n{(a.Control?"control":"view")}");
    public bool Approve(Visit phone,Approval a,string pin)
    {
        lock(gate){
            PurgePublic();
            if(!ValidPhone(phone)||!DeviceAuth.Hex(a.Id)||!pendingPublic.TryGetValue(a.Id,out var p)||p.Targets!=null||
                a.Targets is not {Length:>0}||a.Signature is not {Length:>0 and <=128})return false;
            var selection=a.Targets.ToHashSet(StringComparer.Ordinal);
            if(selection.Count!=a.Targets.Length)return false;
            var targets=Computers.List(phone).Where(c=>!c.Self&&selection.Contains(c.Id)).ToArray();
            if(targets.Length!=selection.Count)return false;
            try{
                using var key=ECDsa.Create();
                key.ImportSubjectPublicKeyInfo(phone.Device!.PublicKey,out _);
                if(!key.VerifyData(ApprovalText(pin,a),Convert.FromBase64String(a.Signature),HashAlgorithmName.SHA256,DSASignatureFormat.Rfc3279DerSequence))return false;
            }
            catch(Exception e) when(e is FormatException or CryptographicException){return false;}
            p.Control=a.Control;p.Targets=targets;p.Authority=phone.Device.Id;
            return true;
        }
    }
    private void RevokeTarget(Visit v,string id)
    {
        var scope=v.Temporary!;
        scope.Cancel(id);
        if(id=="main")desktop.Release(v.Input);
        else _=Computers.Send(v.ViewId,new DesktopRequest(id,"leave","{}"),CancellationToken.None);
        if(scope.Targets.Length==0)Drop(v);
    }
    public bool CancelTemporary(Visit phone,string id,string? target=null)
    {
        lock(gate){
            if(!ValidPhone(phone)||!DeviceAuth.Hex(id)||target=="")return false;
            if(pendingPublic.TryGetValue(id,out var pending)){
                if(target==null)pendingPublic.Remove(id);
                else if(pending.Targets!=null){
                    pending.Targets=pending.Targets.Where(c=>c.Id!=target).ToArray();
                    if(pending.Targets.Length==0)pendingPublic.Remove(id);
                }
            }
            foreach(var v in sessions.Values.Where(v=>v.Temporary?.Id==id).ToArray())
            {
                if(target==null)Drop(v);
                else if(!v.Temporary!.Access(target).IsCancellationRequested)RevokeTarget(v,target);
            }
        }
        Changed?.Invoke();return true;
    }
    public (Visit? Session,int Status) PollTemporary(TemporaryPoll request,string ip)
    {
        Visit v;
        lock(gate){
            PurgePublic();
            if(!accepting||!DeviceAuth.Hex(request.Id)||!pendingPublic.TryGetValue(request.Id,out var p)||
               p.Source!=ip||!DeviceAuth.Hex(request.Secret)||
               !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(request.Secret),Encoding.ASCII.GetBytes(p.Info.Secret)))return(null,410);
            if(request.Cancel){pendingPublic.Remove(request.Id);return(null,204);}
            if(p.Targets==null||p.Authority==null)return(null,202);
            pendingPublic.Remove(request.Id);
            var online=Computers.List(null).Select(c=>c.Id).ToHashSet(StringComparer.Ordinal);
            var allowed=p.Targets.Where(c=>online.Contains(c.Id)).ToArray();
            if(allowed.Length==0||!vault.Current.Devices.Any(d=>d.Id==p.Authority&&d.User==vault.Current.Owner?.Name))return(null,410);
            v=new Visit(DeviceAuth.Random(),"网吧临时访问",ip,p.Control)
            {
                Temporary=new TemporaryScope(request.Id,p.Label,p.Info.Words,p.Authority,allowed)
            };
            vault.Update(c=>c with {History=[new Entry("网吧 · "+p.Label,ip,p.Control,v.Started),..c.History.Take(49)]});
            sessions.Add(v.Token,v);
        }
        Changed?.Invoke();return(v,200);
    }
    private void RemoveOfflineTargets()
    {
        if(!sessions.Values.Any(v=>v.Temporary!=null))return;
        var online=Computers.List(null).Select(c=>c.Id).ToHashSet(StringComparer.Ordinal);
        foreach(var v in sessions.Values.Where(s=>s.Temporary!=null).ToArray())
            foreach(var c in v.Temporary!.Targets)
                if(!online.Contains(c.Id))RevokeTarget(v,c.Id);
    }
}
