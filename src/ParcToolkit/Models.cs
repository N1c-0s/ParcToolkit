using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Text.Json.Serialization;

namespace ParcToolkit;

public enum LogLevel { Info, Ok, Attention, Erreur }

public sealed record LogEntry(DateTime Time, string Computer, LogLevel Level, string Message)
{
    public string TimeText => Time.ToString("HH:mm:ss");
    public string LevelText => Level.ToString().ToUpperInvariant();
    public string Text => Computer.Length > 0 && Computer != "-" ? $"{Computer} · {Message}" : Message;
}

public sealed class DiskInfo { public string Letter { get; set; } = ""; public double SizeGB { get; set; } public double FreeGB { get; set; } }
public sealed class PhysicalDiskInfo { public string Name { get; set; } = ""; public string Media { get; set; } = ""; public string Health { get; set; } = ""; }
public sealed class NetworkInfo { public string Name { get; set; } = ""; public string Mac { get; set; } = ""; public string Ip { get; set; } = ""; public string Gateway { get; set; } = ""; public bool Dhcp { get; set; } }
public sealed class AntivirusInfo { public string Name { get; set; } = ""; public bool Active { get; set; } public bool UpToDate { get; set; } }
public sealed class RemoteDesktopInfo { public bool Enabled { get; set; } public bool ByPolicy { get; set; } public bool Nla { get; set; } public int Port { get; set; } public bool Supported { get; set; } }
public sealed class AnyDeskInfo { public string Id { get; set; } = ""; public string Alias { get; set; } = ""; public string Version { get; set; } = ""; public bool Portable { get; set; } public bool Running { get; set; } }
public sealed class SoftwareInfo { public string Name { get; set; } = ""; public string Version { get; set; } = ""; public string Publisher { get; set; } = ""; }
public sealed class UpdateItem { public string Id { get; set; } = ""; public string Title { get; set; } = ""; public string Kb { get; set; } = ""; public double SizeMB { get; set; } public string Severity { get; set; } = ""; public string Category { get; set; } = ""; }
public sealed class VmInfo
{
    public string Name { get; set; } = "";
    public string State { get; set; } = "";
    public double MemoryGB { get; set; }
    public double DiskGB { get; set; }
    public double UptimeDays { get; set; }
    public int Checkpoints { get; set; }
    public string OldestCheckpoint { get; set; } = "";
    [JsonIgnore] public string StateText => State switch { "Running" => "En marche", "Off" => "Arrêtée", "Saved" => "En pause, enregistrée", "Paused" => "En pause", _ => State };
    [JsonIgnore] public string CheckpointText => Checkpoints == 0 ? "" : $"{Checkpoints}, le plus ancien du {OldestCheckpoint}";
    [JsonIgnore] public bool OldCheckpoint => DateTime.TryParse(OldestCheckpoint, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) && (DateTime.Now - d).TotalDays > 7;
}

/// <summary>Tâche planifiée qui lance Robocopy.</summary>
public sealed class CopyTask
{
    public string Name { get; set; } = "";
    public string Script { get; set; } = "";
    public List<string> Lines { get; set; } = new();
    public bool Mirror { get; set; }
    public bool Enabled { get; set; }
    public bool Running { get; set; }
    public string LastRun { get; set; } = "";
    public string NextRun { get; set; } = "";
    public long Result { get; set; }
    [JsonIgnore] public bool Failed => !Running && LastRun.Length > 0 && Result is not (0x41301 or 0x41303 or 0x41325) and (>= 8 or < 0);
    /// <summary>Codes Robocopy : 0 à 7 = copie faite, 8 et plus = au moins un fichier en échec. Avec un script, c'est le code du script.</summary>
    [JsonIgnore] public string ResultText => Running ? "En cours" : LastRun.Length == 0 ? "Jamais lancée" : Failed ? $"ÉCHEC (code {(Result > 0xFFFF ? "0x" + Result.ToString("X") : Result)})" : Script.Length > 0 && Result <= 7 ? $"Terminée (code {Result} du script)" : Result == 0 ? "Rien de nouveau à copier" : Result <= 7 ? $"Copie faite (code {Result})" : "Terminée";
    [JsonIgnore] public string ModeText => Mirror ? "Miroir : efface aussi" : "Copie";
    [JsonIgnore] public string LineText => string.Join("  |  ", Lines);
}

/// <summary>État d'un serveur, lu à la demande.</summary>
public sealed class ServerInfo
{
    public string Date { get; set; } = "";
    public string Os { get; set; } = "";
    public string LastBoot { get; set; } = "";
    public List<string> Roles { get; set; } = new();
    public bool RebootPending { get; set; }
    public double MemoryGB { get; set; }
    public double MemoryFreeGB { get; set; }
    public List<DiskInfo> Disks { get; set; } = new();
    public List<PhysicalDiskInfo> PhysicalDisks { get; set; } = new();
    public List<string> StoppedServices { get; set; } = new();
    public List<VmInfo> Vms { get; set; } = new();
    public string VmError { get; set; } = "";
    public List<CopyTask> Copies { get; set; } = new();
    public List<string> BackupTools { get; set; } = new();
    /// <summary>Dernière Sauvegarde Windows Server réussie, « jamais », ou vide si elle n'est pas installée.</summary>
    public string WindowsBackup { get; set; } = "";

    [JsonIgnore] public string DiskText => string.Join("   ", Disks.Select(d => $"{d.Letter} {d.FreeGB:0} / {d.SizeGB:0} Go"));

    public List<Alert> Alerts()
    {
        var l = new List<Alert>();
        foreach (var d in PhysicalDisks.Where(d => d.Health.Length > 0 && d.Health != "Healthy")) l.Add(new("error", $"Disque {d.Name} : état {d.Health}"));
        foreach (var d in Disks.Where(d => d.FreeGB / d.SizeGB < 0.10 || d.FreeGB < 10)) l.Add(new(d.FreeGB < 5 || d.FreeGB / d.SizeGB < 0.03 ? "error" : "warn", $"{d.Letter} presque plein : {d.FreeGB:0.#} Go libres"));
        foreach (var c in Copies)
        {
            if (!c.Enabled) l.Add(new("warn", $"Copie « {c.Name} » désactivée"));
            else if (c.Failed) l.Add(new("error", $"Copie « {c.Name} » en échec le {c.LastRun}"));
            else if (DateTime.TryParse(c.LastRun, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) && (DateTime.Now - d).TotalDays > 8) l.Add(new("warn", $"Copie « {c.Name} » pas lancée depuis {(int)(DateTime.Now - d).TotalDays} jours"));
        }
        foreach (var v in Vms.Where(v => v.OldCheckpoint)) l.Add(new("warn", $"VM {v.Name} : point de contrôle du {v.OldestCheckpoint}"));
        if (StoppedServices.Count > 0) l.Add(new("warn", $"{StoppedServices.Count} service(s) automatique(s) arrêté(s) : {string.Join(", ", StoppedServices.Take(3))}{(StoppedServices.Count > 3 ? "…" : "")}"));
        if (RebootPending) l.Add(new("warn", "Redémarrage en attente"));
        return l.OrderBy(a => a.Kind == "error" ? 0 : 1).ToList();
    }
}

public sealed class ServiceItem { public string Name { get; set; } = ""; public string Title { get; set; } = ""; public string State { get; set; } = ""; public string Start { get; set; } = ""; public string Account { get; set; } = ""; }
public sealed class ProcessItem { public int Id { get; set; } public string Name { get; set; } = ""; public double MemoryMB { get; set; } public double CpuSec { get; set; } }

/// <param name="Daily">À voir dans le relevé du matin ; les autres points restent dans la fiche.</param>
public sealed record Alert(string Kind, string Text, bool Daily = true);

public sealed class Inventory
{
    public string Date { get; set; } = "";
    public string Domain { get; set; } = "";
    public string Manufacturer { get; set; } = "";
    public string Model { get; set; } = "";
    public string Serial { get; set; } = "";
    public string Bios { get; set; } = "";
    public string Cpu { get; set; } = "";
    public double RamGB { get; set; }
    public bool Laptop { get; set; }
    public bool Server { get; set; }
    public string Os { get; set; } = "";
    public string Release { get; set; } = "";
    public string Build { get; set; } = "";
    public string Installed { get; set; } = "";
    public string LastBoot { get; set; } = "";
    public string LastUpdate { get; set; } = "";
    public bool RebootPending { get; set; }
    public string User { get; set; } = "";
    public string BitLocker { get; set; } = "";
    public string Office { get; set; } = "";
    public string OfficeVersion { get; set; } = "";
    public RemoteDesktopInfo? RemoteDesktop { get; set; }
    public AnyDeskInfo? AnyDesk { get; set; }
    public List<AntivirusInfo> Antivirus { get; set; } = new();
    public List<DiskInfo> Disks { get; set; } = new();
    public List<PhysicalDiskInfo> PhysicalDisks { get; set; } = new();
    public List<NetworkInfo> Networks { get; set; } = new();
    public List<SoftwareInfo> Software { get; set; } = new();

    static DateTime? Day(string s) => DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    /// <summary>Points à surveiller, du plus grave au moins grave.</summary>
    public List<Alert> Alerts()
    {
        var l = new List<Alert>();
        var read = Day(Date) ?? DateTime.Now;
        foreach (var d in PhysicalDisks.Where(d => d.Health.Length > 0 && d.Health != "Healthy"))
            l.Add(new("error", $"Disque {d.Name} : état {d.Health}, sauvegarder et remplacer"));
        foreach (var d in Disks.Where(d => d.SizeGB > 0 && (d.FreeGB / d.SizeGB < 0.10 || d.FreeGB < 10)))
            l.Add(new(d.FreeGB < 5 ? "error" : "warn", $"{d.Letter} presque plein : {d.FreeGB:0.#} Go libres"));
        if (!Server && Antivirus.Count > 0 && !Antivirus.Any(a => a.Active)) l.Add(new("error", "Aucun antivirus actif"));
        foreach (var a in Antivirus.Where(a => a.Active && !a.UpToDate)) l.Add(new("warn", $"{a.Name} : signatures anciennes"));
        if (Os.Contains("Windows 10") && !Os.Contains("LTSC")) l.Add(new("warn", "Windows 10 : support standard terminé le 14/10/2025", false));
        if (Laptop && BitLocker == "Désactivé") l.Add(new("warn", "Portable sans BitLocker actif", false));
        if (RebootPending) l.Add(new("warn", "Redémarrage en attente"));
        if (!Server && Day(LastBoot) is DateTime b && (read - b).TotalDays > 30) l.Add(new("warn", $"Pas redémarré depuis {(int)(read - b).TotalDays} jours"));
        if (Day(LastUpdate) is DateTime u && (read - u).TotalDays > 60) l.Add(new("warn", $"Dernière mise à jour Windows : {u:dd/MM/yyyy}", false));
        return l.OrderBy(a => a.Kind == "error" ? 0 : 1).ToList();
    }
}

public sealed class Poste : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public void Changed() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));

    public string Name { get; set; } = "";
    public string Os { get; set; } = "";
    public string Ou { get; set; } = "";
    public string Description { get; set; } = "";
    public string LastLogon { get; set; } = "";
    public string State { get; set; } = "Non testé";
    public string Ip { get; set; } = "";
    public string User { get; set; } = "";
    public string Tested { get; set; } = "";
    public string Note { get; set; } = "";
    public Inventory? Inventory { get; set; }
    /// <summary>Port 3389 joignable depuis ce PC au dernier test ; null si non testé.</summary>
    public bool? RdpOpen { get; set; }
    /// <summary>Mises à jour Windows en attente à la dernière recherche ; null si jamais cherché.</summary>
    public int? PendingUpdates { get; set; }
    public string UpdatesRead { get; set; } = "";
    /// <summary>Dernier état lu par la page Serveurs.</summary>
    public ServerInfo? Server { get; set; }
    [JsonIgnore] public bool IsServer => Server != null || Inventory?.Server == true || Os.Contains("Server", StringComparison.OrdinalIgnoreCase);
    [JsonIgnore] public string ServerRoles => Server == null ? "" : string.Join(", ", Server.Roles);
    [JsonIgnore] public string ServerDisks => Server?.DiskText ?? "";
    [JsonIgnore] public string ServerRead => Server?.Date ?? "";
    [JsonIgnore] public string ServerTodo => Server == null ? "Pas encore lu" : Server.Alerts() is { Count: > 0 } a ? string.Join(" · ", a.Select(x => x.Text)) : "Rien à signaler";
    /// <summary>Lu par l'inventaire, ou directement par C$.</summary>
    public AnyDeskInfo? AnyDesk { get; set; }

    bool _checked;
    [JsonIgnore]
    public bool Checked
    {
        get => _checked;
        set { if (_checked == value) return; _checked = value; PropertyChanged?.Invoke(this, new(nameof(Checked))); CheckedChanged?.Invoke(); }
    }
    public static event Action? CheckedChanged;

    [JsonIgnore] public int AlertCount => Inventory?.Alerts().Count ?? 0;
    /// <summary>Autres postes à qui le DNS donne la même adresse : au moins un enregistrement est périmé.</summary>
    [JsonIgnore] public string SameIp { get; set; } = "";
    /// <summary>Jours depuis la dernière connexion au domaine (à 14 jours près) ; null si l'annuaire n'a pas été lu.</summary>
    [JsonIgnore] public int? DaysSinceLogon => DateTime.TryParse(LastLogon, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? (int)(DateTime.Now - d).TotalDays : null;
    [JsonIgnore] public bool Inactive => DaysSinceLogon > 90;
    [JsonIgnore] public string AlertText => SameIp.Length > 0 ? $"DNS à vérifier : même adresse que {SameIp}" : Inventory == null && Inactive ? $"Pas connecté au domaine depuis {DaysSinceLogon} jours" : Inventory == null ? "Pas d'inventaire" : AlertCount == 0 ? "Rien à signaler" : Inventory.Alerts()[0].Text + (AlertCount > 1 ? $"  (+{AlertCount - 1})" : "");
    [JsonIgnore] public List<Alert> DailyAlerts => Inventory?.Alerts().Where(a => a.Daily).ToList() ?? new();
    [JsonIgnore] public string DailyText => string.Join(" · ", DailyAlerts.Select(a => a.Text));
    [JsonIgnore] public string Model => Inventory?.Model ?? "";
    [JsonIgnore] public string OsText => Inventory == null ? Os : $"{Inventory.Os.Replace("Microsoft ", "")} {Inventory.Release}".Trim();

    public bool Matches(string q) =>
        q.Length == 0 ||
        new[] { Name, User, Ip, Os, Ou, Description, Note, Inventory?.Serial, Inventory?.Model, AnyDesk?.Id, AnyDesk?.Alias }.Any(x => x?.Contains(q, StringComparison.OrdinalIgnoreCase) == true) ||
        Inventory?.Networks.Any(n => Network.MacAddress.Contains(n.Mac, q)) == true;
}

public sealed class JournalEntry
{
    public DateTime Time { get; set; }
    public string Technician { get; set; } = "";
    public string Computer { get; set; } = "";
    public string Action { get; set; } = "";
    public string Status { get; set; } = "";
    public string Details { get; set; } = "";
    [JsonIgnore] public string TimeText => Time.ToString("dd/MM/yyyy HH:mm");
}
