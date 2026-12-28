using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace ParcToolkit.Services;

public sealed class AppSettings
{
    public string Technician { get; set; } = Environment.UserName;
    public string PsExecPath { get; set; } = "";
    /// <summary>Adresses autorisées à joindre WinRM sur les postes, séparées par des virgules. Vide = pas de restriction.</summary>
    public string? AdminAddresses { get; set; }
    public int Throttle { get; set; } = 12;
    public string SearchBase { get; set; } = "";
}

/// <summary>Fiches, réglages et journal, dans %APPDATA%\ParcToolkit. Aucun mot de passe n'est enregistré.</summary>
public sealed class Store
{
    static readonly JsonSerializerOptions Json = new() { WriteIndented = false };
    public static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ParcToolkit");
    static string ParcFile => Path.Combine(Dir, "parc.json");
    static string SettingsFile => Path.Combine(Dir, "reglages.json");
    static string JournalFile => Path.Combine(Dir, "journal.jsonl");

    readonly bool _readOnly;
    public ObservableCollection<Poste> Postes { get; } = new();
    public ObservableCollection<JournalEntry> Journal { get; } = new();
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
            if (File.Exists(JournalFile))
                foreach (var line in File.ReadLines(JournalFile).Reverse().Take(5000))
                    try { if (JsonSerializer.Deserialize<JournalEntry>(line) is { } j) Journal.Add(j); } catch (JsonException) { }
        }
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
    public void SaveSettings() => Write(SettingsFile, Settings);

    public void AddJournal(JournalEntry e)
    {
        Journal.Insert(0, e);
        if (_readOnly) return;
        Directory.CreateDirectory(Dir);
        File.AppendAllText(JournalFile, JsonSerializer.Serialize(e, Json) + Environment.NewLine);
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
