using System;
using System.IO;
using System.Reflection;

namespace ParcToolkit.Services;

/// <summary>Extrait les scripts PowerShell embarqués dans l'exécutable.</summary>
public static class ScriptStore
{
    static string? _dir;

    public static string PathOf(string name)
    {
        if (_dir == null)
        {
            var asm = Assembly.GetExecutingAssembly();
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ParcToolkit", "Scripts", asm.GetName().Version?.ToString() ?? "0");
            Directory.CreateDirectory(dir);
            foreach (var n in new[] { "Runner.ps1", "Parc.Core.ps1", "Parc.Local.ps1", "Office.Core.ps1", "Office.Remove.ps1", "Office.Adapter.ps1" })
            {
                using var src = asm.GetManifestResourceStream("Scripts." + n) ?? throw new InvalidOperationException($"Script embarqué introuvable : {n}");
                using var dst = File.Create(Path.Combine(dir, n));
                src.CopyTo(dst);
            }
            _dir = dir;
        }
        return Path.Combine(_dir, name);
    }
}
