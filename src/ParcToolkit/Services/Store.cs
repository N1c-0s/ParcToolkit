using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Security.Cryptography;
using ParcToolkit.Network;

namespace ParcToolkit.Services;

public sealed class AppSettings
{
    public string Technician { get; set; } = Environment.UserName;
    public string PsExecPath { get; set; } = "";
    /// <summary>Adresses autorisées à joindre WinRM sur les postes, séparées par des virgules. Vide = pas de restriction.</summary>
    public string? AdminAddresses { get; set; }
    public int Throttle { get; set; } = 12;
    public string SearchBase { get; set; } = "";
    public string NmapPath { get; set; } = "";
    public string AnyDeskPath { get; set; } = "";
    /// <summary>Installateur AnyDesk à déployer, et mot de passe d'accès chiffré (DPAPI) si vous choisissez de le retenir.</summary>
    public string AnyDeskInstaller { get; set; } = "";
    public string AnyDeskSecret { get; set; } = "";
    /// <summary>Community SNMP des imprimantes, chiffrée ; vide = « public ».</summary>
    public string PrinterCommunity { get; set; } = "";
    /// <summary>Verrouillage après ce nombre de minutes sans activité ; 0 = jamais.</summary>
    public int LockMinutes { get; set; } = 15;
    public bool LockAtStart { get; set; } = true;
    /// <summary>Notification Windows à la fin d'une action, si l'application est derrière une autre fenêtre.</summary>
    public bool Notify { get; set; } = true;
    /// <summary>Journal en direct déplié.</summary>
    public bool LogOpen { get; set; }
    public DateTime? MorningRead { get; set; }
    public bool PingForSwitches { get; set; } = true;
}

/// <summary>Switch enregistré ; les secrets sont chiffrés pour le compte Windows qui les a saisis (DPAPI).</summary>
public sealed class SavedSwitch
{
    public string Name { get; set; } = "";
    public string Host { get; set; } = "";
    public int Version { get; set; } = 3;
    public string User { get; set; } = "";
    public string AuthProto { get; set; } = "SHA";
    public string PrivProto { get; set; } = "AES";
    public bool ArpOnly { get; set; }
    public string Community { get; set; } = "";
    public string AuthPass { get; set; } = "";
    public string PrivPass { get; set; } = "";
    public string Status { get; set; } = "Jamais lu";
    public string Model { get; set; } = "";
    [System.Text.Json.Serialization.JsonIgnore] public string Label => Name.Length > 0 ? Name : Host;
    [System.Text.Json.Serialization.JsonIgnore] public string KindText => ArpOnly ? "Routeur (ARP)" : "Switch";
    [System.Text.Json.Serialization.JsonIgnore] public string VersionText => Version == 3 ? "v3" : "v2c";

    static readonly byte[] Entropy = Encoding.ASCII.GetBytes("ParcToolkit");
    public static string Protect(string s) => s.Length == 0 ? "" : Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(s), Entropy, DataProtectionScope.CurrentUser));
    internal static string Unprotect(string s) => s.Length == 0 ? "" : Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(s), Entropy, DataProtectionScope.CurrentUser));

    /// <summary>Lève CryptographicException si les secrets ont été saisis par un autre compte Windows.</summary>
    internal SwitchConf ToConf() => new()
    {
        Name = Name, Host = Host, Version = Version, User = User, AuthProto = AuthProto, PrivProto = PrivProto, ArpOnly = ArpOnly,
        Community = Unprotect(Community), AuthPass = Unprotect(AuthPass), PrivPass = Unprotect(PrivPass),
    };
}

/// <summary>NAS suivi en SNMP, lecture seule.</summary>
public sealed class SavedNas
{
    public string Host { get; set; } = "";
    /// <summary>Chiffrée (DPAPI) ; vide = « public ».</summary>
    public string Community { get; set; } = "";
    public NasStatus? Status { get; set; }
    public string Problem { get; set; } = "";
    /// <summary>Lève CryptographicException si elle a été saisie par un autre compte Windows.</summary>
    internal string ReadCommunity() => Community.Length > 0 ? SavedSwitch.Unprotect(Community) : "public";
}

/// <summary>Fiches, réglages, réseau et journal, dans %APPDATA%\ParcToolkit.</summary>
public sealed class Store
{
    static readonly JsonSerializerOptions Json = new() { WriteIndented = false };
    public static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ParcToolkit");
    static string ParcFile => Path.Combine(Dir, "parc.json");
    static string SettingsFile => Path.Combine(Dir, "reglages.json");
    static string NetworkFile => Path.Combine(Dir, "reseau.json");
    static string SwitchFile => Path.Combine(Dir, "switchs.json");
    static string NasFile => Path.Combine(Dir, "nas.json");
    static string ProfileFile => Path.Combine(Dir, "profils.json");
    static string JournalFile => Path.Combine(Dir, "journal.jsonl");

    readonly bool _readOnly;
    public ObservableCollection<Poste> Postes { get; } = new();
    public ObservableCollection<JournalEntry> Journal { get; } = new();
    public ObservableCollection<SavedSwitch> Switches { get; } = new();
    public List<SavedNas> Nas { get; } = new();
    /// <summary>Profils de préparation d'un nouveau PC.</summary>
    public List<SetupProfile> Profiles { get; private set; } = SetupActions.Examples();
    public NetworkData Network { get; private set; } = new();
    public AppSettings Settings { get; private set; } = new();
    /// <summary>Fichiers illisibles mis de côté au démarrage.</summary>
    public List<string> Problems { get; } = new();

    public Store(bool demo)
    {
        _readOnly = demo;
        if (demo) { DemoData.Fill(this); }
        else
        {
            Settings = Read<AppSettings>(SettingsFile) ?? new();
            foreach (var p in (Read<List<Poste>>(ParcFile) ?? new()).OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)) Postes.Add(p);
            Network = Read<NetworkData>(NetworkFile) ?? new();
            foreach (var w in Read<List<SavedSwitch>>(SwitchFile) ?? new()) Switches.Add(w);
            Nas.AddRange(Read<List<SavedNas>>(NasFile) ?? new());
            Profiles = Read<List<SetupProfile>>(ProfileFile) ?? Profiles;
            if (File.Exists(JournalFile))
                foreach (var line in File.ReadLines(JournalFile).Reverse().Take(5000))
                    try { if (JsonSerializer.Deserialize<JournalEntry>(line) is { } j) Journal.Add(j); } catch (JsonException) { }
        }
        Network.Refresh();
        RefreshSameIp();
        Settings.AdminAddresses ??= string.Join(", ", LocalAddresses());
    }

    T? Read<T>(string file) where T : class
    {
        if (!File.Exists(file)) return null;
        try { return JsonSerializer.Deserialize<T>(File.ReadAllText(file)); }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            var aside = file + $".illisible_{DateTime.Now:yyyyMMdd_HHmmss}";
            try { File.Copy(file, aside); } catch { }
            Problems.Add($"{Path.GetFileName(file)} est illisible, copie gardée : {aside}");
            return null;
        }
    }

    void Write<T>(string file, T value)
    {
        if (_readOnly) return;
        Directory.CreateDirectory(Dir);
        var tmp = file + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(value, Json));
        File.Move(tmp, file, true);
    }

    public void SaveParc() => Write(ParcFile, Postes.ToList());
    /// <summary>Community à utiliser pour les imprimantes ; « public » si rien n'est réglé ou si elle a été saisie par un autre compte Windows.</summary>
    public string PrinterCommunity()
    {
        try { return Settings.PrinterCommunity.Length > 0 ? SavedSwitch.Unprotect(Settings.PrinterCommunity) : "public"; }
        catch (Exception ex) when (ex is CryptographicException or FormatException) { return "public"; }
    }

    public void SaveProfiles() => Write(ProfileFile, Profiles);
    public void SaveNas() => Write(NasFile, Nas);
    public void SaveNetwork() => Write(NetworkFile, Network);
    public void SaveSwitches() => Write(SwitchFile, Switches.ToList());

    /// <summary>MAC d'un poste : son inventaire, sinon l'appareil du même nom vu par le scanner.</summary>
    public List<string> MacsOf(Poste p)
    {
        if (p.Inventory is { Networks.Count: > 0 } i) return i.Networks.Select(n => n.Mac).Where(m => m.Length > 0).ToList();
        return Network.Devices.Where(d => d.Mac.Length > 0 && d.Host.Split('.')[0].Equals(p.Name.Split('.')[0], StringComparison.OrdinalIgnoreCase)).Select(d => d.Mac).ToList();
    }

    /// <summary>MAC → (IP, nom), pour nommer les appareils vus par les switchs.</summary>
    public Dictionary<string, (string Ip, string Host)> KnownMacs()
    {
        var k = new Dictionary<string, (string, string)>();
        foreach (var d in Network.Devices.Where(d => d.Mac.Length > 0)) k[d.Mac] = (d.Ip, d.Host);
        foreach (var p in Postes) foreach (var n in p.Inventory?.Networks ?? new()) if (n.Mac.Length > 0) k[n.Mac] = (n.Ip.Split(',')[0], p.Name);
        return k;
    }

    public void SaveSettings() => Write(SettingsFile, Settings);

    public void AddJournal(JournalEntry e)
    {
        Journal.Insert(0, e);
        if (_readOnly) return;
        Directory.CreateDirectory(Dir);
        File.AppendAllText(JournalFile, JsonSerializer.Serialize(e, Json) + Environment.NewLine);
    }

    public void RefreshSameIp()
    {
        var groups = Postes.Where(p => p.Ip.Length > 0).GroupBy(p => p.Ip).ToDictionary(g => g.Key, g => g.ToList());
        foreach (var p in Postes)
        {
            var others = p.Ip.Length > 0 ? groups[p.Ip].Where(o => o != p).Select(o => o.Name).ToList() : new();
            var text = others.Count == 0 ? "" : others[0] + (others.Count > 1 ? $" (+{others.Count - 1})" : "");
            if (p.SameIp == text) continue;
            p.SameIp = text;
            p.Changed();
        }
    }

    public Poste? Find(string name) => Postes.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    public Poste GetOrAdd(string name)
    {
        if (Find(name) is { } p) return p;
        p = new Poste { Name = name };
        var i = 0;
        while (i < Postes.Count && string.Compare(Postes[i].Name, name, StringComparison.OrdinalIgnoreCase) < 0) i++;
        Postes.Insert(i, p);
        return p;
    }

    static IEnumerable<string> LocalAddresses() => NetworkInterface.GetAllNetworkInterfaces()
        .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback && n.GetIPProperties().GatewayAddresses.Count > 0)
        .SelectMany(n => n.GetIPProperties().UnicastAddresses)
        .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork).Select(a => a.Address.ToString()).Distinct();

    /// <summary>CSV pour Excel : séparateur « ; », et aucune cellule interprétée comme une formule.</summary>
    public static void WriteCsv(string file, IEnumerable<string[]> rows)
    {
        static string Cell(string s)
        {
            if (s.Length > 0 && "=+-@\t".Contains(s[0])) s = "'" + s;
            return "\"" + s.Replace("\"", "\"\"") + "\"";
        }
        File.WriteAllLines(file, rows.Select(r => string.Join(";", r.Select(c => Cell(c ?? "")))), new UTF8Encoding(true));
    }
}
