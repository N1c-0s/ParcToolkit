using System;
using System.Linq;
using ParcToolkit.Network;

namespace ParcToolkit.Services;

/// <summary>Parc fictif du mode --demo.</summary>
static class DemoData
{
    /// <summary>Utilisateurs fictifs, reliés aux postes fictifs par leur identifiant.</summary>
    public static System.Collections.Generic.List<AdUser> Users()
    {
        var now = DateTime.Now;
        string D(double days) => now.AddDays(days).ToString("yyyy-MM-dd HH:mm");
        AdUser U(string name, string login, string service, string title, double set, double expires, params string[] groups) => new()
        {
            Name = name, Login = login, Department = service, Title = title, Mail = login + "@exemple.be", Phone = "+32 2 555 01 " + (10 + login.Length), Ou = service + " < Utilisateurs", Dn = $"CN={name},OU={service},OU=Utilisateurs,DC=exemple,DC=local",
            PasswordSet = D(set)[..10], PasswordExpires = D(expires), LastLogon = D(-3)[..10], Groups = groups.Append("Tout le personnel").OrderBy(g => g).ToList(),
        };
        var l = new System.Collections.Generic.List<AdUser>
        {
            U("Claire Leroy", "c.leroy", "Comptabilité", "Comptable", -61, 29, "Comptabilité", "Imprimante couleur", "VPN"), U("Alice Martin", "a.martin", "Accueil", "Secrétaire", -20, 70, "Accueil"),
            U("Romain Garnier", "r.garnier", "Atelier", "Chef d'atelier", -86, 4, "Atelier", "Plans en écriture"), U("Nadia Blanc", "n.blanc", "Laboratoire", "Technicienne", -95, -5, "Laboratoire"),
            U("Julien Petit", "j.petit", "Accueil", "Accueil", -40, 50, "Accueil"), U("Paul Simon", "p.simon", "Comptabilité", "Responsable", -12, 78, "Comptabilité", "VPN"), U("Luc Morel", "l.morel", "Stock", "Magasinier", -33, 57, "Stock"),
            U("Emma Faure", "e.faure", "Laboratoire", "Analyste", -8, 82, "Laboratoire"), U("Marc Dubois", "m.dubois", "Atelier", "Technicien", -52, 38, "Atelier"), U("Sophie Lambert", "s.lambert", "Direction", "Directrice", -30, 60, "Direction", "VPN"),
            U("Hugo Noël", "h.noel", "Stock", "Stagiaire", -200, -110, "Stock"), U("Compte de service sauvegarde", "svc-sauvegarde", "Informatique", "", -400, 0, "Opérateurs de sauvegarde"),
        };
        AdUser Of(string login) => l.First(u => u.Login == login);
        (Of("c.leroy").Locked, Of("c.leroy").LockedAt) = (true, D(-0.02));
        Of("n.blanc").PasswordExpired = true; Of("j.petit").MustChange = true; Of("h.noel").Disabled = true; Of("svc-sauvegarde").NeverExpires = true; Of("svc-sauvegarde").PasswordExpires = ""; Of("svc-sauvegarde").Admin = true;
        return l;
    }

    public static void Fill(Store s)
    {
        s.Settings.Technician = "admin.demo";
        s.Settings.AdminAddresses = "192.0.2.50";
        var now = DateTime.Now;
        Poste Add(string name, string state, string ip, string user, string os, string ou)
        {
            var p = s.GetOrAdd(name);
            p.State = state; p.Ip = ip; p.User = user; p.Os = os; p.Ou = ou; p.Tested = now.ToString("yyyy-MM-dd HH:mm");
            return p;
        }
        Inventory Inv(string model, bool laptop, string os, string rel, double free, string mac, string ip, string user, int bootDays) => new()
        {
            Date = now.ToString("yyyy-MM-dd HH:mm"), Domain = "exemple.local", Manufacturer = "Fabricant", Model = model, Serial = "DEMO" + mac[^2..], Bios = "1.24",
            Cpu = "Intel Core i5", RamGB = 15.8, RamFreeGB = 6, TempMB = free < 20 ? 21504 : 640, Laptop = laptop, Os = "Microsoft " + os, Release = rel, Build = "26200.1", Installed = "2025-03-11",
            LastBoot = now.AddDays(-bootDays).ToString("yyyy-MM-dd HH:mm"), LastUpdate = now.AddDays(-12).ToString("yyyy-MM-dd"), User = user,
            BitLocker = laptop ? "Désactivé" : "Activé", Office = "O365BusinessRetail", OfficeVersion = "16.0.19000.1",
            Antivirus = { new() { Name = "Windows Defender", Active = true, UpToDate = true } },
            Disks = { new() { Letter = "C:", SizeGB = 476, FreeGB = free } },
            PhysicalDisks = { new() { Name = "SSD NVMe 512 Go", Media = "SSD", Health = "Healthy" } },
            Networks = { new() { Name = "Carte Ethernet", Mac = mac, Ip = ip, Gateway = "192.0.2.1", Dhcp = true } },
            Software = { new() { Name = "7-Zip", Version = "24.09", Publisher = "Igor Pavlov" }, new() { Name = "Microsoft 365 Apps", Version = "16.0", Publisher = "Microsoft Corporation" }, new() { Name = "VLC media player", Version = "3.0.21", Publisher = "VideoLAN" } },
        };
        Add("PC-ACCUEIL-01", "Prêt", "192.0.2.21", @"EXEMPLE\a.martin", "Windows 11 Professionnel", "Accueil").Inventory = Inv("Bureau 7010", false, "Windows 11 Professionnel", "25H2", 210, "02:00:5E:00:00:21", "192.0.2.21", @"EXEMPLE\a.martin", 3);
        var c = Add("PC-COMPTA-04", "Prêt", "192.0.2.34", @"EXEMPLE\c.leroy", "Windows 10 Professionnel", "Comptabilité < Postes");
        c.Inventory = Inv("Portable 5440", true, "Windows 10 Professionnel", "22H2", 8.4, "02:00:5E:00:00:34", "192.0.2.34", @"EXEMPLE\c.leroy", 47);
        c.Inventory.RemoteDesktop = new() { Enabled = true, Nla = true, Port = 3389, Supported = true }; c.RdpOpen = false;
        c.AnyDesk = new() { Id = "123456789", Version = "9.0.0", Running = true };
        c.PendingUpdates = 4; c.UpdatesRead = now.ToString("yyyy-MM-dd HH:mm");
        c.Inventory.RebootPending = true; c.Note = "Double écran. À remplacer en 2027."; c.Checked = true;
        Poste More(string name, string state, int ip, string user, string ou, bool laptop, double free, int days, string os = "Windows 11 Professionnel", string rel = "25H2")
        {
            var p = Add(name, state, "192.0.2." + ip, user.Length > 0 ? @"EXEMPLE\" + user : "", os, ou);
            p.Inventory = Inv(laptop ? "Portable 5440" : "Bureau 7010", laptop, os, rel, free, $"02:00:5E:00:00:{ip:X2}", p.Ip, p.User, days);
            if (laptop) p.Inventory.BitLocker = "Activé";
            return p;
        }
        More("PC-ATELIER-05", "Prêt", 45, "r.garnier", "Atelier", false, 181, 6, "Windows 10 Professionnel", "22H2").Inventory!.PhysicalDisks[0].Health = "Warning";
        More("PC-LABO-07", "WinRM fermé", 47, "n.blanc", "Laboratoire", false, 226, 5).Inventory!.RebootPending = true;
        More("PC-STOCK-05", "Prêt", 48, "l.morel", "Stock", true, 176, 9).Inventory!.Antivirus[0].UpToDate = false;
        More("PC-ACCUEIL-03", "WinRM fermé", 23, "j.petit", "Accueil", false, 262, 2);
        More("PC-COMPTA-02", "WinRM fermé", 32, "p.simon", "Comptabilité", true, 340, 1);
        More("PC-LABO-03", "Prêt", 43, "e.faure", "Laboratoire", false, 286, 12);
        More("PC-ATELIER-08", "WinRM fermé", 49, "m.dubois", "Atelier", false, 138, 4, rel: "24H2");
        Add("PC-FORMATION-02", "Hors ligne", "192.0.2.61", "", "Windows 11 Professionnel", "Salles");
        Add("PC-ATELIER-02", "WinRM fermé", "192.0.2.42", "", "Windows 11 Professionnel", "Atelier").Checked = true;
        Add("PC-DIRECTION-01", "Accès refusé", "192.0.2.11", "", "Windows 11 Professionnel", "Direction");
        Add("PC-REUNION", "Hors ligne", "192.0.2.60", "", "Windows 11 Professionnel", "Salles");
        s.Switches.Add(new() { Name = "SW-ETAGE-1", Host = "192.0.2.10", User = "parctoolkit", Model = "C2960X-UNIVERSALK9-M 15.2(7)E3", Status = "Lu, 5 ports, 5 MAC" });
        SwitchPort Port(int i, string alias, string state, string vlan, string poe, string type, double since, params PortMac[] macs) => new()
        { SwitchHost = "192.0.2.10", Switch = "SW-ETAGE-1", Index = i, Name = "Gi1/0/" + i, Alias = alias, State = state, Speed = state == "Connecté" ? "1 G" : "", Vlan = vlan, Poe = poe, Role = "Accès", Type = type, SinceDays = since, Read = now, Macs = new(macs) };
        s.Network.Ports.Add(Port(1, "Accueil", "Connecté", "10", "", "PC / Serveur", 3, new PortMac { Mac = "02:00:5E:00:00:21", Vlan = 10, Ip = "192.0.2.21", Host = "PC-ACCUEIL-01" }));
        s.Network.Ports.Add(Port(2, "Comptabilité 2", "Connecté", "10 (voix 20)", "⚡ Alimenté (classe 3)", "Téléphone IP + PC", 12, new PortMac { Mac = "02:00:5E:00:00:34", Vlan = 10, Ip = "192.0.2.34", Host = "PC-COMPTA-04" }, new PortMac { Mac = "02:00:5E:00:00:80", Vlan = 20, Ip = "192.0.2.80", Host = "TEL-204" }));
        s.Network.Ports.Add(Port(3, "", "Libre", "10", "", "", 214));
        s.Network.Ports.Add(Port(4, "Caméra parking", "Connecté", "30", "⚡ Alimenté (classe 2)", "Caméra IP", 80, new PortMac { Mac = "02:00:5E:00:00:90", Vlan = 30, Ip = "192.0.2.90" }));
        var up = Port(24, "Vers le coeur", "Connecté", "Trunk", "", "Switch / Routeur", 300, new PortMac { Mac = "02:00:5E:00:00:01", Vlan = 10 });
        up.Uplink = up.Trunk = true; up.Role = "Uplink"; up.Neighbor = "SW-COEUR [Gi1/0/24]";
        s.Network.Ports.Add(up);
        void Dev(string ip, string mac, string host, string vendor, string type, string ports) => s.Network.Devices.Add(new() { Ip = ip, Mac = mac, Host = host, Vendor = vendor, Type = type, Ports = ports, Seen = now });
        Dev("192.0.2.21", "02:00:5E:00:00:21", "PC-ACCUEIL-01", "", "Windows", "135 msrpc, 445 microsoft-ds, 5985 http");
        Dev("192.0.2.34", "02:00:5E:00:00:34", "PC-COMPTA-04", "", "Windows", "135 msrpc, 445 microsoft-ds, 5985 http");
        Dev("192.0.2.80", "02:00:5E:00:00:80", "TEL-204", "Yealink", "Téléphone IP", "80 http, U:5060 sip");
        Dev("192.0.2.81", "02:00:5E:00:00:81", "TEL-ACCUEIL", "Yealink", "Téléphone IP", "80 http, 443 https, U:5060 sip");
        Dev("192.0.2.91", "02:00:5E:00:00:91", "CAM-ENTREE", "Axis", "Caméra IP", "443 https, 554 rtsp");
        Dev("192.0.2.95", "02:00:5E:00:00:95", "FAP-ETAGE1", "Fortinet", "Borne Wi-Fi", "22 ssh, 443 https");
        Dev("192.0.2.96", "02:00:5E:00:00:96", "FAP-ATELIER", "Fortinet", "Borne Wi-Fi", "22 ssh, 443 https");
        Dev("192.0.2.90", "02:00:5E:00:00:90", "", "Hikvision", "Caméra IP", "80 http, 554 rtsp, 8000 http-alt");
        void Prn(string ip, string mac, string host, string model, long pages, string err, params (string, int)[] inks) => s.Network.Devices.Add(new()
        {
            Ip = ip, Mac = mac, Host = host, Vendor = "Fabricant", Type = "Imprimante", Ports = "80 http, 443 https, 9100 jetdirect", Web = "https", Seen = now, Place = host == "IMP-ACCUEIL" ? "Accueil" : "Étage 1, couloir",
            Printer = new() { Model = model, Serial = "DEMO" + mac[^2..], Pages = pages, Errors = err, Read = now, Supplies = inks.Select(i => new Supply { Name = "Toner " + i.Item1, Color = i.Item1, Percent = i.Item2 }).Append(new Supply { Name = "Tambour", Kind = "usure", Percent = 64 }).ToList() },
        });
        Prn("192.0.2.70", "02:00:5E:00:00:70", "IMP-ACCUEIL", "Laser Couleur M400", 48213, "", ("K", 54), ("C", 8), ("M", 71), ("J", 33));
        Prn("192.0.2.71", "02:00:5E:00:00:71", "IMP-ETAGE1", "Laser Mono 3000", 182940, "bac vide", ("K", 22));
        var hv = Add("SRV-HYPERV-01", "Prêt", "192.0.2.5", "", "Windows Server 2022 Standard", "Serveurs");
        string Day(double d) => now.AddDays(-d).ToString("yyyy-MM-dd HH:mm");
        hv.Server = new() { Date = Day(0), Os = "Microsoft Windows Server 2022 Standard", LastBoot = Day(41), Roles = { "Hyper-V" }, MemoryGB = 127.7, MemoryFreeGB = 22,
            Disks = { new() { Letter = "C:", SizeGB = 237, FreeGB = 121 }, new() { Letter = "D:", SizeGB = 7450, FreeGB = 512 } }, PhysicalDisks = { new() { Name = "RAID 10", Health = "Healthy" } },
            Vms = { new() { Name = "VM-AD-01", State = "Running", MemoryGB = 8, DiskGB = 96, UptimeDays = 20 }, new() { Name = "VM-FICHIERS", State = "Running", MemoryGB = 16, DiskGB = 4210, UptimeDays = 20, Checkpoints = 1, OldestCheckpoint = Day(143) }, new() { Name = "VM-METIER", State = "Running", MemoryGB = 32, DiskGB = 640, UptimeDays = 20 }, new() { Name = "VM-ESSAI", State = "Off", DiskGB = 60 } } };
        Add("VM-FICHIERS", "Prêt", "192.0.2.7", "", "Windows Server 2019 Standard", "Serveurs").Server = new() { Date = Day(0), Os = "Microsoft Windows Server 2019 Standard", LastBoot = Day(20), Roles = { "Fichiers (14 partage(s))" }, MemoryGB = 16, MemoryFreeGB = 7,
            Disks = { new() { Letter = "C:", SizeGB = 119, FreeGB = 48 }, new() { Letter = "E:", SizeGB = 4096, FreeGB = 890 } },
            Copies = { new() { Name = "Copie vers NAS", Script = @"C:\Scripts\copie.bat", Lines = { @"robocopy E:\Commun \\192.0.2.8\sauvegarde\Commun /MIR /R:2 /W:5" }, Mirror = true, Enabled = true, LastRun = Day(0.4), NextRun = Day(-0.6), Result = 0 }, new() { Name = "Copie Comptabilité", Lines = { @"robocopy.exe E:\Compta \\192.0.2.8\sauvegarde\Compta /E" }, Enabled = true, LastRun = Day(1.4), NextRun = Day(-0.6), Result = 8 } } };
        s.Nas.Add(new() { Host = "192.0.2.8", Status = new() { Name = "NAS-SAUVEGARDE", Model = "NAS 4 baies", Read = now, Volumes = { new() { Name = "Volume 1 (RAID 5)", Total = 10.7 * Math.Pow(1024, 4), Free = 0.66 * Math.Pow(1024, 4), Status = "Ready" } },
            Disks = { new() { Name = "HDD1", Model = "Disque 4 To", Temp = "38 °C", Smart = "GOOD" }, new() { Name = "HDD2", Model = "Disque 4 To", Temp = "39 °C", Smart = "GOOD" }, new() { Name = "HDD3", Model = "Disque 4 To", Temp = "44 °C", Smart = "Warning" }, new() { Name = "HDD4", Model = "Disque 4 To", Temp = "40 °C", Smart = "GOOD" } } } });
        s.Profiles[0].Name = "Comptabilité";
        s.Profiles[0].Steps = new() { SetupActions.Act("gpo"), new() { Kind = "software", Files = { @"\\SRV-FICHIERS\Logiciels\7z2409-x64.msi" } }, new() { Kind = "anydesk" }, SetupActions.Act("reveil"), SetupActions.Act("updates") };
        s.Profiles.Add(new() { Name = "Atelier", Steps = { SetupActions.Act("gpo"), SetupActions.Act("veille") } });
        s.Settings.MorningRead = now;
        s.Network.SetReference();
        Dev("192.0.2.117", "02:00:5E:00:01:17", "", "Inconnu", "Appareil web", "80 http");
        s.AddJournal(new() { Time = now.AddHours(-3), Technician = "admin.demo", Computer = "PC-COMPTA-04", Action = "Vider la file d'impression", Status = "OK", Details = "File d'impression vidée (3 fichier(s)), spouleur redémarré." });
        s.AddJournal(new() { Time = now.AddMinutes(-20), Technician = "admin.demo", Computer = "PC-COMPTA-04", Action = "Inventaire", Status = "OK", Details = "Inventaire lu." });
    }
}
