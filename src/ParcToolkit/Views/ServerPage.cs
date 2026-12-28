using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using ParcToolkit.Network;
using ParcToolkit.Services;

namespace ParcToolkit.Views;

public sealed record VmRow(string Name, string Host, string State, string Memory, string Disk, string Uptime, string Checkpoints);
public sealed record CopyRow(string Name, string Server, string Result, string Last, string Next, string Mode, string What);
public sealed record NasRow(string Nas, string Item, string Detail, string Free, string Fill, string Status, SavedNas Source);

/// <summary>Serveurs, machines virtuelles, copies planifiées et NAS. Lecture seule, sur clic.</summary>
public sealed class ServerPage : UserControl
{
    readonly MainWindow _main;
    readonly TabControl _tabs = new() { Background = System.Windows.Media.Brushes.White, BorderBrush = Ui.Line };
    readonly DataGrid _servers, _vms, _copies, _nas;
    readonly TextBlock _count = Ui.Small(""), _copyNote = Ui.Small(""), _nasNote = Ui.Small("");

    static DataGrid Grid(string name, params (string Header, string Path, double Width, double Min)[] cols)
    {
        var g = Ui.Named(new DataGrid { SelectionMode = DataGridSelectionMode.Extended, BorderThickness = new Thickness(0) }, name);
        foreach (var c in cols)
        {
            var col = Ui.Column(c.Header, c.Path, c.Width, c.Min);
            // Les textes longs passent à la ligne au lieu d'être coupés.
            var wrap = new Style(typeof(TextBlock));
            wrap.Setters.Add(new Setter(TextBlock.TextWrappingProperty, TextWrapping.Wrap));
            wrap.Setters.Add(new Setter(MarginProperty, new Thickness(0, 5, 0, 5)));
            wrap.Setters.Add(new Setter(VerticalAlignmentProperty, VerticalAlignment.Center));
            col.ElementStyle = wrap;
            g.Columns.Add(col);
        }
        g.RowHeight = double.NaN;
        g.MinRowHeight = 32;
        return g;
    }

    public ServerPage(MainWindow main)
    {
        _main = main;
        _servers = Grid("Serveurs", ("Serveur", nameof(Poste.Name), 1, 110), ("Rôles", nameof(Poste.ServerRoles), 1.1, 100), ("Libre / taille", nameof(Poste.ServerDisks), 1.3, 120), ("À voir", nameof(Poste.ServerTodo), 2.6, 200), ("Lu le", nameof(Poste.ServerRead), 0.8, 110));
        _servers.MouseDoubleClick += (_, e) => { if (e.OriginalSource is FrameworkElement { DataContext: Poste p }) main.OpenFiche(p); };
        _vms = Grid("Machines virtuelles", ("Machine", nameof(VmRow.Name), 1.2, 110), ("Hôte", nameof(VmRow.Host), 1, 100), ("État", nameof(VmRow.State), 0.8, 80), ("Mémoire", nameof(VmRow.Memory), 0.6, 70), ("Disques", nameof(VmRow.Disk), 0.6, 70), ("Démarrée depuis", nameof(VmRow.Uptime), 0.8, 100), ("Points de contrôle", nameof(VmRow.Checkpoints), 1.6, 130));
        _copies = Grid("Copies planifiées", ("Tâche", nameof(CopyRow.Name), 1, 100), ("Serveur", nameof(CopyRow.Server), 0.9, 90), ("Résultat", nameof(CopyRow.Result), 1.1, 100), ("Dernière", nameof(CopyRow.Last), 0.8, 110), ("Prochaine", nameof(CopyRow.Next), 0.8, 110), ("Mode", nameof(CopyRow.Mode), 0.9, 90), ("Ce qui est copié", nameof(CopyRow.What), 2.4, 180));
        _nas = Grid("NAS", ("NAS", nameof(NasRow.Nas), 1.2, 110), ("Élément", nameof(NasRow.Item), 1.4, 110), ("Détail", nameof(NasRow.Detail), 1.2, 90), ("Libre", nameof(NasRow.Free), 0.7, 70), ("Rempli", nameof(NasRow.Fill), 0.6, 60), ("État", nameof(NasRow.Status), 1.6, 110));

        void Tab(string h, DataGrid g, params UIElement[] top)
        {
            var d = new DockPanel();
            if (top.Length > 0)
            {
                var s = Ui.Stack(8, top);
                s.Margin = new Thickness(12);
                DockPanel.SetDock(s, Dock.Top);
                d.Children.Add(s);
            }
            d.Children.Add(g);
            _tabs.Items.Add(new TabItem { Header = h, Padding = new Thickness(12, 6, 12, 6), Content = d });
        }
        Tab("Serveurs", _servers);
        Tab("Machines virtuelles", _vms);
        Tab("Copies planifiées", _copies, _copyNote);
        Tab("NAS", _nas, new WrapPanel { Children = {
            Ui.Button("Relever les NAS", async () => await ReadNasAsync(), "Primary"),
            Ui.Button("Ajouter un NAS", AddNas),
            Ui.Button("Retirer", RemoveNas) } }, _nasNote);

        var top = Ui.Stack(8, Ui.H1("Serveurs"),
            Ui.Small("Lecture seule : rien n'est modifié sur les serveurs. Les serveurs viennent de la page Parc."),
            new WrapPanel { Children = {
                Ui.Button("Relever tous les serveurs", async () => await ReadAsync(Servers()), "Primary"),
                Ui.Button("Relever la sélection", async () => await ReadAsync(_servers.SelectedItems.Cast<Poste>().ToList())),
                Ui.Button("Ajouter un serveur", AddServer) } }, _count);
        top.Margin = new Thickness(0, 0, 0, 10);
        var root = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top); root.Children.Add(_tabs);
        Content = root;
        IsVisibleChanged += (_, _) => { if (IsVisible) Fill(); };
        main.PosteChanged += _ => { if (!main.IsBusy) Fill(); };
        main.NetworkChanged += Fill;
        Fill();
    }

    public void ShowTab(int i) => _tabs.SelectedIndex = i;

    List<Poste> Servers() => _main.Store.Postes.Where(p => p.IsServer)
        .OrderBy(p => p.Server?.Alerts() switch { null => 2, { Count: 0 } => 3, var a when a[0].Kind == "error" => 0, _ => 1 }).ThenBy(p => p.Name).ToList();

    void Fill()
    {
        var l = Servers();
        var read = l.Where(p => p.Server != null).ToList();
        _servers.ItemsSource = l;
        _vms.ItemsSource = read.SelectMany(p => p.Server!.Vms.Select(v => new VmRow(v.Name, p.Name, v.StateText, v.MemoryGB > 0 ? $"{v.MemoryGB:0.#} Go" : "", v.DiskGB > 0 ? $"{v.DiskGB:0} Go" : "", v.State == "Running" ? $"{v.UptimeDays:0} jour(s)" : "", v.CheckpointText + (v.OldCheckpoint ? " : à supprimer s'il ne sert plus" : "")))).ToList();
        var copies = read.SelectMany(p => p.Server!.Copies.Select(c => new CopyRow(c.Name, p.Name, c.Enabled ? c.ResultText : "Désactivée", c.LastRun, c.NextRun, c.ModeText, c.LineText))).ToList();
        // Les autres moyens de sauvegarde vus sur les serveurs.
        copies.AddRange(read.Where(p => p.Server!.WindowsBackup.Length > 0).Select(p => new CopyRow("Sauvegarde Windows Server", p.Name, p.Server!.WindowsBackup == "jamais" ? "Aucune réussie" : "Dernière réussie", p.Server.WindowsBackup == "jamais" ? "" : p.Server.WindowsBackup, "", "Sauvegarde", "")));
        copies.AddRange(read.SelectMany(p => p.Server!.BackupTools.Select(t => new CopyRow(t, p.Name, "Installé : à voir dans son logiciel", "", "", "Sauvegarde", ""))));
        _copies.ItemsSource = copies;
        _copyNote.Text = copies.Count == 0 ? "Aucune copie Robocopy ni logiciel de sauvegarde vu sur les serveurs relevés."
            : "Robocopy copie des fichiers : il ne permet pas de remonter un serveur. En mode miroir, un fichier effacé ou chiffré l'est aussi sur la copie. Avec un script, le code affiché est celui du script : il peut cacher un échec de Robocopy.";
        _nas.ItemsSource = _main.Store.Nas.SelectMany(n =>
        {
            var name = n.Status?.Label(n.Host) is { } x && x != n.Host ? $"{x} ({n.Host})" : n.Host;
            if (n.Status == null) return new[] { new NasRow(name, "", "", "", "", n.Problem.Length > 0 ? n.Problem : "Pas encore lu", n) };
            return n.Status.Volumes.Select(v => new NasRow(name, v.Name, $"{n.Status.Model}, {v.TotalText}", v.FreeText, v.PercentText, v.Bad ? "À VOIR : " + v.Status : v.UsedPercent >= 90 ? "Presque plein" : "Bon", n))
                .Concat(n.Status.Disks.Select(d => new NasRow(name, d.Name, $"{d.Model}{(d.Temp.Length > 0 ? ", " + d.Temp : "")}", "", "", d.Bad ? "À VOIR : SMART " + d.Smart : "Bon", n)));
        }).ToList();
        var last = _main.Store.Nas.Where(n => n.Status != null).Select(n => n.Status!.Read).DefaultIfEmpty().Max();
        var broken = _main.Store.Nas.Where(n => n.Status != null && n.Problem.Length > 0).Select(n => n.Host).ToList();
        _nasNote.Text = _main.Store.Nas.Count == 0 ? "Ajoutez votre NAS par son adresse IP. Activez d'abord SNMP v2 sur le NAS, avec une community à vous, et limitez-le à l'adresse de ce PC."
            : last == default ? "Pas encore de lecture réussie." : $"Dernière lecture réussie : {last:dd/MM/yyyy HH:mm}." + (broken.Count > 0 ? $" Ne répond plus : {string.Join(", ", broken)}, valeurs anciennes." : "");
        _count.Text = l.Count == 0 ? "Aucun serveur connu. Chargez l'Active Directory dans Parc, ou ajoutez-en un par son nom."
            : $"{l.Count} serveur(s), {read.Count} relevé(s), {read.Count(p => p.Server!.Alerts().Count > 0)} avec un point à voir. Double-clic : ouvrir la fiche.";
    }

    async Task ReadAsync(List<Poste> l)
    {
        if (l.Count == 0) { MessageBox.Show(_main, "Aucun serveur à relever.", "Serveurs"); return; }
        await _main.RunAsync("État des serveurs", "Get-ServerStatus", l.Select(p => p.Name).ToList(), new { }, false, 6);
        Fill();
    }

    async void AddServer()
    {
        var n = InputDialog.Ask(_main, "Ajouter un serveur", "Nom du serveur dans le domaine (pas son adresse IP)", "")?.Trim();
        if (string.IsNullOrEmpty(n)) return;
        if (n.Length > 200 || !n.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.' or '_') || IPAddress.TryParse(n, out _)) { MessageBox.Show(_main, "Nom de serveur invalide.", "Serveurs"); return; }
        var p = _main.Store.GetOrAdd(n);
        if (p.Os.Length == 0) p.Os = "Windows Server";
        if (!App.Demo) _main.Store.SaveParc();
        Fill();
        if (!_main.IsBusy) await ReadAsync(new() { p });
    }

    async Task ReadNasAsync()
    {
        if (_main.Store.Nas.Count == 0) { MessageBox.Show(_main, "Ajoutez d'abord un NAS.", "NAS"); return; }
        await _main.ReadNasAsync(_main.Store.Nas.ToList());
        Fill();
    }

    async void AddNas()
    {
        var ip = InputDialog.Ask(_main, "Ajouter un NAS", "Adresse IP du NAS (QNAP ou Synology)", "")?.Trim();
        if (string.IsNullOrEmpty(ip)) return;
        if (ip.Count(c => c == '.') != 3 || !IPAddress.TryParse(ip, out _)) { MessageBox.Show(_main, $"Adresse IP invalide : {ip}", "NAS"); return; }
        var community = InputDialog.Ask(_main, "Ajouter un NAS", "Community SNMP, en lecture seule. Ce n'est pas le mot de passe du NAS. Elle est enregistrée chiffrée.", "public")?.Trim();
        if (string.IsNullOrEmpty(community)) return;
        var n = _main.Store.Nas.FirstOrDefault(x => x.Host == ip);
        if (n == null) _main.Store.Nas.Add(n = new SavedNas { Host = ip });
        n.Community = community == "public" ? "" : SavedSwitch.Protect(community);
        _main.Store.SaveNas();
        Fill();
        if (!_main.IsBusy) { await _main.ReadNasAsync(new[] { n }); Fill(); }
    }

    void RemoveNas()
    {
        if (_nas.SelectedItem is not NasRow r) { MessageBox.Show(_main, "Choisissez le NAS dans la liste.", "NAS"); return; }
        if (MessageBox.Show(_main, $"Retirer {r.Nas} de l'application ? Rien ne change sur le NAS.", "NAS", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        _main.Store.Nas.Remove(r.Source);
        _main.Store.SaveNas();
        Fill();
    }
}
