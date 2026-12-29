using System;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using ParcToolkit.Services;

namespace ParcToolkit.Views;

public sealed class ReportPage : UserControl
{
    public ReportPage(MainWindow main)
    {
        var o = new ReportOptions();
        var title = Ui.Named(new TextBox { Text = o.Title, Width = 460, HorizontalAlignment = HorizontalAlignment.Left }, "Titre du rapport");
        CheckBox Box(string text, bool on, Action<bool> set) { var c = new CheckBox { Content = text, IsChecked = on }; c.Click += (_, _) => set(c.IsChecked == true); return c; }
        var make = Ui.Button("Créer le rapport", () =>
        {
            o.Title = title.Text.Trim().Length > 0 ? title.Text.Trim() : "Rapport du parc informatique";
            var d = new SaveFileDialog { Filter = "Page web|*.html", FileName = $"Rapport_parc_{DateTime.Now:yyyyMMdd}.html" };
            if (d.ShowDialog(main) != true) return;
            try { File.WriteAllText(d.FileName, ReportBuilder.Build(main.Store, o), new UTF8Encoding(true)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { main.AddLog(LogLevel.Erreur, ex.Message); return; }
            main.AddLog(LogLevel.Ok, "Rapport créé : " + d.FileName);
            Ui.Open(d.FileName);
        }, "Primary");
        make.HorizontalAlignment = HorizontalAlignment.Left;
        var root = Ui.Stack(8, Ui.H1("Rapport du parc"),
            Ui.Small("Une page à lire, imprimer ou enregistrer en PDF depuis le navigateur (Ctrl + P). Il reprend ce que l'application connaît déjà : rien n'est relu sur le réseau."),
            Ui.Card(Ui.Stack(4, Ui.H2("Titre"), title), margin: new Thickness(0, 8, 0, 0)),
            Ui.Card(Ui.Stack(2, Ui.H2("Contenu"),
                Box("Chiffres clés, versions de Windows et d'Office", o.Summary, v => o.Summary = v),
                Box("Postes à voir : disque plein, redémarrage, antivirus", o.Watch, v => o.Watch = v),
                Box("Liste détaillée des postes inventoriés", o.Computers, v => o.Computers = v),
                Box("Serveurs, machines virtuelles, copies et NAS", o.Servers, v => o.Servers = v),
                Box("Imprimantes : encres et compteurs", o.Printers, v => o.Printers = v),
                Box("Autres appareils, par type", o.Network, v => o.Network = v),
                Box("Interventions des 30 derniers jours", o.Actions, v => o.Actions = v)), margin: new Thickness(0, 8, 0, 0)),
            Ui.Card(Ui.Stack(2, Ui.H2("Confidentialité"),
                Box("Montrer le nom des utilisateurs", o.Users, v => o.Users = v),
                Ui.Small("Décochez si le rapport sort du service informatique : le service (OU) est montré à la place.")), margin: new Thickness(0, 8, 0, 0)),
            make);
        make.Margin = new Thickness(0, 14, 0, 0);
        Content = Ui.Titled(root);
    }
}
