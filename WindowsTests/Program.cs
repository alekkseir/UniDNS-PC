using UniDNS;
using System.Security.Cryptography;
using System.Text;

// A disposable GitHub runner only. Never activate a tunnel or change routes.
if (args.Length!=0) return Guard.Run(args);
if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true" || !WireGuardHost.Installed) return 1;
string Key()=>Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
string sample=$"""
    [Interface]
    PrivateKey = {Key()}
    Address = 10.77.0.2/32
    DNS = 10.77.0.1
    [Peer]
    PublicKey = {Key()}
    Endpoint = 192.0.2.1:51820
    AllowedIPs = 0.0.0.0/0, ::/0
    """;
string name;
await using (var guard=new GuardClient())
{
    await guard.Start(CancellationToken.None,true);
    name=await guard.Request("IMPORT "+Convert.ToBase64String(Encoding.UTF8.GetBytes(sample)));
    if (!VpnProfile.ValidId(name)) throw new InvalidOperationException("Import failed: "+name);
}
string path=Path.Combine(Path.GetDirectoryName(WireGuardHost.App)!,"Data","Configurations",name+".conf");
if (!File.Exists(path+".dpapi") || File.Exists(path) || WireGuardHost.Pending!=null) return 2;
Console.WriteLine("PASS  WireGuard imported the temporary profile and removed its plaintext copy.");
File.Delete(path+".dpapi");
return 0;
