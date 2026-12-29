using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Microsoft.Win32;
using ParcToolkit.Services;

namespace ParcToolkit.Views;

public sealed class ParcPage : UserControl
{
    readonly MainWindow _main;
    readonly ListCollectionView _view;
    readonly ComboBox _state = Ui.Named(new ComboBox { Width = 240 }, "Filtrer par état");
    readonly TextBlock _count = Ui.Small("");
    readonly Grid _strip = new() { Height = 10, Margin = new Thickness(0, 2, 0, 10) };
    readonly WrapPanel _levels = new();
    readonly StackPanel _bars = new();
    readonly Border _selection;
    readonly TextBlock _selected = new() { FontSize = 14.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 16, 0) };
    readonly WrapPanel _general;
    readonly CheckBox _all = Ui.Named(new CheckBox { Margin = new Thickness(0), ToolTip = "Cocher tous les postes affichés" }, "Cocher tous les postes affichés");
    string _filter = "", _level = "";
    bool _counting;

    static readonly (string Level, string Label, string Color)[] Levels = { ("err", "à réparer", "#C8372D"), ("warn", "à voir", "#E39A1F"), ("ok", "prêts", "#2B8A5B"), ("none", "à tester", "#6E9CC4"), ("off", "éteints", "#A9B7C6") };

    sealed class ByUrgency : System.Collections.IComparer
    {
        public int Compare(object? a, object? b) => a is Poste x && b is Poste y ? x.LevelRank != y.LevelRank ? x.LevelRank - y.LevelRank : string.Compare(x.Name, y.Name, StringComparison.OrdinalIgnoreCase) : 0;
    }

    public ParcPage(MainWindow main)
    {
        _main = main;
        var store = main.Store;
        _view = new ListCollectionView(store.Postes) { Filter = o => Accept((Poste)o), CustomSort = new ByUrgency() };
        foreach (var s in new[] { "Tous les états", "Prêt", "WinRM fermé", "Ping seulement", "Accès refusé", "Hors ligne", "Inconnu du DNS", "Non testé", "Avec alerte", "Actifs (vus par l'AD, 90 jours)", "Inactifs (plus de 90 jours)", "Même adresse IP", "Bureau à distance activé", "AnyDesk présent" }) _state.Items.Add(s);
        _state.SelectedIndex = 0;
        _state.SelectionChanged += (_, _) => Refresh();
        Poste.CheckedChanged += Count;
        store.Postes.CollectionChanged += (_, _) => Count();
        main.PosteChanged += _ => Count();
        main.Finished += Refresh;

        var grid = Ui.Named(new DataGrid { ItemsSource = _view, SelectionMode = DataGridSelectionMode.Extended, MinHeight = 160, RowHeight = 36, RowStyle = (Style)Application.Current.FindResource("PosteRow") }, "Postes");
        void Cell(object header, string template, double w, double min, string sort = "")
        {
            grid.Columns.Add(new DataGridTemplateColumn { Header = header, CellTemplate = (DataTemplate)Application.Current.FindResource(template), Width = new DataGridLength(w, DataGridLengthUnitType.Star), MinWidth = min, SortMemberPath = sort, CanUserSort = sort.Length > 0 });
        }
        grid.Columns.Add(new DataGridTemplateColumn { Header = _all, CellTemplate = (DataTemplate)Application.Current.FindResource("CheckCell"), Width = 40, MinWidth = 40, CanUserResize = false, CanUserSort = false });
        Cell("Poste", "PosteCell", 1.5, 170, nameof(Poste.Name));
        Cell("Système", "OsCell", 1.45, 150, nameof(Poste.OsText));
        var user = Ui.Column("Utilisateur", nameof(Poste.UserShort), 1, 90); grid.Columns.Add(user);
        grid.Columns.Add(Ui.Column("Adresse IP", nameof(Poste.Ip), 0.9, 100));
        Cell("Disque C:, libre", "DiskCell", 1.15, 130, nameof(Poste.DiskUsed));
        Cell("État", "RunCell", 1.7, 190, nameof(Poste.LevelRank));
        grid.MouseDoubleClick += (_, e) => { if (e.OriginalSource is FrameworkElement { DataContext: Poste p }) main.OpenFiche(p); };
        grid.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Enter && grid.SelectedItem is Poste p) { e.Handled = true; main.OpenFiche(p); }
            if (e.Key == System.Windows.Input.Key.Space && e.OriginalSource is not CheckBox) { e.Handled = true; foreach (var x in grid.SelectedItems.OfType<Poste>().ToList()) x.Checked = !x.Checked; }
        };
        // Clic droit : agit sur la ligne visée, ou sur les lignes choisies si elle en fait partie.
        grid.PreviewMouseRightButtonDown += (_, e) => { if (e.OriginalSource is FrameworkElement { DataContext: Poste p } && !grid.SelectedItems.Contains(p)) grid.SelectedItem = p; };
        var menu = new ContextMenu();
        grid.ContextMenu = menu;
        grid.ContextMenuOpening += (_, e) =>
        {
            var l = grid.SelectedItems.OfType<Poste>().ToList();
            if (l.Count == 0 || e.CursorLeft >= 0 && e.OriginalSource is not FrameworkElement { DataContext: Poste }) { e.Handled = true; return; }
            PosteMenu.Fill(menu, main, l);
        };
        _all.Click += (_, _) => { var on = _all.IsChecked == true; Many(() => { foreach (var p in _view.Cast<Poste>().ToList()) p.Checked = on; }); };

        var clear = Ui.Button("Tout décocher", () => Many(() => { foreach (var p in store.Postes) p.Checked = false; }), "Ghost");
        clear.Margin = new Thickness(0);
        var bar = new WrapPanel { Children = { _selected,
            Ui.Button("Inventorier", async () => await main.InventoryAsync(main.Checked), "Primary"),
            Ui.Button("Tester la connexion", async () => await main.TestAsync(main.Checked)),
            Ui.Button("Installer AnyDesk", async () => await main.InstallAnyDeskAsync(main.Checked)),
            Ui.Button("Maintenance", () => main.ShowPage("Maintenance")),
            Ui.MenuButton("Plus", m =>
            {
                m.Item("Réveiller (allumer par le réseau)", async () => await main.WakeAsync(main.Checked));
                m.Items.Add(new Separator());
                m.Item("Envoyer des fichiers…", async () => await main.SendFilesAsync(main.Checked));
                m.Item("Installer un logiciel…", async () => await main.DeployAsync(main.Checked));
                m.Item("Lire les identifiants AnyDesk", async () => await main.ReadAnyDeskAsync(main.Checked));
                m.Items.Add(new Separator());
                m.Item("Activer WinRM (PsExec)", async () => await main.WinRmAsync(main.Checked, true));
                m.Item("Désactiver WinRM", async () => await main.WinRmAsync(main.Checked, false));
                m.Items.Add(new Separator());
                m.Item("Exporter la liste affichée…", Export);
                m.Item("Retirer ces fiches de l'application…", RemoveChecked);
            }) } };
        var dock = new DockPanel();
        DockPanel.SetDock(clear, Dock.Right);
        dock.Children.Add(clear); dock.Children.Add(bar);
        _selection = new Border { Background = Art.Color("#DCEAF9"), CornerRadius = new CornerRadius(10), Padding = new Thickness(10, 7, 8, 7), Child = dock };
        _general = new WrapPanel { Margin = new Thickness(0, 7, 0, 7), Children = {
            Ui.Button("Charger l'Active Directory", LoadDirectory, store.Postes.Count == 0 ? "Primary" : null),
            Ui.Button("Ajouter un poste", Add), Ui.Button("Importer un CSV", Import), Ui.Button("Exporter", Export), _count } };
        _count.VerticalAlignment = VerticalAlignment.Center; _count.Margin = new Thickness(6, 0, 0, 0);
        _bars.Children.Add(_selection); _bars.Children.Add(_general);

        var line = new DockPanel();
        DockPanel.SetDock(_state, Dock.Right);
        line.Children.Add(_state); line.Children.Add(_levels);
        var top = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        var title = Ui.H1("Parc"); title.Margin = new Thickness(0, 1, 0, 14);
        foreach (var e in new UIElement[] { title, _strip, line, _bars }) top.Children.Add(e);
        _bars.Margin = new Thickness(0, 10, 0, 0);
        var root = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);
        root.Children.Add(Empty.Over(grid, Nothing));
        Content = root;
        Count();
    }

    void ShowAll() { _level = ""; _state.SelectedIndex = 0; _main.ClearSearch(); Refresh(); }

    /// <summary>Pourquoi la liste est vide, et quoi faire.</summary>
    FrameworkElement Nothing()
    {
        if (_main.Store.Postes.Count == 0)
            return Empty.Page("parc", "Votre parc est encore vide", "Chargez la liste des ordinateurs du domaine. Rien n'est modifié sur les postes.", ("Charger l'Active Directory", LoadDirectory), ("Ajouter un poste", Add));
        if (_filter.Length > 0)
        {
            var clear = ("Effacer la recherche", (Action)ShowAll);
            var help = "Essayez avec un nom d'utilisateur, une adresse IP ou un numéro de série.";
            return ValidName(_filter) ? Empty.Page("search", $"Aucun poste pour « {_filter} »", help, clear, ("Ajouter ce poste", () => { var n = _filter; ShowAll(); Add(n); })) : Empty.Page("search", $"Aucun poste pour « {_filter} »", help, clear);
        }
        if (_level is "err" or "warn" || (string?)_state.SelectedItem == "Avec alerte")
            return Empty.Page("calm", _level == "warn" ? "Rien à voir" : "Rien d'urgent", "Aucun poste dans ce cas d'après les dernières lectures. Vous pouvez prendre un café.", ("Voir tous les postes", ShowAll));
        return Empty.Page("search", "Aucun poste dans ce cas", "D'après les dernières lectures. Un test de connexion met les états à jour.", ("Voir tous les postes", ShowAll));
    }

    async void LoadDirectory() => await _main.RunAsync("Lecture de l'annuaire", "Get-AdComputers", new[] { "-" }, new { _main.Store.Settings.SearchBase }, false);

    /// <summary>Texte de la recherche, en haut de la fenêtre.</summary>
    public void SetFilter(string q) { q = q.Trim(); if (q == _filter) return; _filter = q; Refresh(); }

    bool Accept(Poste p) => p.Matches(_filter) && (_level.Length == 0 || p.Level == _level) && ((string?)_state.SelectedItem switch { null or "Tous les états" => true, "Avec alerte" => p.AlertCount > 0, "Actifs (vus par l'AD, 90 jours)" => p.DaysSinceLogon <= 90, "Inactifs (plus de 90 jours)" => p.Inactive, "Même adresse IP" => p.SameIp.Length > 0, "Bureau à distance activé" => p.Inventory?.RemoteDesktop?.Enabled == true || p.RdpOpen == true, "AnyDesk présent" => p.AnyDesk != null, var s => p.State == s });

    void Refresh() { _view.Refresh(); Count(); }

    /// <summary>Coche beaucoup de postes en ne recomptant qu'une fois.</summary>
    void Many(Action change) { _counting = true; try { change(); } finally { _counting = false; } Count(); }

    void Count()
    {
        if (_counting) return;
        var all = _main.Store.Postes;
        var n = all.GroupBy(p => p.Level).ToDictionary(g => g.Key, g => g.Count());
        _strip.ColumnDefinitions.Clear(); _strip.Children.Clear(); _levels.Children.Clear();
        foreach (var (level, label, color) in Levels)
        {
            var k = n.GetValueOrDefault(level);
            if (k == 0 && level is "none") continue;
            if (k > 0)
            {
                _strip.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(k, GridUnitType.Star), MinWidth = 8 });
                var seg = new Border { Background = Art.Color(color), CornerRadius = new CornerRadius(5), Margin = new Thickness(0, 0, 3, 0) };
                Grid.SetColumn(seg, _strip.ColumnDefinitions.Count - 1);
                _strip.Children.Add(seg);
            }
            var text = Ui.Row(new System.Windows.Shapes.Ellipse { Width = 10, Height = 10, Fill = Art.Color(color), VerticalAlignment = VerticalAlignment.Center },
                new TextBlock { Text = k.ToString(), FontSize = 18, FontWeight = FontWeights.Bold, Margin = new Thickness(8, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center },
                new TextBlock { Text = label, FontWeight = FontWeights.Normal, FontSize = 14, Foreground = Ui.Soft, VerticalAlignment = VerticalAlignment.Center });
            var b = Ui.Button("", () => { _level = _level == level ? "" : level; Refresh(); }, "Ghost");
            b.Content = text; b.Foreground = (System.Windows.Media.Brush)FindResource("Ink"); b.Padding = new Thickness(10, 3, 12, 4); b.Margin = new Thickness(0, 0, 6, 0);
            b.ToolTip = _level == level ? "Tout afficher" : $"Afficher seulement les postes {label}";
            if (_level == level) { b.Background = Art.Color("#DCEAF9"); b.BorderBrush = Art.Color("#0B66C3"); }
            Ui.Named(b, $"{k} {label}");
            _levels.Children.Add(b);
        }
        var on = all.Count(p => p.Checked);
        _selected.Text = on == 1 ? "1 poste coché" : $"{on} postes cochés";
        _selection.Visibility = on > 0 ? Visibility.Visible : Visibility.Collapsed;
        _general.Visibility = on > 0 ? Visibility.Collapsed : Visibility.Visible;
        _all.IsChecked = _view.Count > 0 && _view.Cast<Poste>().All(p => p.Checked);
        _count.Text = all.Count == 0 ? "Aucun poste : chargez l'annuaire, ou ajoutez un poste de test."
            : (_view.Count < all.Count ? $"{_view.Count} affiché(s) sur {all.Count}. " : "") + "Cochez des postes pour agir dessus, double-cliquez pour ouvrir une fiche.";
    }

    static bool ValidName(string n) => Regex.IsMatch(n, @"^(?!\d+(\.\d+){3}$)[A-Za-z0-9][A-Za-z0-9.\-]{0,253}$");

    public void Add()
    {
        var n = InputDialog.Ask(_main, "Ajouter un poste", "Nom du poste dans le domaine (pas son adresse IP)", "")?.Trim();
        if (!string.IsNullOrEmpty(n)) Add(n);
    }

    void Add(string n)
    {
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
