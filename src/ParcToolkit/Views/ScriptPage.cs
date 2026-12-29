using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using ParcToolkit.Services;

namespace ParcToolkit.Views;

/// <summary>Vos scripts PowerShell, lancés sur les postes cochés.</summary>
public sealed class ScriptPage : UserControl
{
    static string Folder => Path.Combine(Store.Dir, "scripts");
    static readonly (string Name, string Code)[] Examples =
    {
        ("Exemple - taille des profils", "# Lecture seule : taille du dossier de chaque utilisateur\nGet-CimInstance Win32_UserProfile -Filter 'Special=FALSE' | ForEach-Object {\n    $o = (Get-ChildItem $_.LocalPath -Recurse -File -Force -ErrorAction SilentlyContinue | Measure-Object Length -Sum).Sum\n    '{0} : {1:N1} Go' -f $_.LocalPath, ($o / 1GB)\n}\n"),
        ("Exemple - imprimantes installées", "# Lecture seule\nGet-Printer | Sort-Object Name | ForEach-Object { \"$($_.Name) sur $($_.PortName)\" }\n"),
        ("Exemple - derniers démarrages", "# Lecture seule : 5 derniers démarrages de Windows\nGet-WinEvent -FilterHashtable @{ LogName = 'System'; ProviderName = 'Microsoft-Windows-Kernel-General'; Id = 12 } -MaxEvents 5 |\n    ForEach-Object { $_.TimeCreated.ToString('dd/MM/yyyy HH:mm') }\n"),
    };

    readonly MainWindow _main;
    readonly Dictionary<string, string> _scripts = new(StringComparer.OrdinalIgnoreCase);
    readonly ListBox _list = Ui.Named(new ListBox { Style = (Style)Application.Current.FindResource("PlainList"), Width = 250, Margin = new Thickness(0, 0, 8, 0), FontSize = 13.5 }, "Scripts");
    readonly TextBox _name = Ui.Named(new TextBox { Width = 300, Margin = new Thickness(0, 0, 8, 0) }, "Nom du script");
    readonly TextBox _code = Ui.Named(new TextBox { AcceptsReturn = true, AcceptsTab = true, FontFamily = new("Cascadia Mono, Consolas"), FontSize = 13, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, TextWrapping = TextWrapping.NoWrap }, "Code PowerShell");
    readonly TextBox _minutes = Ui.Named(new TextBox { Text = "10", Width = 50, Margin = new Thickness(0, 0, 8, 0) }, "Durée maximale en minutes");
    readonly TextBlock _target = Ui.Small("");

    public ScriptPage(MainWindow main)
    {
        _main = main;
        Load();
        _list.SelectionChanged += (_, _) => { if (_list.SelectedItem is string n && _scripts.TryGetValue(n, out var c)) { _name.Text = n; _code.Text = c; } };
        void Target() { var l = main.Checked; _target.Text = l.Count == 0 ? "Aucun poste coché : choisissez-les dans la page Parc." : $"Agit sur {l.Count} poste(s) : {string.Join(", ", l.Take(8).Select(p => p.Name))}{(l.Count > 8 ? "…" : "")}"; }
        Poste.CheckedChanged += Target;
        Target();

        var top = Ui.Stack(8, Ui.H1("Scripts"),
            Ui.Small("Le script tourne avec tous les droits sur chaque poste coché, sans fenêtre visible. Ne lancez que ce que vous comprenez, et essayez d'abord sur un seul poste. N'écrivez pas de mot de passe dedans : il serait lisible."), _target,
            new WrapPanel { Children = { Ui.Label("Nom"), _name, Ui.Button("Enregistrer", Save), Ui.Button("Nouveau", () => { _list.SelectedIndex = -1; _name.Text = ""; _code.Text = ""; _name.Focus(); }), Ui.Button("Importer un .ps1", Import), Ui.Button("Supprimer", Delete) } },
            new WrapPanel { Children = { Ui.Button("Lancer sur les postes cochés", Run, "Caution"), Ui.Label("Durée maximale (minutes)"), _minutes } });
        top.Margin = new Thickness(0, 0, 0, 10);
        var box = new DockPanel { Background = System.Windows.Media.Brushes.White };
        DockPanel.SetDock(_list, Dock.Left);
        box.Children.Add(_list); box.Children.Add(_code);
        var root = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top); root.Children.Add(box);
        Content = root;
        if (_list.Items.Count > 0) _list.SelectedIndex = 0;
    }

    public IEnumerable<string> Names => _scripts.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase);
    public string? CodeOf(string name) => _scripts.TryGetValue(name, out var c) ? c : null;

    void Load()
    {
        try
        {
            if (!App.Demo && !Directory.Exists(Folder)) { Directory.CreateDirectory(Folder); foreach (var (n, c) in Examples) File.WriteAllText(Path.Combine(Folder, n + ".ps1"), c, new UTF8Encoding(true)); }
            if (App.Demo) foreach (var (n, c) in Examples) _scripts[n] = c;
            else foreach (var f in Directory.GetFiles(Folder, "*.ps1")) _scripts[Path.GetFileNameWithoutExtension(f)] = File.ReadAllText(f);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _main.AddLog(LogLevel.Erreur, "Scripts : " + ex.Message); }
        _list.ItemsSource = _scripts.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToList();
    }

    void Save()
    {
        var n = _name.Text.Trim();
        if (n.Length is 0 or > 80 || n.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) { MessageBox.Show(_main, "Donnez un nom au script, sans caractère spécial.", "Scripts"); return; }
        if (App.Demo) return;
        if (_scripts.TryGetValue(n, out var old) && old != _code.Text && (_list.SelectedItem as string) != n &&
            MessageBox.Show(_main, $"« {n} » existe déjà. Le remplacer ?", "Scripts", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        try { File.WriteAllText(Path.Combine(Folder, n + ".ps1"), _code.Text, new UTF8Encoding(true)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _main.AddLog(LogLevel.Erreur, ex.Message); return; }
        _scripts[n] = _code.Text;
        _list.ItemsSource = _scripts.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToList();
        _list.SelectedItem = n;
        _main.AddLog(LogLevel.Ok, $"Script « {n} » enregistré.");
    }

    void Import()
    {
        var d = new OpenFileDialog { Filter = "Script PowerShell|*.ps1" };
        if (d.ShowDialog(_main) != true) return;
        _list.SelectedIndex = -1;
        _name.Text = Path.GetFileNameWithoutExtension(d.FileName);
        _code.Text = File.ReadAllText(d.FileName);
    }

    void Delete()
    {
        if (_list.SelectedItem is not string n || App.Demo) return;
        if (MessageBox.Show(_main, $"Supprimer définitivement le script « {n} » de l'application ?", "Scripts", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        try { File.Delete(Path.Combine(Folder, n + ".ps1")); } catch (IOException ex) { _main.AddLog(LogLevel.Erreur, ex.Message); return; }
        _scripts.Remove(n);
        _name.Text = ""; _code.Text = "";
        _list.ItemsSource = _scripts.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToList();
    }

    async void Run()
    {
        var l = _main.Checked;
        if (l.Count == 0) { MessageBox.Show(_main, "Cochez au moins un poste dans la page Parc.", "Scripts"); return; }
        if (_code.Text.Trim().Length == 0) { MessageBox.Show(_main, "Le script est vide.", "Scripts"); return; }
        if (!int.TryParse(_minutes.Text, out var m) || m is < 1 or > 240) { MessageBox.Show(_main, "Durée maximale : entre 1 et 240 minutes.", "Scripts"); return; }
        var n = _name.Text.Trim().Length > 0 ? _name.Text.Trim() : "sans nom";
        var preview = string.Join("\n", _code.Text.Split('\n').Where(x => x.Trim().Length > 0).Take(8));
        if (ConfirmDialog.Ask(_main, $"Script « {n} »", $"Ce code va tourner avec tous les droits sur les postes, et ParcToolkit ne peut pas l'annuler :\n\n{preview}{(_code.Text.Split('\n').Count(x => x.Trim().Length > 0) > 8 ? "\n…" : "")}", l.Select(p => p.Name).ToList(), true) is not { } names) return;
        await _main.RunAsync($"Script « {n} »", "Invoke-CustomScript", names, new { Code = _code.Text }, true, minutes: m);
    }
}
