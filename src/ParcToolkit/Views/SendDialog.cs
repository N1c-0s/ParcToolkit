using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using ParcToolkit.Network;

namespace ParcToolkit.Views;

public sealed record SendOptions(List<string> Files, FileTarget Target, string Folder, bool Replace, bool FirstOnly);

/// <summary>Choix des fichiers, du dossier d'arrivée et de ce qu'on fait des fichiers déjà présents.</summary>
public sealed class SendDialog : Window
{
    readonly List<string> _files = new();
    readonly ListBox _list = Ui.Named(new ListBox { Style = (Style)Application.Current.FindResource("PlainList"), MinHeight = 60, MaxHeight = 130, FontSize = 13 }, "Fichiers à envoyer");
    readonly TextBlock _size = Ui.Small("");
    readonly IReadOnlyList<Poste> _postes;
    SendOptions? _result;

    SendDialog(IReadOnlyList<Poste> postes)
    {
        _postes = postes;
        Title = "Envoyer des fichiers";
        Width = 580; SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.NoResize; ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Brushes.White;

        var pick = Ui.Button("Choisir des fichiers…", () =>
        {
            var d = new OpenFileDialog { Multiselect = true, Title = "Fichiers à envoyer" };
            if (d.ShowDialog(this) != true) return;
            // Deux fichiers du même nom se gêneraient à l'arrivée.
            foreach (var f in d.FileNames) if (!_files.Any(x => Path.GetFileName(x).Equals(Path.GetFileName(f), StringComparison.OrdinalIgnoreCase))) _files.Add(f);
            Fill();
        });
        var clear = Ui.Button("Vider", () => { _files.Clear(); Fill(); });

        var desk = new RadioButton { Content = "Bureau commun à tous les utilisateurs du poste", IsChecked = true, GroupName = "cible" };
        var user = new RadioButton { Content = "Bureau de l'utilisateur connecté", GroupName = "cible" };
        var other = new RadioButton { Content = "Autre dossier, créé s'il manque :", GroupName = "cible" };
        var folder = Ui.Named(new TextBox { Text = @"C:\Outils", Width = 330, IsEnabled = false, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(22, 2, 0, 0) }, "Dossier d'arrivée");
        other.Checked += (_, _) => folder.IsEnabled = true;
        other.Unchecked += (_, _) => folder.IsEnabled = false;
        var replace = new CheckBox { Content = "Si un fichier existe déjà : le remplacer, en gardant l'ancien renommé en .old" };

        void Go(bool first)
        {
            var target = desk.IsChecked == true ? FileTarget.PublicDesktop : user.IsChecked == true ? FileTarget.UserDesktop : FileTarget.Folder;
            var why = _files.Count == 0 ? "Choisissez au moins un fichier." : target == FileTarget.Folder ? FileSender.CheckFolder(folder.Text.Trim()) : null;
            if (why != null) { MessageBox.Show(this, why, Title); return; }
            _result = new SendOptions(_files.ToList(), target, folder.Text.Trim(), replace.IsChecked == true, first);
            DialogResult = true;
        }
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(Ui.Button(postes.Count == 1 ? "Envoyer" : $"Envoyer aux {postes.Count} postes", () => Go(false), "Primary"));
        if (postes.Count > 1) buttons.Children.Add(Ui.Button($"Essayer sur {postes[0].Name}", () => Go(true)));
        buttons.Children.Add(new Button { Content = "Annuler", IsCancel = true });

        var names = string.Join(", ", postes.Take(12).Select(p => p.Name)) + (postes.Count > 12 ? $" et {postes.Count - 12} autres" : "");
        var root = Ui.Stack(10, Ui.H1("Envoyer des fichiers"), Ui.Small($"Vers {names}."), Ui.Row(pick, clear), _list, _size,
            Ui.H2("Où les mettre"), Ui.Stack(2, desk, user, other, folder), replace,
            Ui.Small("Sans la case cochée, un fichier déjà présent est laissé tel quel. La copie vers C:\\Windows est bloquée."), buttons);
        root.Margin = new Thickness(22);
        root.Background = Brushes.White;
        Content = root;
        Fill();
    }

    void Fill()
    {
        _list.ItemsSource = _files.Select(Path.GetFileName).ToList();
        var mb = _files.Where(File.Exists).Sum(f => new FileInfo(f).Length) / 1048576.0;
        _size.Text = _files.Count == 0 ? "Aucun fichier choisi." : $"{_files.Count} fichier(s), {mb:0.#} Mo par poste, {mb * _postes.Count:0.#} Mo au total sur le réseau.";
    }

    public static SendOptions? Ask(Window owner, IReadOnlyList<Poste> postes) { var d = new SendDialog(postes) { Owner = owner }; return d.ShowDialog() == true ? d._result : null; }

    /// <summary>Image de contrôle pour la compilation automatique.</summary>
    public static void Preview(Window owner, IReadOnlyList<Poste> postes, string file)
    {
        var d = new SendDialog(postes) { Owner = owner };
        d.Show();
        d.UpdateLayout();
        var c = (FrameworkElement)d.Content;
        var b = new RenderTargetBitmap((int)c.ActualWidth + 44, (int)c.ActualHeight + 44, 96, 96, PixelFormats.Pbgra32);
        b.Render(Ui.Flat(b));
        b.Render(c);
        d.Close();
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(b));
        using var s = File.Create(file);
        enc.Save(s);
    }
}
