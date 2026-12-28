using System;
using System.Collections.Generic;
using System.Diagnostics;

using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using ParcToolkit.Services;

namespace ParcToolkit.Views;

/// <summary>Tout ce que l'on sait d'un poste, et les actions sur lui.</summary>
public sealed class FichePage : UserControl
{
    readonly MainWindow _main;
    Poste? _p;
    int _tab;
    List<ServiceItem> _services = new();
    List<ProcessItem> _processes = new();

    public FichePage(MainWindow main)
    {
        _main = main;
        main.PosteChanged += p => { if (p == _p) Build(); };
        main.NetworkChanged += Build;
        main.Data += (pc, kind, j) =>
        {
            if (_p == null || !pc.Equals(_p.Name, StringComparison.OrdinalIgnoreCase)) return;
            if (kind == "services") _services = j.GetProperty("Items").Deserialize<List<ServiceItem>>() ?? new();
            if (kind == "processes") _processes = j.GetProperty("Items").Deserialize<List<ProcessItem>>() ?? new();
        };
        Build();
    }

    public void Show(Poste p) { if (_p != p) { _p = p; _tab = 0; _services = new(); _processes = new(); } Build(); }

    void Build()
    {
        if (_p is not { } p)
        {
            Content = Ui.Stack(8, Ui.H1("Fiche"), Ui.Body("Cherchez un appareil en haut de la fenêtre, ou double-cliquez sur un poste dans la page Parc."));
            return;
        }
        var one = new[] { p };
        var badges = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        badges.Children.Add(Ui.Badge(p.State, p.State switch { "Prêt" => "ok", "Accès refusé" => "error", "WinRM fermé" => "warn", _ => "neutral" }));
        if (p.Tested.Length > 0) badges.Children.Add(Ui.Badge("testé le " + p.Tested, "neutral"));
        if (p.Inventory != null) foreach (var a in p.Inventory.Alerts()) badges.Children.Add(Ui.Badge(a.Text, a.Kind));
        foreach (FrameworkElement b in badges.Children) b.Margin = new Thickness(0, 0, 6, 6);

        var menu = new ContextMenu();
        foreach (var g in Catalog.All.GroupBy(a => a.Group))
        {
            if (menu.Items.Count > 0) menu.Items.Add(new Separator());
            foreach (var a in g)
            {
                var item = new MenuItem { Header = a.Title, ToolTip = a.Description };
                item.Click += async (_, _) => await _main.RunActionAsync(a, one);
                menu.Items.Add(item);
            }
        }
        Button? more = null;
        more = Ui.Button("Maintenance ▾", () => { menu.PlacementTarget = more; menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom; menu.IsOpen = true; });
        var actions = new WrapPanel { Children = {
            Ui.Button("Actualiser", async () => await _main.InventoryAsync(one), "Primary"),
            Ui.Button("Tester", async () => await _main.TestAsync(one)), more } };
        if (p.State == "WinRM fermé") actions.Children.Add(Ui.Button("Activer WinRM", async () => await _main.WinRmAsync(one, true)));
        actions.Children.Add(Ui.Button("Bureau à distance", () => Launch("mstsc.exe", "/v:" + p.Name)));
        actions.Children.Add(Ui.Button("Ouvrir C$", () => Launch("explorer.exe", $@"\\{p.Name}\c$")));
        actions.Children.Add(Ui.Button("Gestion de l'ordinateur", () => Launch("mmc.exe", "compmgmt.msc", "/computer=" + p.Name)));

        var top = Ui.Stack(8, Ui.H1(p.Name), badges, actions);
        top.Margin = new Thickness(0, 0, 0, 10);
        var tabs = new TabControl { Background = System.Windows.Media.Brushes.White, BorderBrush = Ui.Line };
        void Tab(string h, Func<UIElement> c) => tabs.Items.Add(new TabItem { Header = h, Padding = new Thickness(12, 6, 12, 6), Content = c() });
        Tab("Résumé", () => Summary(p));
        Tab($"Logiciels ({p.Inventory?.Software.Count ?? 0})", () => Software(p));
        Tab("Services", () => Services(p));
        Tab("Processus", () => Processes(p));
        Tab("Historique", () => History(p));
        tabs.SelectedIndex = _tab;
        tabs.SelectionChanged += (_, e) => { if (e.OriginalSource == tabs) _tab = tabs.SelectedIndex; };

        var root = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);
        root.Children.Add(tabs);
        Content = root;
    }

    void Launch(string exe, params string[] args)
    {
        if (App.Demo) return;
        try
        {
            var psi = new ProcessStartInfo(exe) { UseShellExecute = false };
            foreach (var a in args) psi.ArgumentList.Add(a);
            Process.Start(psi);
        }
        catch (Exception ex) { _main.AddLog(LogLevel.Erreur, ex.Message); }
    }

    UIElement Summary(Poste p)
    {
        var wrap = new WrapPanel { Margin = new Thickness(12) };
        void Card(string title, params (string, string?)[] rows)
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(104) });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            foreach (var (k, v) in rows.Where(r => !string.IsNullOrWhiteSpace(r.Item2)))
            {
                g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var a = Ui.Small(k); a.Margin = new Thickness(0, 3, 8, 3);
                // Champ en lecture seule : la valeur se sélectionne et se copie.
                var b = new TextBox { Text = v, IsReadOnly = true, BorderThickness = new Thickness(0), Padding = new Thickness(0), Background = null, FontSize = 13.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 2) };
                System.Windows.Automation.AutomationProperties.SetName(b, k);
                Grid.SetRow(a, g.RowDefinitions.Count - 1); Grid.SetRow(b, g.RowDefinitions.Count - 1); Grid.SetColumn(b, 1);
                g.Children.Add(a); g.Children.Add(b);
            }
            var c = Ui.Card(Ui.Stack(4, Ui.H2(title), g), margin: new Thickness(0, 0, 12, 12));
            c.Width = 340;
            wrap.Children.Add(c);
        }
        var i = p.Inventory;
        Card("Utilisateur et annuaire", ("Session", p.User.Length > 0 ? p.User : "Aucune session connue"), ("Adresse IP", p.Ip), ("OU", p.Ou), ("Description", p.Description), ("Connexion AD", p.LastLogon), ("Domaine", i?.Domain));
        var net = _main.Store.Network;
        if (net.Ports.Count > 0 && net.Locate(_main.Store.MacsOf(p)) is { } loc)
            Card(loc.Certain ? "Branché sur" : "Vu derrière (port exact inconnu)", ("Switch", loc.Port.Switch), ("Port", loc.Port.Name), ("Description", loc.Port.Alias), ("VLAN", loc.Port.Vlan), ("Vitesse", loc.Port.Speed), ("PoE", loc.Port.Poe), ("Aussi dessus", string.Join(", ", loc.Port.Macs.Where(m => m != loc.Mac).Take(4).Select(m => m.Host.Length > 0 ? m.Host : m.Mac))), ("Relevé le", loc.Port.Read.ToString("dd/MM/yyyy HH:mm")));
        else if (net.Ports.Count > 0) Card("Branché sur", ("Switch", _main.Store.MacsOf(p).Count == 0 ? "Inconnu : il faut l'inventaire pour avoir l'adresse MAC." : "MAC non vue au dernier relevé (poste éteint, ou switch non ajouté)."));
        if (i == null) wrap.Children.Add(Ui.Card(Ui.Stack(8, Ui.H2("Pas encore d'inventaire"), Ui.Body(p.State == "Prêt" || p.State == "Non testé" ? "Cliquez sur « Actualiser » pour le lire." : "Il faut d'abord que le poste réponde par WinRM.")), margin: new Thickness(0, 0, 12, 12)));
        else
        {
            Card("Windows", ("Système", i.Os), ("Version", $"{i.Release} (build {i.Build})"), ("Installé le", i.Installed), ("Démarré le", i.LastBoot), ("Mise à jour", i.LastUpdate), ("Office", i.OfficeVersion.Length > 0 ? $"{i.Office} {i.OfficeVersion}" : ""));
            Card("Matériel", ("Modèle", $"{i.Manufacturer} {i.Model}"), ("N° de série", i.Serial), ("BIOS", i.Bios), ("Processeur", i.Cpu), ("Mémoire", $"{i.RamGB:0.#} Go"), ("Type", i.Server ? "Serveur" : i.Laptop ? "Portable" : "Fixe"));
            Card("Disques", i.Disks.Select(d => (d.Letter, (string?)$"{d.FreeGB:0.#} Go libres sur {d.SizeGB:0.#} Go")).Concat(i.PhysicalDisks.Select(d => (d.Media.Length > 0 ? d.Media : "Disque", (string?)$"{d.Name} : {(d.Health == "Healthy" ? "sain" : d.Health)}"))).ToArray());
            foreach (var n in i.Networks) Card("Réseau", ("Carte", n.Name), ("MAC", n.Mac), ("IP", n.Ip), ("Passerelle", n.Gateway), ("DHCP", n.Dhcp ? "Oui" : "Non, adresse fixe"));
            Card("Sécurité", i.Antivirus.Select(a => ("Antivirus", (string?)$"{a.Name} : {(a.Active ? a.UpToDate ? "actif, à jour" : "actif, signatures anciennes" : "inactif")}")).Append(("BitLocker", i.BitLocker)).ToArray());
        }
        var note = new TextBox { Text = p.Note, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 80 };
        System.Windows.Automation.AutomationProperties.SetName(note, "Note");
        note.LostFocus += (_, _) => { if (p.Note == note.Text) return; p.Note = note.Text; _main.Store.SaveParc(); };
        var nc = Ui.Card(Ui.Stack(4, Ui.H2("Note"), note), margin: new Thickness(0, 0, 12, 12));
        nc.Width = 340;
        wrap.Children.Add(nc);
        return Ui.Scroll(wrap);
    }

    static UIElement Table<T>(IReadOnlyList<T> items, Func<T, string> text, (string Header, string Path, double Width)[] cols, Func<Func<T?>, UIElement[]>? bar = null)
    {
        var view = new ListCollectionView(items.ToList());
        var grid = new DataGrid { ItemsSource = view, SelectionMode = DataGridSelectionMode.Single, BorderThickness = new Thickness(0) };
        foreach (var c in cols) grid.Columns.Add(new DataGridTextColumn { Header = c.Header, Binding = new Binding(c.Path) { Mode = BindingMode.OneWay }, Width = new DataGridLength(c.Width, DataGridLengthUnitType.Star) });
        var filter = new TextBox { Width = 220, Margin = new Thickness(0, 0, 8, 0) };
        System.Windows.Automation.AutomationProperties.SetName(filter, "Filtrer la liste");
        view.Filter = o => filter.Text.Trim().Length == 0 || text((T)o).Contains(filter.Text.Trim(), StringComparison.OrdinalIgnoreCase);
        filter.TextChanged += (_, _) => view.Refresh();
        var top = new WrapPanel { Margin = new Thickness(12) };
        top.Children.Add(new TextBlock { Text = "Filtrer", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        top.Children.Add(filter);
        if (bar != null) foreach (var b in bar(() => grid.SelectedItem is T t ? t : default)) top.Children.Add(b);
        var d = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        d.Children.Add(top);
        d.Children.Add(grid);
        return d;
    }

    UIElement Software(Poste p) => Table(p.Inventory?.Software ?? new(), s => s.Name + " " + s.Publisher, new[] { ("Logiciel", "Name", 2.0), ("Version", "Version", 1.0), ("Éditeur", "Publisher", 1.2) });

    UIElement History(Poste p) => Table(_main.Store.Journal.Where(j => j.Computer.Equals(p.Name, StringComparison.OrdinalIgnoreCase)).ToList(), j => j.Action + " " + j.Details,
        new[] { ("Date", "TimeText", 0.8), ("Action", "Action", 1.1), ("Résultat", "Status", 0.6), ("Détail", "Details", 2.2), ("Technicien", "Technician", 0.8) });

    UIElement Services(Poste p) => Table(_services, s => s.Name + " " + s.Title, new[] { ("Service", "Title", 2.0), ("Nom", "Name", 1.1), ("État", "State", 0.6), ("Démarrage", "Start", 0.7), ("Compte", "Account", 1.0) },
        bar: sel =>
        {
            async Task Do(string verb, string label)
            {
                if (sel() is not { } s) { MessageBox.Show(_main, "Choisissez un service dans la liste.", "Parc Toolkit"); return; }
                if (ConfirmDialog.Ask(_main, $"{label} « {s.Title} »", verb == "Start" ? "Le service sera démarré." : "Les services qui dépendent de lui seront aussi arrêtés." + (s.Name.Equals("WinRM", StringComparison.OrdinalIgnoreCase) ? "\nATTENTION : ce service est celui qui vous relie au poste." : ""), new() { p.Name }, verb == "Stop") == null) return;
                await _main.RunAsync($"{label} le service {s.Name}", "Set-ServiceState", new[] { p.Name }, new { s.Name, Verb = verb }, true);
                await _main.RunAsync("Services", "Get-ServiceList", new[] { p.Name }, new { }, false);
            }
            return new UIElement[] {
                Ui.Button("Lire les services", async () => await _main.RunAsync("Services", "Get-ServiceList", new[] { p.Name }, new { }, false), "Primary"),
                Ui.Button("Redémarrer", async () => await Do("Restart", "Redémarrer")), Ui.Button("Démarrer", async () => await Do("Start", "Démarrer")), Ui.Button("Arrêter", async () => await Do("Stop", "Arrêter")) };
        });

    UIElement Processes(Poste p) => Table(_processes, x => x.Name, new[] { ("Processus", "Name", 2.0), ("PID", "Id", 0.6), ("Mémoire (Mo)", "MemoryMB", 0.8), ("Processeur (s)", "CpuSec", 0.8) },
        bar: sel => new UIElement[] {
            Ui.Button("Lire les processus", async () => await _main.RunAsync("Processus", "Get-ProcessList", new[] { p.Name }, new { }, false), "Primary"),
            Ui.Button("Arrêter le processus", async () =>
            {
                if (sel() is not { } x) { MessageBox.Show(_main, "Choisissez un processus dans la liste.", "Parc Toolkit"); return; }
                if (ConfirmDialog.Ask(_main, $"Arrêter {x.Name} ({x.Id})", "Arrêt immédiat : ce qui n'est pas enregistré dans ce programme est perdu. Arrêter un processus système peut faire planter le poste.", new() { p.Name }, true) == null) return;
                await _main.RunAsync($"Arrêter le processus {x.Name}", "Stop-OneProcess", new[] { p.Name }, new { x.Id, x.Name }, true);
                await _main.RunAsync("Processus", "Get-ProcessList", new[] { p.Name }, new { }, false);
            }) });
}
