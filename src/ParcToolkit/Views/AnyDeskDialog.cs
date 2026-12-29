using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using ParcToolkit.Services;

namespace ParcToolkit.Views;

public sealed record AnyDeskOptions(string File, string Secret, bool FirstOnly);

/// <summary>Installateur et mot de passe d'accès AnyDesk. Le mot de passe ne sort d'ici que chiffré.</summary>
public sealed class AnyDeskDialog : Window
{
    AnyDeskOptions? _result;

    AnyDeskDialog(MainWindow main, IReadOnlyList<Poste> postes)
    {
        var s = main.Store.Settings;
        // Installé partout : seul le mot de passe est à régler.
        var installed = postes.All(p => p.AnyDesk is { Portable: false });
        Title = installed ? "Mot de passe AnyDesk" : "Installer AnyDesk";
        Width = 560; SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.NoResize; ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = System.Windows.Media.Brushes.White;

        var path = File.Exists(s.AnyDeskInstaller) ? s.AnyDeskInstaller : "";
        var file = Ui.Body(path.Length > 0 ? path : "Aucun fichier choisi. Prenez le MSI ou l'EXE sur votre compte ou sur anydesk.com.");
        var sign = Ui.Small("");
        async void Check() => sign.Text = await DeployDialog.SignatureAsync(path);
        if (path.Length > 0 && !App.Demo) Check();
        var pick = Ui.Button("Choisir le fichier AnyDesk…", () =>
        {
            var d = new OpenFileDialog { Filter = "AnyDesk (MSI ou EXE)|*.msi;*.exe" };
            if (d.ShowDialog(this) != true) return;
            path = d.FileName; file.Text = path; sign.Text = "Vérification de la signature…";
            Check();
        });
        pick.HorizontalAlignment = HorizontalAlignment.Left;

        PasswordBox Secret(string name) => Ui.Named(new PasswordBox { MinHeight = 32, Padding = new Thickness(6, 5, 6, 5), MaxLength = 64 }, name);
        var one = Secret("Mot de passe"); var two = Secret("Confirmer le mot de passe");
        var saved = s.AnyDeskSecret.Length > 0;
        var keep = new CheckBox { Content = "Retenir ce mot de passe pour les prochains postes", IsChecked = saved };

        void Go(bool first)
        {
            void Say(string m) => MessageBox.Show(this, m, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            if (!installed && !File.Exists(path)) { Say("Choisissez le fichier d'installation AnyDesk."); return; }
            var pw = one.Password;
            if (pw != two.Password) { Say("Les deux mots de passe sont différents."); return; }
            if (pw.Length > 0 && (pw.Length < 8 || pw.Any(c => c is <= ' ' or > '~'))) { Say("Mot de passe : au moins 8 caractères, sans accent ni espace. 12 ou plus, c'est mieux."); return; }
            var secret = "";
            if (pw.Length > 0) secret = SavedSwitch.Protect(pw);
            else if (saved)
            {
                // Vérifie qu'il est lisible avec ce compte Windows avant de lancer quoi que ce soit.
                try { SavedSwitch.Unprotect(s.AnyDeskSecret); secret = s.AnyDeskSecret; }
                catch (Exception ex) when (ex is CryptographicException or FormatException) { Say("Le mot de passe retenu a été enregistré avec un autre compte Windows. Saisissez-le de nouveau."); return; }
            }
            if (secret.Length == 0)
            {
                if (installed) { Say("Saisissez un mot de passe."); return; }
                if (MessageBox.Show(this, "Sans mot de passe, l'utilisateur devra accepter chaque connexion, sauf si votre fichier AnyDesk en contient déjà un.\n\nInstaller quand même ?", Title, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            }
            s.AnyDeskInstaller = path;
            s.AnyDeskSecret = keep.IsChecked == true ? secret : "";
            main.Store.SaveSettings();
            _result = new AnyDeskOptions(installed ? "" : path, secret, first);
            DialogResult = true;
        }

        var verb = installed ? "Régler" : "Installer";
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        if (postes.Count > 1) buttons.Children.Add(Ui.Button($"Essayer sur {postes[0].Name}", () => Go(true), "Primary"));
        buttons.Children.Add(Ui.Button(postes.Count == 1 ? $"{verb} sur {postes[0].Name}" : $"{verb} sur les {postes.Count} postes", () => Go(false), postes.Count == 1 ? "Primary" : "Danger"));
        buttons.Children.Add(new Button { Content = "Annuler", IsCancel = true });

        var items = new List<UIElement> { Ui.H1(Title),
            Ui.Small((postes.Count == 1 ? "Poste : " : "Postes : ") + string.Join(", ", postes.Take(10).Select(p => p.Name)) + (postes.Count > 10 ? $" et {postes.Count - 10} autres" : "") + (installed ? "." : ". Si AnyDesk est déjà installé, seul le mot de passe est réglé.")) };
        if (!installed) items.AddRange(new UIElement[] { pick, file, sign });
        items.AddRange(new UIElement[] { Ui.H2("Mot de passe d'accès"),
            Ui.Small(saved ? "Un mot de passe est retenu : laissez vide pour l'utiliser, ou saisissez-en un nouveau." : "Avec lui, vous prenez le contrôle sans que l'utilisateur accepte."), one,
            Ui.Small("Confirmer"), two, keep,
            Ui.Small("Retenu chiffré, lisible par votre compte Windows seulement. Quiconque connaît ce mot de passe et l'identifiant peut ouvrir le poste depuis Internet : 12 caractères ou plus, et différent de vos autres mots de passe."), buttons });
        var root = Ui.Stack(9, items.ToArray());
        root.Margin = new Thickness(22);
        Content = root;
    }

    public static AnyDeskOptions? Ask(MainWindow owner, IReadOnlyList<Poste> postes) { var d = new AnyDeskDialog(owner, postes) { Owner = owner }; return d.ShowDialog() == true ? d._result : null; }

    /// <summary>Capture d'écran pour la documentation.</summary>
    public static void Preview(MainWindow owner, IReadOnlyList<Poste> postes, string file)
    {
        var d = new AnyDeskDialog(owner, postes) { Owner = owner };
        d.Show();
        d.UpdateLayout();
        var c = (FrameworkElement)d.Content;
        var b = new RenderTargetBitmap((int)c.ActualWidth + 44, (int)c.ActualHeight + 44, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        b.Render(Ui.Flat(b));
        b.Render(c);
        d.Close();
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(b));
        using var s = File.Create(file);
        enc.Save(s);
    }
}
