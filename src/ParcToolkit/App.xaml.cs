using System;
using System.Linq;
using System.Windows;

namespace ParcToolkit;

public partial class App : Application
{
    /// <summary>--demo : parc fictif, aucune action possible, rien n'est enregistré.</summary>
    public static bool Demo { get; private set; }
    /// <summary>--capture dossier : enregistre une image de chaque page puis quitte (contrôle automatique).</summary>
    public static string? CaptureDir { get; private set; }

    /// <summary>--essai fichier : données fictives, mais vraies actions sans effet, pour le contrôle automatique.</summary>
    public static bool Trial => TrialFile != null;
    public static string? TrialFile { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var i = Array.IndexOf(e.Args, "--capture");
        if (i >= 0 && i + 1 < e.Args.Length) CaptureDir = e.Args[i + 1];
        var t = Array.IndexOf(e.Args, "--essai");
        if (t >= 0 && t + 1 < e.Args.Length) TrialFile = e.Args[t + 1];
        Demo = CaptureDir != null || Trial || e.Args.Contains("--demo");
        DispatcherUnhandledException += (_, x) =>
        {
            x.Handled = true;
            if (CaptureDir != null) { System.IO.File.WriteAllText(System.IO.Path.Combine(CaptureDir, "erreur.txt"), x.Exception.ToString()); Shutdown(1); return; }
            MessageBox.Show("Erreur inattendue : " + x.Exception.Message, "Parc Toolkit", MessageBoxButton.OK, MessageBoxImage.Error);
        };
        // Les fenêtres secondaires reprennent la police et le fond de l'application.
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler((w, _) =>
        {
            if (w is not Window x || x is MainWindow) return;
            x.FontFamily = new System.Windows.Media.FontFamily("Segoe UI Variable Text, Segoe UI");
            x.Background = System.Windows.Media.Brushes.White;
            x.Foreground = (System.Windows.Media.Brush)Resources["Ink"];
        }));
        new MainWindow().Show();
    }
}
