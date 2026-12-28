// Profils, classification et lecture des résultats nmap, repris de NetScanAdmin (ScanTool).
#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace ParcToolkit.Network
{
    // ------------------------------------------------------------------
    // Profils de scan prédéfinis  (AJOUTEZ VOS PROPRES COMMANDES ICI)
    // ------------------------------------------------------------------
    class ScanProfile
    {
        public string Category, Name, Description, Args;
        public bool NoTarget;      // scripts broadcast : pas de cible
        public bool Intrusive;     // demande confirmation
        public ScanProfile(string cat, string name, string args, string desc, bool noTarget = false, bool intrusive = false)
        { Category = cat; Name = name; Args = args; Description = desc; NoTarget = noTarget; Intrusive = intrusive; }
    }

    static class ScanProfiles
    {
        public static readonly List<ScanProfile> All = new List<ScanProfile>
        {
            // --- Découverte ---
            new ScanProfile("Découverte du réseau", "Découverte rapide (qui est branché ?)",
                "-sn -PR -PE -PS22,80,443,3389 -PA80",
                "Liste tous les appareils actifs avec IP, adresse MAC et fabricant. Idéal pour retrouver un appareil qui vient de prendre une IP en DHCP. Comparez avec la référence pour voir les NOUVEAUX appareils."),
            new ScanProfile("Découverte du réseau", "Inventaire complet (OS + services)",
                "-sS -sV -O --osscan-guess --top-ports 100",
                "Identifie le système d'exploitation et les services des 100 ports les plus courants. Plus lent."),
            new ScanProfile("Découverte du réseau", "Ports TCP courants (top 1000)",
                "-sS",
                "Scan SYN des 1000 ports TCP les plus utilisés."),
            new ScanProfile("Découverte du réseau", "Tous les ports TCP (1-65535)",
                "-sS -p-",
                "Scan exhaustif de tous les ports TCP. Lent : à réserver à un hôte précis."),

            // --- Caméras ---
            new ScanProfile("Caméras IP / Vidéosurveillance", "Détecter les caméras IP et NVR",
                "-sS -sU -p T:80,81,88,443,554,1935,7001,8000,8080,8081,8443,8554,9000,10554,34567,37777,37778,U:3702 -sV --version-light --script rtsp-methods,http-title",
                "Cherche les ports caméra : RTSP (554/8554), Hikvision (8000), Dahua (37777), XMEye (34567), ONVIF (3702/UDP), interfaces web. Les fabricants (Hikvision, Dahua, Axis, Hanwha...) sont reconnus via l'adresse MAC."),
            new ScanProfile("Caméras IP / Vidéosurveillance", "Caméras ONVIF (WS-Discovery, broadcast)",
                "--script broadcast-wsdd-discover",
                "Envoie une requête multicast WS-Discovery : toutes les caméras ONVIF du réseau local répondent, même sans connaître leur IP. Aucune cible nécessaire.", noTarget: true),
            new ScanProfile("Caméras IP / Vidéosurveillance", "Flux RTSP (méthodes et serveur)",
                "-sS -p 554,8554,10554 -sV --script rtsp-methods",
                "Vérifie les serveurs RTSP et le logiciel qui les fait tourner."),

            // --- Téléphonie ---
            new ScanProfile("Téléphonie IP / SIP", "Détecter les téléphones IP (SIP, SCCP)",
                "-sS -sU -p U:5060,U:5061,U:69,T:80,T:443,T:2000,T:5060,T:5061 -sV --version-light --script sip-methods,http-title",
                "Cherche les téléphones SIP (5060/5061), Cisco SCCP (2000) et leur interface web. Les fabricants (Yealink, Polycom/Poly, Grandstream, Snom, Fanvil, Gigaset, Avaya, Mitel...) sont reconnus via la MAC."),
            new ScanProfile("Téléphonie IP / SIP", "IPBX / serveurs SIP (Asterisk, 3CX, FreePBX)",
                "-sS -sU -p U:5060,T:22,T:80,T:443,T:5000,T:5001,T:5038,T:5060,T:5061,T:5015 -sV --script sip-methods,http-title",
                "Repère les serveurs de téléphonie : SIP, AMI Asterisk (5038), console 3CX (5000/5001/5015)."),
            new ScanProfile("Téléphonie IP / SIP", "Serveurs TFTP (provisioning téléphones)",
                "-sU -p 69 -sV --version-light",
                "Trouve les serveurs TFTP utilisés pour provisionner les téléphones IP."),

            // --- DHCP ---
            new ScanProfile("DHCP", "Trouver les serveurs DHCP (détecter un DHCP pirate)",
                "--script broadcast-dhcp-discover",
                "Envoie un DHCPDISCOVER en broadcast et liste TOUS les serveurs DHCP qui répondent, avec l'IP proposée, le masque, la passerelle, les DNS et la durée du bail. S'il y en a plus d'un : DHCP pirate possible ! Aucune cible nécessaire.", noTarget: true),
            new ScanProfile("DHCP", "Interroger un serveur DHCP précis",
                "-sU -p 67 --script dhcp-discover",
                "Interroge directement le serveur DHCP indiqué en cible (ex. 192.168.1.1) et affiche ses options."),
            new ScanProfile("DHCP", "Nouveaux appareils depuis la référence",
                "-sn -PR -PE -PS22,80,443,3389 -PA80",
                "Scan rapide, puis cochez « Nouveaux seulement ». Pensez d'abord à cliquer « Définir comme référence » sur un réseau propre : chaque nouvel appareil (nouvelle MAC) qui prend une IP DHCP apparaîtra en VERT."),

            // --- Imprimantes ---
            new ScanProfile("Imprimantes", "Détecter les imprimantes",
                "-sS -sU -p T:80,443,515,631,9100,U:161 -sV --version-light --script http-title,snmp-sysdescr",
                "Ports d'impression : RAW/JetDirect (9100), IPP (631), LPD (515), SNMP (161) avec description du modèle."),

            // --- Réseau ---
            new ScanProfile("Équipements réseau", "Switchs, routeurs, bornes Wi-Fi",
                "-sS -sU -p T:22,23,80,443,830,8291,8443,U:161 -sV --version-light --script snmp-sysdescr,http-title",
                "SSH, Telnet, web, NETCONF, MikroTik Winbox (8291) et SNMP avec description de l'équipement."),
            new ScanProfile("Équipements réseau", "SNMP (community « public »)",
                "-sU -p 161 --script snmp-sysdescr,snmp-info",
                "Trouve les équipements qui répondent en SNMP avec la community par défaut « public » (à corriger !)."),

            new ScanProfile("Bornes Wi-Fi", "Détecter les bornes Wi-Fi",
                "-sS -sU -p T:22,80,443,8080,8443,U:161,U:10001 -sV --version-light --script http-title,snmp-sysdescr",
                "Cherche l'administration web, SSH, SNMP et la découverte Ubiquiti (10001). Reconnues par leur fabricant, leur nom ou leur page (UniFi, FortiAP, Aruba, Ruckus, Aironet...). Si une borne est prise pour un switch, corrigez son type dans sa fiche."),

            // --- Serveurs ---
            new ScanProfile("Postes & serveurs", "Postes et serveurs Windows",
                "-sS -p 135,139,445,3389,5985 --script smb-os-discovery,smb-protocols,rdp-ntlm-info",
                "SMB, RDP, WinRM. Donne le nom NetBIOS, le domaine et la version de Windows."),
            new ScanProfile("Postes & serveurs", "Contrôleurs de domaine (Active Directory)",
                "-sS -p 53,88,389,445,636,3268,3269 --script ldap-rootdse",
                "Kerberos (88) + LDAP (389) = contrôleur de domaine. Affiche le domaine et le niveau fonctionnel."),
            new ScanProfile("Postes & serveurs", "Serveurs Linux / SSH",
                "-sS -p 22 -sV --script ssh-hostkey",
                "Serveurs SSH avec version et empreinte de clé."),
            new ScanProfile("Postes & serveurs", "Serveurs web et certificats",
                "-sS -p 80,443,8000,8080,8443,8888 -sV --script http-title,ssl-cert",
                "Interfaces web avec titre de la page et certificat SSL (date d'expiration)."),

            // --- Sécurité ---
            new ScanProfile("Sécurité", "Services non sécurisés (Telnet, FTP, SMBv1...)",
                "-sS -p 21,23,69,445,512,513,514,1900 -sV --script smb-protocols,ftp-anon",
                "Repère les protocoles en clair ou obsolètes : Telnet, FTP (anonyme ?), rlogin, SMBv1."),
            new ScanProfile("Sécurité", "Recherche de vulnérabilités connues",
                "-sV --script vuln",
                "Lance les scripts « vuln » de nmap. INTRUSIF et lent : à utiliser uniquement sur vos propres équipements, hors heures de production.", intrusive: true),

            // --- Libre ---
            new ScanProfile("Personnalisé", "Commande libre",
                "",
                "Écrivez vos propres options nmap dans la zone « Commande » puis cliquez sur Lancer."),
        };
    }

    // ------------------------------------------------------------------
    // Modèle de données
    // ------------------------------------------------------------------
    class NmapPort
    {
        public string Proto, Port, State, Service = "", Product = "", Version = "", Extra = "";
        public List<string> Scripts = new List<string>();
        public string Key { get { return Proto + "/" + Port; } }
        public string Describe()
        {
            string s = (Product + " " + Version + " " + Extra).Trim();
            return s.Length > 0 ? Service + " (" + s + ")" : Service;
        }
    }

    class NmapHost
    {
        public string Ip = "", Mac = "", Vendor = "", Hostname = "", Os = "", Type = "", Info = "";
        public bool IsNew, Up = true, Onvif, DhcpServer;
        public DateTime LastSeen = DateTime.Now;
        public Dictionary<string, NmapPort> Ports = new Dictionary<string, NmapPort>();
        public List<string> HostScripts = new List<string>();

        public IEnumerable<NmapPort> OpenPorts { get { return Ports.Values.Where(p => p.State == "open"); } }
        public bool Open(string proto, int port)
        {
            NmapPort p; return Ports.TryGetValue(proto + "/" + port, out p) && p.State == "open";
        }
        public string OpenPortsText
        {
            get
            {
                return string.Join(", ", OpenPorts
                    .OrderBy(p => p.Proto).ThenBy(p => { int n; int.TryParse(p.Port, out n); return n; })
                    .Select(p => (p.Proto == "udp" ? "U:" : "") + p.Port + (p.Service.Length > 0 ? " " + p.Service : "")));
            }
        }
    }

    // ------------------------------------------------------------------
    // Classification automatique des appareils
    // ------------------------------------------------------------------
    static class Classifier
    {
        static readonly string[] CamVendors = { "hikvision", "dahua", "axis comm", "hanwha", "samsung techwin", "vivotek", "uniview",
            "bosch security", "mobotix", "reolink", "foscam", "amcrest", "avigilon", "pelco", "milesight", "tiandy", "geovision",
            "i-pro", "ezviz", "lorex", "honeywell security", "provision-isr", "annke", "imou", "hipcam", "sunell", "idis" };
        static readonly string[] CamProducts = { "hikvision", "dahua", "axis", "onvif", "ip camera", "ipcam", "webcam", "nvr", "dvr", "rtsp", "live555", "hipcam", "goahead" };
        static readonly string[] PhoneVendors = { "yealink", "polycom", "grandstream", "snom", "fanvil", "gigaset", "avaya", "mitel",
            "aastra", "alcatel-lucent enterprise", "htek", "unify", "spectralink", "escene", "akuvox", "2n telekom", "flyingvoice", "obihai", "poly " };
        static readonly string[] PbxProducts = { "asterisk", "3cx", "freepbx", "freeswitch", "kamailio", "opensips", "issabel", "wildix", "xivo" };
        static readonly string[] PrinterVendors = { "brother", "canon", "seiko epson", "epson", "kyocera", "ricoh", "xerox", "lexmark",
            "konica minolta", "sharp", "toshiba tec", "oki data", "zebra", "sindoh" };
        static readonly string[] WifiVendors = { "ruckus", "aerohive", "cambium", "engenius", "mist systems" };
        static readonly string[] NetVendors = { "cisco", "ubiquiti", "mikrotik", "routerboard", "aruba", "hewlett packard enterprise",
            "juniper", "fortinet", "netgear", "tp-link", "d-link", "zyxel", "ruckus", "extreme networks", "allied telesis", "sophos",
            "palo alto", "meraki", "huawei", "draytek", "watchguard", "stormshield", "netgate", "edgecore", "cambium", "teltonika" };

        static bool Has(string text, string[] words) { foreach (var w in words) if (text.Contains(w)) return true; return false; }

        public static string Classify(NmapHost d)
        {
            string v = (d.Vendor + " " + d.Hostname).ToLowerInvariant();
            string prod = string.Join(" ", d.OpenPorts.Select(p => p.Product + " " + p.Version + " " + p.Extra + " " + string.Join(" ", p.Scripts))).ToLowerInvariant()
                          + " " + string.Join(" ", d.HostScripts).ToLowerInvariant();
            string os = d.Os.ToLowerInvariant();

            if (d.DhcpServer || d.Open("udp", 67)) return "Serveur DHCP";

            bool sip = d.Open("udp", 5060) || d.Open("tcp", 5060) || d.Open("tcp", 5061) || d.Open("udp", 5061);
            if (Has(prod, PbxProducts) || (sip && (d.Open("tcp", 5038) || d.Open("tcp", 5001) || d.Open("tcp", 5015))))
                return "IPBX / Serveur SIP";

            if (d.Onvif || Has(v, CamVendors) || Has(prod, CamProducts) || d.Open("tcp", 554) || d.Open("tcp", 8554) ||
                d.Open("tcp", 10554) || d.Open("tcp", 37777) || d.Open("tcp", 34567) || d.Open("udp", 3702))
                return "Caméra IP";

            if (Has(v, WifiVendors) || Regex.IsMatch(v + " " + prod, @"\b(uap|u6|u7|unifi ap|fortiap|fap-?\w*|aironet|air-\w+|access point|wi-?fi|instant ap|ap\d{3,4}\w*)\b"))
                return "Borne Wi-Fi";

            if (Has(v, PhoneVendors) || sip || d.Open("tcp", 2000) || (v.Contains("cisco") && prod.Contains("sip")))
                return "Téléphone IP";

            if (Has(v, PrinterVendors) || d.Open("tcp", 9100) || d.Open("tcp", 631) || d.Open("tcp", 515) ||
                prod.Contains("printer") || prod.Contains("jetdirect") || prod.Contains("laserjet"))
                return "Imprimante";

            if (d.Open("tcp", 88) && d.Open("tcp", 389)) return "Contrôleur de domaine";

            if (d.Open("tcp", 445) || d.Open("tcp", 3389) || d.Open("tcp", 135) || os.Contains("windows"))
                return "Windows";

            if (Has(v, NetVendors) || d.Open("tcp", 8291) || d.Open("tcp", 830) || d.Open("udp", 161) ||
                os.Contains("switch") || os.Contains("router") || os.Contains("routeros") || os.Contains("cisco ios"))
                return "Équipement réseau";

            if (d.Open("tcp", 22) || os.Contains("linux") || os.Contains("unix") || os.Contains("bsd")) return "Linux / Unix";
            if (d.Open("tcp", 80) || d.Open("tcp", 443) || d.Open("tcp", 8080)) return "Appareil web";
            return "Inconnu";
        }

        public static readonly string[] Types = { "Tous les types", "Caméra IP", "Téléphone IP", "IPBX / Serveur SIP", "Serveur DHCP",
            "Imprimante", "Borne Wi-Fi", "Équipement réseau", "Contrôleur de domaine", "Windows", "Linux / Unix", "Appareil web", "Inconnu" };
    }

    // ------------------------------------------------------------------
    // Lecture du XML nmap (-oX)
    // ------------------------------------------------------------------
    static class NmapParser
    {
        static string Attr(XmlNode n, string name)
        {
            if (n == null || n.Attributes == null) return "";
            var a = n.Attributes[name]; return a == null ? "" : a.Value;
        }

        static NmapHost Get(Dictionary<string, NmapHost> devs, string ip)
        {
            NmapHost d;
            if (!devs.TryGetValue(ip, out d)) { d = new NmapHost { Ip = ip }; devs[ip] = d; }
            return d;
        }

        /// Fusionne le résultat d'un scan dans la liste d'appareils. Retourne le nombre d'hôtes actifs trouvés.
        public static int Parse(string xmlPath, Dictionary<string, NmapHost> devs, StringBuilder info)
        {
            var doc = new XmlDocument();
            doc.XmlResolver = null;
            string xml = File.ReadAllText(xmlPath);
            // un scan interrompu laisse un XML non fermé : on le referme
            if (!xml.Contains("</nmaprun>"))
            {
                int cut = -1;
                foreach (var tag in new[] { "</host>", "</prescript>", "</hosthint>", "/>" })
                {
                    int i = xml.LastIndexOf(tag, StringComparison.Ordinal);
                    if (i >= 0 && xml.IndexOf("<nmaprun", StringComparison.Ordinal) < i) { cut = i + tag.Length; break; }
                }
                if (cut > 0) xml = xml.Substring(0, cut);
                xml += "</nmaprun>";
            }
            xml = Regex.Replace(xml, @"<!DOCTYPE[^>]*>", "");
            doc.LoadXml(xml);

            int found = 0;
            foreach (XmlNode h in doc.SelectNodes("/nmaprun/host"))
            {
                if (Attr(h.SelectSingleNode("status"), "state") != "up") continue;
                string ip = "", mac = "", vendor = "";
                foreach (XmlNode a in h.SelectNodes("address"))
                {
                    string t = Attr(a, "addrtype");
                    if (t == "ipv4" || (t == "ipv6" && ip == "")) ip = Attr(a, "addr");
                    else if (t == "mac") { mac = Attr(a, "addr").ToUpperInvariant(); vendor = Attr(a, "vendor"); }
                }
                if (ip == "") continue;
                found++;
                var d = Get(devs, ip);
                d.Up = true; d.LastSeen = DateTime.Now;
                if (mac != "") d.Mac = mac;
                if (vendor != "") d.Vendor = vendor;
                var hn = h.SelectSingleNode("hostnames/hostname");
                if (hn != null && Attr(hn, "name") != "") d.Hostname = Attr(hn, "name");

                foreach (XmlNode p in h.SelectNodes("ports/port"))
                {
                    var pi = new NmapPort { Proto = Attr(p, "protocol"), Port = Attr(p, "portid") };
                    pi.State = Attr(p.SelectSingleNode("state"), "state");
                    var s = p.SelectSingleNode("service");
                    if (s != null)
                    {
                        pi.Service = Attr(s, "name"); pi.Product = Attr(s, "product");
                        pi.Version = Attr(s, "version"); pi.Extra = Attr(s, "extrainfo");
                        if (Attr(s, "devicetype") != "") pi.Extra = (pi.Extra + " " + Attr(s, "devicetype")).Trim();
                    }
                    foreach (XmlNode sc in p.SelectNodes("script"))
                        pi.Scripts.Add(Attr(sc, "id") + ": " + Attr(sc, "output").Trim());
                    d.Ports[pi.Key] = pi;
                }

                var hs = h.SelectNodes("hostscript/script");
                if (hs.Count > 0)
                {
                    d.HostScripts.Clear();
                    foreach (XmlNode sc in hs)
                    {
                        string id = Attr(sc, "id"), outp = Attr(sc, "output").Trim();
                        d.HostScripts.Add(id + ": " + outp);
                        if (id == "dhcp-discover") d.DhcpServer = true;
                        if (id == "smb-os-discovery")
                        {
                            var m = Regex.Match(outp, @"OS:\s*(.+)");
                            if (m.Success && d.Os == "") d.Os = m.Groups[1].Value.Trim();
                            m = Regex.Match(outp, @"Computer name:\s*(\S+)");
                            if (m.Success && d.Hostname == "") d.Hostname = m.Groups[1].Value.Trim();
                        }
                    }
                }

                var osm = h.SelectSingleNode("os/osmatch");
                if (osm != null) d.Os = Attr(osm, "name") + " (" + Attr(osm, "accuracy") + "%)";
            }

            // Scripts broadcast (pas de cible) : DHCP / ONVIF
            foreach (XmlNode sc in doc.SelectNodes("/nmaprun/prescript/script|/nmaprun/postscript/script"))
            {
                string id = Attr(sc, "id"), outp = Attr(sc, "output");
                info.AppendLine("=== " + id + " ===").AppendLine(outp.Trim()).AppendLine();
                if (id == "broadcast-dhcp-discover") found += ParseDhcpBroadcast(outp, devs);
                else if (id == "broadcast-wsdd-discover") found += ParseWsdd(outp, devs);
            }
            return found;
        }

        static int ParseDhcpBroadcast(string outp, Dictionary<string, NmapHost> devs)
        {
            int n = 0;
            // chaque réponse : "Response 1 of 2:" ... "Server Identifier: 192.168.1.1"
            var blocks = Regex.Split(outp, @"Response \d+ of \d+:");
            foreach (var b in blocks)
            {
                var m = Regex.Match(b, @"Server Identifier:\s*([0-9a-fA-F\.:]+)");
                if (!m.Success) continue;
                var d = Get(devs, m.Groups[1].Value);
                d.DhcpServer = true; d.Up = true; d.LastSeen = DateTime.Now;
                var lines = b.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
                var mi = Regex.Match(b, @"IP Offered:\s*(\S+)");
                var mr = Regex.Match(b, @"Router:\s*(.+)");
                var mn = Regex.Match(b, @"Subnet Mask:\s*(\S+)");
                var ml = Regex.Match(b, @"IP Address Lease Time:\s*(.+)");
                d.Info = "DHCP offre " + (mi.Success ? mi.Groups[1].Value : "?") +
                         (mn.Success ? " /" + mn.Groups[1].Value : "") +
                         (mr.Success ? "  GW " + mr.Groups[1].Value.Trim() : "") +
                         (ml.Success ? "  bail " + ml.Groups[1].Value.Trim() : "");
                d.HostScripts.Clear();
                d.HostScripts.Add("broadcast-dhcp-discover:\r\n" + string.Join("\r\n", lines));
                n++;
            }
            return n;
        }

        static int ParseWsdd(string outp, Dictionary<string, NmapHost> devs)
        {
            int n = 0; NmapHost cur = null;
            foreach (var raw in outp.Split('\n'))
            {
                string l = raw.Trim();
                var m = Regex.Match(l, @"^Address:\s*(\d+\.\d+\.\d+\.\d+)$");
                if (m.Success)
                {
                    cur = Get(devs, m.Groups[1].Value); cur.Up = true; cur.LastSeen = DateTime.Now; n++;
                    continue;
                }
                if (cur == null) continue;
                if (l.StartsWith("Type:"))
                {
                    if (l.Contains("NetworkVideoTransmitter") || l.Contains("onvif")) cur.Onvif = true;
                    cur.Info = ("WS-Discovery " + l).Trim();
                }
                if (l.StartsWith("Address:") && l.Contains("http")) cur.HostScripts.Add("ONVIF: " + l.Substring(8).Trim());
            }
            return n;
        }
    }

    // Bibliothèque des scripts nmap (lue depuis le dossier scripts de nmap)
    // ------------------------------------------------------------------
    class NmapScript
    {
        public string Name = "", Summary = "", Description = "", ArgsHelp = "", Usage = "";
        public List<string> Categories = new List<string>();
        public bool Dangerous { get { return Categories.Contains("dos") || Categories.Contains("exploit") || Categories.Contains("malware"); } }
        public bool Intrusive { get { return Categories.Contains("intrusive") || Categories.Contains("brute") || Categories.Contains("fuzzer"); } }
        public bool Safe { get { return Categories.Contains("safe") && !Dangerous && !Intrusive; } }
    }

    static class ScriptLibrary
    {
        public static readonly string[][] CategoryLabels = {
            new[] { "", "Toutes les catégories" },
            new[] { "safe", "safe — sans risque" },
            new[] { "default", "default — scripts par défaut (-sC)" },
            new[] { "discovery", "discovery — découverte / infos" },
            new[] { "version", "version — détection de version" },
            new[] { "broadcast", "broadcast — diffusion réseau local" },
            new[] { "auth", "auth — authentification" },
            new[] { "vuln", "vuln — vulnérabilités" },
            new[] { "intrusive", "intrusive — intrusifs" },
            new[] { "brute", "brute — force brute (mots de passe)" },
            new[] { "exploit", "exploit — exploitation (DANGER)" },
            new[] { "dos", "dos — déni de service (DANGER)" },
            new[] { "malware", "malware — détection de malware" },
            new[] { "external", "external — interroge Internet" },
            new[] { "fuzzer", "fuzzer — fuzzing" },
        };

        public static string FindDir(string nmapPath)
        {
            var c = new List<string>();
            try { if (nmapPath.Length > 0) c.Add(Path.Combine(Path.GetDirectoryName(nmapPath), "scripts")); } catch { }
            c.Add(@"C:\Program Files (x86)\Nmap\scripts");
            c.Add(@"C:\Program Files\Nmap\scripts");
            c.Add("/usr/share/nmap/scripts");
            c.Add("/usr/local/share/nmap/scripts");
            return c.FirstOrDefault(d => { try { return Directory.Exists(d) && Directory.GetFiles(d, "*.nse").Length > 0; } catch { return false; } }) ?? "";
        }

        public static List<NmapScript> Load(string dir)
        {
            var list = new List<NmapScript>();
            if (dir.Length == 0) return list;
            // catégories depuis script.db (rapide)
            var cats = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            string db = Path.Combine(dir, "script.db");
            if (File.Exists(db))
            {
                foreach (Match m in Regex.Matches(File.ReadAllText(db), @"filename\s*=\s*""([^""]+)\.nse""\s*,\s*categories\s*=\s*\{([^}]*)\}"))
                    cats[m.Groups[1].Value] = Regex.Matches(m.Groups[2].Value, @"""([^""]+)""").Cast<Match>().Select(x => x.Groups[1].Value).ToList();
            }
            foreach (var f in Directory.GetFiles(dir, "*.nse"))
            {
                var s = new NmapScript { Name = Path.GetFileNameWithoutExtension(f) };
                string txt;
                try { txt = File.ReadAllText(f); } catch { continue; }
                List<string> c;
                if (cats.TryGetValue(s.Name, out c)) s.Categories = c;
                else
                {
                    var mc = Regex.Match(txt, @"categories\s*=\s*\{([^}]*)\}");
                    if (mc.Success) s.Categories = Regex.Matches(mc.Groups[1].Value, @"""([^""]+)""").Cast<Match>().Select(x => x.Groups[1].Value).ToList();
                }
                var md = Regex.Match(txt, @"description\s*=\s*\[(=*)\[(.*?)\]\1\]", RegexOptions.Singleline);
                if (!md.Success) md = Regex.Match(txt, @"description\s*=\s*""((?:[^""\\]|\\.)*)""");
                if (md.Success)
                {
                    string d = md.Groups[md.Groups.Count - 1].Value.Trim().Replace("\r", "");
                    s.Description = d.Replace("\n", "\r\n");
                    string first = Regex.Split(d, @"\n\s*\n")[0];
                    s.Summary = Regex.Replace(first, @"\s+", " ").Trim();
                    if (s.Summary.Length > 160) s.Summary = s.Summary.Substring(0, 157) + "…";
                }
                // @args et @usage dans les commentaires
                var args = new StringBuilder(); var usage = new StringBuilder();
                string mode = "";
                foreach (var raw in txt.Split('\n'))
                {
                    string l = raw.TrimEnd('\r');
                    if (!l.StartsWith("--")) { if (mode.Length > 0 && l.Trim().Length > 0) mode = ""; continue; }
                    string body = l.TrimStart('-').Trim();
                    if (body.Length == 0) { mode = ""; continue; }
                    if (body.StartsWith("@args")) { mode = "args"; args.AppendLine("• " + body.Substring(5).Trim()); continue; }
                    if (body.StartsWith("@usage")) { mode = "usage"; string r = body.Substring(6).Trim(); if (r.Length > 0) usage.AppendLine(r); continue; }
                    if (body.StartsWith("@")) { mode = ""; continue; }
                    if (mode == "args" && body.Length > 0) args.AppendLine("    " + body);
                    else if (mode == "usage" && body.Length > 0) usage.AppendLine(body);
                }
                s.ArgsHelp = args.ToString().TrimEnd();
                s.Usage = usage.ToString().TrimEnd();
                list.Add(s);
            }
            return list.OrderBy(x => x.Name).ToList();
        }
    }
}
