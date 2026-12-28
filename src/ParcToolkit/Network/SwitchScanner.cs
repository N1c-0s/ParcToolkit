// Collecte des switchs (Cisco Catalyst + MIB standard), reprise de SwitchMap (ScanTool).
#nullable disable
// SwitchMap - collecte des informations des switchs (Cisco Catalyst + MIB standard)
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace ParcToolkit.Network
{
    // ------------------------------------------------------------------ modèle
    class SwitchConf
    {
        public string Name = "", Host = "";
        public int Port = 161, Version = 2;
        public string Community = "public", User = "", AuthProto = "SHA", AuthPass = "", PrivProto = "AES", PrivPass = "";
        public bool ArpOnly;        // routeur / cœur L3 : on ne lit que la table ARP
        public bool Enabled = true;

        // résultats
        public string SysName = "", SysDescr = "", Model = "", Status = "", Version_ = "";
        public long UpTimeTicks;
        public DateTime LastScan;
        public int PortCount, PortsUp, MacCount;

        public string Label { get { return Name.Length > 0 ? Name : (SysName.Length > 0 ? SysName : Host); } }
        public string Key { get { return Host + ":" + Port; } }

        public SnmpCreds Creds(int timeout = 2000)
        {
            return new SnmpCreds
            {
                Host = Host, Port = Port, Version = Version, Community = Community, User = User,
                AuthProto = AuthProto, AuthPass = AuthPass, PrivProto = PrivProto, PrivPass = PrivPass,
                TimeoutMs = timeout, Retries = 1
            };
        }

        public SwitchConf CloneCreds(string host)
        {
            return new SwitchConf
            {
                Host = host, Port = Port, Version = Version, Community = Community, User = User,
                AuthProto = AuthProto, AuthPass = AuthPass, PrivProto = PrivProto, PrivPass = PrivPass
            };
        }
    }

    class RawMac
    {
        public string Mac = "";
        public int Vlan;
        public RawPort Port;
        public string Ip = "", Host = "", Vendor = "", Type = "";
    }

    class RawPort
    {
        public SwitchConf Sw;
        public int IfIndex, IfType, Oper, Admin;
        public string Name = "", Descr = "", Alias = "";
        public long SpeedMbps, LastChange;
        public int Vlan, VoiceVlan;
        public bool Trunk;
        public string Channel = "", Poe = "";
        public string NbName = "", NbPort = "", NbPlatform = "", NbIp = "", NbProto = "";
        public bool NbSwitch, NbPhone, NbAp;
        public List<RawMac> Macs = new List<RawMac>();
        public string Role = "Accès", DeviceType = "";

        public bool IsUplink { get { return Role.StartsWith("Uplink") || Role.StartsWith("Membre"); } }
        public bool Up { get { return Oper == 1; } }
        public bool Shutdown { get { return Admin == 2; } }

        /// Durée depuis le dernier changement d'état (secondes), bornée par l'uptime.
        public double SinceChangeSec
        {
            get
            {
                long up = Sw.UpTimeTicks;
                if (up <= 0) return -1;
                long d = up - LastChange;
                if (d < 0) d = up;
                return d / 100.0;
            }
        }

        public string StateText
        {
            get
            {
                if (Shutdown) return "Désactivé";
                if (Oper == 1) return "Connecté";
                if (Oper == 7) return "Absent";
                return "Libre";
            }
        }

        public string SpeedText
        {
            get
            {
                if (!Up || SpeedMbps <= 0) return "";
                if (SpeedMbps >= 1000) return (SpeedMbps / 1000) + " G";
                return SpeedMbps + " M";
            }
        }

        public string VlanText
        {
            get
            {
                if (Channel.Length > 0) return "→ " + Channel;
                if (Trunk) return "Trunk";
                string s = Vlan > 0 ? Vlan.ToString() : "";
                if (VoiceVlan > 0 && VoiceVlan < 4095) s += " (voix " + VoiceVlan + ")";
                return s;
            }
        }

        public string NeighborText
        {
            get
            {
                if (NbName.Length == 0) return "";
                return NbName + (NbPort.Length > 0 ? " [" + NbPort + "]" : "") + (NbPlatform.Length > 0 ? " — " + NbPlatform : "");
            }
        }
    }

    class ScanResult
    {
        public List<RawPort> Ports = new List<RawPort>();
        public List<KeyValuePair<string, string>> Arp = new List<KeyValuePair<string, string>>(); // mac, ip
        public List<string> NeighborSwitchIps = new List<string>();
        public List<string> Warnings = new List<string>();
    }

    // ------------------------------------------------------------------ OID
    static class O
    {
        public const string SysDescr = "1.3.6.1.2.1.1.1.0", SysUpTime = "1.3.6.1.2.1.1.3.0", SysName = "1.3.6.1.2.1.1.5.0";
        public const string IfDescr = "1.3.6.1.2.1.2.2.1.2", IfType = "1.3.6.1.2.1.2.2.1.3", IfAdmin = "1.3.6.1.2.1.2.2.1.7",
                            IfOper = "1.3.6.1.2.1.2.2.1.8", IfLastChange = "1.3.6.1.2.1.2.2.1.9";
        public const string IfName = "1.3.6.1.2.1.31.1.1.1.1", IfHighSpeed = "1.3.6.1.2.1.31.1.1.1.15", IfAlias = "1.3.6.1.2.1.31.1.1.1.18";
        public const string VtpVlanState = "1.3.6.1.4.1.9.9.46.1.3.1.1.2", VtpVlanName = "1.3.6.1.4.1.9.9.46.1.3.1.1.4";
        public const string VmVlan = "1.3.6.1.4.1.9.9.68.1.2.2.1.2", VmVoiceVlan = "1.3.6.1.4.1.9.9.68.1.5.1.1.1";
        public const string TrunkStatus = "1.3.6.1.4.1.9.9.46.1.6.1.1.14";
        public const string BasePortIfIndex = "1.3.6.1.2.1.17.1.4.1.2";
        public const string FdbPort = "1.3.6.1.2.1.17.4.3.1.2", FdbStatus = "1.3.6.1.2.1.17.4.3.1.3";
        public const string QFdbPort = "1.3.6.1.2.1.17.7.1.2.2.1.2", QPvid = "1.3.6.1.2.1.17.7.1.4.5.1.1";
        public const string Cdp = "1.3.6.1.4.1.9.9.23.1.2.1.1";
        public const string LldpRem = "1.0.8802.1.1.2.1.4.1.1", LldpRemMan = "1.0.8802.1.1.2.1.4.2.1.3", LldpLocPortId = "1.0.8802.1.1.2.1.3.7.1.3";
        public const string PoeDetect = "1.3.6.1.2.1.105.1.1.1.6", PoeClass = "1.3.6.1.2.1.105.1.1.1.10";
        public const string LagAttached = "1.2.840.10006.300.43.1.2.1.1.13";
        public const string ArpPhys = "1.3.6.1.2.1.4.22.1.2";
    }

    // ------------------------------------------------------------------ collecte
    static class SwitchScanner
    {
        static Dictionary<int, SnmpVar> ByIndex(List<SnmpVar> l, string root)
        {
            var d = new Dictionary<int, SnmpVar>();
            foreach (var v in l) { int i; if (int.TryParse(v.Suffix(root), out i)) d[i] = v; }
            return d;
        }

        static List<SnmpVar> TryWalk(SnmpClient c, string oid, ScanResult r, string what, int vlan = 0)
        {
            try { return c.Walk(oid, vlan); }
            catch (SnmpException e) { if (what != null) r.Warnings.Add(what + " : " + e.Message); return new List<SnmpVar>(); }
        }

        public static string MacFromOid(string suffix)
        {
            var p = suffix.Split('.');
            if (p.Length < 6) return "";
            return string.Join(":", p.Skip(p.Length - 6).Select(x => int.Parse(x).ToString("X2")));
        }

        public static string MacFromBytes(byte[] b)
        {
            if (b == null || b.Length != 6) return "";
            return BitConverter.ToString(b).Replace("-", ":");
        }

        public static ScanResult Scan(SwitchConf sw, Action<string> log, Func<bool> cancel)
        {
            var r = new ScanResult();
            using (var c = new SnmpClient(sw.Creds()))
            {
                var sys = c.Get(O.SysDescr, O.SysUpTime, O.SysName);
                sw.SysDescr = sys[0].IsEnd ? "" : sys[0].AsString();
                sw.UpTimeTicks = sys[1].IsEnd ? 0 : sys[1].AsLong();
                sw.SysName = sys[2].IsEnd ? "" : sys[2].AsString();
                var mm = Regex.Match(sw.SysDescr, @"\((C\d+[^)]*)\)");
                var mv = Regex.Match(sw.SysDescr, @"Version\s+([^\s,]+)");
                sw.Model = mm.Success ? mm.Groups[1].Value : (sw.SysDescr.Split('\n')[0].Length > 60 ? sw.SysDescr.Substring(0, 60) : sw.SysDescr.Split('\n')[0]);
                sw.Version_ = mv.Success ? mv.Groups[1].Value : "";
                log(sw.Label + " : " + sw.Model + " " + sw.Version_);

                // ---- ARP (utile pour les routeurs / switchs L3)
                foreach (var v in TryWalk(c, O.ArpPhys, r, null))
                {
                    var p = v.Suffix(O.ArpPhys).Split('.');
                    if (p.Length < 5) continue;
                    string ip = string.Join(".", p.Skip(p.Length - 4));
                    string mac = MacFromBytes(v.Data);
                    if (mac.Length > 0 && mac != "00:00:00:00:00:00" && mac != "FF:FF:FF:FF:FF:FF") r.Arp.Add(new KeyValuePair<string, string>(mac, ip));
                }
                if (sw.ArpOnly) { log(sw.Label + " : " + r.Arp.Count + " entrées ARP"); return r; }
                if (cancel()) return r;

                // ---- interfaces
                var names = ByIndex(c.Walk(O.IfName), O.IfName);
                var descr = ByIndex(TryWalk(c, O.IfDescr, r, null), O.IfDescr);
                var types = ByIndex(TryWalk(c, O.IfType, r, null), O.IfType);
                var alias = ByIndex(TryWalk(c, O.IfAlias, r, null), O.IfAlias);
                var oper = ByIndex(TryWalk(c, O.IfOper, r, null), O.IfOper);
                var admin = ByIndex(TryWalk(c, O.IfAdmin, r, null), O.IfAdmin);
                var speed = ByIndex(TryWalk(c, O.IfHighSpeed, r, null), O.IfHighSpeed);
                var last = ByIndex(TryWalk(c, O.IfLastChange, r, null), O.IfLastChange);
                var ports = new Dictionary<int, RawPort>();
                foreach (var kv in names)
                {
                    int idx = kv.Key;
                    int t = types.ContainsKey(idx) ? (int)types[idx].AsLong() : 0;
                    string n = kv.Value.AsString();
                    bool phys = t == 6 || t == 117 || t == 62 || t == 69 || t == 161 ||
                                Regex.IsMatch(n, @"^(Gi|Fa|Te|Tw|Fo|Hu|Twe|Po|Eth|ge-|xe-|et-)", RegexOptions.IgnoreCase);
                    if (!phys || Regex.IsMatch(n, @"^(Vl|Nu|Lo|St|Tu|Ap|CPU)", RegexOptions.IgnoreCase) || n.StartsWith("Fa0") && n == "Fa0") continue;
                    ports[idx] = new RawPort
                    {
                        Sw = sw, IfIndex = idx, IfType = t, Name = n,
                        Descr = descr.ContainsKey(idx) ? descr[idx].AsString() : "",
                        Alias = alias.ContainsKey(idx) ? alias[idx].AsString() : "",
                        Oper = oper.ContainsKey(idx) ? (int)oper[idx].AsLong() : 0,
                        Admin = admin.ContainsKey(idx) ? (int)admin[idx].AsLong() : 0,
                        SpeedMbps = speed.ContainsKey(idx) ? speed[idx].AsLong() : 0,
                        LastChange = last.ContainsKey(idx) ? last[idx].AsLong() : 0,
                    };
                }
                log(sw.Label + " : " + ports.Count + " ports");
                if (cancel()) return r;

                // ---- VLAN, trunk, voix (Cisco)
                foreach (var kv in ByIndex(TryWalk(c, O.VmVlan, r, null), O.VmVlan))
                    if (ports.ContainsKey(kv.Key)) ports[kv.Key].Vlan = (int)kv.Value.AsLong();
                foreach (var kv in ByIndex(TryWalk(c, O.VmVoiceVlan, r, null), O.VmVoiceVlan))
                    if (ports.ContainsKey(kv.Key)) ports[kv.Key].VoiceVlan = (int)kv.Value.AsLong();
                foreach (var kv in ByIndex(TryWalk(c, O.TrunkStatus, r, null), O.TrunkStatus))
                    if (ports.ContainsKey(kv.Key)) ports[kv.Key].Trunk = kv.Value.AsLong() == 1;

                // ---- agrégats (Port-channel)
                foreach (var kv in ByIndex(TryWalk(c, O.LagAttached, r, null), O.LagAttached))
                {
                    int agg = (int)kv.Value.AsLong();
                    if (agg > 0 && agg != kv.Key && ports.ContainsKey(kv.Key) && ports.ContainsKey(agg)) ports[kv.Key].Channel = ports[agg].Name;
                }

                // ---- table MAC
                var vlans = new List<int>();
                foreach (var v in TryWalk(c, O.VtpVlanState, r, null))
                {
                    var p = v.Suffix(O.VtpVlanState).Split('.');
                    int id;
                    if (p.Length == 2 && int.TryParse(p[1], out id) && v.AsLong() == 1 && (id < 1002 || id > 1005)) vlans.Add(id);
                }
                int macTotal = 0;
                if (vlans.Count > 0)
                {
                    log(sw.Label + " : lecture des MAC sur " + vlans.Count + " VLAN(s)");
                    int failed = 0; string firstErr = null;
                    foreach (int vlan in vlans)
                    {
                        if (cancel()) return r;
                        try
                        {
                            var bp = ByIndex(c.Walk(O.BasePortIfIndex, vlan), O.BasePortIfIndex);
                            var st = new Dictionary<string, long>();
                            foreach (var v in c.Walk(O.FdbStatus, vlan)) st[v.Suffix(O.FdbStatus)] = v.AsLong();
                            foreach (var v in c.Walk(O.FdbPort, vlan))
                            {
                                string suf = v.Suffix(O.FdbPort);
                                long s; if (st.TryGetValue(suf, out s) && s == 4) continue; // self
                                SnmpVar ifv;
                                if (!bp.TryGetValue((int)v.AsLong(), out ifv)) continue;
                                RawPort pi;
                                if (!ports.TryGetValue((int)ifv.AsLong(), out pi)) continue;
                                pi.Macs.Add(new RawMac { Mac = MacFromOid(suf), Vlan = vlan, Port = pi });
                                macTotal++;
                            }
                        }
                        catch (SnmpException e) { failed++; if (firstErr == null) firstErr = e.Message; }
                    }
                    if (failed > 0)
                        r.Warnings.Add(failed + " VLAN(s) illisible(s) — " + firstErr +
                            (sw.Version == 3 ? "  ► En SNMPv3, ajoutez sur le switch : snmp-server group <GROUPE> v3 priv context vlan- match prefix read <VUE>" : ""));
                }
                else
                {
                    // switch non Cisco : Q-BRIDGE puis BRIDGE-MIB
                    var bp = ByIndex(TryWalk(c, O.BasePortIfIndex, r, null), O.BasePortIfIndex);
                    foreach (var kv in ByIndex(TryWalk(c, O.QPvid, r, null), O.QPvid))
                    {
                        SnmpVar ifv; RawPort pi;
                        if (bp.TryGetValue(kv.Key, out ifv) && ports.TryGetValue((int)ifv.AsLong(), out pi)) pi.Vlan = (int)kv.Value.AsLong();
                    }
                    var q = TryWalk(c, O.QFdbPort, r, null);
                    var src = q.Count > 0 ? q : TryWalk(c, O.FdbPort, r, null);
                    string root = q.Count > 0 ? O.QFdbPort : O.FdbPort;
                    foreach (var v in src)
                    {
                        string suf = v.Suffix(root);
                        var parts = suf.Split('.');
                        int vlan = 0;
                        if (q.Count > 0 && parts.Length >= 7) int.TryParse(parts[0], out vlan);
                        SnmpVar ifv; RawPort pi;
                        if (!bp.TryGetValue((int)v.AsLong(), out ifv) || !ports.TryGetValue((int)ifv.AsLong(), out pi)) continue;
                        pi.Macs.Add(new RawMac { Mac = MacFromOid(suf), Vlan = vlan > 0 ? vlan : pi.Vlan, Port = pi });
                        macTotal++;
                    }
                }
                log(sw.Label + " : " + macTotal + " adresses MAC");
                if (cancel()) return r;

                // ---- CDP
                var cdp = new Dictionary<string, Dictionary<int, SnmpVar>>(); // "ifIndex.dev" -> col -> var
                foreach (var v in TryWalk(c, O.Cdp, r, null))
                {
                    var p = v.Suffix(O.Cdp).Split('.');
                    if (p.Length < 3) continue;
                    int col; if (!int.TryParse(p[0], out col)) continue;
                    string key = p[1] + "." + p[2];
                    if (!cdp.ContainsKey(key)) cdp[key] = new Dictionary<int, SnmpVar>();
                    cdp[key][col] = v;
                }
                foreach (var kv in cdp)
                {
                    int idx = int.Parse(kv.Key.Split('.')[0]);
                    RawPort pi; if (!ports.TryGetValue(idx, out pi)) continue;
                    var cols = kv.Value;
                    pi.NbProto = "CDP";
                    pi.NbName = cols.ContainsKey(6) ? cols[6].AsString() : "";
                    pi.NbPort = cols.ContainsKey(7) ? cols[7].AsString() : "";
                    pi.NbPlatform = cols.ContainsKey(8) ? cols[8].AsString() : "";
                    if (cols.ContainsKey(4) && cols[4].Data.Length == 4) pi.NbIp = string.Join(".", cols[4].Data.Select(b => b.ToString()));
                    uint caps = 0;
                    if (cols.ContainsKey(9)) foreach (var b in cols[9].Data) caps = (caps << 8) | b;
                    string plat = pi.NbPlatform.ToLowerInvariant();
                    pi.NbPhone = (caps & 0x80) != 0 || plat.Contains("phone");
                    pi.NbAp = Regex.IsMatch(plat, @"\bair-|\bc91\d\d|\bcw91|access point|meraki mr|\bap\d{3,4}") || ((caps & 0x02) != 0 && (caps & 0x08) == 0);
                    pi.NbSwitch = !pi.NbPhone && !pi.NbAp && (caps & 0x09) != 0;
                    if (pi.NbSwitch && pi.NbIp.Length > 0) r.NeighborSwitchIps.Add(pi.NbIp);
                }

                // ---- LLDP (si pas déjà de voisin CDP)
                var locPort = new Dictionary<int, string>();
                foreach (var v in TryWalk(c, O.LldpLocPortId, r, null)) { int n; if (int.TryParse(v.Suffix(O.LldpLocPortId), out n)) locPort[n] = v.AsString(); }
                var lldp = new Dictionary<string, Dictionary<int, SnmpVar>>();
                foreach (var v in TryWalk(c, O.LldpRem, r, null))
                {
                    var p = v.Suffix(O.LldpRem).Split('.');
                    if (p.Length < 4) continue;
                    int col; if (!int.TryParse(p[0], out col)) continue;
                    string key = p[2] + "." + p[3];
                    if (!lldp.ContainsKey(key)) lldp[key] = new Dictionary<int, SnmpVar>();
                    lldp[key][col] = v;
                }
                var lldpIp = new Dictionary<string, string>();
                foreach (var v in TryWalk(c, O.LldpRemMan, r, null))
                {
                    var p = v.Suffix(O.LldpRemMan).Split('.');
                    // timemark.localPort.idx.addrSubtype(1).len(4).a.b.c.d
                    if (p.Length >= 9 && p[3] == "1" && p[4] == "4") lldpIp[p[1] + "." + p[2]] = string.Join(".", p.Skip(5).Take(4));
                }
                foreach (var kv in lldp)
                {
                    int lp = int.Parse(kv.Key.Split('.')[0]);
                    RawPort pi = null;
                    string lpName;
                    if (locPort.TryGetValue(lp, out lpName))
                        pi = ports.Values.FirstOrDefault(x => string.Equals(x.Name, lpName, StringComparison.OrdinalIgnoreCase) || string.Equals(x.Descr, lpName, StringComparison.OrdinalIgnoreCase));
                    if (pi == null) ports.TryGetValue(lp, out pi);
                    if (pi == null || pi.NbProto == "CDP") continue;
                    var cols = kv.Value;
                    pi.NbProto = "LLDP";
                    pi.NbName = cols.ContainsKey(9) ? cols[9].AsString() : "";
                    pi.NbPort = cols.ContainsKey(8) && cols[8].AsString().Length > 0 ? cols[8].AsString() : (cols.ContainsKey(7) ? cols[7].AsString() : "");
                    string desc = cols.ContainsKey(10) ? cols[10].AsString() : "";
                    pi.NbPlatform = desc.Split('\n')[0];
                    if (pi.NbPlatform.Length > 70) pi.NbPlatform = pi.NbPlatform.Substring(0, 70);
                    if (pi.NbName.Length == 0 && cols.ContainsKey(5)) pi.NbName = cols[5].AsString();
                    string ip; if (lldpIp.TryGetValue(kv.Key, out ip)) pi.NbIp = ip;
                    int caps = cols.ContainsKey(12) && cols[12].Data.Length > 0 ? cols[12].Data[0] : 0;
                    pi.NbPhone = (caps & 0x04) != 0;
                    pi.NbAp = (caps & 0x10) != 0;
                    pi.NbSwitch = !pi.NbPhone && !pi.NbAp && (caps & 0x28) != 0;
                    if (pi.NbSwitch && pi.NbIp.Length > 0) r.NeighborSwitchIps.Add(pi.NbIp);
                }

                // ---- PoE (POWER-ETHERNET-MIB : groupe = membre de pile, port = n° de port)
                var poeClass = new Dictionary<string, long>();
                foreach (var v in TryWalk(c, O.PoeClass, r, null)) poeClass[v.Suffix(O.PoeClass)] = v.AsLong();
                foreach (var v in TryWalk(c, O.PoeDetect, r, null))
                {
                    var p = v.Suffix(O.PoeDetect).Split('.');
                    if (p.Length != 2) continue;
                    var rx = new Regex("^[A-Za-z]+" + p[0] + "/(0/)?" + p[1] + "$");
                    var pi = ports.Values.FirstOrDefault(x => rx.IsMatch(x.Name));
                    if (pi == null) continue;
                    long st = v.AsLong();
                    long cls; poeClass.TryGetValue(v.Suffix(O.PoeDetect), out cls);
                    switch (st)
                    {
                        case 3: pi.Poe = "⚡ Alimenté" + (cls > 0 ? " (classe " + (cls - 1) + ")" : ""); break;
                        case 4: case 6: pi.Poe = "⚠ Défaut PoE"; break;
                        case 1: pi.Poe = "PoE désactivé"; break;
                        default: pi.Poe = ""; break;
                    }
                }

                // ---- rôle des ports
                foreach (var pi in ports.Values)
                {
                    if (pi.IfType == 161 || pi.Name.StartsWith("Po", StringComparison.OrdinalIgnoreCase)) pi.Role = "Uplink (agrégat)";
                    else if (pi.Channel.Length > 0) pi.Role = "Membre " + pi.Channel;
                    else if (pi.NbSwitch) pi.Role = "Uplink";
                    else if (pi.Trunk) pi.Role = "Trunk";
                    else pi.Role = "Accès";
                }

                r.Ports = ports.Values.OrderBy(p => p.IfIndex).ToList();
                sw.PortCount = r.Ports.Count(p => !p.Name.StartsWith("Po"));
                sw.PortsUp = r.Ports.Count(p => p.Up && !p.Name.StartsWith("Po"));
                sw.MacCount = macTotal;
                return r;
            }
        }
    }

    // ------------------------------------------------------------------ fabricants (OUI)
    static class Oui
    {
        static Dictionary<string, string> db;
        public static string Source = "";

        public static void Load(string extraDir)
        {
            db = new Dictionary<string, string>();
            var files = new List<string>();
            if (!string.IsNullOrEmpty(extraDir)) { files.Add(Path.Combine(extraDir, "oui.txt")); files.Add(Path.Combine(extraDir, "nmap-mac-prefixes")); }
            files.Add(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "oui.txt"));
            files.Add(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "nmap-mac-prefixes"));
            files.Add(@"C:\Program Files (x86)\Nmap\nmap-mac-prefixes");
            files.Add(@"C:\Program Files\Nmap\nmap-mac-prefixes");
            files.Add("/usr/share/nmap/nmap-mac-prefixes");
            foreach (var f in files)
            {
                try
                {
                    if (!File.Exists(f)) continue;
                    foreach (var line in File.ReadLines(f))
                    {
                        // nmap : "001A2B Vendor" / IEEE oui.txt : "00-1A-2B   (hex)		Vendor"
                        var m = Regex.Match(line, @"^([0-9A-Fa-f]{2})[-:]?([0-9A-Fa-f]{2})[-:]?([0-9A-Fa-f]{2})\s+(?:\(hex\)\s+)?(.+)$");
                        if (!m.Success) continue;
                        string k = (m.Groups[1].Value + m.Groups[2].Value + m.Groups[3].Value).ToUpperInvariant();
                        if (!db.ContainsKey(k)) db[k] = m.Groups[4].Value.Trim();
                    }
                    if (db.Count > 1000) { Source = f; break; }
                }
                catch { }
            }
        }

        public static string Lookup(string mac)
        {
            if (db == null) Load(null);
            string h = Regex.Replace(mac ?? "", "[^0-9A-Fa-f]", "").ToUpperInvariant();
            if (h.Length < 6) return "";
            if ((Convert.ToInt32(h.Substring(1, 1), 16) & 2) != 0) return "(MAC aléatoire / locale)";
            string v; return db.TryGetValue(h.Substring(0, 6), out v) ? v : "";
        }
    }

    // ------------------------------------------------------------------ type d'appareil
    static class Guess
    {
        static readonly string[] Cam = { "hikvision", "dahua", "axis comm", "hanwha", "samsung techwin", "vivotek", "uniview", "bosch security",
            "mobotix", "reolink", "foscam", "amcrest", "avigilon", "pelco", "milesight", "tiandy", "geovision", "i-pro", "ezviz", "lorex", "idis", "sunell" };
        static readonly string[] Phone = { "yealink", "polycom", "grandstream", "snom", "fanvil", "gigaset", "avaya", "mitel", "aastra",
            "alcatel-lucent enterprise", "htek", "unify", "spectralink", "escene", "akuvox", "2n telekom", "poly " };
        static readonly string[] Printer = { "brother", "canon", "seiko epson", "epson", "kyocera", "ricoh", "xerox", "lexmark",
            "konica minolta", "sharp", "toshiba tec", "oki data", "zebra" };
        static readonly string[] Ap = { "ubiquiti", "ruckus", "aruba", "cambium", "meraki", "aerohive", "extreme networks", "mist systems", "engenius" };
        static readonly string[] Net = { "cisco", "juniper", "fortinet", "netgear", "tp-link", "d-link", "zyxel", "mikrotik", "routerboard",
            "hewlett packard enterprise", "allied telesis", "sophos", "palo alto", "huawei", "draytek", "watchguard", "stormshield" };
        static readonly string[] Vm = { "vmware", "microsoft corp", "xensource", "qemu", "parallels", "nutanix", "red hat" };
        static readonly string[] Pc = { "dell", "lenovo", "hp inc", "hewlett packard", "hewlett-packard", "asustek", "intel corp", "micro-star",
            "giga-byte", "gigabyte", "apple", "fujitsu", "acer", "liteon", "realtek", "azurewave", "chicony", "wistron", "quanta", "pegatron", "elitegroup", "shuttle", "super micro", "supermicro" };

        static bool Has(string v, string[] l) { foreach (var x in l) if (v.Contains(x)) return true; return false; }

        public static string ForMac(RawMac m)
        {
            string v = (m.Vendor + " " + m.Host).ToLowerInvariant();
            if (Has(v, Cam)) return "Caméra IP";
            if (Has(v, Phone)) return "Téléphone IP";
            if (Has(v, Printer)) return "Imprimante";
            if (Has(v, Vm)) return "Machine virtuelle";
            if (Has(v, Ap)) return "Borne Wi-Fi / réseau";
            if (Has(v, Net)) return "Équipement réseau";
            if (Has(v, Pc)) return "PC / Serveur";
            if (m.Vendor.StartsWith("(MAC aléatoire")) return "Mobile / MAC aléatoire";
            return "";
        }

        public static string ForPort(RawPort p)
        {
            if (p.IsUplink) return p.NbName.Length > 0 ? "Switch / Routeur" : "Uplink";
            if (p.NbPhone)
            {
                bool pc = p.Macs.Any(m => m.Vlan != p.VoiceVlan && m.Vlan != 0 && p.VoiceVlan > 0 && p.VoiceVlan < 4095);
                return pc ? "Téléphone IP + PC" : "Téléphone IP";
            }
            if (p.NbAp) return "Borne Wi-Fi";
            if (p.NbSwitch) return "Switch / Routeur";
            if (p.Macs.Count == 0) return p.NbName.Length > 0 ? "Appareil (voisin LLDP/CDP)" : "";
            var types = p.Macs.Select(m => m.Type).Where(t => t.Length > 0).Distinct().ToList();
            if (p.Macs.Count > 6 && !p.Trunk) return "Plusieurs appareils (hub / mini-switch ?)";
            if (types.Count == 0) return "Inconnu";
            if (types.Contains("Machine virtuelle") && p.Macs.Count > 1) return "Serveur de virtualisation";
            if (types.Contains("Téléphone IP") && types.Count > 1) return "Téléphone IP + PC";
            return types[0];
        }
    }

    // ------------------------------------------------------------------ IP / DNS depuis ce PC
    static class LocalNet
    {
        public static List<string> LocalSubnets()
        {
            var nets = new List<string>();
            try
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                    {
                        if (ua.Address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork) continue;
                        var b = ua.Address.GetAddressBytes();
                        if (b[0] == 169 && b[1] == 254) continue;
                        IPAddress mask = null; try { mask = ua.IPv4Mask; } catch { }
                        if (mask == null) continue;
                        int prefix = mask.GetAddressBytes().Sum(x => Convert.ToString(x, 2).Count(ch => ch == '1'));
                        if (prefix < 22) prefix = 24;
                        uint ip = ToUint(b), m = prefix == 0 ? 0 : 0xFFFFFFFF << (32 - prefix);
                        string n = FromUint(ip & m) + "/" + prefix;
                        if (!nets.Contains(n)) nets.Add(n);
                    }
                }
            }
            catch { }
            return nets;
        }

        public static uint ToUint(byte[] b) { return (uint)(b[0] << 24 | b[1] << 16 | b[2] << 8 | b[3]); }
        public static string FromUint(uint v) { return (v >> 24) + "." + (v >> 16 & 255) + "." + (v >> 8 & 255) + "." + (v & 255); }
        public static uint IpKey(string ip)
        {
            IPAddress a;
            return IPAddress.TryParse(ip, out a) && a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? ToUint(a.GetAddressBytes()) : uint.MaxValue;
        }

        /// Liste les IP d'une plage CIDR (max /20)
        public static List<string> Expand(string cidr)
        {
            var l = new List<string>();
            var m = Regex.Match(cidr.Trim(), @"^(\d+\.\d+\.\d+\.\d+)(?:/(\d+))?$");
            if (!m.Success) return l;
            int prefix = m.Groups[2].Success ? int.Parse(m.Groups[2].Value) : 32;
            if (prefix < 20) prefix = 20;
            uint ip = IpKey(m.Groups[1].Value);
            if (ip == uint.MaxValue) return l;
            uint mask = prefix == 0 ? 0 : 0xFFFFFFFF << (32 - prefix);
            uint net = ip & mask, bcast = net | ~mask;
            if (prefix >= 31) { l.Add(m.Groups[1].Value); return l; }
            for (uint i = net + 1; i < bcast; i++) l.Add(FromUint(i));
            return l;
        }

        /// Ping (en parallèle) pour remplir le cache ARP de ce PC, puis lecture "arp -a".
        public static List<KeyValuePair<string, string>> PingSweepArp(IEnumerable<string> cidrs, Action<string> log, Func<bool> cancel)
        {
            var ips = cidrs.SelectMany(Expand).Distinct().ToList();
            if (ips.Count > 0)
            {
                log("Balayage ping de " + ips.Count + " adresses…");
                try
                {
                    Parallel.ForEach(ips, new ParallelOptions { MaxDegreeOfParallelism = 64 }, (ip, state) =>
                    {
                        if (cancel()) { state.Stop(); return; }
                        try { using (var p = new Ping()) p.Send(ip, 500); } catch { }
                    });
                }
                catch { }
            }
            return ReadArpCache();
        }

        public static List<KeyValuePair<string, string>> ReadArpCache()
        {
            var res = new List<KeyValuePair<string, string>>();
            try
            {
                var psi = new ProcessStartInfo("arp", "-a") { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true };
                using (var p = Process.Start(psi))
                {
                    string outp = p.StandardOutput.ReadToEnd();
                    p.WaitForExit(5000);
                    foreach (var line in outp.Split('\n'))
                    {
                        var mi = Regex.Match(line, @"(\d{1,3}\.\d{1,3}\.\d{1,3}\.\d{1,3})");
                        var mm = Regex.Match(line, @"([0-9a-fA-F]{1,2}[-:]){5}[0-9a-fA-F]{1,2}");
                        if (!mi.Success || !mm.Success) continue;
                        string mac = string.Join(":", mm.Value.Split('-', ':').Select(x => x.PadLeft(2, '0').ToUpperInvariant()));
                        if (mac == "FF:FF:FF:FF:FF:FF" || mac.StartsWith("01:00:5E")) continue;
                        res.Add(new KeyValuePair<string, string>(mac, mi.Groups[1].Value));
                    }
                }
            }
            catch { }
            return res;
        }

        public static Dictionary<string, string> ReverseDns(IEnumerable<string> ips, Func<bool> cancel)
        {
            var res = new Dictionary<string, string>();
            var list = ips.Distinct().ToList();
            object lk = new object();
            try
            {
                Parallel.ForEach(list, new ParallelOptions { MaxDegreeOfParallelism = 32 }, (ip, state) =>
                {
                    if (cancel()) { state.Stop(); return; }
                    try
                    {
                        var t = Dns.GetHostEntryAsync(ip);
                        if (t.Wait(1500) && t.Result != null && t.Result.HostName != ip)
                            lock (lk) res[ip] = t.Result.HostName;
                    }
                    catch { }
                });
            }
            catch { }
            return res;
        }
    }
}
