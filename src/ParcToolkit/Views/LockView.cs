using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using ParcToolkit.Services;

namespace ParcToolkit.Views;

/// <summary>Écran de verrouillage. Trois erreurs ferment l'application, pour ne pas bloquer le compte dans l'annuaire.</summary>
public sealed class LockView : UserControl
{
    const int MaxErrors = 3;
    readonly MainWindow _main;
    readonly Button _hello;
    readonly PasswordBox _password = Ui.Named(new PasswordBox { MinHeight = 42, MaxLength = 256, FontSize = 15 }, "Mot de passe Windows");
    readonly StackPanel _byPassword;
    readonly Button _other;
    readonly TextBlock _message = new() { FontSize = 14, TextWrapping = TextWrapping.Wrap, Foreground = Art.Color("#A3231B"), Visibility = Visibility.Collapsed };
    readonly TextBlock _note = Ui.Body("");
    int _errors;
    bool _busy;

    public LockView(MainWindow main)
    {
        _main = main;
        Focusable = false;
        Button Big(string t, Action a, string style) { var b = Ui.Button(t, a, style); b.MinHeight = 48; b.FontSize = 15.5; b.Margin = new Thickness(0); return b; }
        _hello = Big("Déverrouiller avec Windows", async () => await HelloAsync(), "Primary");
        var ok = Big("Déverrouiller", CheckPassword, "Primary");
        _password.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; CheckPassword(); } };
        _byPassword = Ui.Stack(10, Ui.Label("Mot de passe Windows"), _password, ok);
        _other = Ui.Button("Utiliser le mot de passe", () => ShowPassword(true), "Ghost");
        _other.Margin = new Thickness(0);
        _note.Foreground = Ui.Soft;

        var title = Ui.H1("Parc Toolkit est verrouillé");
        var root = Ui.Stack(16, new Image { Source = Art.Logo, Width = 60, Height = 60, HorizontalAlignment = HorizontalAlignment.Left },
            Ui.Stack(4, title, new TextBlock { Text = "Compte utilisé : " + (App.Demo ? @"EXEMPLE\admin.demo" : SessionLock.Account), FontSize = 14.5, Foreground = Ui.Soft, TextWrapping = TextWrapping.Wrap }),
            _message, _hello, _byPassword, _other, new Border { Height = 1, Background = Ui.Line }, _note);
        Content = new Grid
        {
            Background = Art.Color("#10263B"),
            Children = { new Border { Background = Brushes.White, CornerRadius = new CornerRadius(18), Padding = new Thickness(36), Width = 430, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Child = root } },
        };
        ShowPassword(false);
        IsVisibleChanged += (_, _) => ShowPassword(_byPassword.Visibility == Visibility.Visible);
    }

    /// <summary>Choisit le moyen disponible ; appelé à chaque verrouillage.</summary>
    public async void Start()
    {
        _errors = 0;
        _message.Visibility = Visibility.Collapsed;
        _password.Clear();
        var m = _main.Store.Settings.LockMinutes;
        _note.Text = (m > 0 ? $"Se verrouille seul après {m} minutes sans activité. " : "") + "Une action déjà lancée continue.";
        if (App.Demo) { ShowPassword(false); return; }
        ShowPassword(!await SessionLock.HelloReadyAsync());
    }

    void ShowPassword(bool on)
    {
        _hello.Visibility = _other.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        _byPassword.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        Dispatcher.BeginInvoke(() => { if (IsVisible) (on ? (UIElement)_password : _hello).Focus(); }, System.Windows.Threading.DispatcherPriority.Input);
    }

    void Say(string text) { _message.Text = text; _message.Visibility = Visibility.Visible; }

    async Task HelloAsync()
    {
        if (App.Demo) { _main.Unlock(); return; }
        if (_busy) return;
        _busy = true;
        try
        {
            switch (await SessionLock.HelloAsync(new WindowInteropHelper(_main).Handle))
            {
                case UnlockResult.Ok: _main.Unlock(); break;
                case UnlockResult.Cancelled: break;
                default: Say("Windows n'a pas pu vous reconnaître. Utilisez votre mot de passe."); ShowPassword(true); break;
            }
        }
        finally { _busy = false; }
    }

    async void CheckPassword()
    {
        if (_busy) return;
        _busy = true;
        var typed = _password.Password;
        _password.Clear();
        IsEnabled = false;
        // Hors de l'écran : un contrôleur de domaine lent ne doit pas figer la fenêtre.
        var (result, message) = await Task.Run(() => SessionLock.CheckPassword(SessionLock.Domain, SessionLock.User, typed));
        IsEnabled = true;
        _busy = false;
        if (result == UnlockResult.Ok) { _main.Unlock(); return; }
        if (result == UnlockResult.Wrong && ++_errors >= MaxErrors)
        {
            IsEnabled = false;
            Say("Trois erreurs : l'application se ferme." + (_main.IsBusy ? " L'action en cours se termine d'abord." : ""));
            _main.CloseWhenIdle();
            return;
        }
        Say(result == UnlockResult.Wrong ? $"{message} Encore {MaxErrors - _errors} essai(s) avant la fermeture de l'application." : message);
        _password.Focus();
    }
}
