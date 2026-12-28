using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace ParcToolkit.Network;

public sealed class Supply
{
    public string Name { get; set; } = "";
    /// <summary>K, C, M, J, ou vide si la couleur est inconnue.</summary>
    public string Color { get; set; } = "";
    /// <summary>encre, usure (tambour, four…) ou déchets (bac récupérateur).</summary>
    public string Kind { get; set; } = "encre";
    /// <summary>Pourcentage restant ; null si l'imprimante ne le donne pas.</summary>
    public int? Percent { get; set; }
    public string State { get; set; } = "";
    [JsonIgnore] public string Text => Percent is { } p ? p + " %" : State;
    [JsonIgnore] public string Label => Color.Length > 0 ? Color : "•";
    [JsonIgnore] public string Brush => Color switch { "K" => "#3A3A3A", "C" => "#0098C7", "M" => "#C2257A", "J" => "#D9A900", _ => "#7A7A7A" };
    [JsonIgnore] public double BarWidth => (Percent ?? 0) * 0.26;
    [JsonIgnore] public string Tip => $"{Name} : {Text}";
}

public sealed class PrinterStatus
{
    public string Model { get; set; } = "";
    public string Serial { get; set; } = "";
    public string Location { get; set; } = "";
    /// <summary>Compteur total de pages depuis la fabrication ; null si non communiqué.</summary>
    public long? Pages { get; set; }
    public string Errors { get; set; } = "";
    public List<Supply> Supplies { get; set; } = new();
    public DateTime Read { get; set; }
    [JsonIgnore] public List<Supply> Inks => Supplies.Where(s => s.Kind == "encre").ToList();
    /// <summary>Encre la plus basse ; 101 si aucun pourcentage n'est donné, pour la classer après les autres.</summary>
    [JsonIgnore] public int Lowest => Inks.Where(s => s.Percent != null).Select(s => s.Percent!.Value).DefaultIfEmpty(Inks.Any(s => s.State == "Bas") ? 5 : 101).Min();
}

/// <summary>Lecture d'une imprimante réseau en SNMP (Printer-MIB, RFC 3805). Lecture seule.</summary>
internal static class PrinterReader
{
    const string Prt = "1.3.6.1.2.1.43.";

    internal static string Text(SnmpVar? v)
    {
        if (v?.Data == null || v.IsEnd) return "";
        string s;
        try { s = new UTF8Encoding(false, true).GetString(v.Data); }
        catch (DecoderFallbackException) { s = Encoding.Latin1.GetString(v.Data); }
        return new string(s.Where(c => !char.IsControl(c)).ToArray()).Trim();
    }

    /// <summary>Essaie SNMP v2c puis v1, que les anciens modèles sont seuls à parler.</summary>
    public static PrinterStatus Read(string host, string community, int port = 161, int timeoutMs = 1500)
    {
        try { return Read(host, community, port, timeoutMs, 2); }
        catch (SnmpException) { return Read(host, community, port, timeoutMs, 1); }
    }

    static PrinterStatus Read(string host, string community, int port, int timeoutMs, int version)
    {
        using var c = new SnmpClient(new SnmpCreds { Host = host, Port = port, Version = version, Community = community, TimeoutMs = timeoutMs, Retries = 1 });
        List<SnmpVar> Walk(string oid) { try { return c.Walk(oid); } catch (SnmpException) { return new(); } }
        // Première lecture sans filet : si elle échoue, l'imprimante ne répond pas du tout.
        var descr = Text(c.Walk("1.3.6.1.2.1.1.1").FirstOrDefault());
        var levels = Walk(Prt + "11.1.1.9");
        if (levels.Count == 0 && Walk(Prt + "10.2.1.4").Count == 0)
            throw new SnmpException("Répond en SNMP, mais ne donne ni encres ni compteur (ce n'est peut-être pas une imprimante).");
        Dictionary<string, SnmpVar> Column(string col) => Walk(Prt + "11.1.1." + col).ToDictionary(v => v.Suffix(Prt + "11.1.1." + col));
        var classes = Column("4"); var types = Column("5"); var names = Column("6"); var units = Column("7"); var max = Column("8"); var colorants = Column("3");
        var colors = Walk(Prt + "12.1.1.4").ToDictionary(v => v.Suffix(Prt + "12.1.1.4"), Text);
        var model = Text(Walk("1.3.6.1.2.1.25.3.2.1.3").FirstOrDefault(v => Text(v).Length > 0));
        var s = new PrinterStatus
        {
            Model = model.Length > 0 ? model : descr.Length > 80 ? descr[..80] : descr,
            Serial = Text(Walk(Prt + "5.1.1.17").FirstOrDefault()),
            Location = Text(Walk("1.3.6.1.2.1.1.6").FirstOrDefault()),
            Errors = Errors(Walk("1.3.6.1.2.1.25.3.5.1.2").FirstOrDefault()?.Data),
            Read = DateTime.Now,
        };
        if (Walk(Prt + "10.2.1.4").Select(v => v.AsLong()).Where(n => n >= 0).ToList() is { Count: > 0 } counts) s.Pages = counts.Max();
        foreach (var v in levels)
        {
            var key = v.Suffix(Prt + "11.1.1.9");
            long N(Dictionary<string, SnmpVar> d, long def) => d.TryGetValue(key, out var x) ? x.AsLong() : def;
            var name = names.TryGetValue(key, out var nv) ? Text(nv) : "";
            var type = N(types, 0); var level = v.AsLong(); var cap = N(max, -2);
            var waste = N(classes, 3) == 4 || type is 4 or 8;
            var device = key.Split('.')[0];
            var colorant = colors.GetValueOrDefault($"{device}.{N(colorants, 0)}") ?? "";
            var supply = new Supply
            {
                Name = name.Length > 0 ? name : colorant.Length > 0 ? colorant : "Consommable " + key,
                Kind = waste ? "déchets" : type is 3 or 5 or 6 or 7 or 21 ? "encre" : "usure",
            };
            if (supply.Kind == "encre") supply.Color = ColorOf(colorant) is { Length: > 0 } k ? k : ColorOf(name);
            if (level >= 0 && cap > 0) supply.Percent = (int)Math.Clamp(Math.Round(100.0 * level / cap), 0, 100);
            else if (level is >= 0 and <= 100 && N(units, 0) == 19) supply.Percent = (int)level;
            else supply.State = level == -3 ? "OK" : level == 0 ? "Bas" : "Inconnu";
            s.Supplies.Add(supply);
        }
        return s;
    }

    static string ColorOf(string name)
    {
        var n = name.ToLowerInvariant();
        if (n.Contains("cyan")) return "C";
        if (n.Contains("magenta")) return "M";
        if (n.Contains("yellow") || n.Contains("jaune") || n.Contains("gelb") || n.Contains("geel")) return "J";
        if (n.Contains("black") || n.Contains("noir") || n.Contains("schwarz") || n.Contains("zwart")) return "K";
        return "";
    }

    static string Errors(byte[]? b)
    {
        if (b == null) return "";
        var labels = new[] { "papier bas", "plus de papier", "encre basse", "plus d'encre", "capot ouvert", "bourrage", "hors ligne", "intervention demandée", "bac d'entrée absent", "bac de sortie absent", "cartouche absente", "sortie presque pleine", "sortie pleine", "bac vide", "entretien à prévoir" };
        return string.Join(", ", labels.Where((_, i) => i / 8 < b.Length && (b[i / 8] & (0x80 >> (i % 8))) != 0));
    }
}

public static class WebAccess
{
    /// <summary>« http » ou « https » selon le port qui répond, vide si aucun.</summary>
    public static async Task<string> ProbeAsync(string ip, CancellationToken ct = default)
    {
        async Task<bool> Open(int port)
        {
            using var c = new TcpClient();
            using var t = CancellationTokenSource.CreateLinkedTokenSource(ct);
            t.CancelAfter(1200);
            try { await c.ConnectAsync(ip, port, t.Token); return true; }
            catch (Exception e) when (e is SocketException or OperationCanceledException) { return false; }
        }
        var both = await Task.WhenAll(Open(443), Open(80));
        return both[0] ? "https" : both[1] ? "http" : "";
    }
}
