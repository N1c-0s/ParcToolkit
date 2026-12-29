using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using ParcToolkit.Network;
using ParcToolkit.Services;

namespace ParcToolkit.Views;

/// <summary>Une page par famille d'appareils : téléphones, caméras, bornes Wi-Fi.</summary>
public sealed class DevicePage : UserControl
{
    readonly MainWindow _main;
    readonly string _title, _one;
    readonly string[] _types;
    readonly DataGrid _grid;
    readonly TextBlock _count = Ui.Small("");
    readonly TextBox _filter = Ui.Named(new TextBox { Width = 200, Margin = new Thickness(0, 0, 8, 0) }, "Filtrer la liste");

    public DevicePage(MainWindow main, string title, string[] types, string one, bool phones, bool video, params (string Label, string Scan)[] searches)
    {
        (_main, _title, _types, _one) = (main, title, types, one);
        _grid = Ui.Named(new DataGrid { SelectionMode = DataGridSelectionMode.Extended }, title);
        _grid.Columns.Add(Ui.Column("Nom", nameof(NetDevice.Label), 1.1, 100));
        _grid.Columns.Add(Ui.LinkColumn("Page web", nameof(NetDevice.Ip), 0.9, 90));
        _grid.Columns.Add(Ui.Column(phones ? "Personne ou lieu" : "Emplacement", nameof(NetDevice.PlaceText), 1.2, 100));
        _grid.Columns.Add(Ui.Column("Fabricant", nameof(NetDevice.Vendor), 0.9, 80));
        _grid.Columns.Add(Ui.Column("Branché sur", nameof(NetDevice.PluggedInto), 1.2, 90));
        if (phones) _grid.Columns.Add(Ui.Column("PC derrière", nameof(NetDevice.Behind), 1.1, 90));
        _grid.Columns.Add(Ui.Column("Adresse MAC", nameof(NetDevice.Mac), 1.1, 90));
        _grid.Columns.Add(Ui.Column("Répond", nameof(NetDevice.Online), 0.6, 62));
        _grid.Columns.Add(Ui.Column("Vu le", nameof(NetDevice.SeenText), 0.8, 70));
        Ui.OnLink<NetDevice>(_grid, async d => await main.OpenWebAsync(d));
        _grid.MouseDoubleClick += (_, e) => { if (e.OriginalSource is FrameworkElement { DataContext: NetDevice d }) main.OpenDevice(d); };
        _filter.TextChanged += (_, _) => Fill();

        var bar = new WrapPanel();
        for (var i = 0; i < searches.Length; i++)
        {
            var s = searches[i];
            bar.Children.Add(Ui.Button(s.Label, () => { main.ShowPage("Scanner"); main.Scanner.Select(s.Scan); }, i == 0 ? "Primary" : null));
        }
        bar.Children.Add(Ui.Button("Qui répond ?", async () =>
        {
            var l = List();
            if (l.Count == 0) { MessageBox.Show(main, "La liste est vide.", "Parc Toolkit"); return; }
            await main.CheckOnlineAsync(l, title);
        }));
        if (video) bar.Children.Add(Ui.Button("Vidéo RTSP", () => { if (_grid.SelectedItem is not NetDevice d) MessageBox.Show(main, "Choisissez une caméra dans la liste.", "Parc Toolkit"); else if (!App.Demo) Ui.Open($"rtsp://{d.Ip}:554/"); }));
        bar.Children.Add(Ui.Button("Ajouter par adresse IP", Add));
        bar.Children.Add(Ui.Button("Exporter", Export));
        var top = Ui.Stack(8, Ui.H1(title), Ui.Small("Cliquez sur l'adresse pour ouvrir la page d'administration, double-cliquez pour ouvrir la fiche."), bar, Ui.Row(Ui.Label("Filtrer"), _filter), _count);
        top.Margin = new Thickness(0, 0, 0, 10);
        var root = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top); root.Children.Add(Empty.Over(_grid, () => _filter.Text.Trim().Length > 0
            ? Empty.Page("search", $"Rien pour « {_filter.Text.Trim()} »", "Essayez un nom, une adresse IP, un fabricant ou un emplacement.", ("Effacer le filtre", () => _filter.Text = ""))
            : Empty.Page("search", $"Aucune {one} connue".Replace("Aucune téléphone connue", "Aucun téléphone connu"), "Un scan du réseau trouve ces appareils et les range ici.", (searches[0].Label, () => { main.ShowPage("Scanner"); main.Scanner.Select(searches[0].Scan); }), ("Ajouter par adresse IP", Add))));
        Content = root;
        main.NetworkChanged += Fill;
        Fill();
    }

    List<NetDevice> List() => _main.Store.Network.Devices.Where(d => _types.Contains(d.Type) && d.Matches(_filter.Text.Trim())).OrderBy(d => LocalNet.IpKey(d.Ip)).ToList();

    void Fill()
    {
        var l = List();
        _grid.ItemsSource = l;
        var all = _main.Store.Network.Devices.Count(d => _types.Contains(d.Type));
        _count.Text = all == 0 ? "Liste vide. Cherchez sur le réseau (nmap nécessaire), ou ajoutez par adresse IP."
            : $"{l.Count} affiché(s) sur {all}." + (l.Any(d => d.Online == "Non") ? $" {l.Count(d => d.Online == "Non")} ne répond(ent) pas." : "");
    }

    void Add()
    {
        var ip = InputDialog.Ask(_main, "Ajouter : " + _one, "Adresse IP", "")?.Trim();
        if (string.IsNullOrEmpty(ip)) return;
        if (ip.Count(c => c == '.') != 3 || !IPAddress.TryParse(ip, out _)) { MessageBox.Show(_main, $"Adresse IP invalide : {ip}", "Parc Toolkit"); return; }
        var net = _main.Store.Network;
        var d = net.Devices.Where(x => x.Ip == ip).OrderByDescending(x => x.Seen).FirstOrDefault();
        if (d == null) net.Devices.Add(d = new NetDevice { Ip = ip, Seen = DateTime.Now });
        d.Type = _types[0]; d.TypeFixed = true;
        _main.NotifyNetwork();
        _main.OpenDevice(d);
    }

    void Export()
    {
        var f = new SaveFileDialog { Filter = "CSV|*.csv", FileName = $"{_title.Replace(" ", "_")}_{DateTime.Now:yyyyMMdd}.csv" };
        if (f.ShowDialog(_main) != true) return;
        try
        {
            Store.WriteCsv(f.FileName, new[] { new[] { "Nom", "IP", "Emplacement ou personne", "Type", "Fabricant", "MAC", "Branché sur", "Derrière", "Répond", "Vu le", "Note" } }
                .Concat(List().Select(d => new[] { d.Label, d.Ip, d.PlaceText, d.Type, d.Vendor, d.Mac, d.PluggedInto, d.Behind, d.Online, d.Seen.ToString("dd/MM/yyyy HH:mm"), d.Note })));
            _main.AddLog(LogLevel.Ok, "Liste exportée : " + f.FileName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _main.AddLog(LogLevel.Erreur, ex.Message); }
    }
}
