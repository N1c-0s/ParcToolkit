using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace ParcToolkit.Network;

public sealed class NasVolume
{
    public string Name { get; set; } = "";
    /// <summary>Octets.</summary>
    public double Total { get; set; }
    public double Free { get; set; }
    public string Status { get; set; } = "";
    [JsonIgnore] public double UsedPercent => Total > 0 ? 100 * (Total - Free) / Total : 0;
    [JsonIgnore] public string PercentText => Total > 0 ? $"{Math.Round(UsedPercent)} %" : "";
    [JsonIgnore] public string FreeText => Size(Free);
    [JsonIgnore] public string TotalText => Size(Total);
    [JsonIgnore] public bool Bad => Status.Length > 0 && !Status.StartsWith("Ready", StringComparison.OrdinalIgnoreCase) && Status is not ("Normal" or "En cours de vérification");
    static string Size(double b) => b <= 0 ? "" : b >= Math.Pow(1024, 4) ? $"{b / Math.Pow(1024, 4):0.0} To" : $"{b / Math.Pow(1024, 3):0} Go";
}

public sealed class NasDisk
{
    public string Name { get; set; } = "";
    public string Model { get; set; } = "";
    public string Temp { get; set; } = "";
    public string Smart { get; set; } = "";
    [JsonIgnore] public bool Bad => Smart.Length > 0 && !Smart.Equals("GOOD", StringComparison.OrdinalIgnoreCase) && Smart is not ("Normal" or "Inutilisé");
}

public sealed record NasAlert(bool Error, string Text);

public sealed class NasStatus
{
    public string Name { get; set; } = "";
    public string Model { get; set; } = "";
    public DateTime Read { get; set; }
    public List<NasVolume> Volumes { get; set; } = new();
    public List<NasDisk> Disks { get; set; } = new();
    public string Label(string host) => Name.Length > 0 ? Name : host;

    public List<NasAlert> Alerts()
    {
        var l = new List<NasAlert>();
        foreach (var v in Volumes.Where(v => v.Bad)) l.Add(new(true, $"{v.Name} : {v.Status}"));
        foreach (var d in Disks.Where(d => d.Bad)) l.Add(new(true, $"{d.Name} : état SMART {d.Smart}"));
        foreach (var v in Volumes.Where(v => v.UsedPercent >= 90)) l.Add(new(v.UsedPercent >= 97, $"{v.Name} rempli à {v.PercentText}, {v.FreeText} libres"));
        return l.OrderByDescending(a => a.Error).ToList();
    }
}

/// <summary>Lecture d'un NAS QNAP ou Synology en SNMP. Lecture seule.</summary>
internal static class NasReader
{
    const string Qnap = "1.3.6.1.4.1.24681.1.2.", QnapNew = "1.3.6.1.4.1.24681.1.4.1.1.1.2.3.2.1.", Syno = "1.3.6.1.4.1.6574.";

    /// <summary>« 10.73 TB » → octets.</summary>
    static double Size(string s)
    {
        var m = Regex.Match(s, @"([\d.,]+)\s*([KMGTP])B", RegexOptions.IgnoreCase);
        return m.Success && double.TryParse(m.Groups[1].Value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? n * Math.Pow(1024, "KMGTP".IndexOf(char.ToUpperInvariant(m.Groups[2].Value[0])) + 1) : 0;
    }

    public static NasStatus Read(string host, string community, int port = 161, int timeoutMs = 2000)
    {
        try { return Read(host, community, port, timeoutMs, 2); }
        catch (SnmpException e) when (e.Message.StartsWith("Pas de réponse")) { return Read(host, community, port, timeoutMs, 1); }
    }

    static NasStatus Read(string host, string community, int port, int timeoutMs, int version)
    {
        using var c = new SnmpClient(new SnmpCreds { Host = host, Port = port, Version = version, Community = community, TimeoutMs = timeoutMs, Retries = 1 });
        // Première lecture sans filet : si elle échoue, le NAS ne répond pas du tout.
        c.Walk("1.3.6.1.2.1.1.1");
        List<SnmpVar> Walk(string oid) { try { return c.Walk(oid); } catch (SnmpException) { return new(); } }
        Dictionary<string, string> Col(string oid) => Walk(oid).ToDictionary(v => v.Suffix(oid), PrinterReader.Text);
        Dictionary<string, long> Num(string oid) => Walk(oid).ToDictionary(v => v.Suffix(oid), v => v.AsLong());
        string One(string oid) => PrinterReader.Text(Walk(oid).FirstOrDefault());
        var s = new NasStatus { Name = One("1.3.6.1.2.1.1.5"), Read = DateTime.Now };

        var names = Col(Qnap + "17.1.2");
        var fresh = Num(QnapNew + "3");
        if (names.Count > 0 || fresh.Count > 0)
        {
            s.Model = One(Qnap + "12");
            if (One(Qnap + "13") is { Length: > 0 } h) s.Name = h;
            // QNAP recommande la table récente quand elle existe : l'ancienne n'est pas toujours à jour.
            if (fresh.Count > 0)
            {
                var free = Num(QnapNew + "4"); var st = Col(QnapNew + "5"); var nm = Col(QnapNew + "8");
                foreach (var (k, total) in fresh) s.Volumes.Add(new() { Name = nm.GetValueOrDefault(k) is { Length: > 0 } n ? n : "Volume " + k, Total = total, Free = free.GetValueOrDefault(k), Status = st.GetValueOrDefault(k, "") });
            }
            else
            {
                var total = Col(Qnap + "17.1.4"); var free = Col(Qnap + "17.1.5"); var st = Col(Qnap + "17.1.6");
                foreach (var (k, n) in names) s.Volumes.Add(new() { Name = n.Trim('[', ']'), Total = Size(total.GetValueOrDefault(k, "")), Free = Size(free.GetValueOrDefault(k, "")), Status = st.GetValueOrDefault(k, "") });
            }
            var temp = Col(Qnap + "11.1.3"); var model = Col(Qnap + "11.1.5"); var smart = Col(Qnap + "11.1.7");
            foreach (var (k, n) in Col(Qnap + "11.1.2").Where(d => model.GetValueOrDefault(d.Key, "").Trim('-', ' ').Length > 0))
                s.Disks.Add(new() { Name = n, Model = model[k], Temp = Regex.Match(temp.GetValueOrDefault(k, ""), @"^\d+") is { Success: true } t ? t.Value + " °C" : "", Smart = smart.GetValueOrDefault(k, "").Trim('-') });
            return s;
        }

        var vol = Col(Syno + "3.1.1.2");
        if (vol.Count > 0)
        {
            s.Model = $"{One(Syno + "1.5.1")} {One(Syno + "1.5.3")}".Trim();
            var state = Num(Syno + "3.1.1.3"); var free = Num(Syno + "3.1.1.4"); var total = Num(Syno + "3.1.1.5");
            foreach (var (k, n) in vol) s.Volumes.Add(new() { Name = n, Total = total.GetValueOrDefault(k), Free = free.GetValueOrDefault(k), Status = state.GetValueOrDefault(k) switch { 1 => "Normal", 11 => "Dégradé", 12 => "Planté", >= 2 and <= 10 => "En cours de vérification", _ => "État " + state.GetValueOrDefault(k) } });
            var model = Col(Syno + "2.1.1.3"); var ds = Num(Syno + "2.1.1.5"); var temp = Num(Syno + "2.1.1.6");
            foreach (var (k, n) in Col(Syno + "2.1.1.2")) s.Disks.Add(new() { Name = n, Model = model.GetValueOrDefault(k, ""), Temp = temp.TryGetValue(k, out var t) ? t + " °C" : "", Smart = ds.GetValueOrDefault(k) switch { 1 => "Normal", 2 => "Inutilisé", 3 => "Non initialisé", 4 => "Système en panne", 5 => "En panne", var x => "État " + x } });
            return s;
        }
        throw new SnmpException("Répond en SNMP, mais ne donne aucun volume (ce n'est peut-être pas un NAS QNAP ou Synology).");
    }
}
