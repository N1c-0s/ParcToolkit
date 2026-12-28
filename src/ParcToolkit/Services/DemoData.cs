using System;

namespace ParcToolkit.Services;

/// <summary>Parc fictif du mode --demo.</summary>
static class DemoData
{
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
            Cpu = "Intel Core i5", RamGB = 15.8, Laptop = laptop, Os = "Microsoft " + os, Release = rel, Build = "26200.1", Installed = "2025-03-11",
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
        c.Inventory.RebootPending = true; c.Note = "Double écran. À remplacer en 2027."; c.Checked = true;
        Add("PC-ATELIER-02", "WinRM fermé", "192.0.2.42", "", "Windows 11 Professionnel", "Atelier").Checked = true;
        Add("PC-DIRECTION-01", "Accès refusé", "192.0.2.11", "", "Windows 11 Professionnel", "Direction");
        Add("PC-REUNION", "Hors ligne", "192.0.2.60", "", "Windows 11 Professionnel", "Salles");
        s.AddJournal(new() { Time = now.AddHours(-3), Technician = "admin.demo", Computer = "PC-COMPTA-04", Action = "Vider la file d'impression", Status = "OK", Details = "File d'impression vidée (3 fichier(s)), spouleur redémarré." });
        s.AddJournal(new() { Time = now.AddMinutes(-20), Technician = "admin.demo", Computer = "PC-COMPTA-04", Action = "Inventaire", Status = "OK", Details = "Inventaire lu." });
    }
}
