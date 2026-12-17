using System.Text.RegularExpressions;

namespace EasyDesk;

internal sealed record Account(string Name, bool Owner, bool Control, byte[] Salt, byte[] Verifier)
{
    private static byte[] Derive(string password, byte[] salt) =>
        Rfc2898DeriveBytes.Pbkdf2(password, salt, 600_000, HashAlgorithmName.SHA256, 32);

    public static Account Create(string name, string password, bool owner, bool control)
    {
        name = name.Trim();
        if (!Regex.IsMatch(name, @"\A[\p{L}\p{Nd}_.-]{2,24}\z"))
            throw new ArgumentException("账号用 2 至 24 个汉字、字母、数字、点、横线或下划线。");
        if (password.Length is < 10 or > 128 || password.Trim().Length < 10)
            throw new ArgumentException("请使用 10 至 128 个字符的独立密码。");
        var salt = RandomNumberGenerator.GetBytes(16);
        return new(name, owner, owner || control, salt, Derive(password, salt));
    }

    public bool Matches(string password) =>
        password.Length <= 128 && CryptographicOperations.FixedTimeEquals(Derive(password, Salt), Verifier);
}

internal sealed record Signup(string? Name, string? Password);
internal sealed record Registration(Guid Id, Account Candidate, DateTime RequestedUtc)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsPending => RequestedUtc > DateTime.UtcNow.AddDays(-7);
}
internal sealed record Entry(string Name, string Address, bool Control, DateTime At);
internal sealed record Settings(Account[] Accounts, bool Lan, bool PrivateNet, bool KeepAwake, int Port, Entry[] History)
{
    public bool Internet { get; init; }
    public bool ResumeAtLogon { get; init; }
    public bool RememberOwner { get; init; }
    public bool HostPaused { get; init; }
    public Registration[] Requests { get; init; } = [];
    public TrustedDevice[] Devices { get; init; } = [];
    [System.Text.Json.Serialization.JsonIgnore]
    public Account? Owner => Accounts.SingleOrDefault(a => a.Owner);
    public Account? Find(string name) => Accounts.FirstOrDefault(a =>
        a.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase));
}

internal sealed class Vault
{
    private readonly string file;
    private readonly object gate = new();
    private Settings current;
    public Settings Current { get { lock (gate) return current; } }
    public Vault(string directory)
    {
        Directory.CreateDirectory(directory);
        file = Path.Combine(directory, "profile.dat");
        current = File.Exists(file)
            ? JsonSerializer.Deserialize<Settings>(Unseal(File.ReadAllBytes(file))) ?? throw new InvalidDataException()
            : new Settings([], true, false, false, 47536, []);
        if (current.Accounts.Length > 0 && current.Owner is null) throw new InvalidDataException();
    }

    public static byte[] Unseal(byte[] bytes) => ProtectedData.Unprotect(bytes, null, DataProtectionScope.CurrentUser);
    public static void Seal(string path, byte[] bytes)
    {
        var tmp = path + ".new";
        File.WriteAllBytes(tmp, ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser));
        File.Move(tmp, path, true);
    }

    // Owner creation is available only to the local first-run window.
    public void RegisterOwner(string name, string password)
    {
        var owner=Account.Create(name,password,true,true);
        Update(c => c.Owner is null && c.Accounts.Length==0
            ? c with { Accounts=[owner] }
            : throw new ArgumentException("主人账号已存在，请直接登录。"));
    }

    public void Submit(Account candidate)
    {
        if (candidate.Owner || candidate.Control) throw new ArgumentException("注册账号不能申请额外权限。");
        Update(c => {
            if(c.Owner is null) throw new InvalidOperationException("请先在主机创建主人账号。");
            var pending=c.Requests.Where(r=>r.IsPending).ToArray();
            // Identical replies for both existing and pending names. Never replace credentials.
            if(c.Find(candidate.Name)!=null || pending.Any(r=>r.Candidate.Name.Equals(candidate.Name,StringComparison.OrdinalIgnoreCase)))
                return c;
            if(pending.Length>=50) throw new InvalidOperationException("待处理的申请过多，请联系主机主人。");
            return c with {Requests=[..pending,new Registration(Guid.NewGuid(),candidate,DateTime.UtcNow)]};
        });
    }

    public void Review(Guid id,bool approve)
    {
        Update(c => {
            var item=c.Requests.SingleOrDefault(r=>r.Id==id && r.IsPending)
                ?? throw new ArgumentException("该申请已处理或过期。");
            return c with {
                Requests=c.Requests.Where(r=>r.Id!=id && r.IsPending).ToArray(),
                Accounts=approve ? [..c.Accounts,item.Candidate with { Owner=false,Control=false }] : c.Accounts
            };
        });
    }

    public void Update(Func<Settings, Settings> change)
    {
        lock (gate)
        {
            var next = change(current);
            if (next.Owner is null || next.Accounts.DistinctBy(a => a.Name, StringComparer.OrdinalIgnoreCase).Count() != next.Accounts.Length)
                throw new ArgumentException("该账号已存在，请换一个名称。");
            if(ReferenceEquals(next,current))return;
            // A removed account, new password or changed privilege invalidates its old device grants.
            if(!ReferenceEquals(current.Accounts,next.Accounts))
            {
                bool Unchanged(string user) => current.Find(user) is { } old && ReferenceEquals(old,next.Find(user));
                var keep=next.Devices.Where(d=>Unchanged(d.User)).ToArray();
                next=next with { Devices=keep, Requests=next.Requests
                    .Where(r=>r.IsPending && next.Find(r.Candidate.Name)==null).ToArray() };
            }
            Seal(file, JsonSerializer.SerializeToUtf8Bytes(next));
            current = next;
        }
    }
}

internal sealed class Visit(string token, string name, string ip, bool control, bool owner=false)
{
    public TrustedDevice? Device {get;init;}
    public TemporaryScope? Temporary {get;init;}
    public string Token { get; } = token;
    public string Name { get; } = name;
    public string Ip { get; } = ip;
    public bool Control { get; } = control;
    public bool Owner { get; } = owner;
    public string ViewId {get;}=Guid.NewGuid().ToString("N");
    public DateTime Started { get; } = DateTime.Now;
    public DateTime Last { get; set; } = DateTime.UtcNow;
    public readonly CancellationTokenSource Stop = new();
    public readonly SemaphoreSlim FrameLock = new(1);
    public readonly SemaphoreSlim Activity = new(0, 1);
    public readonly FrameBuffer Buffer = new();
    public readonly InputState Input = new();
}

internal sealed record Login(string? Name, string? Password, Enrollment? Device=null);
internal sealed partial class Sessions(Vault vault, IDesktop desktop)
{
    private readonly object gate = new();
    private readonly Dictionary<string, Visit> sessions = [];
    private readonly Dictionary<string, Queue<DateTime>> failures = [];
    private readonly SemaphoreSlim hashing = new(3);
    private sealed record Prompt(string Device,string Source,long Deadline);
    private readonly Dictionary<string,Prompt> prompts=[];
    private int revision;
    private bool accepting;
    public event Action? Changed;
    public ConnectedComputers Computers { get; }=new();

    public Visit[] Online { get { lock (gate) return sessions.Values.ToArray(); } }
    public void Begin() { lock (gate) accepting = true; }

    private readonly Queue<DateTime> signupAttempts = new();
    public async Task<int> RequestRegistrationAsync(Signup request)
    {
        if(string.IsNullOrWhiteSpace(request.Name) || request.Name.Length>24 ||
           string.IsNullOrEmpty(request.Password))return 400;
        int generation;
        lock(gate)
        {
            if(!accepting || vault.Current.Owner is null)return 503;
            generation=revision;
            // Bound the total password work even across multiple short-lived connections.
            while(signupAttempts.TryPeek(out var t) && t<DateTime.UtcNow.AddMinutes(-1))signupAttempts.Dequeue();
            if(signupAttempts.Count>=8)return 429;
            signupAttempts.Enqueue(DateTime.UtcNow);
        }
        if(!await hashing.WaitAsync(0))return 429;
        Account candidate;
        try { candidate=Account.Create(request.Name,request.Password,false,false); }
        catch(ArgumentException){return 400;}
        finally { hashing.Release(); }
        lock(gate)
        {
            if(!accepting || generation!=revision)return 503;
            try { vault.Submit(candidate); }
            catch(InvalidOperationException){return 429;}
        }
        Changed?.Invoke();
        return 202;
    }

    public async Task<(Visit? Session, int Status)> SignInAsync(Login request, string address)
    {
        var bucket = address.StartsWith("直连/", StringComparison.Ordinal) ? "直连" : address;
        int generation;
        lock (gate)
        {
            if (!accepting || vault.Current.Owner is null) return (null, 503);
            generation = revision;
            if (!failures.TryGetValue(bucket, out var attempts))
                failures[bucket] = attempts = new();
            while (attempts.TryPeek(out var t) && t < DateTime.UtcNow.AddMinutes(-1)) attempts.Dequeue();
            if (attempts.Count >= 8) return (null, 429);
            attempts.Enqueue(DateTime.UtcNow);
        }

        if (string.IsNullOrWhiteSpace(request.Name) || string.IsNullOrEmpty(request.Password)) return (null, 401);
        Account? account;
        if (!await hashing.WaitAsync(0)) return (null, 429);
        try
        {
            var snapshot = vault.Current;
            account = snapshot.Find(request.Name);
            bool ok = (account ?? snapshot.Owner!).Matches(request.Password);
            if (!ok || account is null) return (null, 401);
        }
        finally { hashing.Release(); }
        var device=request.Device==null ? null : DeviceAuth.Enroll(account,request.Device);
        if(request.Device!=null && device==null)return (null,400);
        Visit visit;
        lock (gate)
        {
            if (!accepting || generation != revision) return (null, 401);
            if (!ReferenceEquals(account, vault.Current.Find(account.Name))) return (null, 401);
            if(device!=null && vault.Current.Devices.Any(d=>d.Id==device.Id&&d.User!=account.Name))return (null,409);
            visit=Open(account,address,device);
            failures.Remove(bucket);
        }
        Changed?.Invoke();
        return (visit, 200);
    }
    private Visit Open(Account account,string address,TrustedDevice? device)
    {
        var v=new Visit(DeviceAuth.Random(),account.Name,address,account.Control,account.Owner){Device=device};
        vault.Update(cfg=>cfg with {
            Devices=device==null?cfg.Devices:[device,..cfg.Devices.Where(d=>d.Id!=device.Id)],
            History=[new Entry(v.Name,address,v.Control,v.Started),..cfg.History.Take(49)]
        });
        if(device!=null)foreach(var previous in sessions.Values.Where(s=>s.Device?.Id==device.Id).ToArray())Drop(previous);
        sessions.Add(v.Token,v);
        return v;
    }

    public string? Challenge(string id, string source)
    {
        if(!DeviceAuth.Hex(id))return null;
        lock(gate)
        {
            if(!accepting || !vault.Current.Devices.Any(d=>d.Id==id))return null;
            foreach(var old in prompts.Where(p=>p.Value.Device==id&&p.Value.Source==source).Select(p=>p.Key).ToArray())
                prompts.Remove(old);
            if(prompts.Count>=1024)return null;
            var value=DeviceAuth.Random();
            prompts.Add(value,new(id,source,Environment.TickCount64+45000));
            return value;
        }
    }
    public Visit? Resume(LoginProof proof,string source,string pin)
    {
        if(!DeviceAuth.Hex(proof.Id)||!DeviceAuth.Hex(proof.Challenge))return null;
        Visit result;
        lock(gate)
        {
            if(!accepting||!prompts.Remove(proof.Challenge,out var prompt)||prompt.Source!=source||
                prompt.Device!=proof.Id||prompt.Deadline<Environment.TickCount64)return null;
            var snapshot=vault.Current;
            var known=snapshot.Devices.SingleOrDefault(d=>d.Id==proof.Id);
            if(known==null || snapshot.Find(known.User) is not { } account || !DeviceAuth.Check(known,proof,pin))return null;
            result=Open(account,source,known with {LastLogin=DateTime.Now});
        }
        Changed?.Invoke();
        return result;
    }
    public void Revoke(string id)
    {
        lock(gate){
            if(!DeviceAuth.Hex(id))return;
            vault.Update(c=>c with {Devices=c.Devices.Where(d=>d.Id!=id).ToArray()});
            foreach(var v in sessions.Values.Where(v=>v.Device?.Id==id||v.Temporary?.Device==id).ToArray())Drop(v);
            foreach(var p in pendingPublic.Values.Where(p=>p.Authority==id).ToArray())pendingPublic.Remove(p.Info.Id);
            foreach(var token in prompts.Where(p=>p.Value.Device==id).Select(p=>p.Key).ToArray())prompts.Remove(token);
        }
        Changed?.Invoke();
    }

    public Visit? Resolve(string token, string address)
    {
        lock (gate)
        {
            if (!sessions.TryGetValue(token, out var v) || v.Ip != address) return null;
            if (DateTime.UtcNow - v.Last > TimeSpan.FromSeconds(55)) return null;
            v.Last = DateTime.UtcNow;
            return v;
        }
    }

    public bool Send(Visit v, Command[] items)
    {
        lock (gate)
        {
            if (!v.Control || !sessions.ContainsKey(v.Token)||v.Temporary?.Access("main").IsCancellationRequested==true) return false;
            bool applied = desktop.Apply(v.Input, items);
            if (applied && v.Activity.CurrentCount == 0) v.Activity.Release();
            return applied;
        }
    }

    private void Drop(Visit v)
    {
        if (!sessions.Remove(v.Token)) return;
        v.Stop.Cancel();
        if(v.Temporary is {} scope){
            foreach(var target in scope.Targets){
                scope.Cancel(target.Id);
                if(!target.Main)_=Computers.Send(v.ViewId,new DesktopRequest(target.Id,"leave","{}"),CancellationToken.None);
            }
        }
        Computers.Remove(v);
        desktop.Release(v.Input);
    }

    public void EndWhere(Func<Visit,bool> matches, bool stop = false)
    {
        lock (gate)
        {
            if (stop) {accepting=false;prompts.Clear();pendingPublic.Clear();}
            revision++;
            foreach (var s in sessions.Values.Where(matches).ToArray()) Drop(s);
        }
        Changed?.Invoke();
    }

    public void Sweep()
    {
        Computers.Sweep();
        bool changed = false;
        lock (gate)
        {
            var now = DateTime.UtcNow;
            PurgePublic();
            int before=sessions.Count;
            RemoveOfflineTargets();
            changed=before!=sessions.Count;
            foreach(var token in prompts.Where(p=>p.Value.Deadline<Environment.TickCount64).Select(p=>p.Key).ToArray())
                prompts.Remove(token);
            foreach (var s in sessions.Values.ToArray())
            {
                if (now - s.Last > TimeSpan.FromSeconds(55)) { Drop(s); changed = true; }
                else if (now - s.Last > TimeSpan.FromSeconds(4)) desktop.Release(s.Input);
            }
            foreach (var ip in failures.Where(p => !p.Value.TryPeek(out var t) || t < now.AddMinutes(-1))
                .Select(p => p.Key).ToArray()) failures.Remove(ip);
        }
        if (changed) Changed?.Invoke();
    }
}
