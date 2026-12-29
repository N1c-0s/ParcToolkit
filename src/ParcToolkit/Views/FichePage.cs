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

    /// <summary>Gardée d'une reconstruction à l'autre : la fiche se redessine à chaque lecture.</summary>
    readonly ActivityStrip _activity = new();

    public void Show(NetDevice d) { _d = d; Build(); }

    public void Show(Poste p) { _d = null; if (_p != p) { _p = p; _tab = 0; _services = new(); _processes = new(); _updates = new(); _users.Clear(); _user = 0; } Build(); }

    void Build()
    {
        (_activity.Parent as Panel)?.Children.Remove(_activity);
        _activity.Follow(_d == null ? _p : null);
        if (_d is { } dev) { BuildDevice(dev); return; }
        if (_p is not { } p)
        {
            Content = Ui.Stack(10, Ui.H1("Fiche"), Ui.Body("Cherchez un appareil en haut de la fenêtre, ou double-cliquez sur un poste dans la page Parc."));
            return;
        }
        var one = new[] { p };
        var (stateKind, stateText) = p.State switch { "Prêt" => ("ok", "En ligne"), "WinRM fermé" => ("ok", "En ligne, par PsExec"), "Hors ligne" => ("neutral", "Éteint"), "Accès refusé" => ("warn", p.State), var x => ("neutral", x) };
        var name = Ui.H1(p.Name); name.Margin = new Thickness(0, 0, 14, 0); name.VerticalAlignment = VerticalAlignment.Center;
        var state = Ui.Badge(stateText, stateKind); state.VerticalAlignment = VerticalAlignment.Center;
        if (p.Tested.Length > 0) state.ToolTip = "Testé le " + Dates.Fr(p.Tested);
        var i = p.Inventory;
        var facts = string.Join(", ", new[] { i == null ? "" : $"{i.Manufacturer} {i.Model}".Trim(), i?.Serial.Length > 0 ? "n° de série " + i.Serial : "" }.Where(x => x.Length > 0));
        var os = new Border { Background = p.OsColor, CornerRadius = new CornerRadius(6), Padding = new Thickness(9, 2, 9, 3), Margin = new Thickness(0, 0, 10, 0), Child = new TextBlock { Text = p.OsText.Length > 0 ? p.OsText : "Système inconnu", Foreground = System.Windows.Media.Brushes.White, FontSize = 12.5, FontWeight = FontWeights.Bold } };
        var who = new TextBlock { FontSize = 14.5, TextWrapping = TextWrapping.Wrap, Foreground = Ui.Soft };
        if (p.User.Length > 0) { who.Inlines.Add("Utilisé par "); who.Inlines.Add(new System.Windows.Documents.Run(p.UserShort) { FontWeight = FontWeights.SemiBold }); if (p.Ou.Length > 0) who.Inlines.Add(", " + p.Ou); }
        else who.Text = "Aucune session connue" + (p.Ou.Length > 0 ? ", " + p.Ou : "");
        var identity = Ui.Stack(7, new WrapPanel { Children = { name, state } }, new WrapPanel { Children = { os, new TextBlock { Text = facts, FontSize = 14.5, VerticalAlignment = VerticalAlignment.Center } } }, who);
        identity.VerticalAlignment = VerticalAlignment.Center;

        var anydesk = p.AnyDesk?.Id.Length > 0;
        var take = Ui.Button("Prendre la main", () => { if (anydesk) _main.OpenAnyDesk(p); else Launch("mstsc.exe", "/v:" + p.Name); }, "Primary");
        take.ToolTip = anydesk ? $"AnyDesk {p.AnyDesk!.Id}" : "Bureau à distance : AnyDesk n'est pas connu sur ce poste";
        Button? files = null;
        files = Ui.Button("Fichiers  ▾", async () => await ShowFilesAsync(p, files!));
        var actions = new WrapPanel { VerticalAlignment = VerticalAlignment.Center, Children = {
            take, Ui.Button("Actualiser", async () => await _main.InventoryAsync(one)), files,
            Ui.MenuButton("Maintenance", m =>
            {
                foreach (var g in Catalog.All.GroupBy(a => a.Group))
                {
                    if (m.Items.Count > 0) m.Items.Add(new Separator());
                    foreach (var a in g) m.Item(a.Title, async () => await _main.RunActionAsync(a, one), a.Description);
                }
            }),
            Ui.MenuButton("Plus", m =>
            {
                m.Item("Réveiller (allumer par le réseau)", async () => await _main.WakeAsync(one));
                if (p.User.Length > 0) m.Item("Voir l'utilisateur " + p.UserShort, () => _main.OpenUser(p.UserShort));
                m.Items.Add(new Separator());
                m.Item("Tester la connexion", async () => await _main.TestAsync(one));
                m.Item("Bureau à distance", () => Launch("mstsc.exe", "/v:" + p.Name));
                m.Item("Gestion de l'ordinateur", () => Launch("mmc.exe", "compmgmt.msc", "/computer=" + p.Name));
                m.Items.Add(new Separator());
                m.Item(p.AnyDesk is null or { Portable: true } ? "Installer AnyDesk…" : "Régler le mot de passe AnyDesk…", async () => await _main.InstallAnyDeskAsync(one));
                m.Item("Installer un logiciel…", async () => await _main.DeployAsync(one));
                if (p.State != "Prêt") { m.Items.Add(new Separator()); m.Item("Activer WinRM (PsExec)", async () => await _main.WinRmAsync(one, true)); }
            }) } };
        foreach (FrameworkElement b in actions.Children) b.Margin = new Thickness(0, 4, 8, 4);

        var head = new DockPanel();
        var pic = new Border { Width = 134, Height = 96, CornerRadius = new CornerRadius(12), Background = Art.Color("#E1EEFB"), Margin = new Thickness(0, 0, 22, 0), Child = Art.Picture(Art.Big(p), 112, 80) };
        DockPanel.SetDock(pic, Dock.Left); DockPanel.SetDock(actions, Dock.Right);
        head.Children.Add(pic); head.Children.Add(actions); head.Children.Add(identity);
        actions.MaxWidth = 570;
        var card = new Border { Background = System.Windows.Media.Brushes.White, CornerRadius = new CornerRadius(12, 12, 0, 0), Padding = new Thickness(20, 16, 14, 12), Child = head };

        var tabs = new TabControl { Style = (Style)Application.Current.FindResource("FicheTabs") };
        void Tab(string h, Func<UIElement> c, bool white = true) => tabs.Items.Add(new TabItem { Header = h, Content = white ? Ui.Card(c(), new Thickness(4)) : c() });
        Tab("Résumé", () => Summary(p), false);
        Tab("Office", () => OfficeTab(p));
        Tab($"Logiciels ({i?.Software.Count ?? 0})", () => Software(p));
        Tab("Services", () => Services(p));
        Tab("Processus", () => Processes(p));
        Tab("Mises à jour" + (p.PendingUpdates > 0 ? $" ({p.PendingUpdates})" : ""), () => Updates(p));
        Tab("Historique", () => History(p));
        tabs.SelectedIndex = _tab;
        tabs.SelectionChanged += (_, e) => { if (e.OriginalSource == tabs) _tab = tabs.SelectedIndex; };
        Content = Layout("Parc", new StackPanel { Children = { card, _activity } }, tabs);
    }

    /// <summary>Lien de retour à la hauteur de la recherche, puis la carte d'identité et le contenu.</summary>
    UIElement Layout(string back, UIElement head, UIElement body)
    {
        var link = Ui.Button("‹  " + back, () => _main.ShowPage(back), "Ghost");
        link.HorizontalAlignment = HorizontalAlignment.Left; link.Margin = new Thickness(-6, 0, 0, 12);
        var root = new DockPanel();
        DockPanel.SetDock(link, Dock.Top); DockPanel.SetDock(head, Dock.Top);
        root.Children.Add(link); root.Children.Add(head); root.Children.Add(body);
        return root;
    }

    void Launch(string exe, params string[] args) => _main.Launch(exe, args);

    internal static Panel AddCard(Panel wrap, string title, (string, string?)[] rows)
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

        var top = Ui.Card(Ui.Stack(8, Ui.H1(d.Label), web, badges, actions), new Thickness(20, 16, 20, 16), new Thickness(0, 0, 0, 12));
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

        Content = Layout(d.IsPrinter ? "Imprimantes" : d.Type switch { "Téléphone IP" or "IPBX / Serveur SIP" => "Téléphones IP", "Caméra IP" => "Caméras", "Borne Wi-Fi" => "Bornes Wi-Fi", _ => "Scanner" }, top, Ui.Scroll(wrap));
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

    static readonly Dictionary<string, (string Bg, string Dot)> Tones = new() { ["error"] = ("#FDF1EF", "#C8372D"), ["warn"] = ("#FFF9EC", "#E39A1F") };

    UIElement Todo(Poste p)
    {
        var l = new List<(string Kind, string Title, string Detail, string Button, string Style, Action? Do)>();
        ActionDef Def(string engine) => Catalog.All.First(a => a.Engine == engine && (a.Engine != "Clear-TempFiles" || a.Confirm != null));
        var one = new[] { p };
        if (p.State == "Hors ligne") l.Add(("warn", "Poste éteint", _main.Store.MacsOf(p).Count > 0 ? "Il ne répondait pas au dernier test." : "Il ne répondait pas au dernier test. Son adresse MAC est inconnue : pas de réveil possible.", _main.Store.MacsOf(p).Count > 0 ? "Réveiller" : "", "Primary", _main.Store.MacsOf(p).Count > 0 ? async () => await _main.WakeAsync(one) : null));
        if (p.State == "Accès refusé") l.Add(("warn", "Accès refusé", "Le poste répond, mais refuse votre compte : il doit être administrateur de ce poste.", "", "", null));
        if (p.State == "Ping seulement") l.Add(("warn", "Poste injoignable par l'application", "Il répond au ping, mais un pare-feu bloque le reste, ou le DNS désigne un autre appareil.", "", "", null));
        if (p.SameIp.Length > 0) l.Add(("warn", "DNS à vérifier", $"Même adresse que {p.SameIp} : un des deux enregistrements est périmé.", "", "", null));
        foreach (var a in (p.Inventory?.Alerts() ?? new()).Concat((p.Server?.Alerts() ?? new()).Where(a => a.Code.Length == 0 && p.Inventory == null)))
        {
            // Un seul conseil de redémarrage, même s'il y a deux raisons.
            if (a.Code == "uptime" && p.Inventory!.RebootPending) continue;
            (string, string, Action?) offer = a.Code switch
            {
                "disk" => ("Nettoyer", "Primary", async () => await _main.RunActionAsync(Def("Clear-TempFiles"), one)),
                "reboot" or "uptime" => ("Redémarrer", "Caution", async () => await _main.RunActionAsync(Def("Restart-Poste"), one)),
                "update" => ("Chercher", "", async () => { _tab = 5; await _main.RunAsync("Recherche des mises à jour", "Get-WindowsUpdates", new[] { p.Name }, new { }, false); }),
                _ => ("", "", null),
            };
            var (button, style, act) = offer;
            l.Add((a.Kind, a.Text, a.Detail, button, style, act));
        }
        if (p.PendingUpdates > 0) l.Add(("warn", $"{p.PendingUpdates} mise(s) à jour Windows", $"Recherche du {Dates.Fr(p.UpdatesRead)}.", "Voir", "", () => { _tab = 5; Build(); }));

        var root = new StackPanel();
        var h = Ui.H2(l.Count > 0 ? $"À faire ({l.Count})" : "À faire"); h.FontSize = 18; h.Margin = new Thickness(0, 0, 0, 10);
        root.Children.Add(h);
        if (p.Inventory == null && p.Server == null) root.Children.Add(Ui.Body(p.State is "Prêt" or "WinRM fermé" or "Non testé" ? "Pas encore d'inventaire : cliquez sur « Actualiser » pour lire ce poste." : "Pas d'inventaire. Il faut d'abord que le poste soit allumé et joignable."));
        else if (l.Count == 0) root.Children.Add(Ui.Row(Art.Picture(Art.Done, 52, 52), new TextBlock { Text = "Rien à faire sur ce poste.", FontSize = 15.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 0) }));
        foreach (var (kind, title, detail, button, style, act) in l)
        {
            var row = new DockPanel();
            var dot = new System.Windows.Shapes.Ellipse { Width = 12, Height = 12, Fill = Art.Color(Tones[kind].Dot), Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center };
            row.Children.Add(dot);
            if (act != null)
            {
                var b = Ui.Button(button, act, style.Length > 0 ? style : null);
                b.Margin = new Thickness(14, 0, 0, 0); b.VerticalAlignment = VerticalAlignment.Center;
                DockPanel.SetDock(b, Dock.Right);
                row.Children.Add(b);
            }
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { new TextBlock { Text = title, FontSize = 15.5, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap } } };
            if (detail.Length > 0) text.Children.Add(Ui.Small(detail));
            row.Children.Add(text);
            root.Children.Add(new Border { Background = Art.Color(Tones[kind].Bg), CornerRadius = new CornerRadius(10), Padding = new Thickness(14, 11, 12, 11), Margin = new Thickness(0, 0, 0, 9), Child = row });
        }
        return Ui.Card(root, new Thickness(20, 18, 20, 12));
    }

    static UIElement Health(Poste p)
    {
        var i = p.Inventory;
        var g = new StackPanel();
        var h = Ui.H2("État"); h.FontSize = 18; h.Margin = new Thickness(0, 0, 0, 12);
        g.Children.Add(h);
        void Line(System.Windows.Media.ImageSource pic, string title, string text) => g.Children.Add(new DockPanel { Margin = new Thickness(0, 0, 0, 13), Children = { Art.Picture(pic, 64, 64), new StackPanel { Margin = new Thickness(15, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Children = { new TextBlock { Text = title, FontSize = 15, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap }, Ui.Small(text) } } } });
        var c = (i?.Disks.Count > 0 ? i.Disks : p.Server?.Disks)?.FirstOrDefault(d => d.Letter == "C:");
        if (c is { SizeGB: > 0 }) Line(Art.Ring(p.DiskUsed, p.DiskLow ? "#C8372D" : "#2B8A5B"), "Disque C:", $"{c.FreeGB:0.#} Go libres sur {c.SizeGB:0}");
        if (i is { RamGB: > 0, RamFreeGB: { } free }) { var used = Math.Max(0, i.RamGB - free); Line(Art.Ring(100 * used / i.RamGB, used / i.RamGB > 0.9 ? "#E39A1F" : "#0B66C3"), "Mémoire", $"{used:0.#} Go utilisés sur {i.RamGB:0.#}, à l'inventaire"); }
        if (i is { Server: false })
        {
            var av = i.Antivirus.FirstOrDefault(a => a.Active) ?? i.Antivirus.FirstOrDefault();
            if (av == null) Line(Art.ShieldUnknown, "Antivirus", "Non lu");
            else Line(av is { Active: true, UpToDate: true } ? Art.Shield : Art.ShieldBad, "Antivirus", $"{av.Name} : {(av.Active ? av.UpToDate ? "actif et à jour" : "signatures anciennes" : "inactif")}");
        }
        if (DateTime.TryParse(i?.LastBoot ?? p.Server?.LastBoot, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var boot))
        {
            var days = Math.Max(0, (int)(DateTime.Now - boot).TotalDays);
            Line(days > 30 ? Art.ClockLate : Art.Clock, days == 0 ? "Démarré aujourd'hui" : days == 1 ? "1 jour" : $"{days} jours", days == 0 ? boot.ToString("HH:mm") : "sans redémarrer, d'après la dernière lecture");
        }
        if (g.Children.Count == 1) g.Children.Add(Ui.Small("Aucune mesure : il faut un inventaire."));
        return Ui.Card(g, new Thickness(20, 18, 16, 6));
    }

    /// <summary>Chemin réseau dessiné : poste, téléphone éventuel, switch.</summary>
    UIElement Plug(Poste p)
    {
        var net = _main.Store.Network;
        var loc = net.Ports.Count > 0 ? net.Locate(_main.Store.MacsOf(p)) : null;
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 30, 0), MinWidth = 230 };
        var h = Ui.H2("Où il est branché"); h.FontSize = 18; text.Children.Add(h);
        var row = new DockPanel();
        DockPanel.SetDock(text, Dock.Left);
        row.Children.Add(text);
        if (loc == null)
        {
            text.Children.Add(Ui.Small(net.Ports.Count == 0 ? "Inconnu : aucun relevé de switch. Voir la page Switchs." : _main.Store.MacsOf(p).Count == 0 ? "Inconnu : il faut l'inventaire pour avoir l'adresse MAC." : "Adresse MAC non vue au dernier relevé : poste éteint, ou switch non ajouté."));
            return Ui.Card(row, new Thickness(20, 16, 20, 16));
        }
        text.Children.Add(Ui.Small(string.Join(", ", new[] { "Port " + loc.Port.Name, loc.Port.Alias, loc.Port.Vlan.Length > 0 ? "VLAN " + loc.Port.Vlan : "", loc.Port.Speed }.Where(x => x.Length > 0))));
        text.Children.Add(Ui.Small((loc.Certain ? "" : "Port exact inconnu : vu derrière ce port. ") + $"Relevé du {loc.Port.Read:dd/MM/yyyy HH:mm}"));
        var phone = loc.Certain ? loc.Port.Macs.Where(m => m.Mac != loc.Mac.Mac).Select(m => net.Devices.FirstOrDefault(d => d.Mac == m.Mac && d.Type == "Téléphone IP")).FirstOrDefault(d => d != null) : null;
        var stops = new List<(System.Windows.Media.ImageSource, string)> { (Art.Small(p), "Ce poste") };
        if (phone != null) stops.Add((Art.Phone, phone.Label));
        stops.Add((Art.Switch, loc.Port.Switch));
        var path = new Grid { VerticalAlignment = VerticalAlignment.Center };
        for (var k = 0; k < stops.Count; k++)
        {
            if (k > 0)
            {
                path.ColumnDefinitions.Add(new ColumnDefinition());
                var wire = new Border { Height = 3, CornerRadius = new CornerRadius(1.5), Background = Art.Color(loc.Certain ? "#2B8A5B" : "#A9B7C6"), Margin = new Thickness(4, 0, 4, 20), VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(wire, path.ColumnDefinitions.Count - 1); path.Children.Add(wire);
            }
            path.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, MinWidth = 90 });
            var stop = new StackPanel { Children = { Art.Picture(stops[k].Item1, 56, 44), new TextBlock { Text = stops[k].Item2, FontWeight = FontWeights.SemiBold, FontSize = 13.5, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 0) } } };
            Grid.SetColumn(stop, path.ColumnDefinitions.Count - 1); path.Children.Add(stop);
        }
        row.Children.Add(path);
        return Ui.Card(row, new Thickness(20, 16, 20, 16));
    }

    UIElement Summary(Poste p)
    {
        var main = new Grid();
        main.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.75, GridUnitType.Star) });
        main.ColumnDefinitions.Add(new ColumnDefinition { MinWidth = 270 });
        var tasks = (FrameworkElement)Todo(p); tasks.Margin = new Thickness(0, 0, 14, 0);
        var health = Health(p); Grid.SetColumn(health, 1);
        main.Children.Add(tasks); main.Children.Add(health);
        var plug = (FrameworkElement)Plug(p); plug.Margin = new Thickness(0, 14, 0, 0);
        var more = Ui.H2("Détails"); more.FontSize = 18; more.Margin = new Thickness(2, 20, 0, 10);
        var wrap = new WrapPanel();
        var page = new StackPanel { Margin = new Thickness(0, 0, 6, 0), Children = { main, plug, more, wrap } };
        Panel Card(string title, params (string, string?)[] rows) => AddCard(wrap, title, rows);
        var i = p.Inventory;
        Card("Utilisateur et annuaire", ("Session", p.User.Length > 0 ? p.User : "Aucune session connue"), ("Adresse IP", p.Ip), ("OU", p.Ou), ("Description", p.Description), ("Connexion AD", p.LastLogon), ("Domaine", i?.Domain));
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
        if (i != null)
        {
            Card("Windows", ("Système", i.Os), ("Version", $"{i.Release} (build {i.Build})"), ("Installé le", Dates.Fr(i.Installed)), ("Démarré le", Dates.Fr(i.LastBoot)), ("Mise à jour", i.LastUpdate), ("En attente", p.PendingUpdates is { } todo ? $"{todo} mise(s) à jour, vu le {Dates.Fr(p.UpdatesRead)}" : ""), ("Office", i.OfficeVersion.Length > 0 ? $"{i.Office} {i.OfficeVersion}" : ""));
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
        return Ui.Scroll(page);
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
                }, a.Danger ? "Caution" : null);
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
                Ui.Label(p.PendingUpdates == null ? "Jamais cherché" : $"{p.PendingUpdates} en attente au {Dates.Fr(p.UpdatesRead)}") };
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
