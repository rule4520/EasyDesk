using EasyDesk;
using System.Net;
using System.Text;

// Provision a new host identity off-line. The first owner is registered later in
// the local Windows UI. This utility never starts a listener or supplies a password.
var path = args is ["--sandbox"] ? Path.GetFullPath(".tools/test-host") :
    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
    "EasyDeskCommunity","AccountsV3");
var vault = new Vault(path);
var desktop = new WindowsDesktop();
var host = new Server(vault,new Sessions(vault,desktop),desktop,path);
var addresses = Route.List(vault.Current);
using var cert = host.Certificate(addresses.Length==0?[new Route(IPAddress.Loopback,8,false,"local")]:addresses);
var instance=Path.GetFullPath(".tools/instance");
Directory.CreateDirectory(instance);
var output=Path.Combine(instance,"host.id");
string pin=LinkCodec.Pin(cert);
if(File.Exists(output) && File.ReadAllText(output).Trim()!=pin)
    throw new InvalidOperationException("This checkout is bound to a different host. Use a fresh checkout on the intended host.");
File.WriteAllText(output,pin,new UTF8Encoding(false));
Console.WriteLine("Host identity ready. Start the Windows application locally to register the owner.");
