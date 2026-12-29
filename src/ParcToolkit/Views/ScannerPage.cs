using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Principal;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Microsoft.Win32;
using ParcToolkit.Network;
using ParcToolkit.Services;

namespace ParcToolkit.Views;

/// <summary>Scanner réseau nmap (repris de NetScanAdmin).</summary>
public sealed class ScannerPage : UserControl
{
    readonly MainWindow _main;
    readonly ComboBox _profile = Ui.Named(new ComboBox { Width = 420, MaxDropDownHeight = 420 }, "Type de scan");
    readonly ComboBox _target = Ui.Named(new ComboBox { Width = 210, IsEditable = true, Margin = new Thickness(0, 0, 8, 0) }, "Cible");
    readonly TextBox _args = Ui.Named(new TextBox { MinHeight = 32, VerticalContentAlignment = VerticalAlignment.Center, FontFamily = new("Cascadia Mono, Consolas"), FontSize = 12.5 }, "Options nmap");
    readonly TextBlock _help = Ui.Small("");
    readonly TextBox _filter = Ui.Named(new TextBox { Width = 180, Margin = new Thickness(0, 0, 8, 0) }, "Filtrer les appareils");
    readonly ComboBox _type = Ui.Named(new ComboBox { Width = 180, Margin = new Thickness(0, 0, 8, 0) }, "Type d'appareil");
    readonly CheckBox _new = new() { Content = "Nouveaux seulement", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
    readonly TextBlock _count = Ui.Small("");
    readonly DataGrid _grid = Ui.Named(new DataGrid { SelectionMode = DataGridSelectionMode.Single, MinHeight = 110 }, "Appareils");
    readonly TextBox _details = Ui.Named(new TextBox { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FontSize = 12.5, Visibility = Visibility.Collapsed, MaxHeight = 130 }, "Détails de l'appareil");
    List<NmapScript>? _library;

    static bool IsAdmin => new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);

    public ScannerPage(MainWindow main)
    {
        _main = main;
        foreach (var g in ScanProfiles.All.GroupBy(p => p.Category))
            foreach (var p in g) _profile.Items.Add(new ComboBoxItem { Content = $"{g.Key} : {p.Name}", Tag = p });
        foreach (var n in App.Demo ? new List<string> { "192.0.2.0/24" } : LocalNet.LocalSubnets()) _target.Items.Add(n);
        if (_target.Items.Count > 0) _target.SelectedIndex = 0;
        foreach (var t in Classifier.Types) _type.Items.Add(t);
        _type.SelectedIndex = 0;
        _profile.SelectionChanged += (_, _) => UpdateArgs();
        _target.SelectionChanged += (_, _) => Dispatcher.BeginInvoke(UpdateArgs);
        _target.LostKeyboardFocus += (_, _) => UpdateArgs();
        _profile.SelectedIndex = 0;
        _filter.TextChanged += (_, _) => Fill();
        _type.SelectionChanged += (_, _) => Fill();
        _new.Click += (_, _) => Fill();
        main.NetworkChanged += Fill;

        foreach (var c in new DataGridColumn[] {
            Ui.Column("", nameof(NetDevice.NewText), 0.6, 96), Ui.LinkColumn("Adresse IP", nameof(NetDevice.Ip), 1, 95), Ui.Column("Nom", nameof(NetDevice.Host), 1.2, 90), Ui.Column("Type", nameof(NetDevice.Type), 1, 90),
            Ui.Column("Branché sur", nameof(NetDevice.PluggedInto), 1.2, 90), Ui.Column("Adresse MAC", nameof(NetDevice.Mac), 1.2, 128), Ui.Column("Fabricant", nameof(NetDevice.Vendor), 1), Ui.Column("Ports ouverts", nameof(NetDevice.Ports), 1.8), Ui.Column("Vu le", nameof(NetDevice.SeenText), 0.8, 96) })
            _grid.Columns.Add(c);
        Ui.OnLink<NetDevice>(_grid, async d => await main.OpenWebAsync(d));
        _grid.MouseDoubleClick += (_, e) => { if (e.OriginalSource is FrameworkElement { DataContext: NetDevice }) OpenFiche(); };
        _grid.SelectionChanged += (_, _) =>
        {
            var d = Sel;
            _details.Visibility = d == null || d.Details.Length + d.OsInfo.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            _details.Text = d == null ? "" : string.Join("\n", new[] { d.OsInfo, d.Details }.Where(x => x.Length > 0));
        };

        var run = Ui.Button("Lancer le scan", async () => await ScanAsync(), "Primary");
        var top = Ui.Stack(8, Ui.H1("Scanner réseau"),
            new WrapPanel { Children = { Ui.Label("Cible"), _target, _profile } }, _help,
            Row(run, Ui.Label("nmap"), _args));
        if (!IsAdmin && !App.Demo)
            top.Children.Add(new WrapPanel { Margin = new Thickness(0, 8, 0, 0), Children = { Ui.Button("Relancer en administrateur", Elevate), new TextBlock { Text = "Sans droits administrateur, nmap ne lit ni les adresses MAC ni les systèmes.", VerticalAlignment = VerticalAlignment.Center, FontSize = 12.5, Foreground = Ui.Soft } } });
        var bar = new WrapPanel { Margin = new Thickness(0, 12, 0, 0), Children = { Ui.Label("Filtrer"), _filter, _type, _new,
            Ui.Button("Définir comme référence", SetReference), Ui.Button("Exporter", Export) } };
        top.Children.Add(bar);
        top.Children.Add(new WrapPanel { Margin = new Thickness(0, 8, 0, 0), Children = {
            Ui.Button("Ouvrir la fiche", OpenFiche), Ui.Button("Vidéo RTSP", () => With(d => Ui.Open($"rtsp://{d.Ip}:554/"))), Ui.Button("Scan détaillé", async () => { if (Sel is { } d) await DetailAsync(d); else With(_ => { }); }), Ui.Button("Oublier", Forget) } });
        top.Children.Add(_count);
        _count.Margin = new Thickness(0, 6, 0, 8);

        var root = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(_details, Dock.Bottom);
        root.Children.Add(top);
        root.Children.Add(_details);
        root.Children.Add(_grid);
        Content = root;
        Fill();
    }

    static DockPanel Row(Button left, TextBlock label, UIElement fill)
    {
        var d = new DockPanel();
        DockPanel.SetDock(left, Dock.Left); DockPanel.SetDock(label, Dock.Left);
        d.Children.Add(left); d.Children.Add(label); d.Children.Add(fill);
        return d;
    }

    NetDevice? Sel => _grid.SelectedItem as NetDevice;
    ScanProfile Profile => (ScanProfile)((ComboBoxItem)_profile.SelectedItem).Tag;
    void With(Action<NetDevice> a) { if (Sel is { } d) a(d); else MessageBox.Show(_main, "Choisissez un appareil dans la liste.", "Parc Toolkit"); }

    /// <summary>Choisit un type de scan par son nom, sans le lancer.</summary>
    public void Select(string profile) => _profile.SelectedItem = _profile.Items.Cast<ComboBoxItem>().First(i => ((ScanProfile)i.Tag).Name == profile);

    public void SetFilter(string q) { _type.SelectedIndex = 0; _new.IsChecked = false; _filter.Text = q; }

    void UpdateArgs()
    {
        if (_profile.SelectedItem == null) return;
        _help.Text = Profile.Description.Replace("cochez « Nouveaux seulement »", "cochez « Nouveaux seulement » plus bas");
        _args.Text = NmapRunner.BuildArgs(Profile, _target.Text);
        _target.IsEnabled = !Profile.NoTarget;
    }

    void Fill()
    {
        var net = _main.Store.Network;
        var keep = Sel;
        var q = _filter.Text.Trim();
        var type = _type.SelectedIndex > 0 ? (string)_type.SelectedItem : null;
        var l = net.Devices.Where(d => d.Matches(q) && (type == null || d.Type == type) && (_new.IsChecked != true || d.IsNew)).OrderBy(d => LocalNet.IpKey(d.Ip)).ToList();
        _grid.ItemsSource = l;
        if (keep != null && l.Contains(keep)) _grid.SelectedItem = keep;
        _count.Text = net.Devices.Count == 0 ? "Aucun appareil. Lancez une découverte rapide de votre réseau."
            : $"{l.Count} affiché(s) sur {net.Devices.Count} · " + (net.Reference == null ? "aucune référence : définissez-la quand le réseau est propre, les appareils apparus ensuite seront signalés." : $"{net.Devices.Count(d => d.IsNew)} nouveau(x) depuis la référence.");
    }

    async Task ScanAsync()
    {
        UpdateTargetOnly();
        var args = _args.Text.Trim();
        if (args.StartsWith("nmap ", StringComparison.OrdinalIgnoreCase)) args = args[5..].Trim();
        if (args.Length == 0 || (!Profile.NoTarget && Profile.Args.Length > 0 && _target.Text.Trim().Length == 0)) { MessageBox.Show(_main, "Indiquez une cible, par exemple 192.168.1.0/24.", "Parc Toolkit"); return; }
        await RunAsync(args, Profile.Name, Profile.Intrusive);
    }

    // La cible vient d'être tapée sans quitter le champ : on refait les options, sauf si elles ont été modifiées à la main.
    string _lastTarget = "";
    void UpdateTargetOnly()
    {
        var t = _target.Text.Trim();
        if (t != _lastTarget && !_args.Text.Contains(t, StringComparison.Ordinal)) UpdateArgs();
        _lastTarget = t;
    }

    public Task DetailAsync(NetDevice d) => RunAsync($"-sS -sV -O --osscan-guess --top-ports 1000 -sC -T4 --open {d.Ip}", "Scan détaillé de " + d.Ip, false);

    async Task RunAsync(string args, string name, bool intrusive)
    {
        if (App.Demo) { await _main.RunLocalAsync(name, null!); return; }
        var nmap = NmapRunner.Find(_main.Store.Settings.NmapPath);
        if (nmap.Length == 0)
        {
            if (MessageBox.Show(_main, "nmap n'est pas installé sur ce PC.\n\nOuvrir sa page de téléchargement officielle ? Installez-le avec Npcap (proposé par son installateur).\n\nS'il est installé ailleurs, indiquez son chemin dans Réglages.", "nmap", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes) Ui.Open("https://nmap.org/download.html#windows");
            return;
        }
        _library ??= await Task.Run(() => ScriptLibrary.Load(ScriptLibrary.FindDir(nmap)));
        var risky = NmapRunner.RiskyScripts(args, _library);
        if ((intrusive || risky.Count > 0) && MessageBox.Show(_main, "Ce scan est INTRUSIF : il peut perturber ou bloquer certains équipements." + (risky.Count > 0 ? $"\n\nScripts concernés : {string.Join(", ", risky.Take(12))}{(risky.Count > 12 ? "…" : "")}" : "") + "\n\nÀ lancer uniquement sur vos propres équipements, hors des heures de travail. Continuer ?", "Scan intrusif", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        await _main.RunLocalAsync("Scan : " + name, async (progress, ct) =>
        {
            _main.AddLog(LogLevel.Info, "nmap " + args);
            var lines = 0;
            var (hosts, broadcast, code) = await NmapRunner.RunAsync(nmap, args, l => { if (l.StartsWith('!') || (NmapRunner.Useful(l) && ++lines <= 300)) _main.AddLog(l.StartsWith('!') ? LogLevel.Attention : LogLevel.Info, l); }, progress.Report, ct);
            var n = _main.Store.Network.Merge(hosts);
            foreach (var l in broadcast.Split('\n').Where(l => l.Trim().Length > 0).Take(60)) _main.AddLog(LogLevel.Info, l.TrimEnd());
            var dhcp = hosts.Count(h => h.DhcpServer);
            if (args.Contains("dhcp-discover") && dhcp > 1) return ("ATTENTION", $"{dhcp} serveurs DHCP ont répondu : vérifiez qu'aucun n'est non autorisé (box, routeur Wi-Fi…).");
            if (code != 0 && !ct.IsCancellationRequested) return ("ERREUR", $"nmap a terminé avec le code {code}. Causes fréquentes : option refusée sans droits administrateur, Npcap absent, commande mal écrite.");
            var fresh = _main.Store.Network.Devices.Count(d => d.IsNew);
            return ("OK", $"{n} appareil(s) : {_main.Store.Network.Summary(hosts)}" + (_main.Store.Network.Reference != null && fresh > 0 ? $", {fresh} nouveau(x) depuis la référence." : "."));
        });
    }

    void SetReference()
    {
        var net = _main.Store.Network;
        if (net.Devices.Count == 0) { MessageBox.Show(_main, "Lancez d'abord un scan.", "Parc Toolkit"); return; }
        if (MessageBox.Show(_main, $"Prendre les {net.Devices.Count} appareils connus comme référence ?\n\nLes appareils découverts ensuite seront marqués NOUVEAU.", "Référence", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        net.SetReference();
        _main.NotifyNetwork();
    }

    void OpenFiche() => With(d =>
    {
        var s = _main.Store;
        var p = s.Postes.FirstOrDefault(x => d.Mac.Length > 0 && s.MacsOf(x).Contains(d.Mac)) ?? (d.Host.Length > 0 ? s.Find(d.Host) ?? s.Find(d.Host.Split('.')[0]) : null);
        if (p != null) _main.OpenFiche(p); else _main.OpenDevice(d);
    });

    void Forget() => With(d =>
    {
        if (MessageBox.Show(_main, $"Retirer {(d.Host.Length > 0 ? d.Host : d.Ip)} de la liste ? Il reviendra au prochain scan s'il est toujours branché.", "Oublier l'appareil", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        _main.Store.Network.Devices.Remove(d);
        _main.NotifyNetwork();
    });

    void Elevate()
    {
        try { Process.Start(new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas" }); _main.Close(); }
        catch (System.ComponentModel.Win32Exception) { _main.AddLog(LogLevel.Attention, "Élévation annulée."); }
    }

    void Export()
    {
        var d = new SaveFileDialog { Filter = "CSV|*.csv", FileName = $"Appareils_{DateTime.Now:yyyyMMdd}.csv" };
        if (d.ShowDialog(_main) != true) return;
        try
        {
            Store.WriteCsv(d.FileName, new[] { new[] { "Nouveau", "IP", "Nom", "Type", "Branché sur", "MAC", "Fabricant", "Ports", "Système", "Vu le" } }.Concat(((IEnumerable<NetDevice>)_grid.ItemsSource).Select(x => new[] { x.NewText, x.Ip, x.Host, x.Type, x.PluggedInto, x.Mac, x.Vendor, x.Ports, x.OsInfo, x.Seen.ToString("dd/MM/yyyy HH:mm") })));
            _main.AddLog(LogLevel.Ok, "Appareils exportés : " + d.FileName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _main.AddLog(LogLevel.Erreur, ex.Message); }
    }
}
