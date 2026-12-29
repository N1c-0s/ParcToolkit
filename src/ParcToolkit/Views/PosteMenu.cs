using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ParcToolkit.Services;

namespace ParcToolkit.Views;

/// <summary>Clic droit sur un poste, ou sur plusieurs lignes choisies. N'utilise pas les cases cochées.</summary>
public static class PosteMenu
{
    public static void Fill(ContextMenu m, MainWindow main, IReadOnlyList<Poste> l)
    {
        m.Items.Clear();
        if (l.Count == 0) return;
        var p = l[0];
        var one = l.Count == 1;
        m.Items.Add(new MenuItem { Header = new TextBlock { Text = one ? p.Name : $"{l.Count} postes", FontWeight = FontWeights.Bold }, IsEnabled = false });
        void Line() => m.Items.Add(new Separator());
        if (one) m.Item("Ouvrir la fiche", () => main.OpenFiche(p));
        if (l.Any(x => x.Level == "off")) m.Item("Réveiller (allumer par le réseau)", async () => await main.WakeAsync(l));
        m.Item("Tester la connexion", async () => await main.TestAsync(l));
        m.Item("Inventorier", async () => await main.InventoryAsync(l));
        Line();
        if (one)
        {
            if (p.AnyDesk?.Id.Length > 0) m.Item("Prendre la main (AnyDesk)", () => main.OpenAnyDesk(p));
            m.Item("Bureau à distance", () => main.Launch("mstsc.exe", "/v:" + p.Name));
            m.Item("Ouvrir le disque C$", () => main.Launch("explorer.exe", $@"\\{p.Name}\C$"));
        }
        m.Item("Envoyer des fichiers…", async () => await main.SendFilesAsync(l));
        m.Item("Installer un logiciel…", async () => await main.DeployAsync(l));
        m.Item("Installer AnyDesk…", async () => await main.InstallAnyDeskAsync(l));
        var more = new MenuItem { Header = new TextBlock { Text = "Maintenance" } };
        foreach (var g in Catalog.All.GroupBy(a => a.Group))
        {
            var sub = new MenuItem { Header = new TextBlock { Text = g.Key } };
            foreach (var a in g)
            {
                var i = new MenuItem { Header = new TextBlock { Text = a.Title }, ToolTip = a.Description };
                i.Click += async (_, _) => await main.RunActionAsync(a, l);
                sub.Items.Add(i);
            }
            more.Items.Add(sub);
        }
        m.Items.Add(more);
        if (l.All(x => x.Level != "off")) m.Item("Réveiller (allumer par le réseau)", async () => await main.WakeAsync(l));
        Line();
        m.Item(one ? "Copier le nom" : "Copier les noms", () => Copy(main, string.Join(Environment.NewLine, l.Select(x => x.Name))));
        if (one && p.Ip.Length > 0) m.Item("Copier l'adresse " + p.Ip, () => Copy(main, p.Ip));
        var on = l.All(x => x.Checked);
        m.Item(on ? "Décocher" : "Cocher", () => { foreach (var x in l) x.Checked = !on; });
    }

    static void Copy(MainWindow main, string text) { try { Clipboard.SetText(text); } catch (System.Runtime.InteropServices.COMException) { main.AddLog(LogLevel.Attention, "Presse-papiers occupé, réessayez."); } }

    /// <summary>Image de contrôle pour la compilation automatique.</summary>
    public static void Preview(MainWindow main, IReadOnlyList<Poste> l, string file)
    {
        var m = new ContextMenu { PlacementTarget = main };
        Fill(m, main, l);
        m.IsOpen = true;
        m.UpdateLayout();
        var b = new RenderTargetBitmap(Math.Max(1, (int)m.ActualWidth), Math.Max(1, (int)m.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        b.Render(Ui.Flat(b)); b.Render(m);
        m.IsOpen = false;
        var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(b));
        using var s = File.Create(file); enc.Save(s);
    }
}
