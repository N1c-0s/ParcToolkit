using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace ParcToolkit.Network;

/// <summary>Adresse MAC vue sur un port de switch.</summary>
public sealed class PortMac
{
    public string Mac { get; set; } = "";
    public int Vlan { get; set; }
    public string Ip { get; set; } = "";
    public string Host { get; set; } = "";
    public string Vendor { get; set; } = "";
    public string Type { get; set; } = "";
}

/// <summary>État d'un port au dernier relevé.</summary>
public sealed class SwitchPort
{
    public string SwitchHost { get; set; } = "";
    public string Switch { get; set; } = "";
    public int Index { get; set; }
    public string Name { get; set; } = "";
    public string Alias { get; set; } = "";
    public string State { get; set; } = "";
    public string Speed { get; set; } = "";
    public string Vlan { get; set; } = "";
    public string Poe { get; set; } = "";
    public string Role { get; set; } = "";
    public string Type { get; set; } = "";
    public string Neighbor { get; set; } = "";
    /// <summary>Jours depuis le dernier changement d'état ; -1 = inconnu.</summary>
    public double SinceDays { get; set; } = -1;
    public bool Uplink { get; set; }
    public bool Trunk { get; set; }
    public DateTime Read { get; set; }
    public List<PortMac> Macs { get; set; } = new();

    static string Join(IEnumerable<string> l) { var a = l.Where(x => x.Length > 0).Distinct().ToList(); return string.Join(", ", a.Take(3)) + (a.Count > 3 ? $" +{a.Count - 3}" : ""); }
    [JsonIgnore] public string MacText => Uplink && Macs.Count > 0 ? $"{Macs.Count} appareils plus loin" : Macs.Count == 0 ? "" : Macs[0].Mac + (Macs.Count > 1 ? $" +{Macs.Count - 1}" : "");
    [JsonIgnore] public string DeviceText => Uplink ? Neighbor : Join(Macs.Select(m => m.Host.Length > 0 ? m.Host : m.Ip.Length > 0 ? m.Ip : m.Vendor));
    [JsonIgnore] public string TypeText => Uplink ? Role : Type;
    [JsonIgnore] public string FreeText => State != "Libre" || SinceDays < 0 ? "" : SinceDays < 1 ? "moins d'un jour" : $"{(int)SinceDays} j";

    public bool Matches(string q)
    {
        if (q.Length == 0) return true;
        if (new[] { Switch, SwitchHost, Name, Alias, State, Vlan, Poe, TypeText, Neighbor }.Any(x => x.Contains(q, StringComparison.OrdinalIgnoreCase))) return true;
        return Macs.Any(m => m.Ip == q || m.Host.Contains(q, StringComparison.OrdinalIgnoreCase) || m.Vendor.Contains(q, StringComparison.OrdinalIgnoreCase)) || Macs.Any(m => MacAddress.Contains(m.Mac, q));
    }
}

/// <summary>Appareil trouvé par le scanner réseau.</summary>
public sealed class NetDevice
{
    public string Ip { get; set; } = "";
    public string Mac { get; set; } = "";
    public string Vendor { get; set; } = "";
    public string Host { get; set; } = "";
    public string Os { get; set; } = "";
    public string Type { get; set; } = "";
    public string Info { get; set; } = "";
    public string Ports { get; set; } = "";
    public string Details { get; set; } = "";
    public DateTime Seen { get; set; }
    /// <summary>Type choisi à la main : les scans ne le changent plus.</summary>
    public bool TypeFixed { get; set; }
    public string Place { get; set; } = "";
    public string Note { get; set; } = "";
    /// <summary>« http » ou « https », d'après la dernière vérification.</summary>
    public string Web { get; set; } = "";
    public PrinterStatus? Printer { get; set; }
    public string PrinterProblem { get; set; } = "";
    [JsonIgnore] public string Online { get; set; } = "";
    [JsonIgnore] public string Behind { get; set; } = "";
    [JsonIgnore] public bool IsPrinter => Type == "Imprimante";
    [JsonIgnore] public string Label => Host.Length > 0 ? Host : Ip;
    [JsonIgnore] public string PlaceText => Place.Length > 0 ? Place : Printer?.Location ?? "";
    [JsonIgnore] public string PagesText => Printer?.Pages is { } n ? n.ToString("N0", System.Globalization.CultureInfo.GetCultureInfo("fr-FR")) : "";
    [JsonIgnore] public string ModelText => Printer is { Model.Length: > 0 } p ? p.Model : Vendor;
    [JsonIgnore] public List<Supply> Inks => Printer?.Inks ?? new();
    [JsonIgnore] public string PrinterState => PrinterProblem.Length > 0 ? PrinterProblem : Printer == null ? "Jamais relevée" : Printer.Errors.Length > 0 ? Printer.Errors : "Prête";
    [JsonIgnore] public string PrinterRead => Printer?.Read.ToString("dd/MM HH:mm") ?? "";
    [JsonIgnore] public bool IsNew { get; set; }
    [JsonIgnore] public string NewText => IsNew ? "NOUVEAU" : "";
    [JsonIgnore] public string OsInfo => string.Join(" · ", new[] { Os, Info }.Where(x => x.Length > 0));
    [JsonIgnore] public string SeenText => Seen.ToString("dd/MM HH:mm");
    [JsonIgnore] public string PluggedInto { get; set; } = "";

    public bool Matches(string q) => q.Length == 0 || Ip == q || new[] { Ip, Host, Vendor, Type, Ports, Os, Info, Place, Note, Printer?.Model ?? "", Printer?.Serial ?? "" }.Any(x => x.Contains(q, StringComparison.OrdinalIgnoreCase)) || MacAddress.Contains(Mac, q);
}

public static class MacAddress
{
    public static string Hex(string s) => new(s.Where(char.IsAsciiHexDigit).Select(char.ToUpperInvariant).ToArray());

    /// <summary>q est une MAC, entière ou partielle (4 chiffres au moins), dans n'importe quelle écriture ; une adresse IP n'en est pas une.</summary>
    public static bool Contains(string mac, string q)
    {
        if (q.Any(c => !char.IsAsciiHexDigit(c) && c is not (':' or '-' or '.' or ' '))) return false;
        if (q.Contains('.') && q.Split('.').Any(p => p.Length != 4)) return false;
        var h = Hex(q);
        return h.Length >= 4 && Hex(mac).Contains(h);
    }
}

public sealed record PortLocation(SwitchPort Port, PortMac Mac, bool Certain);

/// <summary>Données réseau conservées : ports, appareils et référence.</summary>
public sealed class NetworkData
{
    public List<SwitchPort> Ports { get; set; } = new();
    public List<NetDevice> Devices { get; set; } = new();
    /// <summary>MAC (ou IP quand la MAC est inconnue) déjà connues ; null = aucune référence.</summary>
    public HashSet<string>? Reference { get; set; }

    static string Key(NetDevice d) => d.Mac.Length > 0 ? d.Mac : d.Ip;

    /// <summary>Meilleur port pour ces MAC : port d'accès d'abord, puis celui qui voit le moins d'appareils.</summary>
    public PortLocation? Locate(IEnumerable<string> macs)
    {
        var set = macs.Select(MacAddress.Hex).Where(h => h.Length == 12).ToHashSet();
        if (set.Count == 0) return null;
        return Ports.SelectMany(p => p.Macs.Where(m => set.Contains(MacAddress.Hex(m.Mac))).Select(m => new PortLocation(p, m, !p.Uplink && !p.Trunk)))
            .OrderBy(l => l.Port.Uplink ? 2 : l.Port.Trunk ? 1 : 0).ThenBy(l => l.Port.Macs.Count).FirstOrDefault();
    }

    public void SetReference() { Reference = Devices.SelectMany(d => new[] { d.Mac, d.Mac.Length == 0 ? d.Ip : "" }).Where(x => x.Length > 0).ToHashSet(); Refresh(); }

    public void Refresh()
    {
        foreach (var d in Devices)
        {
            d.IsNew = Reference != null && !Reference.Contains(Key(d));
            var l = d.Mac.Length > 0 ? Locate(new[] { d.Mac }) : null;
            d.Behind = l is { Certain: true } ? string.Join(", ", l.Port.Macs.Where(m => m != l.Mac).Take(3).Select(m => m.Host.Length > 0 ? m.Host : m.Ip.Length > 0 ? m.Ip : m.Mac)) : "";
            d.PluggedInto = l == null ? "" : (l.Certain ? "" : "vers ") + $"{l.Port.Switch} {l.Port.Name}";
        }
    }

    /// <summary>Ajoute le résultat d'un scan. Un scan rapide n'efface pas les ports ni le type trouvés par un scan complet.</summary>
    internal int Merge(IEnumerable<NmapHost> hosts)
    {
        var n = 0;
        foreach (var h in hosts)
        {
            n++;
            // Même MAC = même appareil, même si son adresse IP a changé.
            var d = h.Mac.Length > 0 ? Devices.FirstOrDefault(x => x.Mac == h.Mac) ?? Devices.FirstOrDefault(x => x.Mac.Length == 0 && x.Ip == h.Ip)
                                     : Devices.Where(x => x.Ip == h.Ip).OrderByDescending(x => x.Seen).FirstOrDefault();
            if (d == null) Devices.Add(d = new NetDevice());
            d.Ip = h.Ip; d.Seen = h.LastSeen;
            if (h.Mac.Length > 0) d.Mac = h.Mac;
            if (h.Vendor.Length > 0) d.Vendor = h.Vendor;
            if (h.Hostname.Length > 0) d.Host = h.Hostname;
            if (h.Os.Length > 0) d.Os = h.Os;
            if (h.Open("tcp", 443)) d.Web = "https"; else if (h.Open("tcp", 80)) d.Web = "http";
            if (h.Info.Length > 0) d.Info = h.Info;
            if (h.Vendor.Length == 0) h.Vendor = d.Vendor;
            if (h.Hostname.Length == 0) h.Hostname = d.Host;
            var type = Classifier.Classify(h);
            if (h.Ports.Count > 0 || h.HostScripts.Count > 0)
            {
                if (h.OpenPorts.Any()) d.Ports = MergePorts(d.Ports, h.OpenPortsText);
                var lines = h.OpenPorts.SelectMany(p => new[] { $"{p.Key} : {p.Describe()}" }.Concat(p.Scripts.Select(s => "    " + s))).Concat(h.HostScripts);
                var text = string.Join("\n", lines);
                d.Details = text.Length > 8000 ? text[..8000] + "…" : text;
                if (!d.TypeFixed && d.Printer == null && (d.Type.Length == 0 || Vague.Contains(d.Type) || !Vague.Contains(type))) d.Type = type;
            }
            else if (d.Type.Length == 0 || d.Type == "Inconnu") d.Type = type;
        }
        Refresh();
        return n;
    }

    /// <summary>Types trop généraux pour remplacer un type précis : un scan ciblé ne regarde que quelques ports.</summary>
    static readonly string[] Vague = { "Inconnu", "Appareil web", "Linux / Unix", "Équipement réseau" };

    /// <summary>Ajoute les ports du nouveau scan à ceux déjà connus.</summary>
    static string MergePorts(string old, string fresh)
    {
        static string Key(string p) => p.Split(' ')[0];
        var l = fresh.Split(", ", StringSplitOptions.RemoveEmptyEntries).ToList();
        l.AddRange(old.Split(", ", StringSplitOptions.RemoveEmptyEntries).Where(o => l.All(n => Key(n) != Key(o))));
        return string.Join(", ", l);
    }

    /// <summary>« 6 Téléphone IP, 3 Imprimante… » pour ce qu'un scan vient de voir.</summary>
    internal string Summary(IEnumerable<NmapHost> hosts)
    {
        var ips = hosts.Select(h => h.Ip).ToHashSet();
        return string.Join(", ", Devices.Where(d => ips.Contains(d.Ip)).GroupBy(d => d.Type.Length > 0 ? d.Type : "Inconnu").OrderByDescending(g => g.Count()).Select(g => $"{g.Count()} {g.Key}"));
    }

    /// <summary>Remplace les ports des switchs relevés, garde ceux des autres.</summary>
    internal void Replace(IReadOnlyDictionary<SwitchConf, ScanResult> results, DateTime when)
    {
        foreach (var (sw, r) in results.Where(x => !x.Key.ArpOnly))
        {
            Ports.RemoveAll(p => p.SwitchHost == sw.Host);
            Ports.AddRange(r.Ports.Select(p => new SwitchPort
            {
                SwitchHost = sw.Host, Switch = sw.Label, Index = p.IfIndex, Name = p.Name, Alias = p.Alias, State = p.StateText, Speed = p.SpeedText, Vlan = p.VlanText,
                Poe = p.Poe, Role = p.Role, Type = p.DeviceType, Neighbor = p.NeighborText, SinceDays = p.SinceChangeSec < 0 ? -1 : p.SinceChangeSec / 86400,
                Uplink = p.IsUplink, Trunk = p.Trunk, Read = when,
                Macs = p.Macs.Select(m => new PortMac { Mac = m.Mac, Vlan = m.Vlan, Ip = m.Ip, Host = m.Host, Vendor = m.Vendor, Type = m.Type }).ToList(),
            }));
        }
        Ports = Ports.OrderBy(p => p.Switch, StringComparer.OrdinalIgnoreCase).ThenBy(p => p.Index).ToList();
        Refresh();
    }
}
