using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using ParcToolkit.Network;
using ParcToolkit.Services;

namespace ParcToolkit.Views;

/// <summary>Carte des ports de switch en SNMP, lecture seule (reprise de SwitchMap).</summary>
public sealed class SwitchPage : UserControl
{
    readonly MainWindow _main;
    readonly TabControl _tabs = new() { Background = System.Windows.Media.Brushes.White, BorderBrush = Ui.Line };
    readonly DataGrid _ports = Ui.Named(new DataGrid { SelectionMode = DataGridSelectionMode.Single, BorderThickness = new Thickness(0) }, "Ports");
    readonly DataGrid _switches = Ui.Named(new DataGrid { SelectionMode = DataGridSelectionMode.Extended, BorderThickness = new Thickness(0) }, "Switchs");
    readonly TextBox _filter = Ui.Named(new TextBox { Width = 180, Margin = new Thickness(0, 0, 8, 0) }, "Filtrer les ports");
    readonly ComboBox _state = Ui.Named(new ComboBox { Width = 240, Margin = new Thickness(0, 0, 8, 0) }, "Filtrer par état");
    readonly TextBlock _count = Ui.Small("");
    readonly TextBox _details = Ui.Named(new TextBox { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FontSize = 12.5, MaxHeight = 120, Visibility = Visibility.Collapsed }, "Détails du port");
    readonly Button _neighborButton;
    List<string> _neighbors = new();

    public SwitchPage(MainWindow main)
    {
        _main = main;
        foreach (var s in new[] { "Tous les ports", "Connectés", "Libres", "Libres depuis plus de 90 jours", "Désactivés", "Alimentés en PoE", "Défaut PoE", "Uplinks et trunks", "Plusieurs appareils sur le port" }) _state.Items.Add(s);
        _state.SelectedIndex = 0;
        _filter.TextChanged += (_, _) => Fill();
        _state.SelectionChanged += (_, _) => Fill();
        main.NetworkChanged += Fill;
        foreach (var c in new[] {
            Ui.Column("Switch", nameof(SwitchPort.Switch), 1.1, 90), Ui.Column("Port", nameof(SwitchPort.Name), 0.8, 72), Ui.Column("Description", nameof(SwitchPort.Alias), 1.2, 80), Ui.Column("État", nameof(SwitchPort.State), 0.8, 76),
            Ui.Column("VLAN", nameof(SwitchPort.Vlan), 0.9), Ui.Column("Appareil", nameof(SwitchPort.DeviceText), 1.6, 100), Ui.Column("Type", nameof(SwitchPort.TypeText), 1.2, 80), Ui.Column("MAC", nameof(SwitchPort.MacText), 1.3, 80), Ui.Column("PoE", nameof(SwitchPort.Poe), 1), Ui.Column("Vitesse", nameof(SwitchPort.Speed), 0.6, 56), Ui.Column("Libre depuis", nameof(SwitchPort.FreeText), 0.8) })
            _ports.Columns.Add(c);
        _ports.SelectionChanged += (_, _) =>
        {
            var p = _ports.SelectedItem as SwitchPort;
            _details.Visibility = p == null ? Visibility.Collapsed : Visibility.Visible;
            if (p == null) return;
            _details.Text = $"{p.Switch} ({p.SwitchHost}) {p.Name}, relevé le {p.Read:dd/MM/yyyy HH:mm}, rôle : {p.Role}" + (p.Neighbor.Length > 0 ? $"\nVoisin : {p.Neighbor}" : "") + (p.Uplink ? "\nCes appareils sont branchés plus loin, derrière cet uplink :" : "") +
                string.Concat(p.Macs.Take(200).Select(m => $"\n{m.Mac}   VLAN {m.Vlan}   {m.Ip}   {m.Host}   {m.Vendor}   {m.Type}"));
        };
        foreach (var c in new[] { Ui.Column("Nom", nameof(SavedSwitch.Label), 1), Ui.Column("Adresse", nameof(SavedSwitch.Host), 1), Ui.Column("Rôle", nameof(SavedSwitch.KindText), 0.8), Ui.Column("SNMP", nameof(SavedSwitch.VersionText), 0.5), Ui.Column("Modèle", nameof(SavedSwitch.Model), 1.8), Ui.Column("Dernier relevé", nameof(SavedSwitch.Status), 2.2) })
            _switches.Columns.Add(c);
        _switches.ItemsSource = main.Store.Switches;
        _switches.MouseDoubleClick += (_, _) => Edit();

        _neighborButton = Ui.Button("", AddNeighbors);
        _neighborButton.Visibility = Visibility.Collapsed;
        var ping = new CheckBox { Content = "Compléter les IP par un ping de mon réseau", IsChecked = main.Store.Settings.PingForSwitches, VerticalAlignment = VerticalAlignment.Center };
        ping.Click += (_, _) => { main.Store.Settings.PingForSwitches = ping.IsChecked == true; main.Store.SaveSettings(); };

        var portTab = new DockPanel();
        var bar = new WrapPanel { Margin = new Thickness(12, 12, 12, 6), Children = { Ui.Label("Filtrer"), _filter, _state, Ui.Button("Exporter", Export) } };
        _count.Margin = new Thickness(12, 0, 12, 8);
        DockPanel.SetDock(bar, Dock.Top); DockPanel.SetDock(_count, Dock.Top); DockPanel.SetDock(_details, Dock.Bottom);
        portTab.Children.Add(bar); portTab.Children.Add(_count); portTab.Children.Add(_details); portTab.Children.Add(_ports);

        var swTab = new DockPanel();
        var swBar = new WrapPanel { Margin = new Thickness(12), Children = { Ui.Button("Ajouter un switch", Add), Ui.Button("Modifier", Edit), Ui.Button("Retirer", Remove), _neighborButton } };
        DockPanel.SetDock(swBar, Dock.Top);
        swTab.Children.Add(swBar); swTab.Children.Add(_switches);

        foreach (var (h, c) in new (string, UIElement)[] { ("Ports", portTab), ("Switchs", swTab), ("Activer SNMP", Setup()) }) _tabs.Items.Add(new TabItem { Header = h, Padding = new Thickness(12, 6, 12, 6), Content = c });

        var top = Ui.Stack(8, Ui.H1("Switchs"), Ui.Small("Quel appareil est branché sur quel port. Lecture seule : rien n'est modifié sur les switchs."),
            new WrapPanel { Children = { Ui.Button("Relever les switchs", async () => await ScanAsync(), "Primary"), ping } });
        top.Margin = new Thickness(0, 0, 0, 10);
        var root = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top); root.Children.Add(_tabs);
        Content = root;
        if (main.Store.Switches.Count == 0) _tabs.SelectedIndex = 2;
        Fill();
    }

    public void SetFilter(string q) { _tabs.SelectedIndex = 0; _state.SelectedIndex = 0; _filter.Text = q; }
    public void ShowSetup() => _tabs.SelectedIndex = 2;

    void Fill()
    {
        var all = _main.Store.Network.Ports;
        var q = _filter.Text.Trim();
        var l = all.Where(p => p.Matches(q) && _state.SelectedIndex switch
        {
            1 => p.State == "Connecté", 2 => p.State == "Libre", 3 => p.State == "Libre" && p.SinceDays > 90, 4 => p.State == "Désactivé",
            5 => p.Poe.Contains("Alimenté"), 6 => p.Poe.Contains("Défaut"), 7 => p.Uplink || p.Trunk, 8 => !p.Uplink && !p.Trunk && p.Macs.Count > 1, _ => true,
        }).ToList();
        _ports.ItemsSource = l;
        _count.Text = all.Count == 0 ? "Aucun relevé. Activez SNMP sur un switch, ajoutez-le, puis « Relever les switchs »."
            : $"{l.Count} port(s) affiché(s) sur {all.Count} · {all.Count(p => p.State == "Connecté")} connecté(s) · {all.Count(p => p.State == "Libre")} libre(s). La durée « libre » repart de zéro si le switch redémarre.";
    }

    async Task ScanAsync()
    {
        var saved = _main.Store.Switches.ToList();
        if (saved.Count == 0) { _tabs.SelectedIndex = 1; MessageBox.Show(_main, "Ajoutez d'abord un switch.", "Parc Toolkit"); return; }
        await _main.RunLocalAsync("Relevé des switchs", async (progress, ct) =>
        {
            var conf = new Dictionary<SwitchConf, SavedSwitch>();
            foreach (var s in saved)
                try { conf[s.ToConf()] = s; }
                catch (Exception ex) when (ex is CryptographicException or FormatException) { s.Status = "Secrets illisibles : saisis avec un autre compte Windows. Modifiez le switch."; _main.AddLog(LogLevel.Erreur, s.Status, s.Label); }
            var r = await SwitchJob.RunAsync(conf.Keys.ToList(), _main.Store.KnownMacs(), _main.Store.Settings.PingForSwitches, m => _main.AddLog(LogLevel.Info, m), ct);
            foreach (var (c, e) in r.Errors) { conf[c].Status = "Erreur : " + e; _main.AddLog(LogLevel.Erreur, e, conf[c].Label); }
            foreach (var (c, res) in r.Results)
            {
                conf[c].Model = (c.Model + " " + c.Version_).Trim();
                conf[c].Status = $"{DateTime.Now:dd/MM HH:mm} : " + (c.ArpOnly ? $"{res.Arp.Count} correspondances MAC-IP" : $"{res.Ports.Count} ports, {c.MacCount} MAC") + (res.Warnings.Count > 0 ? $", {res.Warnings.Count} avertissement(s)" : "");
                foreach (var w in res.Warnings) _main.AddLog(LogLevel.Attention, w, conf[c].Label);
            }
            _main.Store.Network.Replace(r.Results, DateTime.Now);
            _main.Store.SaveSwitches();
            _switches.Items.Refresh();
            _neighbors = r.NewNeighbors.Where(ip => !saved.Any(s => s.Host == ip)).ToList();
            _neighborButton.Content = $"Ajouter les voisins CDP/LLDP ({_neighbors.Count})";
            _neighborButton.Visibility = _neighbors.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            var bad = saved.Count - r.Results.Count;
            return (bad == 0 ? "OK" : r.Results.Count == 0 ? "ERREUR" : "ATTENTION", $"{r.Results.Count} équipement(s) lu(s) sur {saved.Count}, {r.Results.Values.Sum(x => x.Ports.Count)} ports." + (bad > 0 ? " Voir l'onglet Switchs." : ""));
        });
    }

    void Add() { if (SwitchDialog.Ask(_main, null) is { } s) { if (_main.Store.Switches.Any(x => x.Host == s.Host)) { MessageBox.Show(_main, $"{s.Host} est déjà dans la liste.", "Parc Toolkit"); return; } _main.Store.Switches.Add(s); _main.Store.SaveSwitches(); _tabs.SelectedIndex = 1; } }

    void Edit()
    {
        if (_switches.SelectedItem is not SavedSwitch s) { MessageBox.Show(_main, "Choisissez un switch dans la liste.", "Parc Toolkit"); return; }
        if (SwitchDialog.Ask(_main, s) is not { } n) return;
        _main.Store.Switches[_main.Store.Switches.IndexOf(s)] = n;
        _main.Store.SaveSwitches();
    }

    void Remove()
    {
        var l = _switches.SelectedItems.Cast<SavedSwitch>().ToList();
        if (l.Count == 0) { MessageBox.Show(_main, "Choisissez un switch dans la liste.", "Parc Toolkit"); return; }
        if (MessageBox.Show(_main, $"Retirer {string.Join(", ", l.Select(s => s.Label))} de l'application, avec ses ports et ses identifiants ?\n\nRien n'est modifié sur le switch.", "Retirer", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        foreach (var s in l) { _main.Store.Switches.Remove(s); _main.Store.Network.Ports.RemoveAll(p => p.SwitchHost == s.Host); }
        _main.Store.SaveSwitches();
        _main.NotifyNetwork();
    }

    void AddNeighbors()
    {
        var from = _main.Store.Switches.FirstOrDefault(s => !s.ArpOnly && !s.Status.StartsWith("Erreur"));
        if (from == null) return;
        if (ConfirmDialog.Ask(_main, "Ajouter les voisins", $"Ces switchs ont été annoncés par CDP ou LLDP. Au prochain relevé, l'application leur enverra les mêmes identifiants SNMP que « {from.Label} ». Vérifiez que ce sont bien vos équipements.", _neighbors.ToList(), false) is not { } l) return;
        foreach (var ip in l) _main.Store.Switches.Add(new SavedSwitch { Host = ip, Version = from.Version, User = from.User, AuthProto = from.AuthProto, PrivProto = from.PrivProto, Community = from.Community, AuthPass = from.AuthPass, PrivPass = from.PrivPass });
        _neighborButton.Visibility = Visibility.Collapsed;
        _main.Store.SaveSwitches();
    }

    UIElement Setup()
    {
        var ip = Regex.Match(_main.Store.Settings.AdminAddresses ?? "", @"\d+(\.\d+){3}") is { Success: true } m ? m.Value : "192.168.1.50";
        var text = $"""
            configure terminal
             ip access-list standard SNMP-RO
              permit host {ip}
             snmp-server view VUE-TOUT iso included
             snmp-server group GRP-RO v3 priv read VUE-TOUT access SNMP-RO
             snmp-server group GRP-RO v3 priv context vlan- match prefix read VUE-TOUT access SNMP-RO
             snmp-server user parctoolkit GRP-RO v3 auth sha MOT_DE_PASSE_AUTH priv aes 128 MOT_DE_PASSE_CHIFFREMENT
             cdp run
             lldp run
            end
            show snmp user
            """;
        var box = Ui.Named(new TextBox { Text = text, IsReadOnly = true, FontFamily = new("Cascadia Mono, Consolas"), FontSize = 12.5, TextWrapping = TextWrapping.NoWrap, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto }, "Commandes Cisco");
        var copy = Ui.Button("Copier les commandes", () => { try { Clipboard.SetText(text); } catch (System.Runtime.InteropServices.COMException) { } });
        copy.HorizontalAlignment = HorizontalAlignment.Left;
        var root = Ui.Stack(8,
            Ui.H2("Activer SNMPv3 en lecture seule sur un Cisco Catalyst"),
            Ui.Body($"1. Vérifiez l'adresse autorisée : {ip} doit être celle de ce PC, fixe.\n2. Remplacez les deux mots de passe, différents, de 8 caractères au moins, sans espace ni « ? ». L'application ne les affiche jamais.\n3. Collez les commandes sur UN switch, puis vérifiez que « show snmp user » liste parctoolkit."),
            box, copy,
            Ui.Body("4. Ajoutez ce switch ici et lancez un relevé.\n5. Quand le résultat est bon, enregistrez sur le switch avec « write memory », puis passez aux autres. Tant que ce n'est pas fait, un redémarrage du switch annule tout."),
            Ui.Small("La ligne « context vlan- match prefix » est indispensable : sans elle, les adresses MAC restent vides. Si le switch refuse « priv aes », son IOS n'a pas le chiffrement (image sans K9). Si une access-list SNMP-RO ou une configuration SNMP existe déjà (« show running-config | include snmp »), adaptez les noms au lieu de coller tel quel."));
        root.Margin = new Thickness(14);
        return Ui.Scroll(root);
    }

    void Export()
    {
        var d = new SaveFileDialog { Filter = "CSV|*.csv", FileName = $"Ports_{DateTime.Now:yyyyMMdd}.csv" };
        if (d.ShowDialog(_main) != true) return;
        try
        {
            Store.WriteCsv(d.FileName, new[] { new[] { "Switch", "Port", "Description", "État", "Vitesse", "VLAN", "PoE", "Rôle", "Type", "Appareils", "MAC", "IP", "Voisin", "Libre depuis (jours)", "Relevé le" } }.Concat(((IEnumerable<SwitchPort>)_ports.ItemsSource).Select(p => new[] {
                p.Switch, p.Name, p.Alias, p.State, p.Speed, p.Vlan, p.Poe, p.Role, p.Type, p.DeviceText, string.Join(", ", p.Macs.Select(x => x.Mac)), string.Join(", ", p.Macs.Select(x => x.Ip).Where(x => x.Length > 0)), p.Neighbor, p.State == "Libre" && p.SinceDays >= 0 ? ((int)p.SinceDays).ToString() : "", p.Read.ToString("dd/MM/yyyy HH:mm") })));
            _main.AddLog(LogLevel.Ok, "Ports exportés : " + d.FileName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _main.AddLog(LogLevel.Erreur, ex.Message); }
    }
}

/// <summary>Ajout ou modification d'un switch. Un secret laissé vide garde l'ancien.</summary>
sealed class SwitchDialog : Window
{
    SavedSwitch? _result;

    SwitchDialog(SavedSwitch? old)
    {
        var s = old ?? new SavedSwitch { User = "parctoolkit" };
        Title = old == null ? "Ajouter un switch" : "Modifier " + s.Label;
        Width = 480; SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.NoResize; ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var root = new StackPanel { Margin = new Thickness(22) };
        T Row<T>(string label, T c, Panel to) where T : Control
        {
            to.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 8, 0, 3), FontSize = 13 });
            to.Children.Add(Ui.Named(c, label));
            return c;
        }
        ComboBox Combo(string value, params string[] items) { var b = new ComboBox { ItemsSource = items, SelectedItem = value }; if (b.SelectedIndex < 0) b.SelectedIndex = 0; return b; }
        PasswordBox Secret() => new() { MinHeight = 32, Padding = new Thickness(6, 5, 6, 5) };
        var keep = old != null ? " (vide : inchangé)" : "";
        var host = Row("Adresse IP ou nom", new TextBox { Text = s.Host }, root);
        var name = Row("Nom affiché (facultatif)", new TextBox { Text = s.Name }, root);
        var arp = new CheckBox { Content = "Routeur ou cœur de réseau : lire seulement la table ARP", IsChecked = s.ArpOnly, Margin = new Thickness(0, 12, 0, 0) };
        root.Children.Add(arp);
        var ver = Row("Version SNMP", Combo(s.Version == 3 ? "SNMPv3 (chiffré, recommandé)" : "SNMPv2c (community en clair)", "SNMPv3 (chiffré, recommandé)", "SNMPv2c (community en clair)"), root);
        var p3 = new StackPanel(); var p2 = new StackPanel();
        root.Children.Add(p3); root.Children.Add(p2);
        var user = Row("Utilisateur", new TextBox { Text = s.User }, p3);
        var ap = Row("Authentification", Combo(s.AuthProto, "SHA", "MD5"), p3);
        var a = Row("Mot de passe d'authentification" + keep, Secret(), p3);
        var pp = Row("Chiffrement", Combo(s.PrivProto, "AES", "DES"), p3);
        var p = Row("Mot de passe de chiffrement" + keep, Secret(), p3);
        var com = Row("Community en lecture seule" + keep, Secret(), p2);
        void Show() { p3.Visibility = ver.SelectedIndex == 0 ? Visibility.Visible : Visibility.Collapsed; p2.Visibility = ver.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed; }
        ver.SelectionChanged += (_, _) => Show();
        Show();
        root.Children.Add(new TextBlock { Text = "Les secrets sont chiffrés avec votre compte Windows et ne quittent ce PC que pour interroger le switch.", TextWrapping = TextWrapping.Wrap, FontSize = 12.5, Foreground = Ui.Soft, Margin = new Thickness(0, 12, 0, 0) });
        var ok = Ui.Button("Enregistrer", () =>
        {
            string? bad = null;
            var h = host.Text.Trim();
            var v3 = ver.SelectedIndex == 0;
            if (!Regex.IsMatch(h, @"^[A-Za-z0-9][A-Za-z0-9.\-]{0,253}$")) bad = "Adresse du switch invalide.";
            else if (v3 && user.Text.Trim().Length == 0) bad = "Indiquez l'utilisateur SNMPv3.";
            else if (v3 && ((a.Password.Length == 0 && s.AuthPass.Length == 0) || a.Password.Length is > 0 and < 8 || (p.Password.Length == 0 && s.PrivPass.Length == 0) || p.Password.Length is > 0 and < 8)) bad = "Les mots de passe SNMPv3 ont 8 caractères au moins.";
            else if (!v3 && com.Password.Length == 0 && s.Community.Length == 0) bad = "Indiquez la community.";
            if (bad != null) { MessageBox.Show(this, bad, "Parc Toolkit"); return; }
            _result = new SavedSwitch
            {
                Host = h, Name = name.Text.Trim(), ArpOnly = arp.IsChecked == true, Version = v3 ? 3 : 2, User = user.Text.Trim(), AuthProto = (string)ap.SelectedItem, PrivProto = (string)pp.SelectedItem, Model = s.Model, Status = s.Status,
                AuthPass = !v3 ? "" : a.Password.Length > 0 ? SavedSwitch.Protect(a.Password) : s.AuthPass,
                PrivPass = !v3 ? "" : p.Password.Length > 0 ? SavedSwitch.Protect(p.Password) : s.PrivPass,
                Community = v3 ? "" : com.Password.Length > 0 ? SavedSwitch.Protect(com.Password) : s.Community,
            };
            DialogResult = true;
        }, "Primary");
        ok.IsDefault = true;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(new Button { Content = "Annuler", IsCancel = true });
        root.Children.Add(buttons);
        Content = root;
    }

    public static SavedSwitch? Ask(Window owner, SavedSwitch? old) { var d = new SwitchDialog(old) { Owner = owner }; return d.ShowDialog() == true ? d._result : null; }
}
