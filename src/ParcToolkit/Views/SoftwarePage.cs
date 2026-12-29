using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using ParcToolkit.Services;

namespace ParcToolkit.Views;

public sealed record SoftwareHit(string Name, string Version, string Publisher, Poste Poste)
{
    public string Computer => Poste.Name;
    public string User => Poste.User;
    public string Read => Poste.Inventory?.Date ?? "";
}

/// <summary>Quel poste a quel logiciel, d'après les inventaires déjà faits. Aucun trafic réseau.</summary>
public sealed class SoftwarePage : UserControl
{
    readonly MainWindow _main;
    readonly TextBox _search = Ui.Named(new TextBox { Width = 320, MinHeight = 34, VerticalContentAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) }, "Nom du logiciel");
    readonly CheckBox _missing = new() { Content = "Postes qui ne l'ont PAS", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
    readonly DataGrid _grid = Ui.Named(new DataGrid { SelectionMode = DataGridSelectionMode.Extended }, "Logiciels trouvés");
    readonly TextBlock _count = Ui.Small("");

    public SoftwarePage(MainWindow main)
    {
        _main = main;
        foreach (var c in new[] { Ui.Column("Logiciel", nameof(SoftwareHit.Name), 2, 160), Ui.Column("Version", nameof(SoftwareHit.Version), 1, 90), Ui.Column("Poste", nameof(SoftwareHit.Computer), 1, 120), Ui.Column("Utilisateur", nameof(SoftwareHit.User), 1.1, 100), Ui.Column("Éditeur", nameof(SoftwareHit.Publisher), 1.2, 90), Ui.Column("Inventaire du", nameof(SoftwareHit.Read), 0.9, 100) }) _grid.Columns.Add(c);
        _grid.MouseDoubleClick += (_, e) => { if (e.OriginalSource is FrameworkElement { DataContext: SoftwareHit h }) main.OpenFiche(h.Poste); };
        _search.TextChanged += (_, _) => Fill();
        _missing.Click += (_, _) => Fill();
        main.PosteChanged += _ => { if (!main.IsBusy) Fill(); };
        IsVisibleChanged += (_, _) => { if (IsVisible) Fill(); };
        var top = Ui.Stack(8, Ui.H1("Logiciels"),
            Ui.Small("Cherche dans les inventaires déjà faits : un poste jamais inventorié n'apparaît pas."),
            new WrapPanel { Children = { Ui.Label("Chercher"), _search, _missing } },
            new WrapPanel { Children = {
                Ui.Button("Installer un logiciel…", async () => await main.DeployAsync(main.Checked), "Primary"),
                Ui.Button("Désinstaller la sélection", Uninstall),
                Ui.Button("Cocher ces postes", () => { var n = 0; foreach (var p in Hits().Select(h => h.Poste).Distinct()) { p.Checked = true; n++; } main.AddLog(LogLevel.Info, $"{n} poste(s) coché(s) dans Parc."); }),
                Ui.Button("Exporter", Export) } }, _count);
        top.Margin = new Thickness(0, 0, 0, 10);
        var root = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top); root.Children.Add(_grid);
        Content = root;
        Fill();
    }

    IEnumerable<SoftwareHit> Hits() => (_grid.ItemsSource as IEnumerable<SoftwareHit>) ?? Array.Empty<SoftwareHit>();

    void Fill()
    {
        var known = _main.Store.Postes.Where(p => p.Inventory != null).ToList();
        var words = _search.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        bool Match(SoftwareInfo s) => words.All(w => s.Name.Contains(w, StringComparison.OrdinalIgnoreCase) || s.Publisher.Contains(w, StringComparison.OrdinalIgnoreCase) || s.Version.StartsWith(w));
        List<SoftwareHit> l;
        if (_missing.IsChecked == true && words.Length > 0)
        {
            l = known.Where(p => !p.Inventory!.Software.Any(Match)).Select(p => new SoftwareHit("(absent)", "", "", p)).ToList();
            _count.Text = $"{l.Count} poste(s) sans « {_search.Text.Trim()} », sur {known.Count} inventorié(s).";
        }
        else
        {
            l = known.SelectMany(p => p.Inventory!.Software.Where(Match).Select(s => new SoftwareHit(s.Name, s.Version, s.Publisher, p))).OrderBy(h => h.Name, StringComparer.OrdinalIgnoreCase).ThenBy(h => h.Version).ThenBy(h => h.Computer).ToList();
            _count.Text = known.Count == 0 ? "Aucun inventaire : cochez des postes dans Parc, puis « Inventorier »."
                : $"{l.Select(h => h.Computer).Distinct().Count()} poste(s) sur {known.Count} inventorié(s) · {l.Select(h => h.Name).Distinct().Count()} logiciel(s) · {l.Select(h => (h.Name, h.Version)).Distinct().Count()} version(s).";
        }
        _grid.ItemsSource = l;
    }

    async void Uninstall()
    {
        var l = _grid.SelectedItems.Cast<SoftwareHit>().Where(h => h.Publisher.Length + h.Version.Length > 0 || h.Name != "(absent)").ToList();
        if (l.Count == 0) { MessageBox.Show(_main, "Choisissez une ou plusieurs lignes du même logiciel (Ctrl ou Maj + clic).", "Parc Toolkit"); return; }
        if (l.Select(h => h.Name).Distinct().Count() > 1) { MessageBox.Show(_main, "La sélection contient plusieurs logiciels différents. Un seul à la fois.", "Parc Toolkit"); return; }
        var versions = l.Select(h => h.Version).Distinct().ToList();
        await _main.UninstallAsync(l[0].Name, versions.Count == 1 ? versions[0] : "", l.Select(h => h.Computer).Distinct().ToList());
    }

    void Export()
    {
        var f = new SaveFileDialog { Filter = "CSV|*.csv", FileName = $"Logiciels_{DateTime.Now:yyyyMMdd}.csv" };
        if (f.ShowDialog(_main) != true) return;
        try
        {
            Store.WriteCsv(f.FileName, new[] { new[] { "Logiciel", "Version", "Poste", "Utilisateur", "Éditeur", "Inventaire du" } }.Concat(Hits().Select(h => new[] { h.Name, h.Version, h.Computer, h.User, h.Publisher, h.Read })));
            _main.AddLog(LogLevel.Ok, "Liste exportée : " + f.FileName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _main.AddLog(LogLevel.Erreur, ex.Message); }
    }
}

public sealed record DeployOptions(List<string> Files, string Arguments, bool Refresh, bool FirstOnly);

/// <summary>Choix d'un installateur et de ses options silencieuses.</summary>
public sealed class DeployDialog : Window
{
    readonly List<string> _files = new();
    DeployOptions? _result;

    DeployDialog(IReadOnlyList<Poste> postes)
    {
        Title = "Installer un logiciel";
        Width = 600; SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.NoResize; ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var file = Ui.Body("Aucun fichier choisi.");
        var sign = Ui.Small("");
        var args = Ui.Named(new TextBox(), "Options silencieuses");
        var help = Ui.Small("");
        var others = Ui.Small("");
        var pick = Ui.Button("Choisir l'installateur (MSI ou EXE)…", async () =>
        {
            var d = new OpenFileDialog { Filter = "Installateurs|*.msi;*.exe;*.msp" };
            if (d.ShowDialog(this) != true) return;
            _files.Clear(); _files.Add(d.FileName);
            others.Text = "";
            file.Text = $"{Path.GetFileName(d.FileName)}, {new FileInfo(d.FileName).Length / 1048576.0:0.#} Mo";
            (args.Text, help.Text) = Guess(d.FileName);
            sign.Text = "Vérification de la signature…";
            sign.Text = await SignatureAsync(d.FileName);
        });
        var more = Ui.Button("Fichiers qui l'accompagnent…", () =>
        {
            if (_files.Count == 0) { MessageBox.Show(this, "Choisissez d'abord l'installateur.", Title); return; }
            var d = new OpenFileDialog { Multiselect = true, Title = "Fichiers copiés à côté de l'installateur (.mst, .cab, configuration…)" };
            if (d.ShowDialog(this) != true) return;
            foreach (var f in d.FileNames) if (!_files.Any(x => Path.GetFileName(x).Equals(Path.GetFileName(f), StringComparison.OrdinalIgnoreCase))) _files.Add(f);
            others.Text = "Avec : " + string.Join(", ", _files.Skip(1).Select(Path.GetFileName));
        });
        var forProfile = postes.Count == 0;
        var refresh = new CheckBox { Visibility = forProfile ? Visibility.Collapsed : Visibility.Visible, Content = "Refaire l'inventaire des postes après l'installation", IsChecked = true };
        void Go(bool first)
        {
            if (_files.Count == 0) { MessageBox.Show(this, "Choisissez un installateur.", Title); return; }
            if (Path.GetExtension(_files[0]).Equals(".exe", StringComparison.OrdinalIgnoreCase) && args.Text.Trim().Length == 0 &&
                MessageBox.Show(this, "Sans option silencieuse, un .exe attendra une réponse sur un écran que personne ne voit, puis échouera.\n\nContinuer quand même ?", Title, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            _result = new DeployOptions(_files.ToList(), args.Text.Trim(), refresh.IsChecked == true, first);
            DialogResult = true;
        }
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        // Avec plusieurs postes, l'essai sur un seul est l'action mise en avant.
        if (postes.Count > 1) buttons.Children.Add(Ui.Button($"Essayer sur {postes[0].Name}", () => Go(true), "Primary"));
        buttons.Children.Add(forProfile ? Ui.Button("Ajouter au profil", () => Go(false), "Primary") : Ui.Button(postes.Count == 1 ? $"Installer sur {postes[0].Name}" : $"Installer sur les {postes.Count} postes", () => Go(false), postes.Count == 1 ? "Primary" : "Danger"));
        buttons.Children.Add(new Button { Content = "Annuler", IsCancel = true });
        var root = Ui.Stack(9, Ui.H1("Installer un logiciel"), Ui.Small(forProfile ? "Le fichier reste où il est : il sera copié sur chaque PC au moment de la préparation." : "Vers " + string.Join(", ", postes.Take(10).Select(p => p.Name)) + (postes.Count > 10 ? $" et {postes.Count - 10} autres" : "") + ". L'installation se fait en compte système, sans fenêtre et sans redémarrage."),
            Ui.Row(pick, more), file, sign, others, Ui.H2("Options silencieuses"), args, help, Ui.Small("Pour désigner un fichier qui l'accompagne, écrivez {dossier}. Exemple : /configure {dossier}\\config.xml"), refresh, buttons);
        root.Margin = new Thickness(22);
        Content = root;
    }

    /// <summary>Reconnaît les fabricants d'installateurs courants pour proposer leurs options.</summary>
    static (string, string) Guess(string path)
    {
        if (!path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return ("", "Rien à indiquer pour un MSI : /qn et /norestart sont ajoutés automatiquement. Vous pouvez ajouter des propriétés, par exemple ALLUSERS=1.");
        try
        {
            using var s = File.OpenRead(path);
            var b = new byte[Math.Min(s.Length, 4 << 20)];
            s.ReadExactly(b);
            var t = System.Text.Encoding.Latin1.GetString(b);
            if (t.Contains("Inno Setup")) return ("/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP-", "Installateur Inno Setup reconnu : options proposées.");
            if (t.Contains("Nullsoft")) return ("/S", "Installateur NSIS reconnu : options proposées.");
            if (t.Contains(".wixburn")) return ("/quiet /norestart", "Installateur WiX reconnu : options proposées.");
            if (t.Contains("InstallShield")) return ("/s /v\"/qn /norestart\"", "Installateur InstallShield reconnu : options proposées, à vérifier.");
        }
        catch (IOException) { }
        return ("", "Type non reconnu : cherchez « silent install » avec le nom du logiciel. Options fréquentes : /S, /silent, /quiet.");
    }

    internal static async System.Threading.Tasks.Task<string> SignatureAsync(string file)
    {
        var psi = new System.Diagnostics.ProcessStartInfo(Engine.PowerShellExe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, StandardOutputEncoding = System.Text.Encoding.UTF8 };
        foreach (var a in new[] { "-NoProfile", "-NonInteractive", "-Command", $"[Console]::OutputEncoding=[Text.Encoding]::UTF8; $s = Get-AuthenticodeSignature -LiteralPath '{file.Replace("'", "''")}'; \"$($s.Status)|$($s.SignerCertificate.Subject)\"" }) psi.ArgumentList.Add(a);
        try
        {
            using var p = System.Diagnostics.Process.Start(psi)!;
            var o = (await p.StandardOutput.ReadToEndAsync()).Trim().Split('|', 2);
            await p.WaitForExitAsync();
            var who = o.Length > 1 ? System.Text.RegularExpressions.Regex.Match(o[1], "(?:^|, )O=(\"[^\"]+\"|[^,]+)").Groups[1].Value.Trim('"') : "";
            return o[0] == "Valid" ? $"Signature valide : {who}" : o[0] == "NotSigned" ? "ATTENTION : fichier non signé. Vérifiez qu'il vient bien du site de l'éditeur." : "ATTENTION : signature invalide. Ne l'installez pas sans savoir pourquoi.";
        }
        catch (System.ComponentModel.Win32Exception) { return "Signature non vérifiée."; }
    }

    public static DeployOptions? Ask(Window owner, IReadOnlyList<Poste> postes) { var d = new DeployDialog(postes) { Owner = owner }; return d.ShowDialog() == true ? d._result : null; }
}
