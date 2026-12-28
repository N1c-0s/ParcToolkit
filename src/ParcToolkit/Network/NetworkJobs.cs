using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace ParcToolkit.Network;

internal sealed record SwitchJobResult(Dictionary<SwitchConf, ScanResult> Results, Dictionary<SwitchConf, string> Errors, List<string> NewNeighbors);

/// <summary>Relevé de plusieurs switchs, puis rapprochement MAC, IP et nom.</summary>
internal static class SwitchJob
{
    /// <param name="known">MAC → (IP, nom) déjà connus par les inventaires et le scanner.</param>
    public static Task<SwitchJobResult> RunAsync(IReadOnlyList<SwitchConf> targets, IReadOnlyDictionary<string, (string Ip, string Host)> known, bool ping, Action<string> log, CancellationToken ct) => Task.Run(() =>
    {
        var results = new ConcurrentDictionary<SwitchConf, ScanResult>();
        var errors = new ConcurrentDictionary<SwitchConf, string>();
        Func<bool> cancel = () => ct.IsCancellationRequested;
        Parallel.ForEach(targets, new ParallelOptions { MaxDegreeOfParallelism = 6 }, sw =>
        {
            if (cancel()) return;
            try
            {
                var r = SwitchScanner.Scan(sw, log, cancel);
                // Relevé interrompu : on garde l'ancien plutôt qu'un résultat partiel.
                if (!cancel()) results[sw] = r;
            }
            catch (Exception e) { errors[sw] = e.Message; }
        });
        var arp = new Dictionary<string, string>();
        foreach (var kv in results.Values.SelectMany(r => r.Arp)) arp.TryAdd(kv.Key, kv.Value);
        if (ping && !cancel()) foreach (var kv in LocalNet.PingSweepArp(LocalNet.LocalSubnets(), log, cancel)) arp.TryAdd(kv.Key, kv.Value);
        var macs = results.Values.SelectMany(r => r.Ports).SelectMany(p => p.Macs).ToList();
        foreach (var m in macs)
        {
            m.Vendor = Oui.Lookup(m.Mac);
            var k = known.GetValueOrDefault(m.Mac);
            m.Ip = arp.GetValueOrDefault(m.Mac) ?? k.Ip ?? "";
            m.Host = k.Host ?? "";
        }
        if (!cancel())
        {
            var names = LocalNet.ReverseDns(macs.Where(m => m.Ip.Length > 0 && m.Host.Length == 0 && !m.Port.IsUplink).Select(m => m.Ip), cancel);
            foreach (var m in macs.Where(m => m.Host.Length == 0)) m.Host = names.GetValueOrDefault(m.Ip) ?? "";
        }
        foreach (var m in macs) m.Type = Guess.ForMac(m);
        foreach (var p in results.Values.SelectMany(r => r.Ports)) p.DeviceType = Guess.ForPort(p);
        var neighbors = results.Values.SelectMany(r => r.NeighborSwitchIps).Distinct().ToList();
        return new SwitchJobResult(new(results), new(errors), neighbors);
    });
}

internal static class NmapRunner
{
    public static string Find(string preferred)
    {
        var l = new List<string>();
        if (preferred.Length > 0) l.Add(preferred);
        l.Add(@"C:\Program Files (x86)\Nmap\nmap.exe");
        l.Add(@"C:\Program Files\Nmap\nmap.exe");
        foreach (var d in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            l.Add(Path.Combine(d.Trim('"'), OperatingSystem.IsWindows() ? "nmap.exe" : "nmap"));
        return l.FirstOrDefault(File.Exists) ?? "";
    }

    public static string BuildArgs(ScanProfile p, string target) =>
        string.Join(" ", new[] { p.Args, "-T4", p.NoTarget || p.Args.Contains("-sn") || p.Args.Length == 0 ? "" : "--open", p.NoTarget ? "" : target.Trim() }.Where(x => x.Length > 0));

    /// <summary>Scripts demandés qui sont intrusifs ou dangereux d'après la bibliothèque installée.</summary>
    public static List<string> RiskyScripts(string args, IReadOnlyList<NmapScript> library)
    {
        var risky = new List<string>();
        foreach (Match m in Regex.Matches(args, @"--script(?:=|\s+)(""[^""]*""|\S+)"))
            foreach (var name in m.Groups[1].Value.Trim('"').Split(new[] { ',', ' ', '(', ')' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (name is "and" or "or" or "not") continue;
                if (name is "all" or "vuln" or "intrusive" or "brute" or "exploit" or "dos" or "malware" or "fuzzer") { risky.Add(name); continue; }
                var rx = new Regex("^" + Regex.Escape(Regex.Replace(name, @"\.nse$", "")).Replace(@"\*", ".*").Replace(@"\?", ".") + "$", RegexOptions.IgnoreCase);
                risky.AddRange(library.Where(s => rx.IsMatch(s.Name) && (s.Dangerous || s.Intrusive || s.Categories.Contains("vuln"))).Select(s => s.Name));
            }
        return risky.Distinct().ToList();
    }

    /// <summary>Lignes utiles au journal : sans les empreintes et sorties de scripts, gardées dans la fiche de chaque appareil.</summary>
    public static bool Useful(string line) => !Regex.IsMatch(line, @"^\s*(\||SF[:-]|Not shown|Some closed|PORT\s|Host is up|MAC Address|Service Info|=+NEXT|\d+ services? unrecognized|\d+/(tcp|udp))");

    /// <summary>Lance nmap et lit son résultat. L'arrêt garde les appareils déjà trouvés.</summary>
    public static async Task<(List<NmapHost> Hosts, string Broadcast, int Code)> RunAsync(string nmap, string args, Action<string> output, Action<string> progress, CancellationToken ct)
    {
        var xml = Path.Combine(Path.GetTempPath(), $"parctoolkit-{Guid.NewGuid():N}.xml");
        try
        {
            var psi = new ProcessStartInfo(nmap, $"{args} --stats-every 3s -oX \"{xml}\"")
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = Path.GetDirectoryName(nmap)! };
            using var p = new Process { StartInfo = psi };
            void Line(string? s, bool err)
            {
                if (string.IsNullOrWhiteSpace(s) || s.StartsWith("Stats:")) return;
                var m = Regex.Match(s, @"About ([\d.]+)% done");
                if (m.Success) progress(m.Groups[1].Value + " %"); else output((err ? "! " : "") + s);
            }
            p.OutputDataReceived += (_, e) => Line(e.Data, false);
            p.ErrorDataReceived += (_, e) => Line(e.Data, true);
            p.Start();
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            using (ct.Register(() => { try { if (!p.HasExited) p.Kill(true); } catch { } }))
                await p.WaitForExitAsync(CancellationToken.None);
            var hosts = new Dictionary<string, NmapHost>();
            var info = new StringBuilder();
            if (File.Exists(xml) && new FileInfo(xml).Length > 0)
                try { NmapParser.Parse(xml, hosts, info); }
                catch (System.Xml.XmlException) when (ct.IsCancellationRequested) { }
            return (hosts.Values.ToList(), info.ToString(), p.ExitCode);
        }
        finally { try { File.Delete(xml); } catch { } }
    }
}
