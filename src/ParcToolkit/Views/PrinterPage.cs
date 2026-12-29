using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using ParcToolkit.Network;
using ParcToolkit.Services;

namespace ParcToolkit.Views;

public sealed class PrinterPage : UserControl
{
    readonly MainWindow _main;
    readonly DataGrid _grid;
    readonly TextBlock _count = Ui.Small("");

    /// <summary>Tableau des imprimantes, partagé avec le relevé du matin.</summary>
    public static DataGrid Grid(MainWindow main)
    {
        var g = Ui.Named(new DataGrid { SelectionMode = DataGridSelectionMode.Extended }, "Imprimantes");
        g.Columns.Add(Ui.Column("Imprimante", nameof(NetDevice.Label), 1.1, 100));
        g.Columns.Add(Ui.LinkColumn("Page web", nameof(NetDevice.Ip), 0.8, 90));
        g.Columns.Add(new DataGridTemplateColumn { Header = "Encres restantes", CellTemplate = Ui.InkTemplate, Width = 376, MinWidth = 376 });
        g.Columns.Add(Ui.Column("Compteur", nameof(NetDevice.PagesText), 0.7, 88));
        g.Columns.Add(Ui.Column("État", nameof(NetDevice.PrinterState), 0.9, 80));
        g.Columns.Add(Ui.Column("Emplacement", nameof(NetDevice.PlaceText), 1, 95));
        g.Columns.Add(Ui.Column("Modèle", nameof(NetDevice.ModelText), 1.2, 70));
        g.Columns.Add(Ui.Column("Relevé", nameof(NetDevice.PrinterRead), 0.8, 96));
        Ui.OnLink<NetDevice>(g, async d => await main.OpenWebAsync(d));
        g.MouseDoubleClick += (_, e) => { if (e.OriginalSource is FrameworkElement { DataContext: NetDevice d }) main.OpenDevice(d); };
        return g;
    }

    /// <summary>De l'encre la plus basse à la plus haute.</summary>
    public static List<NetDevice> Sorted(MainWindow main) => main.Store.Network.Devices.Where(d => d.IsPrinter).OrderBy(d => d.Printer?.Lowest ?? 102).ThenBy(d => d.Label, StringComparer.OrdinalIgnoreCase).ToList();

    public PrinterPage(MainWindow main)
    {
        _main = main;
        _grid = Grid(main);
        var top = Ui.Stack(8, Ui.H1("Imprimantes"),
            Ui.Small("Encres et compteur lus en SNMP, lecture seule. Cliquez sur l'adresse pour ouvrir la page d'administration, double-cliquez pour ouvrir la fiche."),
            new WrapPanel { Children = {
                Ui.Button("Relever toutes", async () => await ReadAsync(Sorted(main)), "Primary"),
                Ui.Button("Relever la sélection", async () => await ReadAsync(_grid.SelectedItems.Cast<NetDevice>().ToList())),
                Ui.Button("Chercher sur le réseau", () => { main.ShowPage("Scanner"); main.Scanner.Select("Détecter les imprimantes"); }),
                Ui.Button("Ajouter par adresse IP", Add), Ui.Button("Exporter", Export) } }, _count);
        top.Margin = new Thickness(0, 0, 0, 10);
        var root = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top); root.Children.Add(Empty.Over(_grid, () => Empty.Page("print", "Aucune imprimante connue", "Un scan du réseau les trouve et les range ici.",
            ("Chercher sur le réseau", () => { main.ShowPage("Scanner"); main.Scanner.Select("Détecter les imprimantes"); }), ("Ajouter par adresse IP", Add))));
        Content = root;
        main.NetworkChanged += Fill;
        Fill();
    }

    void Fill()
    {
        var l = Sorted(_main);
        _grid.ItemsSource = l;
        _count.Text = l.Count == 0 ? "Aucune imprimante. Cherchez-les sur le réseau, ou ajoutez-en une par son adresse IP." : $"{l.Count} imprimante(s), de l'encre la plus basse à la plus haute.";
    }

    async Task ReadAsync(List<NetDevice> l)
    {
        if (l.Count == 0) { MessageBox.Show(_main, "Aucune imprimante à relever : ajoutez-en une, ou choisissez-la dans la liste.", "Parc Toolkit"); return; }
        await _main.ReadPrintersAsync(l);
    }

    async void Add()
    {
        var ip = InputDialog.Ask(_main, "Ajouter une imprimante", "Adresse IP de l'imprimante", "")?.Trim();
        if (string.IsNullOrEmpty(ip)) return;
        if (ip.Count(c => c == '.') != 3 || !IPAddress.TryParse(ip, out _)) { MessageBox.Show(_main, $"Adresse IP invalide : {ip}", "Parc Toolkit"); return; }
        var net = _main.Store.Network;
        var d = net.Devices.Where(x => x.Ip == ip).OrderByDescending(x => x.Seen).FirstOrDefault();
        if (d == null) net.Devices.Add(d = new NetDevice { Ip = ip, Seen = DateTime.Now });
        d.Type = "Imprimante"; d.TypeFixed = true;
        _main.NotifyNetwork();
        if (!_main.IsBusy) await _main.ReadPrintersAsync(new[] { d });
    }

    void Export()
    {
        var f = new SaveFileDialog { Filter = "CSV|*.csv", FileName = $"Imprimantes_{DateTime.Now:yyyyMMdd}.csv" };
        if (f.ShowDialog(_main) != true) return;
        static string Ink(NetDevice d, string c) => d.Inks.FirstOrDefault(i => i.Color == c)?.Text ?? "";
        try
        {
            Store.WriteCsv(f.FileName, new[] { new[] { "Imprimante", "IP", "Modèle", "N° de série", "Emplacement", "Compteur", "Noir", "Cyan", "Magenta", "Jaune", "État", "Relevé le" } }
                .Concat(Sorted(_main).Select(d => new[] { d.Label, d.Ip, d.ModelText, d.Printer?.Serial ?? "", d.PlaceText, d.Printer?.Pages?.ToString() ?? "", Ink(d, "K"), Ink(d, "C"), Ink(d, "M"), Ink(d, "J"), d.PrinterState, d.Printer?.Read.ToString("dd/MM/yyyy HH:mm") ?? "" })));
            _main.AddLog(LogLevel.Ok, "Imprimantes exportées : " + f.FileName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _main.AddLog(LogLevel.Erreur, ex.Message); }
    }
}

/// <summary>Un seul bouton : postes allumés et imprimantes. Rien n'est lu sans clic.</summary>
public sealed class MorningPage : UserControl
{
    readonly MainWindow _main;
    readonly DataGrid _printers, _postes;
    readonly TextBlock _printerTitle = Ui.H2(""), _posteTitle = Ui.H2(""), _when = Ui.Small("");
    readonly Button _run;

    public MorningPage(MainWindow main)
    {
        _main = main;
        _printers = PrinterPage.Grid(main);
        _postes = Ui.Named(new DataGrid { SelectionMode = DataGridSelectionMode.Single }, "Postes à voir");
        foreach (var c in new[] { Ui.Column("Poste", nameof(Poste.Name), 1, 130), Ui.Column("Utilisateur", nameof(Poste.User), 1, 110), Ui.Column("À voir", nameof(Poste.DailyText), 3, 200) }) _postes.Columns.Add(c);
        _postes.MouseDoubleClick += (_, e) => { if (e.OriginalSource is FrameworkElement { DataContext: Poste p }) main.OpenFiche(p); };
        _run = Ui.Button("Lancer le relevé", async () => await RunAsync(), "Primary");
        var root = new Grid();
        foreach (var h in new[] { GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, new GridLength(1, GridUnitType.Star) }) root.RowDefinitions.Add(new RowDefinition { Height = h });
        void At(int row, UIElement e) { System.Windows.Controls.Grid.SetRow(e, row); root.Children.Add(e); }
        _when.VerticalAlignment = VerticalAlignment.Center;
        At(0, Ui.Stack(8, Ui.H1("Relevé du matin"), Ui.Row(_run, _when)));
        _printerTitle.Margin = _posteTitle.Margin = new Thickness(0, 12, 0, 6);
        At(1, _printerTitle); At(2, _printers); At(3, _posteTitle); At(4, _postes);
        Content = root;
        main.NetworkChanged += Fill;
        main.PosteChanged += _ => { if (!main.IsBusy) Fill(); };
        Fill();
    }

    void Fill()
    {
        var pr = PrinterPage.Sorted(_main);
        var po = _main.Store.Postes.Where(p => p.DailyAlerts.Count > 0).OrderBy(p => p.DailyAlerts.Any(a => a.Kind == "error") ? 0 : 1).ThenBy(p => p.Name).ToList();
        _printers.ItemsSource = pr; _postes.ItemsSource = po;
        _printerTitle.Text = $"Imprimantes ({pr.Count}), encre la plus basse en premier";
        _posteTitle.Text = po.Count == 0 ? "Postes : rien à signaler d'après la dernière lecture" : $"Postes à voir ({po.Count})";
        _when.Text = _main.Store.Settings.MorningRead is { } t ? $"Dernier relevé : {t:dd/MM/yyyy HH:mm}. Les postes éteints gardent leur lecture précédente." : "Lit les imprimantes et les postes allumés. Rien n'est lu tant que vous ne cliquez pas.";
    }

    async Task RunAsync()
    {
        if (App.Demo) { _main.AddLog(LogLevel.Info, "Démonstration : le relevé n'est pas lancé."); return; }
        if (_main.IsBusy) { MessageBox.Show(_main, "Une action est déjà en cours.", "Parc Toolkit"); return; }
        var printers = PrinterPage.Sorted(_main);
        if (_main.Store.Postes.Count == 0 && printers.Count == 0) { MessageBox.Show(_main, "Ajoutez d'abord des postes (page Parc) ou des imprimantes (page Imprimantes).", "Parc Toolkit"); return; }
        _run.IsEnabled = false;
        var batch = _main.Batch();
        try
        {
            if (_main.Store.Postes.Count > 0)
            {
                if (!await _main.RunAsync("Relevé : postes allumés", "Test-Poste", _main.Store.Postes.Select(p => p.Name).ToList(), new { }, false, 24)) return;
                var ready = _main.Store.Postes.Where(p => p.State == "Prêt").ToList();
                var known = ready.Where(p => p.Inventory != null).Select(p => p.Name).ToList();
                var first = ready.Where(p => p.Inventory == null).Select(p => p.Name).ToList();
                if (known.Count > 0 && !await _main.RunAsync("Relevé : état des postes", "Get-Health", known, new { }, false)) return;
                if (first.Count > 0 && !await _main.RunAsync("Relevé : premier inventaire", "Get-Inventory", first, new { }, false)) return;
            }
            if (printers.Count > 0 && !await _main.ReadPrintersAsync(printers)) return;
            _main.Store.Settings.MorningRead = DateTime.Now;
            _main.Store.SaveSettings();
            _main.AddLog(LogLevel.Ok, "Relevé du matin terminé.");
        }
        finally { batch.Dispose(); _run.IsEnabled = true; Fill(); _main.Notify("Relevé du matin", "terminé", false); }
    }
}
