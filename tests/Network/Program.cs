using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using ParcToolkit.Network;

// Relevé réel : dotnet run --project tests/Network -- chemin\releve-switch.txt
var failed = 0;
void Check(string name, bool ok, object? got = null) { Console.WriteLine($"{(ok ? "OK   " : "ECHEC")} {name}{(ok ? "" : " -> " + got)}"); if (!ok) failed++; }
var known = new Dictionary<string, (string, string)> { ["02:00:5E:00:00:35"] = ("192.0.2.35", "PC-ESSAI-35") };

if (args.Length == 1 && File.Exists(args[0]))
{
    using var real = new FakeSwitch(args[0]);
    var conf = new SwitchConf { Host = "127.0.0.1", Port = real.Port, Community = "essai" };
    var j = await SwitchJob.RunAsync(new[] { conf }, known, false, Console.WriteLine, default);
    foreach (var e in j.Errors) Console.WriteLine("ERREUR " + e.Value);
    foreach (var r in j.Results.Values) { foreach (var w in r.Warnings) Console.WriteLine("! " + w); foreach (var p in r.Ports) Console.WriteLine($"{p.Name,-12} {p.StateText,-10} VLAN {p.VlanText,-12} {p.Role,-16} {p.Poe,-22} {p.Macs.Count,3} MAC  {p.DeviceType}  {p.NeighborText}"); }
    return j.Errors.Count;
}

using (var sw = new FakeSwitch(Path.Combine(AppContext.BaseDirectory, "data", "switch-simule.txt")))
{
    var conf = new SwitchConf { Host = "127.0.0.1", Port = sw.Port, Community = "essai" };
    var j = await SwitchJob.RunAsync(new[] { conf }, known, false, _ => { }, default);
    Check("switch lu sans erreur", j.Errors.Count == 0 && j.Results.Count == 1, string.Join(";", j.Errors.Values));
    var net = new NetworkData();
    net.Replace(j.Results, DateTime.Now);
    SwitchPort P(string n) => net.Ports.Single(p => p.Name == n);
    Check("ports physiques et agrégat, sans interface VLAN", net.Ports.Count == 8, net.Ports.Count);
    Check("modèle et version", conf.Version_ == "15.2(7)E3" && conf.Model.StartsWith("C2960X"), conf.Model + conf.Version_);
    Check("MAC propres au switch ignorées", P("Gi1/0/1").Macs.Count == 1, P("Gi1/0/1").Macs.Count);
    Check("IP par la table ARP", P("Gi1/0/1").Macs[0].Ip == "192.0.2.34", P("Gi1/0/1").Macs[0].Ip);
    Check("IP et nom par les fiches", P("Gi1/0/2").Macs.Any(m => m.Host == "PC-ESSAI-35" && m.Ip == "192.0.2.35"));
    Check("téléphone avec PC derrière", P("Gi1/0/2").Type == "Téléphone IP + PC" && P("Gi1/0/2").Vlan == "10 (voix 20)", P("Gi1/0/2").Type + P("Gi1/0/2").Vlan);
    Check("PoE par membre de pile", P("Gi1/0/2").Poe.Contains("Alimenté") && P("Gi2/0/1").Poe.Contains("Défaut"), P("Gi1/0/2").Poe + P("Gi2/0/1").Poe);
    Check("borne Cisco AIR- non prise pour un switch", P("Gi1/0/3").Type == "Borne Wi-Fi" && !P("Gi1/0/3").Uplink, P("Gi1/0/3").Type);
    Check("agrégat et son membre = uplink", P("Po1").Uplink && P("Gi1/0/49").Uplink);
    Check("voisin switch proposé, borne exclue", j.NewNeighbors.SequenceEqual(new[] { "192.0.2.1" }), string.Join(",", j.NewNeighbors));
    Check("port libre depuis 60 jours", P("Gi1/0/4").State == "Libre" && (int)P("Gi1/0/4").SinceDays == 60, P("Gi1/0/4").SinceDays);
    Check("port désactivé", P("Gi2/0/2").State == "Désactivé");
    Check("poste localisé avec certitude", net.Locate(new[] { "02-00-5E-00-00-34" }) is { Certain: true, Port.Name: "Gi1/0/1" });
    Check("derrière un uplink : pas de certitude", net.Locate(new[] { "02:00:5E:00:00:60" }) is { Certain: false });
    Check("MAC inconnue", net.Locate(new[] { "02:00:5E:00:00:FE" }) == null);
    net.Replace(j.Results, DateTime.Now);
    Check("second relevé sans doublon", net.Ports.Count == 8);
    var bad = await SwitchJob.RunAsync(new[] { new SwitchConf { Host = "127.0.0.1", Port = sw.Port, Community = "faux" } }, known, false, _ => { }, default);
    Check("mauvaise community signalée", bad.Errors.Count == 1 && bad.Results.Count == 0);
}

using (var pr = new FakeSwitch(Path.Combine(AppContext.BaseDirectory, "data", "imprimante-couleur.txt")))
{
    var s = PrinterReader.Read("127.0.0.1", "essai", pr.Port, 600);
    Check("imprimante : modèle, série, compteur", s.Model == "Modele Couleur 400" && s.Serial == "DEMO123" && s.Pages == 48213, $"{s.Model} {s.Serial} {s.Pages}");
    Check("imprimante : quatre encres et leurs couleurs", string.Join(" ", s.Inks.Select(i => i.Color + i.Percent)) == "K50 C8 M100 J0", string.Join(" ", s.Inks.Select(i => i.Color + i.Percent)));
    Check("imprimante : bac et tambour hors des encres", s.Supplies.Count == 6 && s.Supplies[4].Kind == "déchets" && s.Supplies[5].Kind == "usure" && s.Lowest == 0);
    Check("imprimante : bourrage signalé", s.Errors == "bourrage", s.Errors);
    var refused = false;
    try { PrinterReader.Read("127.0.0.1", "faux", pr.Port, 200); } catch (SnmpException) { refused = true; }
    Check("imprimante : mauvaise community signalée", refused);
}
using (var pr = new FakeSwitch(Path.Combine(AppContext.BaseDirectory, "data", "imprimante-ancienne.txt")) { OnlyV1 = true })
{
    var s = PrinterReader.Read("127.0.0.1", "essai", pr.Port, 300);
    Check("vieille imprimante SNMP v1 sans pourcentage", s.Inks.Count == 1 && s.Inks[0] is { Percent: null, State: "OK", Color: "K", Name: "Toner noir économique" } && s.Lowest == 101 && s.Pages == 900, s.Inks.FirstOrDefault()?.Tip);
}
using (var sw = new FakeSwitch(Path.Combine(AppContext.BaseDirectory, "data", "switch-simule.txt")))
{
    var why = "";
    try { PrinterReader.Read("127.0.0.1", "essai", sw.Port, 300); } catch (SnmpException e) { why = e.Message; }
    Check("un switch n'est pas une imprimante", why.Contains("pas une imprimante"), why);
}
using (var n = new FakeSwitch(Path.Combine(AppContext.BaseDirectory, "data", "nas-qnap.txt")))
{
    var s = NasReader.Read("127.0.0.1", "essai", n.Port, 400);
    Check("QNAP : nom, modèle, place", s.Name == "NAS-ESSAI" && s.Model == "TS-000" && s.Volumes.Count == 1 && s.Volumes[0].PercentText == "94 %" && s.Volumes[0].FreeText == "679 Go", $"{s.Name} {s.Model} {s.Volumes.FirstOrDefault()?.PercentText} {s.Volumes.FirstOrDefault()?.FreeText}");
    Check("QNAP : baie vide ignorée, disque fatigué signalé", s.Disks.Count == 2 && s.Disks[0].Temp == "38 °C" && s.Alerts().Count(a => a.Error) == 1 && s.Alerts().Count == 2, string.Join(" ; ", s.Alerts().Select(a => a.Text)));
}
using (var n = new FakeSwitch(Path.Combine(AppContext.BaseDirectory, "data", "nas-synology.txt")))
{
    var s = NasReader.Read("127.0.0.1", "essai", n.Port, 400);
    Check("Synology : modèle, volume dégradé, disque en panne", s.Model == "DS000+ DSM 7.3" && s.Volumes[0].PercentText == "75 %" && s.Alerts().Count(a => a.Error) == 2, s.Model + string.Join(" ; ", s.Alerts().Select(a => a.Text)));
}
using (var sw = new FakeSwitch(Path.Combine(AppContext.BaseDirectory, "data", "switch-simule.txt")))
{
    var why = "";
    try { NasReader.Read("127.0.0.1", "essai", sw.Port, 300); } catch (SnmpException e) { why = e.Message; }
    Check("un switch n'est pas un NAS", why.Contains("aucun volume"), why);
}
Check("page web : aucun port ouvert", await WebAccess.ProbeAsync("127.0.0.1") is "" or "http" or "https");

const string xml = "<?xml version=\"1.0\"?><!DOCTYPE nmaprun><nmaprun><host><status state=\"up\"/><address addr=\"192.0.2.90\" addrtype=\"ipv4\"/><address addr=\"02:00:5e:00:00:90\" addrtype=\"mac\" vendor=\"Hikvision\"/><ports><port protocol=\"tcp\" portid=\"554\"><state state=\"open\"/><service name=\"rtsp\"/></port></ports></host>";
var f = Path.GetTempFileName();
File.WriteAllText(f, xml);
var hosts = new Dictionary<string, NmapHost>();
Check("XML nmap interrompu lu", NmapParser.Parse(f, hosts, new StringBuilder()) == 1);
File.Delete(f);
var n2 = new NetworkData();
n2.Merge(hosts.Values);
Check("caméra reconnue", n2.Devices[0].Type == "Caméra IP" && n2.Devices[0].Ports.Contains("554"), n2.Devices[0].Type);
n2.SetReference();
n2.Merge(new[] { new NmapHost { Ip = "192.0.2.91", Mac = "02:00:5E:00:00:90" }, new NmapHost { Ip = "192.0.2.92", Mac = "02:00:5E:00:00:92" } });
Check("même MAC, nouvelle IP : même appareil, type et ports gardés", n2.Devices.Count == 2 && n2.Devices[0] is { Ip: "192.0.2.91", Type: "Caméra IP", IsNew: false } && n2.Devices[0].Ports.Contains("554"));
n2.Devices[1].Type = "Imprimante"; n2.Devices[1].TypeFixed = true;
var web = new NmapHost { Ip = "192.0.2.92", Mac = "02:00:5E:00:00:92" };
web.Ports["tcp/443"] = new NmapPort { Proto = "tcp", Port = "443", State = "open" };
n2.Merge(new[] { web });
Check("type choisi à la main gardé, https retenu", n2.Devices[1] is { Type: "Imprimante", Web: "https" }, n2.Devices[1].Type + n2.Devices[1].Web);
Check("nouvel appareil signalé", n2.Devices[1].IsNew);
Check("recherche MAC toutes écritures", MacAddress.Contains("02:00:5E:00:00:90", "0200.5e00.0090") && MacAddress.Contains("02:00:5E:00:00:90", "5e-00-00") && !MacAddress.Contains("19:21:68:10:00:00", "192.168.10"));
var lib = new List<NmapScript> { new() { Name = "smb-brute", Categories = { "intrusive", "brute" } }, new() { Name = "http-title", Categories = { "safe" } } };
{
    var m = new NetworkData();
    NmapHost H(params (string P, string S)[] ports) { var h = new NmapHost { Ip = "192.0.2.80", Mac = "02:00:5E:00:00:80" }; foreach (var (p, s) in ports) { var x = p.Split('/'); h.Ports[p] = new NmapPort { Proto = x[0], Port = x[1], State = "open", Service = s }; } return h; }
    m.Merge(new[] { H(("udp/5060", "sip")) });
    var second = new[] { H(("tcp/80", "http")) };
    m.Merge(second);
    Check("scan ciblé : téléphone reste un téléphone, ports cumulés", m.Devices[0] is { Type: "Téléphone IP", Ports: "80 http, U:5060 sip" }, m.Devices[0].Type + " / " + m.Devices[0].Ports);
    Check("résumé par type", m.Summary(second) == "1 Téléphone IP", m.Summary(second));
    Check("journal nmap sans empreintes", !NmapRunner.Useful("|     X-Frame-Options: SAMEORIGIN") && !NmapRunner.Useful("80/tcp    open  http?") && NmapRunner.Useful("Nmap scan report for 192.0.2.1"));
    var pr = new NmapHost { Vendor = "Brother industries" }; pr.HostScripts.Add("http-title: Brother MFC Wi-Fi Direct");
    Check("imprimante Wi-Fi non prise pour une borne", Classifier.Classify(pr) == "Imprimante", Classifier.Classify(pr));
}
string TypeOf(string vendor, string host = "") => Classifier.Classify(new NmapHost { Vendor = vendor, Hostname = host });
Check("bornes Wi-Fi reconnues", TypeOf("Ruckus Wireless") == "Borne Wi-Fi" && TypeOf("Fortinet", "FAP-231F") == "Borne Wi-Fi" && TypeOf("Fortinet", "FGT60F") == "Équipement réseau" && TypeOf("Yealink", "tel-204") == "Téléphone IP", TypeOf("Fortinet", "FAP-231F"));

Check("AnyDesk : identifiant seul", AnyDeskConf.Parse(new[] { "ad.anynet.pwd_hash=SECRET", "ad.anynet.id=987654321", "ad.anynet.alias=pc@ad" }) == ("987654321", "pc@ad") && AnyDeskConf.Parse(new[] { "ad.anynet.id=12 & calc" }).Id == "");
foreach (var bad in new[] { @"C:\Windows", @"c:\WINDOWS\Temp", @"C:\Windows. \x", @"C:\WINDOW~1\x", @"C:\Temp\..\Windows", @"Temp", @"\\srv\part", @"C:\a|b", @"C:\Temp\x:y" })
    Check("destination refusée " + bad, FileSender.CheckFolder(bad) != null);
Check("destination acceptée", FileSender.CheckFolder(@"C:\Outils\Modèles") == null && FileSender.CheckFolder(@"D:\") == null);
{
    var root = Directory.CreateTempSubdirectory("ptk").FullName;
    string Root(string pc, char drive) => Path.Combine(root, pc, drive.ToString());
    foreach (var pc in new[] { "PC1", "PC2" }) Directory.CreateDirectory(Path.Combine(root, pc, "C", "Users", "Public", "Desktop"));
    Directory.CreateDirectory(Path.Combine(root, "PC1", "C", "Users", "c.leroy.DOM", "Desktop"));
    var src = Path.Combine(root, "note.txt"); File.WriteAllText(src, "nouveau");
    var old = Path.Combine(root, "PC2", "C", "Users", "Public", "Desktop", "note.txt"); File.WriteAllText(old, "ancien");
    var send = new FileSender(Root);
    var a = await send.SendAsync("PC1", "", new[] { src }, FileTarget.PublicDesktop, "", false, default);
    Check("fichier envoyé", a.Ok && File.ReadAllText(Path.Combine(root, "PC1", "C", "Users", "Public", "Desktop", "note.txt")) == "nouveau", a.Message);
    var b = await send.SendAsync("PC2", "", new[] { src }, FileTarget.PublicDesktop, "", false, default);
    Check("fichier existant gardé", File.ReadAllText(old) == "ancien" && b.Message.Contains("déjà"), b.Message);
    var c = await send.SendAsync("PC2", "", new[] { src }, FileTarget.PublicDesktop, "", true, default);
    Check("remplacement : ancien renommé", c.Ok && File.ReadAllText(old) == "nouveau" && Directory.GetFiles(Path.GetDirectoryName(old)!).Length == 2, c.Message);
    var u = await send.SendAsync("PC1", @"DOM\c.leroy", new[] { src }, FileTarget.UserDesktop, "", false, default);
    Check("Bureau de l'utilisateur, profil suffixé du domaine", u.Ok && File.Exists(Path.Combine(root, "PC1", "C", "Users", "c.leroy.DOM", "Desktop", "note.txt")), u.Message);
    var x = await send.SendAsync("PC2", "", new[] { src }, FileTarget.UserDesktop, "", false, default);
    Check("Bureau sans utilisateur connu : refus clair", !x.Ok && x.Message.Contains("utilisateur"), x.Message);
    var y = await send.SendAsync("PC1", "", new[] { src }, FileTarget.Folder, @"C:\Outils\Neuf", false, default);
    Check("dossier créé au besoin", y.Ok && File.Exists(Path.Combine(root, "PC1", "C", "Outils", "Neuf", "note.txt")), y.Message);
    var w = await send.SendAsync("PC1", "", new[] { src }, FileTarget.Folder, @"C:\Windows\Temp", false, default);
    Check("C:\\Windows refusé même en direct", !w.Ok, w.Message);
    Check("aucun fichier partiel", Directory.GetFiles(root, "*.ptk-partiel", SearchOption.AllDirectories).Length == 0);
    Directory.Delete(root, true);
}
// Réveil par le réseau : qui envoie le signal
var wake = new[] { new WakeHost("PC-A", "192.0.2.10", 1, false), new WakeHost("PC-B", "192.0.2.11", 2, true), new WakeHost("PC-C", "192.0.2.12", 2, false), new WakeHost("PC-D", "192.0.2.13", 0, false), new WakeHost("PC-E", "198.51.100.9", 2, false), new WakeHost("PC-F", "192.0.2.14", 2, false), new WakeHost("PC-G", "", 2, false) };
Check("réveil : relais du même réseau, WinRM et fixe d'abord, jamais la cible", WakePlan.Relays("192.0.2.60", wake, new[] { "pc-f" }).SequenceEqual(new[] { "PC-C", "PC-B", "PC-A" }), string.Join(",", WakePlan.Relays("192.0.2.60", wake, new[] { "pc-f" })));
Check("réveil : aucun relais ailleurs ni sans adresse", WakePlan.Relays("203.0.113.5", wake, Array.Empty<string>()).Count == 0 && WakePlan.Relays("", wake, Array.Empty<string>()).Count == 0);
Check("réveil : vrai masque respecté", WakePlan.InNets("192.0.3.7", new[] { "192.0.2.50/23" }) && !WakePlan.InNets("192.0.3.7", new[] { "192.0.2.50/24" }) && !WakePlan.InNets("192.0.2.200", new[] { "192.0.2.50/25" }) && !WakePlan.InNets("", new[] { "192.0.2.50/24" }) && WakePlan.InNets("192.0.2.5", new[] { "192.0.2.5/32" }));
Check("scripts intrusifs repérés", NmapRunner.RiskyScripts("-p 445 --script=smb-*,http-title", lib).SequenceEqual(new[] { "smb-brute" }) && NmapRunner.RiskyScripts("--script vuln", lib).Count == 1 && NmapRunner.RiskyScripts("--script http-title", lib).Count == 0);
Check("arguments nmap", NmapRunner.BuildArgs(ScanProfiles.All[0], "192.0.2.0/24") == "-sn -PR -PE -PS22,80,443,3389 -PA80 -T4 192.0.2.0/24", NmapRunner.BuildArgs(ScanProfiles.All[0], "192.0.2.0/24"));

if (NmapRunner.Find("") is { Length: > 0 } nmap)
{
    var r = await NmapRunner.RunAsync(nmap, "-sT -Pn -p 1 127.0.0.1", _ => { }, _ => { }, default);
    Check("nmap réel", r.Code == 0 && r.Hosts.Count == 1, r.Code);
    using var stop = new CancellationTokenSource(1500);
    var t = DateTime.Now;
    await NmapRunner.RunAsync(nmap, "-sT -Pn -p- --max-rate 5 127.0.0.1", _ => { }, _ => { }, stop.Token);
    Check("arrêt de nmap", (DateTime.Now - t).TotalSeconds < 15);
}
else Console.WriteLine("IGNORÉ nmap réel : nmap absent");
if (Environment.GetEnvironmentVariable("PTK_SNMPV3_PORT") is { } v3)
{
    using var c = new SnmpClient(new SnmpCreds { Host = "127.0.0.1", Port = int.Parse(v3), Version = 3, User = "lecteur", AuthPass = "authsecret1", PrivPass = "privsecret1" });
    Check("SNMPv3 SHA + AES", c.Get("1.3.6.1.2.1.1.1.0")[0].AsString().StartsWith("Cisco"));
}
Console.WriteLine(failed == 0 ? "Tout est bon." : $"{failed} échec(s).");
return failed;
