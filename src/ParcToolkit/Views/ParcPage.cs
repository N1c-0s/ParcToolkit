using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Markup;
using Microsoft.Win32;
using ParcToolkit.Services;

namespace ParcToolkit.Views;

public sealed class ParcPage : UserControl
{
    readonly MainWindow _main;
    readonly ListCollectionView _view;
    readonly TextBox _filter = new() { Width = 220, Margin = new Thickness(0, 0, 8, 0) };
    readonly ComboBox _state = new() { Width = 230, Margin = new Thickness(0, 0, 8, 0) };
    readonly TextBlock _count = Ui.Small("");

    public ParcPage(MainWindow main)
    {
        _main = main;
        var store = main.Store;
        _view = new ListCollectionView(store.Postes) { Filter = o => Accept((Poste)o) };
        foreach (var s in new[] { "Tous les états", "Prêt", "WinRM fermé", "Ping seulement", "Accès refusé", "Hors ligne", "Inconnu du DNS", "Non testé", "Avec alerte", "Actifs (vus par l'AD, 90 jours)", "Inactifs (plus de 90 jours)", "Même adresse IP", "Bureau à distance activé", "AnyDesk présent" }) _state.Items.Add(s);
        _state.SelectedIndex = 0;
        System.Windows.Automation.AutomationProperties.SetName(_filter, "Filtrer les postes");
        System.Windows.Automation.AutomationProperties.SetName(_state, "Filtrer par état");
        _filter.TextChanged += (_, _) => Refresh();
        _state.SelectionChanged += (_, _) => Refresh();
        Poste.CheckedChanged += Count;
        store.Postes.CollectionChanged += (_, _) => Count();
        main.PosteChanged += _ => Count();

        var grid = new DataGrid { ItemsSource = _view, SelectionMode = DataGridSelectionMode.Extended, MinHeight = 160 };
        System.Windows.Automation.AutomationProperties.SetName(grid, "Postes");
        grid.Columns.Add(new DataGridTemplateColumn
        {
            Header = "", Width = 38, MinWidth = 38, CanUserResize = false,
            CellTemplate = (DataTemplate)XamlReader.Parse("<DataTemplate xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\"><CheckBox IsChecked=\"{Binding Checked, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}\" AutomationProperties.Name=\"{Binding Name}\" VerticalAlignment=\"Center\" Margin=\"0\"/></DataTemplate>"),
        });
        // Texte trop long : points de suspension et valeur complète au survol.
        void Col(string h, string path, double w, double min = 80)
        {
            var style = new Style(typeof(TextBlock));
            style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
            style.Setters.Add(new Setter(ToolTipProperty, new Binding(path) { Mode = BindingMode.OneWay }));
            grid.Columns.Add(new DataGridTextColumn { Header = h, Binding = new Binding(path) { Mode = BindingMode.OneWay }, Width = new DataGridLength(w, DataGridLengthUnitType.Star), MinWidth = min, ElementStyle = style });
        }
        Col("Poste", nameof(Poste.Name), 1.2, 130);
        Col("État", nameof(Poste.State), 0.9, 100);
        Col("Utilisateur", nameof(Poste.User), 1.2);
        Col("Adresse IP", nameof(Poste.Ip), 0.9, 100);
        Col("Système", nameof(Poste.OsText), 1.5);
        Col("Modèle", nameof(Poste.Model), 1);
        Col("À surveiller", nameof(Poste.AlertText), 2, 120);
        grid.MouseDoubleClick += (_, e) => { if (e.OriginalSource is FrameworkElement { DataContext: Poste p }) main.OpenFiche(p); };
        grid.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Enter && grid.SelectedItem is Poste p) { e.Handled = true; main.OpenFiche(p); }
            if (e.Key == System.Windows.Input.Key.Space && e.OriginalSource is not CheckBox) { e.Handled = true; foreach (var x in grid.SelectedItems.OfType<Poste>().ToList()) x.Checked = !x.Checked; }
        };

        var top = Ui.Stack(10,
            Ui.H1("Parc"),
            new WrapPanel { Children = {
                Ui.Button("Charger depuis l'Active Directory", async () => await main.RunAsync("Lecture de l'annuaire", "Get-AdComputers", new[] { "-" }, new { store.Settings.SearchBase }, false)),
                Ui.Button("Ajouter un poste", Add), Ui.Button("Importer un CSV", Import), Ui.Button("Exporter", Export), Ui.Button("Retirer les cochés", RemoveChecked) } },
            new WrapPanel { Children = {
                new TextBlock { Text = "Filtrer", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) }, _filter, _state,
                Ui.Button("Tout cocher", () => { foreach (var p in _view.Cast<Poste>().ToList()) p.Checked = true; }),
                Ui.Button("Tout décocher", () => { foreach (var p in store.Postes) p.Checked = false; }) } },
            new WrapPanel { Children = {
                Ui.Button("Tester la connexion", async () => await main.TestAsync(main.Checked), "Primary"),
                Ui.Button("Inventorier", async () => await main.InventoryAsync(main.Checked)),
                Ui.Button("Maintenance…", () => main.ShowPage("Maintenance")),
                Ui.Button("Envoyer des fichiers", async () => await main.SendFilesAsync(main.Checked)),
                Ui.Button("Lire les ID AnyDesk", async () => { if (main.Checked.Count == 0) MessageBox.Show(main, "Cochez au moins un poste.", "Parc Toolkit"); else await main.ReadAnyDeskAsync(main.Checked); }),
                Ui.Button("Installer AnyDesk", async () => await main.InstallAnyDeskAsync(main.Checked)),
                Ui.Button("Activer WinRM (PsExec)", async () => await main.WinRmAsync(main.Checked, true)),
                Ui.Button("Désactiver WinRM", async () => await main.WinRmAsync(main.Checked, false)) } },
            _count);
        top.Margin = new Thickness(0, 0, 0, 10);
        var root = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);
        root.Children.Add(grid);
        Content = root;
        Count();
    }

    public void SetFilter(string q) { _state.SelectedIndex = 0; _filter.Text = q; }

    bool Accept(Poste p) => p.Matches(_filter.Text.Trim()) && ((string?)_state.SelectedItem switch { null or "Tous les états" => true, "Avec alerte" => p.AlertCount > 0, "Actifs (vus par l'AD, 90 jours)" => p.DaysSinceLogon <= 90, "Inactifs (plus de 90 jours)" => p.Inactive, "Même adresse IP" => p.SameIp.Length > 0, "Bureau à distance activé" => p.Inventory?.RemoteDesktop?.Enabled == true || p.RdpOpen == true, "AnyDesk présent" => p.AnyDesk != null, var s => p.State == s });

    void Refresh() { _view.Refresh(); Count(); }

    void Count()
    {
        var all = _main.Store.Postes;
        _count.Text = all.Count == 0
            ? "Aucun poste. Commencez par charger l'Active Directory, ou ajoutez un poste de test."
            : $"{all.Count(p => p.Checked)} coché(s) · {_view.Count} affiché(s) sur {all.Count} · {all.Count(p => p.State == "Prêt")} prêt(s) · {all.Count(p => p.AlertCount > 0)} avec alerte. Double-clic : ouvrir la fiche.";
    }

    static bool ValidName(string n) => Regex.IsMatch(n, @"^(?!\d+(\.\d+){3}$)[A-Za-z0-9][A-Za-z0-9.\-]{0,253}$");

    void Add()
    {
        var n = InputDialog.Ask(_main, "Ajouter un poste", "Nom du poste dans le domaine (pas son adresse IP)", "")?.Trim();
        if (string.IsNullOrEmpty(n)) return;
        if (!ValidName(n)) { MessageBox.Show(_main, $"Nom de poste invalide : {n}", "Parc Toolkit"); return; }
        _main.Store.GetOrAdd(n).Checked = true;
        _main.Store.SaveParc();
    }

    void Import()
    {
        var d = new OpenFileDialog { Filter = "CSV ou texte|*.csv;*.txt", Title = "Un nom de poste par ligne, ou en première colonne" };
        if (d.ShowDialog(_main) != true) return;
        int added = 0, bad = 0;
        try
        {
            foreach (var line in File.ReadLines(d.FileName))
            {
                var n = line.Split(';', ',', '\t')[0].Trim().Trim('"').Trim();
                if (n.Length == 0 || n.Equals("nom", StringComparison.OrdinalIgnoreCase) || n.Equals("name", StringComparison.OrdinalIgnoreCase) || n.Equals("poste", StringComparison.OrdinalIgnoreCase)) continue;
                if (!ValidName(n)) { bad++; continue; }
                if (_main.Store.Find(n) == null) { _main.Store.GetOrAdd(n); added++; }
            }
        }
        catch (IOException ex) { _main.AddLog(LogLevel.Erreur, ex.Message); return; }
        _main.Store.SaveParc();
        _main.AddLog(bad > 0 ? LogLevel.Attention : LogLevel.Ok, $"{added} poste(s) ajouté(s)" + (bad > 0 ? $", {bad} ligne(s) ignorée(s) (nom invalide)." : "."));
    }

    void Export()
    {
        var d = new SaveFileDialog { Filter = "CSV|*.csv", FileName = $"Parc_{DateTime.Now:yyyyMMdd}.csv" };
        if (d.ShowDialog(_main) != true) return;
        try
        {
            Store.WriteCsv(d.FileName, new[] { new[] { "Poste", "État", "Testé le", "Utilisateur", "IP", "MAC", "OU", "Système", "Build", "Fabricant", "Modèle", "N° de série", "RAM (Go)", "C: libre (Go)", "BitLocker", "Bureau à distance", "AnyDesk", "Office", "Dernier démarrage", "Inventaire du", "Alertes", "Note" } }
                .Concat(_view.Cast<Poste>().Select(p => { var i = p.Inventory; return new[] { p.Name, p.State, p.Tested, p.User, p.Ip, i == null ? "" : string.Join(", ", i.Networks.Select(n => n.Mac)), p.Ou, p.OsText, i?.Build ?? "", i?.Manufacturer ?? "", i?.Model ?? "", i?.Serial ?? "", i?.RamGB.ToString() ?? "", i?.Disks.FirstOrDefault(x => x.Letter == "C:")?.FreeGB.ToString() ?? "", i?.BitLocker ?? "", i?.RemoteDesktop == null ? "" : i.RemoteDesktop.Enabled ? "Activé" : "Désactivé", p.AnyDesk?.Id ?? "", i?.OfficeVersion ?? "", i?.LastBoot ?? "", i?.Date ?? "", i == null ? "" : string.Join(" ; ", i.Alerts().Select(a => a.Text)), p.Note }; })));
            _main.AddLog(LogLevel.Ok, $"{_view.Count} poste(s) exporté(s) : {d.FileName}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _main.AddLog(LogLevel.Erreur, ex.Message); }
    }

    void RemoveChecked()
    {
        var l = _main.Checked;
        if (l.Count == 0) return;
        if (MessageBox.Show(_main, $"Retirer {l.Count} fiche(s) de l'application, avec leur inventaire et leur note ?\n\nRien n'est modifié sur les postes ni dans l'annuaire.", "Retirer des fiches", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        foreach (var p in l) _main.Store.Postes.Remove(p);
        _main.Store.SaveParc();
    }
}
