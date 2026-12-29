using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ParcToolkit.Services;

public sealed record EngineLine(string Computer, string Kind, string Text);

/// <summary>Lance Runner.ps1 dans Windows PowerShell 5.1 et lit ses lignes « PTK|poste|type|texte ».</summary>
public static class Engine
{
    public static string PowerShellExe => Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");

    /// <summary>Temps laissé à une action passée par PsExec, en minutes.</summary>
    public static int MinutesFor(string engine) => engine switch
    {
        "Install-WindowsUpdates" => 180, "Update-GroupPolicy" => 10, "Start-OfficeRepair" => 120, "Remove-OfficeComplete" or "Repair-WindowsFiles" => 90,
        "Install-AnyDesk" => 20, "Install-Package" or "Uninstall-Software" => 60, "Get-WindowsUpdates" => 20, _ => 6,
    };

    public static async Task RunAsync(string action, IReadOnlyCollection<string> computers, object args, int throttle, string psexec, IReadOnlyList<string> files, int minutes, Action<EngineLine> onLine, CancellationToken ct)
    {
        var request = Path.Combine(Path.GetTempPath(), $"parctoolkit-{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(request, JsonSerializer.Serialize(new { Action = action, Computers = computers, Args = args, Throttle = throttle, ForceRemote = false, PsExec = psexec, ForcePsExec = false, Files = files, Minutes = minutes }), new UTF8Encoding(false), ct);
        try
        {
            var psi = new ProcessStartInfo(PowerShellExe)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            foreach (var a in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", ScriptStore.PathOf("Runner.ps1"), "-RequestFile", request }) psi.ArgumentList.Add(a);
            using var p = new Process { StartInfo = psi };
            p.OutputDataReceived += (_, e) =>
            {
                if (string.IsNullOrWhiteSpace(e.Data)) return;
                var parts = e.Data.Split('|', 4);
                onLine(parts.Length == 4 && parts[0] == "PTK" ? new EngineLine(parts[1], parts[2], parts[3]) : new EngineLine("-", "INFO", e.Data));
            };
            p.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) onLine(new EngineLine("-", "ERREUR", e.Data.Trim())); };
            p.Start();
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            using (ct.Register(() => { try { if (!p.HasExited) p.Kill(true); } catch { } }))
                await p.WaitForExitAsync(CancellationToken.None);
        }
        finally { try { File.Delete(request); } catch { } }
    }
}
