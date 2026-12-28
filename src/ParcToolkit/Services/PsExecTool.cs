using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using System.Windows;

namespace ParcToolkit.Services;

/// <summary>Trouve PsExec ou le télécharge chez Microsoft, et contrôle sa signature avant chaque usage (repris d'Office Toolkit).</summary>
public static class PsExecTool
{
    static string ToolsDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ParcToolkit", "Tools");
    static string ExeName => Environment.Is64BitOperatingSystem ? "PsExec64.exe" : "PsExec.exe";

    static async Task<bool> IsSignedByMicrosoftAsync(string file)
    {
        var script = $"$s = Get-AuthenticodeSignature -LiteralPath '{file.Replace("'", "''")}'; if ($s.Status -eq 'Valid' -and $s.SignerCertificate.Subject -match 'O=Microsoft Corporation') {{ exit 0 }} else {{ exit 1 }}";
        var psi = new ProcessStartInfo(Engine.PowerShellExe) { UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in new[] { "-NoProfile", "-NonInteractive", "-Command", script }) psi.ArgumentList.Add(a);
        try { using var p = Process.Start(psi)!; await p.WaitForExitAsync(); return p.ExitCode == 0; }
        catch { return false; }
    }

    public static async Task<string?> GetAsync(MainWindow main)
    {
        var settings = main.Store.Settings;
        var found = new List<string>();
        if (settings.PsExecPath.Length > 0) found.Add(settings.PsExecPath);
        found.Add(Path.Combine(ToolsDir, ExeName));
        foreach (var d in new[] { AppContext.BaseDirectory }.Concat((Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries)))
            foreach (var n in new[] { "PsExec64.exe", "PsExec.exe" })
                found.Add(Path.Combine(d.Trim(), n));
        foreach (var f in found.Distinct(StringComparer.OrdinalIgnoreCase).Where(File.Exists))
        {
            if (await IsSignedByMicrosoftAsync(f)) return f;
            main.AddLog(LogLevel.Attention, $"{f} n'a pas de signature Microsoft valide : ignoré.");
        }

        var url = "https://live.sysinternals.com/" + ExeName;
        if (MessageBox.Show(main, $"PsExec n'est pas encore sur ce PC.\n\nLe télécharger maintenant chez Microsoft ?\n{url}\n\nSa signature Microsoft est vérifiée avant chaque utilisation. En l'utilisant, vous acceptez la licence Sysinternals.",
                "PsExec", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return null;
        var target = Path.Combine(ToolsDir, ExeName);
        var tmp = Path.Combine(ToolsDir, "telechargement_" + ExeName);
        try
        {
            Directory.CreateDirectory(ToolsDir);
            using (var http = new HttpClient { Timeout = TimeSpan.FromMinutes(2) }) await File.WriteAllBytesAsync(tmp, await http.GetByteArrayAsync(url));
            if (!await IsSignedByMicrosoftAsync(tmp))
            {
                File.Delete(tmp);
                main.AddLog(LogLevel.Erreur, "Le fichier téléchargé n'a pas de signature Microsoft valide : supprimé, rien n'a été lancé.");
                return null;
            }
            File.Move(tmp, target, true);
            main.AddLog(LogLevel.Ok, $"PsExec prêt : {target}");
            return target;
        }
        catch (Exception ex)
        {
            main.AddLog(LogLevel.Erreur, $"Téléchargement de PsExec impossible : {ex.Message}. Vous pouvez placer {ExeName} à côté de ParcToolkit.exe.");
            return null;
        }
    }
}
