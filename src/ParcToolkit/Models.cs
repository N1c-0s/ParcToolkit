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
    [JsonIgnore] public string CheckpointText => Checkpoints == 0 ? "" : $"{Checkpoints}, le plus ancien du {Dates.Fr(OldestCheckpoint)}";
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

public static class Dates
{
    /// <summary>« 2026-08-08 01:23 », tel qu'enregistré, devient « 08/08/2026 01:23 ». Le reste est rendu tel quel.</summary>
    public static string Fr(string s) => DateTime.TryParseExact(s, new[] { "yyyy-MM-dd HH:mm", "yyyy-MM-dd" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d.ToString(s.Length > 10 ? "dd/MM/yyyy HH:mm" : "dd/MM/yyyy", CultureInfo.InvariantCulture) : s;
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

    [JsonIgnore] public string DiskText => string.Join("\n", Disks.Select(d => $"{d.Letter} {d.FreeGB:0} / {d.SizeGB:0} Go"));

    public List<Alert> Alerts()
    {
        var l = new List<Alert>();
        foreach (var d in PhysicalDisks.Where(d => d.Health.Length > 0 && d.Health != "Healthy")) l.Add(new("error", $"Disque {d.Name} : état {d.Health}", Short: "Disque à remplacer"));
        foreach (var d in Disks.Where(d => d.FreeGB / d.SizeGB < 0.10 || d.FreeGB < 10)) l.Add(new(d.FreeGB < 5 || d.FreeGB / d.SizeGB < 0.03 ? "error" : "warn", $"{d.Letter} presque plein : {d.FreeGB:0.#} Go libres", Short: $"{d.Letter} presque plein"));
        foreach (var c in Copies)
        {
            if (!c.Enabled) l.Add(new("warn", $"Copie « {c.Name} » désactivée", Short: "Copie désactivée"));
            else if (c.Failed) l.Add(new("error", $"Copie « {c.Name} » en échec le {Dates.Fr(c.LastRun)}", Short: "Copie en échec"));
            else if (DateTime.TryParse(c.LastRun, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) && (DateTime.Now - d).TotalDays > 8) l.Add(new("warn", $"Copie « {c.Name} » pas lancée depuis {(int)(DateTime.Now - d).TotalDays} jours", Short: "Copie en retard"));
        }
        foreach (var v in Vms.Where(v => v.OldCheckpoint)) l.Add(new("warn", $"VM {v.Name} : point de contrôle du {Dates.Fr(v.OldestCheckpoint)}", Short: "Point de contrôle"));
        if (StoppedServices.Count > 0) l.Add(new("warn", $"{StoppedServices.Count} service(s) automatique(s) arrêté(s) : {string.Join(", ", StoppedServices.Take(3))}{(StoppedServices.Count > 3 ? "…" : "")}", Short: "Service arrêté"));
        if (RebootPending) l.Add(new("warn", "Redémarrage en attente", Short: "À redémarrer"));
        return l.OrderBy(a => a.Kind == "error" ? 0 : 1).ToList();
    }
}

public sealed class ServiceItem { public string Name { get; set; } = ""; public string Title { get; set; } = ""; public string State { get; set; } = ""; public string Start { get; set; } = ""; public string Account { get; set; } = ""; }
public sealed class ProcessItem { public int Id { get; set; } public string Name { get; set; } = ""; public double MemoryMB { get; set; } public double CpuSec { get; set; } }

/// <param name="Daily">À voir dans le relevé du matin ; les autres points restent dans la fiche.</param>
/// <summary>Point à voir. Code : ce que la fiche peut proposer ; Short : texte de la pastille ; Detail : explication.</summary>
public sealed record Alert(string Kind, string Text, bool Daily = true, string Code = "", string Short = "", string Detail = "");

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
    /// <summary>Mémoire libre au moment de l'inventaire ; null si elle n'a pas été lue.</summary>
    public double? RamFreeGB { get; set; }
    /// <summary>Fichiers temporaires de plus de 7 jours ; null si non mesuré.</summary>
    public double? TempMB { get; set; }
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
            l.Add(new("error", $"Disque {d.Name} : état {d.Health}, sauvegarder et remplacer", Code: "phys", Short: "Disque à remplacer", Detail: $"{d.Name} : Windows le signale « {d.Health} ». Sauvegardez avant toute chose."));
        foreach (var d in Disks.Where(d => d.SizeGB > 0 && (d.FreeGB / d.SizeGB < 0.10 || d.FreeGB < 10)))
            l.Add(new(d.FreeGB < 5 ? "error" : "warn", $"{d.Letter} presque plein : {d.FreeGB:0.#} Go libres", Code: d.Letter == "C:" ? "disk" : "data", Short: $"{d.Letter} presque plein", Detail: $"{d.FreeGB:0.#} Go libres sur {d.SizeGB:0}." + (d.Letter == "C:" && TempMB > 100 ? $" {TempMB / 1024:0.#} Go de fichiers temporaires à récupérer." : "")));
        if (!Server && Antivirus.Count > 0 && !Antivirus.Any(a => a.Active)) l.Add(new("error", "Aucun antivirus actif", Code: "av", Short: "Sans antivirus", Detail: "Aucune protection en marche d'après Windows."));
        foreach (var a in Antivirus.Where(a => a.Active && !a.UpToDate)) l.Add(new("warn", $"{a.Name} : signatures anciennes", Code: "sig", Short: "Antivirus ancien", Detail: "Les signatures ne sont plus à jour."));
        if (Os.Contains("Windows 10") && !Os.Contains("LTSC")) l.Add(new("warn", "Windows 10 : support standard terminé le 14/10/2025", false, "win10", "Windows 10", "Plus de mises à jour de sécurité gratuites depuis le 14/10/2025."));
        if (Laptop && BitLocker == "Désactivé") l.Add(new("warn", "Portable sans BitLocker actif", false, "bitlocker", "Sans BitLocker", "Le disque est lisible en cas de vol."));
        if (RebootPending) l.Add(new("warn", "Redémarrage en attente", Code: "reboot", Short: "À redémarrer", Detail: "Une installation attend le redémarrage du poste."));
        if (!Server && Day(LastBoot) is DateTime b && (read - b).TotalDays > 30) l.Add(new("warn", $"Pas redémarré depuis {(int)(read - b).TotalDays} jours", Code: "uptime", Short: "À redémarrer", Detail: $"Dernier démarrage le {b:dd/MM/yyyy}."));
        if (Day(LastUpdate) is DateTime u && (read - u).TotalDays > 60) l.Add(new("warn", $"Dernière mise à jour Windows : {u:dd/MM/yyyy}", false, "update", "Mises à jour", "Aucune mise à jour installée depuis plus de deux mois."));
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

    // ---------------------------------------------------------------- Action en cours, ou tout juste finie. Jamais enregistré.
    /// <summary>Vide, wait, busy, puis ok, warn, err, ou off (testé, éteint).</summary>
    [JsonIgnore] public string Run { get; private set; } = "";
    [JsonIgnore] public string RunTitle { get; private set; } = "";
    [JsonIgnore] public string RunDetail { get; private set; } = "";
    [JsonIgnore] public DateTime RunFrom { get; private set; }
    [JsonIgnore] public bool RunWake { get; private set; }
    bool _runIsState;
    /// <summary>Après un test, la liste montre directement l'état du poste.</summary>
    [JsonIgnore] public string RunMark => _runIsState && Run is not ("wait" or "busy") ? "" : Run;
    [JsonIgnore] public string RunText => Run switch { "wait" => "En attente", "busy" => (RunWake ? "Démarrage attendu, " : "En cours, ") + Views.Motion.Span(DateTime.Now - RunFrom), "ok" => "Fait", "warn" => "À voir", "err" => "Échec", _ => "" };
    [JsonIgnore] public string RunTip => RunTitle + (RunDetail.Length > 0 ? " : " + RunDetail : "");

    /// <param name="isState">Le résultat est l'état du poste lui-même (test de connexion).</param>
    public void SetRun(string run, string title = "", string detail = "", bool wake = false, bool isState = false)
    {
        if (run == "busy" && (Run != "busy" || RunTitle != title)) RunFrom = DateTime.Now;
        (Run, RunTitle, RunDetail, RunWake, _runIsState) = (run, title, detail, wake, isState);
        Changed();
    }
    /// <summary>Une seconde de plus : seul le texte change.</summary>
    public void RunTick() => PropertyChanged?.Invoke(this, new(nameof(RunText)));

    // ---------------------------------------------------------------- Ce que la liste affiche
    IEnumerable<Alert> Urgent => (Server?.Alerts() ?? DailyAlerts).OrderBy(a => a.Kind == "error" ? 0 : 1);
    /// <summary>err : à réparer, warn : à voir, ok : prêt, none : non testé ou injoignable, off : éteint.</summary>
    [JsonIgnore] public string Level => State is "Hors ligne" or "Inconnu du DNS" ? "off" : Urgent.FirstOrDefault()?.Kind switch { "error" => "err", "warn" => "warn", _ => State == "Accès refusé" ? "warn" : State is "Prêt" or "WinRM fermé" ? "ok" : "none" };
    [JsonIgnore] public int LevelRank => Array.IndexOf(new[] { "err", "warn", "ok", "none", "off" }, Level);
    [JsonIgnore] public string StateText
    {
        get
        {
            if (Level is "off") return State == "Hors ligne" ? "Éteint" : State;
            var l = Urgent.ToList();
            if (l.Count == 0) return Level == "ok" ? "Prêt" : State;
            var t = l[0].Short.Length > 0 ? l[0].Short : l[0].Text;
            return (t.Length > 24 ? t[..23] + "…" : t) + (l.Count > 1 ? $" (+{l.Count - 1})" : "");
        }
    }
    /// <summary>Remarque neutre : WinRM fermé n'est pas une panne, l'application passe par PsExec.</summary>
    [JsonIgnore] public string SideText => SameIp.Length > 0 ? "DNS à vérifier" : State == "WinRM fermé" ? "par PsExec" : "";
    [JsonIgnore] public string UserShort => User.Split('\\')[^1];
    [JsonIgnore] public System.Windows.Media.ImageSource Icon => Views.Art.Small(this);
    [JsonIgnore] public string OsShort => OsText.Replace("Professionnel", "Pro").Replace("Professional", "Pro").Replace("Entreprise", "Ent.").Replace("Enterprise", "Ent.").Replace(" Standard", "").Replace(" Datacenter", "");
    /// <summary>« 11 », « 10 », ou l'année d'un serveur.</summary>
    [JsonIgnore] public string OsTile => System.Text.RegularExpressions.Regex.Match(OsText, @"Server\D*20(\d\d)|Windows (\d+)") is { Success: true } m ? m.Groups[1].Value + m.Groups[2].Value : "?";
    [JsonIgnore] public System.Windows.Media.Brush OsColor => Views.Art.Color(Level is "off" or "none" || OsTile == "?" ? "#5B6D80" : IsServer ? "#4B3FA3" : OsTile == "11" ? "#0B66C3" : "#2F6F96");
    DiskInfo? SystemDisk => (Inventory?.Disks.Count > 0 ? Inventory.Disks : Server?.Disks)?.FirstOrDefault(d => d.Letter == "C:");
    [JsonIgnore] public double DiskUsed => SystemDisk is { SizeGB: > 0 } d ? Math.Max(1, 100 * (d.SizeGB - d.FreeGB) / d.SizeGB) : 0;
    [JsonIgnore] public bool DiskLow => SystemDisk is { SizeGB: > 0 } d && (d.FreeGB / d.SizeGB < 0.10 || d.FreeGB < 10);
    [JsonIgnore] public string DiskText => SystemDisk is { } d ? $"{d.FreeGB:0} Go" : "Pas d'inventaire";
    [JsonIgnore] public string DiskTip => SystemDisk is { } d ? $"C: {d.FreeGB:0.#} Go libres sur {d.SizeGB:0}" : "Lancez un inventaire pour connaître le disque.";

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
