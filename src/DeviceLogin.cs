using System.Security.Cryptography.X509Certificates;

namespace EasyDesk;

internal sealed record Enrollment(string Key, string Label, string Platform, string Nonce);
internal sealed record TrustedDevice(string Id,string User,string Label,string Platform,byte[] PublicKey,DateTime LastLogin);
internal sealed record DeviceQuery(string Id);
internal sealed record LoginProof(string Id,string Challenge,string Nonce,string Signature);
internal sealed record DeviceGrant(string Id,string Nonce,bool Owner,string Key,string Signature);

internal static class DeviceAuth
{
    public static bool Hex(string? value) => value is {Length:64} && value.All(char.IsAsciiHexDigit);
    public static string Random() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    public static string KeyId(byte[] key) => Convert.ToHexString(SHA256.HashData(key));
    public static TrustedDevice? Enroll(Account account,Enrollment device)
    {
        if(!Hex(device.Nonce)||device.Platform is not ("Android" or "Windows")||
           device.Label is not {Length:>0 and <=64}||device.Label.Any(char.IsControl)||
           string.IsNullOrWhiteSpace(device.Label)||device.Key is not {Length:>0 and <=200})return null;
        try
        {
            byte[] key=Convert.FromBase64String(device.Key);
            using var verifier=ECDsa.Create();
            verifier.ImportSubjectPublicKeyInfo(key,out int count);
            if(count!=key.Length || verifier.KeySize!=256 ||
               verifier.ExportParameters(false).Curve.Oid.Value != ECCurve.NamedCurves.nistP256.Oid.Value)return null;
            return new(KeyId(key),account.Name,device.Label.Trim(),device.Platform,key,DateTime.Now);
        }
        catch (Exception e) when(e is CryptographicException or FormatException or ArgumentException){return null;}
    }
    public static byte[] LoginMessage(string host,string id,string challenge,string nonce)=>
        Encoding.UTF8.GetBytes($"EasyDesk-login-v5\n{host}\n{id}\n{challenge}\n{nonce}");

    public static bool Check(TrustedDevice device, LoginProof proof,string pin)
    {
        if(device.Id!=proof.Id||!Hex(proof.Nonce)||!Hex(proof.Challenge)||
            proof.Signature is not {Length:>0 and <=128})return false;
        try
        {
            using var verifier=ECDsa.Create();
            verifier.ImportSubjectPublicKeyInfo(device.PublicKey,out _);
            return verifier.VerifyData(LoginMessage(pin,proof.Id,proof.Challenge,proof.Nonce),
                Convert.FromBase64String(proof.Signature),HashAlgorithmName.SHA256,DSASignatureFormat.Rfc3279DerSequence);
        }
        catch(Exception e) when(e is CryptographicException or FormatException or ArgumentException){return false;}
    }
    private static byte[] GrantMessage(string id,string nonce,bool owner)=>
        Encoding.UTF8.GetBytes($"EasyDesk-role-v5\n{id}\n{nonce}\n{(owner?"owner":"guest")}");
    public static DeviceGrant Grant(X509Certificate2 cert, TrustedDevice device, string nonce,bool owner)
    {
        using var rsa=cert.GetRSAPrivateKey()!;
        byte[] signature=rsa.SignData(GrantMessage(device.Id,nonce,owner),HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
        return new(device.Id,nonce,owner,Convert.ToBase64String(rsa.ExportSubjectPublicKeyInfo()),Convert.ToBase64String(signature));
    }
    public static bool ValidateGrant(DeviceGrant grant,string pin,string id,string nonce)
    {
        if(!Hex(nonce)||grant.Id!=id||grant.Nonce!=nonce||grant.Key is not { Length:>0 and <=1024 }||
            grant.Signature is not {Length:>0 and <=1024})return false;
        try
        {
            byte[] key=Convert.FromBase64String(grant.Key);
            var fingerprint=Convert.ToBase64String(SHA256.HashData(key)).TrimEnd('=').Replace('+','-').Replace('/','_');
            if(fingerprint!=pin)return false;
            using var rsa=RSA.Create();
            rsa.ImportSubjectPublicKeyInfo(key,out int length);
            return length==key.Length && rsa.VerifyData(GrantMessage(id,nonce,grant.Owner),
                Convert.FromBase64String(grant.Signature),HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
        }
        catch(Exception e) when(e is CryptographicException or FormatException or ArgumentException){return false;}
    }
}

// One per-user, per-account-host signing key. Only the public key crosses the application bridge.
internal sealed class WindowsLogin : IDisposable
{
    private readonly string path, pin;
    private ECDsa? key;
    private bool remembered;
    private string nonce="";
    public bool VerifiedOwner {get;private set;}
    public bool Paused {get;private set;}
    public bool Remembered => remembered && key!=null;
    private sealed record Saved(byte[] Key,bool Paused);
    public WindowsLogin(string directory,string hostPin)
    {
        pin=hostPin;
        if(pin.Length!=43||!pin.All(c=>char.IsAsciiLetterOrDigit(c)||c is '-' or '_'))throw new InvalidDataException("无效的主机身份");
        Directory.CreateDirectory(directory);
        path=Path.Combine(directory,pin+".bin");
        if(!File.Exists(path))return;
        try{
            var stored=JsonSerializer.Deserialize<Saved>(Vault.Unseal(File.ReadAllBytes(path)));
            if(stored==null||stored.Key.Length==0)return;
            key=ECDsa.Create();
            try{key.ImportPkcs8PrivateKey(stored.Key,out _);}
            finally{CryptographicOperations.ZeroMemory(stored.Key);}
            Paused=stored.Paused;
            remembered=true;
        }
        catch(Exception e) when(e is CryptographicException or IOException or JsonException or ArgumentException){
            key?.Dispose();key=null;
        }
    }
    public Enrollment Prepare()
    {
        key??=ECDsa.Create(ECCurve.NamedCurves.nistP256);
        nonce=DeviceAuth.Random();
        return new(Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()),Environment.MachineName,"Windows",nonce);
    }
    public string Id=>key==null?"":DeviceAuth.KeyId(key.ExportSubjectPublicKeyInfo());
    public LoginProof Prove(string challenge)
    {
        if(!Remembered||!DeviceAuth.Hex(challenge))throw new InvalidOperationException();
        nonce=DeviceAuth.Random();
        var signature=key!.SignData(DeviceAuth.LoginMessage(pin,Id,challenge,nonce),
            HashAlgorithmName.SHA256,DSASignatureFormat.Rfc3279DerSequence);
        return new(Id,challenge,nonce,Convert.ToBase64String(signature));
    }
    public bool Accept(DeviceGrant grant)
    {
        if(key==null||!DeviceAuth.ValidateGrant(grant,pin,Id,nonce))return false;
        nonce="";
        Store(Paused);
        VerifiedOwner=grant.Owner;
        return true;
    }
    public void ClearAccess(){VerifiedOwner=false;nonce="";}
    public void SetPaused(bool paused)
    {
        if(!VerifiedOwner||!Remembered)throw new InvalidOperationException();
        if(Paused!=paused)Store(paused);
    }
    private void Store(bool paused)
    {
        byte[] data=key!.ExportPkcs8PrivateKey();
        try{
            byte[] bytes=JsonSerializer.SerializeToUtf8Bytes(new Saved(data,paused));
            try{Vault.Seal(path,bytes);}
            finally{CryptographicOperations.ZeroMemory(bytes);}
            Paused=paused;remembered=true;
        }
        finally{CryptographicOperations.ZeroMemory(data);}
    }
    public void Forget()
    {
        Dispose();
        remembered=false;Paused=false;
        if(File.Exists(path))Vault.Seal(path,JsonSerializer.SerializeToUtf8Bytes(new Saved([],false)));
    }
    public void Dispose(){ClearAccess();key?.Dispose();key=null;}
}
