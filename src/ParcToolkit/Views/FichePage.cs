using System;
using System.Collections.Generic;
using System.Diagnostics;

using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using ParcToolkit.Network;
using ParcToolkit.Services;

namespace ParcToolkit.Views;

/// <summary>Tout ce que l'on sait d'un poste, et les actions sur lui.</summary>
public sealed class FichePage : UserControl
{
    readonly MainWindow _main;
    Poste? _p;
    NetDevice? _d;
    int _tab;
    List<ServiceItem> _services = new();
    List<ProcessItem> _processes = new();
    List<UpdateItem> _updates = new();
    readonly List<(string Name, string Sid)> _users = new();
    int _user;

    public FichePage(MainWindow main)
    {
        _main = main;
        main.PosteChanged += p => { if (p == _p) Build(); };
        main.NetworkChanged += Build;
        main.Data += (pc, kind, j) =>
        {
            if (_p == null || !pc.Equals(_p.Name, StringComparison.OrdinalIgnoreCase)) return;
            if (kind == "services") _services = j.GetProperty("Items").Deserialize<List<ServiceItem>>() ?? new();
            if (kind == "updates") _updates = j.GetProperty("Items").Deserialize<List<UpdateItem>>() ?? new();
            if (kind == "profiles")
            {
                _users.Clear(); _user = 0;
                foreach (var u in j.GetProperty("Profiles").EnumerateArray())
                    _users.Add(($"{u.GetProperty("Name").GetString()} ({(u.GetProperty("Loaded").GetBoolean() ? "session ouverte" : "session fermée")})", u.GetProperty("Sid").GetString() ?? ""));
            }
            if (kind == "processes") _processes = j.GetProperty("Items").Deserialize<List<ProcessItem>>() ?? new();
        };
        Build();
    }

    public void Show(NetDevice d) { _d = d; Build(); }

    public void Show(Poste p) { _d = null; if (_p != p) { _p = p; _tab = 0; _services = new(); _processes = new(); _updates = new(); _users.Clear(); _user = 0; } Build(); }

    void Build()
    {
        if (_d is { } dev) { BuildDevice(dev); return; }
        if (_p is not { } p)
        {
            Content = Ui.Stack(8, Ui.H1("Fiche"), Ui.Body("Cherchez un appareil en haut de la fenêtre, ou double-cliquez sur un poste dans la page Parc."));
            return;
        }
        var one = new[] { p };
        var badges = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        badges.Children.Add(Ui.Badge(p.State, p.State switch { "Prêt" => "ok", "Accès refusé" => "error", "WinRM fermé" or "Ping seulement" => "warn", _ => "neutral" }));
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
        Button? files = null;
        files = Ui.Button("Fichiers ▾", async () => await ShowFilesAsync(p, files!));
        actions.Children.Add(files);
        if (p.AnyDesk?.Id.Length > 0) actions.Children.Add(Ui.Button("AnyDesk", () => _main.OpenAnyDesk(p)));
        if (p.AnyDesk is null or { Portable: true }) actions.Children.Add(Ui.Button("Installer AnyDesk", async () => await _main.InstallAnyDeskAsync(new[] { p })));
        actions.Children.Add(Ui.Button("Gestion de l'ordinateur", () => Launch("mmc.exe", "compmgmt.msc", "/computer=" + p.Name)));

        var top = Ui.Stack(8, Ui.H1(p.Name), badges, actions);
        top.Margin = new Thickness(0, 0, 0, 10);
        var tabs = new TabControl { Background = System.Windows.Media.Brushes.White, BorderBrush = Ui.Line };
        void Tab(string h, Func<UIElement> c) => tabs.Items.Add(new TabItem { Header = h, Padding = new Thickness(12, 6, 12, 6), Content = c() });
        Tab("Résumé", () => Summary(p));
        Tab("Office", () => OfficeTab(p));
        Tab($"Logiciels ({p.Inventory?.Software.Count ?? 0})", () => Software(p));
        Tab("Services", () => Services(p));
        Tab("Processus", () => Processes(p));
        Tab("Mises à jour" + (p.PendingUpdates > 0 ? $" ({p.PendingUpdates})" : ""), () => Updates(p));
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

    static Panel AddCard(Panel wrap, string title, (string, string?)[] rows)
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
        var stack = Ui.Stack(4, Ui.H2(title), g);
        var c = Ui.Card(stack, margin: new Thickness(0, 0, 12, 12));
        c.Width = 340;
        wrap.Children.Add(c);
        return stack;
    }

    void BuildDevice(NetDevice d)
    {
        var badges = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        badges.Children.Add(Ui.Badge(d.Type.Length > 0 ? d.Type : "Type inconnu", "neutral"));
        badges.Children.Add(Ui.Badge("vu le " + d.SeenText, "neutral"));
        if (d.IsNew) badges.Children.Add(Ui.Badge("NOUVEAU", "warn"));
        if (d.PrinterProblem.Length > 0) badges.Children.Add(Ui.Badge(d.PrinterProblem, "warn"));
        if (d.Printer is { Errors.Length: > 0 } bad) badges.Children.Add(Ui.Badge(bad.Errors, "warn"));

        var link = new System.Windows.Documents.Hyperlink(new System.Windows.Documents.Run((d.Web.Length > 0 ? d.Web + "://" : "") + d.Ip));
        link.Click += async (_, _) => await _main.OpenWebAsync(d);
        var web = new TextBlock(link) { FontSize = 15 };
        var actions = new WrapPanel { Children = { Ui.Button("Page d'administration", async () => await _main.OpenWebAsync(d), "Primary") } };
        if (d.Type == "Caméra IP") actions.Children.Add(Ui.Button("Vidéo RTSP", () => { if (!App.Demo) Ui.Open($"rtsp://{d.Ip}:554/"); }));
        if (d.IsPrinter) actions.Children.Add(Ui.Button("Relever encres et compteur", async () => await _main.ReadPrintersAsync(new[] { d })));

        var top = Ui.Stack(8, Ui.H1(d.Label), web, badges, actions);
        top.Margin = new Thickness(0, 0, 0, 10);
        var wrap = new WrapPanel();
        var net = _main.Store.Network;

        if (d.Printer is { } p)
        {
            AddCard(wrap, "Imprimante", new (string, string?)[] { ("Modèle", p.Model), ("N° de série", p.Serial), ("Compteur", d.PagesText.Length > 0 ? d.PagesText + " pages" : "Non communiqué"), ("État", p.Errors.Length > 0 ? p.Errors : "Prête"), ("Relevé le", p.Read.ToString("dd/MM/yyyy HH:mm")) });
            AddCard(wrap, "Encres et toners", p.Inks.Select(s => (s.Color switch { "K" => "Noir", "C" => "Cyan", "M" => "Magenta", "J" => "Jaune", _ => "Encre" }, (string?)$"{s.Text}   {s.Name}")).ToArray());
            if (p.Supplies.Any(s => s.Kind != "encre")) AddCard(wrap, "Autres pièces", p.Supplies.Where(s => s.Kind != "encre").Select(s => (s.Kind == "déchets" ? "Bac, place libre" : "Usure, reste", (string?)$"{s.Text}   {s.Name}")).ToArray());
        }
        AddCard(wrap, "Réseau", new (string, string?)[] { ("Adresse IP", d.Ip), ("Nom", d.Host), ("MAC", d.Mac), ("Fabricant", d.Vendor), ("Ports ouverts", d.Ports), ("Système", d.OsInfo) });
        if (d.Mac.Length > 0 && net.Locate(new[] { d.Mac }) is { } loc)
        {
            var behind = loc.Certain ? string.Join(", ", loc.Port.Macs.Where(m => m != loc.Mac).Take(4).Select(m => m.Host.Length > 0 ? m.Host : m.Mac)) : "";
            AddCard(wrap, loc.Certain ? "Branché sur" : "Vu derrière (port exact inconnu)", new (string, string?)[] { ("Switch", loc.Port.Switch), ("Port", loc.Port.Name), ("Description", loc.Port.Alias), ("VLAN", loc.Port.Vlan), ("PoE", loc.Port.Poe), (d.Type == "Téléphone IP" ? "PC derrière" : "Aussi dessus", behind), ("Relevé le", loc.Port.Read.ToString("dd/MM/yyyy HH:mm")) });
        }

        var place = Ui.Named(new TextBox { Text = d.Place }, "Emplacement");
        place.LostFocus += (_, _) => { if (d.Place == place.Text) return; d.Place = place.Text; _main.Store.SaveNetwork(); };
        var note = Ui.Named(new TextBox { Text = d.Note, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 60 }, "Note");
        note.LostFocus += (_, _) => { if (d.Note == note.Text) return; d.Note = note.Text; _main.Store.SaveNetwork(); };
        var type = Ui.Named(new ComboBox { ItemsSource = Classifier.Types.Skip(1).ToList(), SelectedItem = d.Type.Length > 0 ? d.Type : "Inconnu" }, "Type d'appareil");
        type.SelectionChanged += (_, _) => { d.Type = (string)type.SelectedItem; d.TypeFixed = true; _main.NotifyNetwork(); };
        var mine = Ui.Card(Ui.Stack(6, Ui.H2("Vos informations"), Ui.Small("Emplacement, ou personne qui l'utilise"), place, Ui.Small("Note"), note, Ui.Small("Type, si l'application s'est trompée"), type), margin: new Thickness(0, 0, 12, 12));
        mine.Width = 340;
        wrap.Children.Add(mine);
        if (d.Details.Length > 0) { var det = Ui.Card(Ui.Stack(4, Ui.H2("Détails du scan"), Ui.Small(d.Details)), margin: new Thickness(0, 0, 12, 12)); det.Width = 692; wrap.Children.Add(det); }

        var root = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);
        root.Children.Add(Ui.Scroll(wrap));
        Content = root;
    }

    /// <summary>Dossiers du poste, par le partage administratif. Le menu ne montre que ce qui existe vraiment.</summary>
    async Task ShowFilesAsync(Poste p, Button from)
    {
        if (App.Demo) { _main.AddLog(LogLevel.Info, "Démonstration : ouvrirait les dossiers du poste."); return; }
        from.IsEnabled = false;
        List<(string Title, string Path)?> l = new();
        try
        {
            if (!await AdminShare.ReachableAsync(p.Name)) { _main.AddLog(LogLevel.Attention, "Éteint, ou partage de fichiers fermé (445 et 139).", p.Name); return; }
            var drives = p.Inventory?.Disks.Select(d => d.Letter.TrimEnd(':')).Where(d => d.Length == 1 && char.IsAsciiLetter(d[0])).Select(d => d[0]).ToList() ?? new();
            if (!drives.Contains('C')) drives.Insert(0, 'C');
            await Task.Run(() =>
            {
                var c = AdminShare.Root(p.Name, 'C');
                void Add(string title, string? path) { if (path != null) l.Add((title, path)); }
                if (p.User.Length > 0 && AdminShare.Profile(c, p.User) is { } home)
                {
                    var who = p.User.Split('\\')[^1];
                    Add($"Bureau de {who}", AdminShare.Known(home, "Desktop", "Bureau"));
                    Add($"Documents de {who}", AdminShare.Known(home, "Documents"));
                    Add($"Téléchargements de {who}", AdminShare.Known(home, "Downloads"));
                    Add($"Tout le dossier de {who}", home);
                    l.Add(null);
                }
                Add("Bureau commun à tous", Path.Combine(c, "Users", "Public", "Desktop"));
                Add("Tous les utilisateurs", Path.Combine(c, "Users"));
                l.Add(null);
                foreach (var d in drives) Add($"Disque {d}:", AdminShare.Root(p.Name, d));
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _main.AddLog(LogLevel.Erreur, "Partage C$ : " + ex.Message, p.Name); return; }
        finally { from.IsEnabled = true; }
        var menu = new ContextMenu { PlacementTarget = from, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (var e in l)
        {
            if (e is not { } x) { menu.Items.Add(new Separator()); continue; }
            var item = new MenuItem { Header = new TextBlock { Text = x.Title }, ToolTip = x.Path };
            item.Click += (_, _) => Launch("explorer.exe", x.Path);
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        var send = new MenuItem { Header = "Envoyer des fichiers…" };
        send.Click += async (_, _) => await _main.SendFilesAsync(new[] { p });
        menu.Items.Add(send);
        menu.IsOpen = true;
    }

    UIElement Summary(Poste p)
    {
        var wrap = new WrapPanel { Margin = new Thickness(12) };
        Panel Card(string title, params (string, string?)[] rows) => AddCard(wrap, title, rows);
        var i = p.Inventory;
        Card("Utilisateur et annuaire", ("Session", p.User.Length > 0 ? p.User : "Aucune session connue"), ("Adresse IP", p.Ip), ("OU", p.Ou), ("Description", p.Description), ("Connexion AD", p.LastLogon), ("Domaine", i?.Domain));
        var net = _main.Store.Network;
        if (net.Ports.Count > 0 && net.Locate(_main.Store.MacsOf(p)) is { } loc)
            Card(loc.Certain ? "Branché sur" : "Vu derrière (port exact inconnu)", ("Switch", loc.Port.Switch), ("Port", loc.Port.Name), ("Description", loc.Port.Alias), ("VLAN", loc.Port.Vlan), ("Vitesse", loc.Port.Speed), ("PoE", loc.Port.Poe), ("Aussi dessus", string.Join(", ", loc.Port.Macs.Where(m => m != loc.Mac).Take(4).Select(m => m.Host.Length > 0 ? m.Host : m.Mac))), ("Relevé le", loc.Port.Read.ToString("dd/MM/yyyy HH:mm")));
        else if (net.Ports.Count > 0) Card("Branché sur", ("Switch", _main.Store.MacsOf(p).Count == 0 ? "Inconnu : il faut l'inventaire pour avoir l'adresse MAC." : "MAC non vue au dernier relevé (poste éteint, ou switch non ajouté)."));
        var one = new[] { p };
        var rd = i?.RemoteDesktop;
        var rdp = Card("Bureau à distance", ("Dans Windows", rd == null ? "Inconnu : actualisez la fiche" : !rd.Supported ? "Non disponible (Windows Famille)" : (rd.Enabled ? "Activé" : "Désactivé") + (rd.ByPolicy ? ", imposé par une GPO" : "")),
            ("Depuis ce PC", p.RdpOpen switch { true => "Joignable", false => rd?.Enabled == true ? "Bloqué : pare-feu du poste ou ESET" : "Non joignable", _ => "Non testé" }),
            ("Protection", rd is { Enabled: true } ? rd.Nla ? "Authentification avant connexion" : "Faible : sans authentification préalable (NLA)" : ""), ("Port", rd is { Enabled: true } && rd.Port != 3389 ? rd.Port.ToString() : ""));
        if (rd is { Supported: true, ByPolicy: false } && i?.Server != true)
        {
            var b = Ui.Button(rd.Enabled ? "Désactiver" : "Activer", async () => await _main.SetRemoteDesktopAsync(one, !rd.Enabled));
            b.HorizontalAlignment = HorizontalAlignment.Left; b.Margin = new Thickness(0, 10, 0, 0);
            rdp.Children.Add(b);
        }
        var ad = Card("AnyDesk", p.AnyDesk is { } y
            ? new (string, string?)[] { ("Identifiant", y.Id.Length > 0 ? y.Id : "Pas encore attribué"), ("Alias", y.Alias), ("Version", y.Version), ("Installation", y.Portable ? "Version portable, lancée par l'utilisateur" : "Installé"), ("Service", y.Portable || y.Version.Length == 0 ? "" : y.Running ? "Démarré" : "Arrêté") }
            : new (string, string?)[] { ("État", i == null ? "Pas encore lu" : "Non trouvé") });
        var adb = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        if (p.AnyDesk?.Id.Length > 0) adb.Children.Add(Ui.Button("Se connecter", () => _main.OpenAnyDesk(p), "Primary"));
        adb.Children.Add(Ui.Button("Lire l'identifiant", async () => await _main.ReadAnyDeskAsync(one)));
        adb.Children.Add(Ui.Button(p.AnyDesk is null or { Portable: true } ? "Installer AnyDesk" : "Régler le mot de passe", async () => await _main.InstallAnyDeskAsync(one)));
        ad.Children.Add(adb);
        if (i == null) wrap.Children.Add(Ui.Card(Ui.Stack(8, Ui.H2("Pas encore d'inventaire"), Ui.Body(p.State == "Prêt" || p.State == "Non testé" ? "Cliquez sur « Actualiser » pour le lire." : "Il faut d'abord que le poste réponde par WinRM.")), margin: new Thickness(0, 0, 12, 12)));
        else
        {
            Card("Windows", ("Système", i.Os), ("Version", $"{i.Release} (build {i.Build})"), ("Installé le", i.Installed), ("Démarré le", i.LastBoot), ("Mise à jour", i.LastUpdate), ("En attente", p.PendingUpdates is { } todo ? $"{todo} mise(s) à jour, vu le {p.UpdatesRead}" : ""), ("Office", i.OfficeVersion.Length > 0 ? $"{i.Office} {i.OfficeVersion}" : ""));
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

    UIElement Software(Poste p) => Table(p.Inventory?.Software ?? new(), s => s.Name + " " + s.Publisher, new[] { ("Logiciel", "Name", 2.0), ("Version", "Version", 1.0), ("Éditeur", "Publisher", 1.2) },
        bar: sel => new UIElement[] { Ui.Button("Désinstaller", async () => { if (sel() is { } s) await _main.UninstallAsync(s.Name, s.Version, new[] { p.Name }); else MessageBox.Show(_main, "Choisissez un logiciel dans la liste.", "Parc Toolkit"); }), Ui.Button("Installer…", async () => await _main.DeployAsync(new[] { p })) });

    public void ShowTab(int i) { _tab = i; Build(); }

    UIElement OfficeTab(Poste p)
    {
        var who = Ui.Named(new ComboBox { Width = 330, Margin = new Thickness(0, 0, 8, 0) }, "Utilisateur visé");
        who.Items.Add("Utilisateur connecté" + (p.User.Length > 0 ? $" ({p.User})" : ""));
        foreach (var u in _users) who.Items.Add(u.Name);
        who.SelectedIndex = Math.Min(_user, who.Items.Count - 1);
        who.SelectionChanged += (_, _) => _user = who.SelectedIndex;
        var root = new StackPanel { Margin = new Thickness(14) };
        root.Children.Add(new WrapPanel { Children = { Ui.Label("Utilisateur"), who, Ui.Button("Lire les utilisateurs du poste", async () => await _main.RunAsync("Utilisateurs", "Get-ProfilesJson", new[] { p.Name }, new { Sid = "", Args = new { } }, false)) } });
        var note = Ui.Small("Les corrections sont sauvegardées sur le poste avant d'être appliquées. Ce qui doit s'ouvrir à l'écran de l'utilisateur, comme Outlook en mode sans échec, se fait avec AnyDesk.");
        note.Margin = new Thickness(0, 8, 0, 4);
        root.Children.Add(note);
        foreach (var g in Catalog.Office.GroupBy(a => a.Group))
        {
            var h = Ui.H2(g.Key.Replace("Office : ", "") is var t ? char.ToUpper(t[0]) + t[1..] : "");
            h.Margin = new Thickness(0, 12, 0, 6);
            root.Children.Add(h);
            var wrap = new WrapPanel();
            foreach (var a in g)
            {
                var b = Ui.Button(a.Title, async () =>
                {
                    var i = who.SelectedIndex;
                    await _main.RunActionAsync(a, new[] { p }, i <= 0 ? "connecte" : _users[i - 1].Sid, i <= 0 ? (p.User.Length > 0 ? p.User + ", connecté au dernier relevé" : "l'utilisateur connecté") : _users[i - 1].Name);
                }, a.Danger ? "Danger" : null);
                b.Margin = new Thickness(0, 0, 8, 8);
                b.ToolTip = a.Description;
                wrap.Children.Add(b);
            }
            root.Children.Add(wrap);
        }
        return Ui.Scroll(root);
    }

    UIElement Updates(Poste p) => Table(_updates, u => u.Title + " " + u.Kb, new[] { ("Mise à jour", "Title", 3.0), ("KB", "Kb", 0.8), ("Importance", "Severity", 0.7), ("Catégorie", "Category", 1.0), ("Taille max (Mo)", "SizeMB", 0.7) },
        bar: sel =>
        {
            async Task Install(string[] ids, string what)
            {
                if (ConfirmDialog.Ask(_main, "Installer " + what, "Téléchargement puis installation. Cela peut dépasser une heure et ralentir le poste. Pas de redémarrage automatique.", new() { p.Name }, false) == null) return;
                if (await _main.RunAsync("Installer " + what, "Install-WindowsUpdates", new[] { p.Name }, new { Ids = ids }, true)) await Search();
            }
            Task<bool> Search() => _main.RunAsync("Recherche des mises à jour", "Get-WindowsUpdates", new[] { p.Name }, new { }, false);
            return new UIElement[] {
                Ui.Button("Chercher", async () => await Search(), "Primary"),
                Ui.Button("Installer la ligne choisie", async () => { if (sel() is { } u) await Install(new[] { u.Id }, u.Kb.Length > 0 ? u.Kb : "la mise à jour choisie"); else MessageBox.Show(_main, "Choisissez une mise à jour dans la liste.", "Parc Toolkit"); }),
                Ui.Button("Tout installer", async () => await Install(Array.Empty<string>(), "toutes les mises à jour")),
                Ui.Label(p.PendingUpdates == null ? "Jamais cherché" : $"{p.PendingUpdates} en attente au {p.UpdatesRead}") };
        });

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
