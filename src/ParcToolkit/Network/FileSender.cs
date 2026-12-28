using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace ParcToolkit.Network;

public enum FileTarget { PublicDesktop, UserDesktop, Folder }

/// <summary>Accès aux fichiers des postes par le partage administratif (C$), sans WinRM.</summary>
public static class AdminShare
{
    public static string Root(string computer, char drive) => $@"\\{computer}\{drive}$";

    /// <summary>Évite d'attendre longtemps un poste éteint.</summary>
    public static async Task<bool> ReachableAsync(string computer, CancellationToken ct = default)
    {
        foreach (var port in new[] { 445, 139 })
        {
            using var c = new TcpClient();
            using var t = CancellationTokenSource.CreateLinkedTokenSource(ct);
            t.CancelAfter(1500);
            try { await c.ConnectAsync(computer, port, t.Token); return true; }
            catch (Exception e) when (e is SocketException or OperationCanceledException) { }
        }
        return false;
    }

    /// <summary>Dossier de profil de l'utilisateur (DOMAINE\nom) ; le plus récemment utilisé s'il y en a plusieurs.</summary>
    public static string? Profile(string driveRoot, string user)
    {
        var parts = user.Split('\\');
        var name = parts[^1];
        if (name.Length == 0 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return null;
        var names = parts.Length > 1 ? new[] { $"{name}.{parts[0]}", name } : new[] { name };
        return names.Select(n => Path.Combine(driveRoot, "Users", n)).Where(Directory.Exists).OrderByDescending(d => File.GetLastWriteTimeUtc(Path.Combine(d, "NTUSER.DAT"))).FirstOrDefault();
    }

    /// <summary>Dossier réel, déplacé dans OneDrive ou non.</summary>
    public static string? Known(string profile, params string[] names)
    {
        IEnumerable<string> roots = new[] { profile };
        try { roots = Directory.GetDirectories(profile, "OneDrive*").Concat(roots); } catch (UnauthorizedAccessException) { }
        return roots.SelectMany(r => names.Select(n => Path.Combine(r, n))).FirstOrDefault(d => Directory.Exists(d) && new DirectoryInfo(d).LinkTarget == null);
    }
}

public sealed record SendResult(bool Ok, string Message);

/// <summary>Copie des fichiers vers un poste. N'écrase jamais : garde l'existant, ou le renomme si on l'a demandé.</summary>
public sealed class FileSender
{
    readonly Func<string, char, string> _root;
    public FileSender(Func<string, char, string>? root = null) => _root = root ?? AdminShare.Root;

    /// <summary>Raison du refus, ou null si le dossier convient.</summary>
    public static string? CheckFolder(string folder)
    {
        if (!Regex.IsMatch(folder, @"^[A-Za-z]:\\")) return "Indiquez un dossier complet, par exemple C:\\Outils.";
        var parts = folder[3..].Split('\\', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Any(p => p.Trim() is "." or ".." || p.IndexOfAny(new[] { '<', '>', ':', '"', '/', '|', '?', '*' }) >= 0 || p.Any(char.IsControl))) return "Ce dossier contient des caractères interdits.";
        // Windows ignore les points et espaces de fin, et accepte les noms courts (WINDOW~1).
        if (parts.Length > 0 && (parts[0].TrimEnd('.', ' ').Equals("Windows", StringComparison.OrdinalIgnoreCase) || Regex.IsMatch(parts[0], @"~\d"))) return "La copie vers C:\\Windows est bloquée.";
        return null;
    }

    public async Task<SendResult> SendAsync(string computer, string user, IReadOnlyList<string> files, FileTarget target, string folder, bool replace, CancellationToken ct)
    {
        try
        {
            string? dest;
            if (target == FileTarget.Folder)
            {
                if (CheckFolder(folder) is { } why) return new(false, why);
                dest = folder[3..].Split('\\', StringSplitOptions.RemoveEmptyEntries).Aggregate(_root(computer, char.ToUpperInvariant(folder[0])), Path.Combine);
                Directory.CreateDirectory(dest);
            }
            else if (target == FileTarget.PublicDesktop) dest = Path.Combine(_root(computer, 'C'), "Users", "Public", "Desktop");
            else
            {
                if (user.Length == 0) return new(false, "Aucun utilisateur connu sur ce poste : lancez d'abord un test ou un inventaire.");
                var profile = AdminShare.Profile(_root(computer, 'C'), user);
                dest = profile == null ? null : AdminShare.Known(profile, "Desktop", "Bureau");
                if (dest == null) return new(false, $"Bureau de {user} introuvable.");
            }
            int copied = 0, kept = 0, renamed = 0;
            foreach (var f in files)
            {
                ct.ThrowIfCancellationRequested();
                var to = Path.Combine(dest, Path.GetFileName(f));
                var exists = File.Exists(to);
                if (exists && !replace) { kept++; continue; }
                var part = to + "." + Guid.NewGuid().ToString("N")[..8] + ".ptk-partiel";
                try
                {
                    await using (var i = File.OpenRead(f))
                    await using (var o = new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 20))
                        await i.CopyToAsync(o, 1 << 20, ct);
                    if (exists)
                    {
                        File.Move(to, Path.Combine(dest, $"{Path.GetFileNameWithoutExtension(to)}.old_{DateTime.Now:yyyyMMdd_HHmmss}{Path.GetExtension(to)}"));
                        renamed++;
                    }
                    File.Move(part, to);
                    copied++;
                }
                finally { try { if (File.Exists(part)) File.Delete(part); } catch (IOException) { } }
            }
            var where = target == FileTarget.UserDesktop ? $"sur le Bureau de {user}" : target == FileTarget.PublicDesktop ? "sur le Bureau commun" : "dans " + folder;
            return new(true, $"{copied} fichier(s) copié(s) {where}" + (kept > 0 ? $", {kept} déjà présent(s) et laissé(s) tel(s) quel(s)" : "") + (renamed > 0 ? $", {renamed} ancien(s) gardé(s) en .old" : "") + ".");
        }
        catch (OperationCanceledException) { return new(false, "Arrêté."); }
        catch (UnauthorizedAccessException) { return new(false, "Accès refusé : ce compte n'est pas administrateur du poste, ou un fichier existant est protégé."); }
        catch (IOException e) { return new(false, e.Message); }
    }
}

public static class AnyDeskConf
{
    /// <summary>Ne garde que l'identifiant et l'alias ; le reste du fichier, dont le mot de passe chiffré, est ignoré.</summary>
    public static (string Id, string Alias) Parse(IEnumerable<string> lines)
    {
        string id = "", alias = "";
        foreach (var l in lines)
        {
            if (id.Length == 0 && Regex.Match(l, @"^ad\.anynet\.id=(\d{6,12})\s*$") is { Success: true } m) id = m.Groups[1].Value;
            if (alias.Length == 0 && Regex.Match(l, @"^ad\.anynet\.alias=([\w.@-]{1,80})\s*$") is { Success: true } a) alias = a.Groups[1].Value;
        }
        return (id, alias);
    }

    /// <summary>Lit l'identifiant par C$, sans WinRM. Vide si AnyDesk est absent.</summary>
    public static (string Id, string Alias, bool Portable) Read(string computer)
    {
        var root = AdminShare.Root(computer, 'C');
        IEnumerable<string> Installed()
        {
            var d = Path.Combine(root, "ProgramData", "AnyDesk");
            return Directory.Exists(d) ? new[] { d }.Concat(Directory.GetDirectories(d)).Select(x => Path.Combine(x, "system.conf")).Where(File.Exists) : Array.Empty<string>();
        }
        IEnumerable<string> Portable() => Directory.GetDirectories(Path.Combine(root, "Users")).Select(u => Path.Combine(u, "AppData", "Roaming", "AnyDesk", "system.conf")).Where(File.Exists);
        foreach (var (files, portable) in new[] { (Installed(), false), (Portable(), true) })
            foreach (var f in files.OrderByDescending(File.GetLastWriteTimeUtc))
            {
                using var s = new StreamReader(new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
                var (id, alias) = Parse(s.ReadToEnd().Split('\n'));
                if (id.Length > 0) return (id, alias, portable);
            }
        return ("", "", false);
    }
}
