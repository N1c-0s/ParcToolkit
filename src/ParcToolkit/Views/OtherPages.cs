using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Microsoft.Win32;
using ParcToolkit.Services;

namespace ParcToolkit.Views;

/// <summary>Actions du catalogue sur les postes cochés.</summary>
public sealed class MaintenancePage : UserControl
{
    public MaintenancePage(MainWindow main)
    {
        var target = Ui.Body("");
        void Update()
        {
            var l = main.Checked;
            target.Text = l.Count == 0 ? "Aucun poste coché : choisissez-les dans la page Parc." : $"Agit sur {l.Count} poste(s) : {string.Join(", ", l.Take(8).Select(p => p.Name))}{(l.Count > 8 ? "…" : "")}";
        }
        Poste.CheckedChanged += Update;
        main.Store.Postes.CollectionChanged += (_, _) => Update();
        Update();
        var root = Ui.Stack(8, Ui.H1("Maintenance"), target);
        foreach (var g in Catalog.All.Concat(Catalog.Office.Where(a => !a.Single)).GroupBy(a => a.Group))
        {
            var h = Ui.H2(g.Key);
            h.Margin = new Thickness(0, 16, 0, 8);
            root.Children.Add(h);
            var wrap = new WrapPanel();
            foreach (var a in g)
            {
                var run = Ui.Button("Lancer", async () => await main.RunActionAsync(a, main.Checked), a.Danger ? "Caution" : a.Confirm == null ? null : "Primary");
                run.HorizontalAlignment = HorizontalAlignment.Left;
                System.Windows.Automation.AutomationProperties.SetName(run, "Lancer : " + a.Title);
                var body = new DockPanel();
                DockPanel.SetDock(run, Dock.Bottom);
                body.Children.Add(run);
                body.Children.Add(Ui.Stack(4, new TextBlock { Text = a.Title, FontWeight = FontWeights.SemiBold, FontSize = 15, TextWrapping = TextWrapping.Wrap }, Ui.Small(a.Description), Ui.Badge(a.Confirm == null ? "lecture seule" : a.NeedsUser ? "utilisateur connecté" : "avec confirmation", a.Confirm == null ? "ok" : "neutral")));
                var c = Ui.Card(body, margin: new Thickness(0, 0, 12, 12));
                c.Width = 320; c.Height = 158;
                wrap.Children.Add(c);
            }
            root.Children.Add(wrap);
        }
        Content = Ui.Titled(root);
    }
}

public sealed class JournalPage : UserControl
{
    public JournalPage(MainWindow main)
    {
        var filter = new TextBox { Width = 260, Margin = new Thickness(0, 0, 8, 0) };
        System.Windows.Automation.AutomationProperties.SetName(filter, "Filtrer le journal");
        var view = new ListCollectionView(main.Store.Journal)
        {
            Filter = o => { var j = (JournalEntry)o; var q = filter.Text.Trim(); return q.Length == 0 || $"{j.Computer} {j.Action} {j.Status} {j.Details} {j.Technician}".Contains(q, StringComparison.OrdinalIgnoreCase); },
        };
        filter.TextChanged += (_, _) => view.Refresh();
        var grid = new DataGrid { ItemsSource = view };
        System.Windows.Automation.AutomationProperties.SetName(grid, "Journal des actions");
        foreach (var (h, p, w) in new[] { ("Date", "TimeText", 0.9), ("Poste", "Computer", 0.9), ("Action", "Action", 1.3), ("Résultat", "Status", 0.7), ("Détail", "Details", 2.6), ("Technicien", "Technician", 0.8) })
            grid.Columns.Add(new DataGridTextColumn { Header = h, Binding = new Binding(p) { Mode = BindingMode.OneWay }, Width = new DataGridLength(w, DataGridLengthUnitType.Star) });
        var export = Ui.Button("Exporter", () =>
        {
            var d = new SaveFileDialog { Filter = "CSV|*.csv", FileName = $"Journal_{DateTime.Now:yyyyMMdd}.csv" };
            if (d.ShowDialog(main) != true) return;
            try
            {
                Store.WriteCsv(d.FileName, new[] { new[] { "Date", "Poste", "Action", "Résultat", "Détail", "Technicien" } }.Concat(view.Cast<JournalEntry>().Select(j => new[] { j.TimeText, j.Computer, j.Action, j.Status, j.Details, j.Technician })));
                main.AddLog(LogLevel.Ok, "Journal exporté : " + d.FileName);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { main.AddLog(LogLevel.Erreur, ex.Message); }
        });
        var top = Ui.Stack(8, Ui.H1("Journal"), Ui.Small("Chaque action lancée depuis cette application, poste par poste."), Ui.Row(new TextBlock { Text = "Filtrer", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) }, filter, export));
        top.Margin = new Thickness(0, 0, 0, 10);
        var root = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);
        root.Children.Add(Empty.Over(grid, () => main.Store.Journal.Count == 0
            ? Empty.Page("log", "Le journal est vide", "Chaque action que vous lancez s'inscrira ici, avec sa date et son résultat.", ("Aller au parc", () => main.ShowPage("Parc")))
            : Empty.Page("search", "Rien dans le journal pour ce filtre", "Essayez un nom de poste, une action, ou « ERREUR ».", ("Effacer le filtre", () => filter.Text = ""))));
        Content = root;
    }
}

public sealed class SettingsPage : UserControl
{
    public SettingsPage(MainWindow main)
    {
        var s = main.Store.Settings;
        var root = Ui.Stack(8, Ui.H1("Réglages"));
        TextBox Field(string label, string help, string value)
        {
            var box = new TextBox { Text = value, Width = 460, HorizontalAlignment = HorizontalAlignment.Left };
            System.Windows.Automation.AutomationProperties.SetName(box, label);
            var h = Ui.Small(help); h.MaxWidth = 760; h.HorizontalAlignment = HorizontalAlignment.Left;
            root.Children.Add(Ui.Card(Ui.Stack(4, Ui.H2(label), h, box), margin: new Thickness(0, 10, 0, 0)));
            return box;
        }
        var tech = Field("Technicien", "Nom inscrit au journal.", s.Technician);
        var lockMin = Field("Verrouillage", "Verrouiller après ce nombre de minutes sans clavier ni souris sur ce PC, de 1 à 240 ; 0 pour ne jamais verrouiller tout seul. On déverrouille avec le code PIN, l'empreinte ou le mot de passe Windows.", s.LockMinutes.ToString());
        var lockStart = new CheckBox { Content = "Demander aussi à l'ouverture de l'application", IsChecked = s.LockAtStart, Margin = new Thickness(0, 6, 0, 0) };
        ((StackPanel)lockMin.Parent).Children.Add(lockStart);
        var notify = new CheckBox { Content = "Prévenir par une notification Windows", IsChecked = s.Notify, Margin = new Thickness(0, 6, 0, 0) };
        root.Children.Add(Ui.Card(Ui.Stack(4, Ui.H2("Fin d'une action"), Ui.Small("Seulement pour une action que vous avez lancée, et si l'application est derrière une autre fenêtre. Aucune alerte automatique."), notify), margin: new Thickness(0, 10, 0, 0)));
        var addr = Field("Adresses d'administration", "Seules ces adresses pourront joindre WinRM sur les postes activés par PsExec (IP ou réseau, ex. 192.168.1.50, 192.168.10.0/24). Donnez une adresse FIXE à ce PC : si elle change, les postes ne répondront plus. Vide : pas de restriction.", s.AdminAddresses ?? "");
        var ou = Field("Limiter à une OU", "Facultatif. Exemple : OU=Postes,DC=entreprise,DC=local", s.SearchBase);
        var thr = Field("Postes traités en même temps", "De 1 à 32.", s.Throttle.ToString());
        var psx = Field("Chemin de PsExec", "Facultatif. Vide : cherché à côté de l'application, dans le PATH, puis proposé au téléchargement chez Microsoft.", s.PsExecPath);
        var nm = Field("Chemin de nmap", "Facultatif. Vide : cherché dans Program Files puis dans le PATH.", s.NmapPath);
        var ad = Field("Chemin d'AnyDesk", "Facultatif. Vide : cherché dans Program Files.", s.AnyDeskPath);
        var pc = Field("Community SNMP des imprimantes", "Lecture seule. Vide : « public », la valeur d'usine de la plupart des imprimantes.", main.Store.PrinterCommunity() is "public" ? "" : main.Store.PrinterCommunity());
        var save = Ui.Button("Enregistrer", () =>
        {
            if (!int.TryParse(lockMin.Text, out var lm) || lm is < 0 or > 240) { MessageBox.Show(main, "Verrouillage : un nombre de minutes entre 0 et 240.", "Parc Toolkit"); return; }
            if (!int.TryParse(thr.Text, out var n) || n is < 1 or > 32) { MessageBox.Show(main, "Postes en même temps : un nombre entre 1 et 32.", "Parc Toolkit"); return; }
            s.Technician = tech.Text.Trim(); s.AdminAddresses = addr.Text.Trim(); s.SearchBase = ou.Text.Trim(); s.Throttle = n; s.PsExecPath = psx.Text.Trim().Trim('"'); s.AnyDeskPath = ad.Text.Trim().Trim('"'); s.NmapPath = nm.Text.Trim().Trim('"');
            s.PrinterCommunity = SavedSwitch.Protect(pc.Text.Trim());
            s.LockMinutes = lm; s.LockAtStart = lockStart.IsChecked == true; s.Notify = notify.IsChecked == true;
            main.Store.SaveSettings();
            main.AddLog(LogLevel.Ok, "Réglages enregistrés.");
        }, "Primary");
        save.HorizontalAlignment = HorizontalAlignment.Left;
        save.Margin = new Thickness(0, 14, 0, 14);
        root.Children.Add(save);
        root.Children.Add(Ui.Small("Fiches, réglages et journal : " + Store.Dir));
        Content = Ui.Titled(root);
    }
}
