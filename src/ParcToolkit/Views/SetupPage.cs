using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using ParcToolkit.Services;

namespace ParcToolkit.Views;

/// <summary>Prépare un ou plusieurs PC neufs : les étapes d'un profil, dans l'ordre, puis un bilan par PC.</summary>
public sealed class SetupPage : UserControl
{
    readonly MainWindow _main;
    readonly ListBox _list = Ui.Named(new ListBox { Style = (Style)Application.Current.FindResource("PlainList"), DisplayMemberPath = nameof(SetupProfile.Name), MinHeight = 120, FontSize = 14 }, "Profils");
    readonly StackPanel _steps = new();
    readonly StackPanel _report = new();
    readonly TextBlock _target = Ui.Body("");
    readonly TextBlock _title = Ui.H2("");
    Button? _go;
    bool _running;

    sealed record Line(string Step, string Status, string Detail);
    readonly Dictionary<string, List<Line>> _done = new(StringComparer.OrdinalIgnoreCase);

    public SetupPage(MainWindow main)
    {
        _main = main;
        void Target()
        {
            var l = main.Checked;
            _target.Text = l.Count == 0 ? "Aucun PC coché. Cochez-les dans Parc, ou ajoutez le nouveau par son nom." : $"Sur {l.Count} PC coché(s) : {string.Join(", ", l.Take(8).Select(p => p.Name))}{(l.Count > 8 ? "…" : "")}";
        }
        Poste.CheckedChanged += Target;
        main.Store.Postes.CollectionChanged += (_, _) => Target();
        Target();
        _list.SelectionChanged += (_, _) => Steps();

        var left = Ui.Stack(8, Ui.H2("Profils"), _list,
            new WrapPanel { Children = { Ui.Button("Nouveau", New), Ui.Button("Copier", Copy) } }, new WrapPanel { Children = { Ui.Button("Renommer", Rename), Ui.Button("Supprimer", Remove) } });
        left.Width = 226; left.Margin = new Thickness(0, 0, 18, 0);

        _title.FontSize = 18;
        _go = Ui.Button("Préparer ces PC", async () => await RunAsync(), "Primary");
        var add = Ui.MenuButton("Ajouter une étape", m =>
        {
            m.Item("Installer un logiciel (MSI ou EXE)…", () => { if (DeployDialog.Ask(main, Array.Empty<Poste>()) is { } o) Add(new SetupStep { Kind = "software", Files = o.Files, Arguments = o.Arguments }); });
            m.Item("Installer AnyDesk", () => Add(new SetupStep { Kind = "anydesk" }));
            var names = main.Scripts.Names.ToList();
            if (names.Count > 0) { m.Items.Add(new Separator()); foreach (var n in names) m.Item($"Script « {n} »", () => Add(new SetupStep { Kind = "script", Key = n })); }
            m.Items.Add(new Separator());
            foreach (var a in SetupActions.All) m.Item(a.Title, () => Add(SetupActions.Act(a.Key)), a.Detail);
        });
        var right = Ui.Stack(12, Ui.Card(Ui.Stack(8, _title, _steps, new WrapPanel { Children = { add } })),
            Ui.Card(Ui.Stack(10, _target, new WrapPanel { Children = { _go, Ui.Button("Ajouter un PC par son nom", main.AddPoste) } }, Ui.Small("Le PC doit déjà être dans le domaine et allumé. Si WinRM est fermé, l'application passe par PsExec. Une étape qui échoue n'arrête pas les suivantes."))), _report);
        var body = new DockPanel { Children = { left, right } };
        DockPanel.SetDock(left, Dock.Left);
        Content = Ui.Titled(Ui.Stack(8, Ui.H1("Préparer un nouveau PC"), body));
        Fill(main.Store.Profiles.FirstOrDefault());
    }

    List<SetupProfile> All => _main.Store.Profiles;
    SetupProfile? Current => _list.SelectedItem as SetupProfile;
    void Save() => _main.Store.SaveProfiles();

    void Fill(SetupProfile? select) { _list.ItemsSource = null; _list.ItemsSource = All; _list.SelectedItem = select; Steps(); }

    string? AskName(string title, string initial)
    {
        var n = InputDialog.Ask(_main, title, "Nom du profil, par exemple « Comptabilité » ou « Atelier »", initial)?.Trim();
        if (string.IsNullOrEmpty(n)) return null;
        if (All.Any(p => p != Current && p.Name.Equals(n, StringComparison.CurrentCultureIgnoreCase)) || title != "Renommer le profil" && All.Any(p => p.Name.Equals(n, StringComparison.CurrentCultureIgnoreCase))) { MessageBox.Show(_main, "Ce nom est déjà pris.", title); return null; }
        return n.Length > 60 ? n[..60] : n;
    }
    void New() { if (AskName("Nouveau profil", "") is { } n) { var p = new SetupProfile { Name = n }; All.Add(p); Save(); Fill(p); } }
    void Copy()
    {
        if (Current is not { } c || AskName("Copier le profil", c.Name + " (copie)") is not { } n) return;
        var p = new SetupProfile { Name = n, Steps = c.Steps.Select(s => new SetupStep { Kind = s.Kind, Key = s.Key, Arguments = s.Arguments, Files = s.Files.ToList() }).ToList() };
        All.Add(p); Save(); Fill(p);
    }
    void Rename() { if (Current is { } c && AskName("Renommer le profil", c.Name) is { } n) { c.Name = n; Save(); Fill(c); } }
    void Remove()
    {
        if (Current is not { } c || MessageBox.Show(_main, $"Supprimer le profil « {c.Name} » ? Les logiciels et les scripts eux-mêmes ne sont pas touchés.", "Profils", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        All.Remove(c); Save(); Fill(All.FirstOrDefault());
    }
    void Add(SetupStep s)
    {
        if (Current is not { } c) { MessageBox.Show(_main, "Créez d'abord un profil.", "Profils"); return; }
        if (s.Kind is not "software" && c.Steps.Any(x => x.Kind == s.Kind && x.Key == s.Key)) { MessageBox.Show(_main, "Cette étape est déjà dans le profil.", "Profils"); return; }
        // Le redémarrage reste toujours la dernière étape.
        var last = c.Steps.FindIndex(x => x.Key == "restart" && x.Kind == "action");
        if (last >= 0) c.Steps.Insert(last, s); else c.Steps.Add(s);
        Save(); Steps();
    }

    /// <summary>Ce qui empêcherait l'étape de marcher, vu d'ici ; vide si tout est là.</summary>
    string Problem(SetupStep s)
    {
        if (App.Demo) return "";
        var set = _main.Store.Settings;
        return s.Kind switch
        {
            "software" => s.Files.Count == 0 ? "Aucun fichier." : s.Files.FirstOrDefault(f => !File.Exists(f)) is { } f ? "Fichier introuvable : " + f : "",
            "anydesk" => !File.Exists(set.AnyDeskInstaller) ? "Choisissez d'abord le fichier AnyDesk : page Parc ou fiche, « Installer AnyDesk »." : set.AnyDeskSecret.Length > 0 && !Readable(set.AnyDeskSecret) ? "Le mot de passe AnyDesk a été retenu avec un autre compte Windows : saisissez-le de nouveau." : "",
            "script" => _main.Scripts.CodeOf(s.Key) is null ? "Ce script n'existe plus dans la page Scripts." : "",
            _ => SetupActions.Find(s.Key) is null ? "Action inconnue." : s.Key == "rdp" && Addresses.Length == 0 ? "Indiquez les adresses d'administration dans Réglages." : "",
        };
    }
    static bool Readable(string secret) { try { SavedSwitch.Unprotect(secret); return true; } catch (Exception ex) when (ex is CryptographicException or FormatException) { return false; } }
    string[] Addresses => (_main.Store.Settings.AdminAddresses ?? "").Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries);

    void Steps()
    {
        _steps.Children.Clear();
        var c = Current;
        _title.Text = c?.Name ?? "Aucun profil";
        if (_go != null) _go.IsEnabled = c?.Steps.Count > 0 && !_running;
        if (c == null) { _steps.Children.Add(Ui.Body("Créez un profil par type de PC, puis ajoutez ses étapes.")); return; }
        if (c.Steps.Count == 0) _steps.Children.Add(Ui.Body("Ce profil est vide : ajoutez une première étape."));
        for (var i = 0; i < c.Steps.Count; i++)
        {
            var (n, s) = (i, c.Steps[i]);
            Button Tiny(string t, string name, Action a, bool on) { var b = Ui.Button(t, a, "Ghost"); b.Padding = new Thickness(9, 3, 9, 3); b.Margin = new Thickness(0); b.IsEnabled = on; b.ToolTip = name; return Ui.Named(b, $"{name} : {s.Title}"); }
            void Swap(int j) { (c.Steps[n], c.Steps[j]) = (c.Steps[j], c.Steps[n]); Save(); Steps(); }
            var tools = Ui.Row(Tiny("↑", "Monter", () => Swap(n - 1), n > 0), Tiny("↓", "Descendre", () => Swap(n + 1), n < c.Steps.Count - 1), Tiny("✕", "Retirer du profil", () => { c.Steps.RemoveAt(n); Save(); Steps(); }, true));
            DockPanel.SetDock(tools, Dock.Right);
            var circle = new Border { Width = 28, Height = 28, CornerRadius = new CornerRadius(14), Background = Art.Color("#DCEAF9"), Margin = new Thickness(0, 0, 13, 0), VerticalAlignment = VerticalAlignment.Center, Child = new TextBlock { Text = (n + 1).ToString(), FontWeight = FontWeights.Bold, Foreground = Art.Color("#0A4F98"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { new TextBlock { Text = s.Title, FontSize = 14.5, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis }, Ui.Small(s.Detail) } };
            if (Problem(s) is { Length: > 0 } bad) text.Children.Add(new TextBlock { Text = bad, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Art.Color("#A3231B"), TextWrapping = TextWrapping.Wrap });
            _steps.Children.Add(new Border { Background = Art.Color("#F7FAFC"), BorderBrush = Ui.Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 9, 8, 9), Margin = new Thickness(0, 0, 0, 7), Child = new DockPanel { Children = { tools, circle, text } } });
        }
    }

    async Task RunAsync()
    {
        if (Current is not { Steps.Count: > 0 } profile || _running) return;
        var postes = _main.Checked;
        if (postes.Count == 0) { MessageBox.Show(_main, "Cochez les PC à préparer dans la page Parc, ou ajoutez le nouveau par son nom.", "Préparer"); return; }
        // Copie de travail : modifier le profil pendant la préparation ne change pas ce qui est lancé.
        var steps = profile.Steps.OrderBy(s => s.Kind == "action" && s.Key == "restart" ? 1 : 0).ToList();
        if (steps.Select(s => (s.Title, Bad: Problem(s))).Where(x => x.Bad.Length > 0).ToList() is { Count: > 0 } bad) { MessageBox.Show(_main, "À corriger d'abord :\n\n" + string.Join("\n\n", bad.Select(b => $"{b.Title}\n{b.Bad}")), "Préparer", MessageBoxButton.OK, MessageBoxImage.Warning); return; }
        if (postes.Where(p => p.IsServer).Select(p => p.Name).ToList() is { Count: > 0 } servers) { MessageBox.Show(_main, $"{string.Join(", ", servers)} : c'est un serveur. La préparation est réservée aux PC, décochez-le.", "Préparer", MessageBoxButton.OK, MessageBoxImage.Warning); return; }
        var danger = steps.Any(s => s.Kind == "script" || s.Key is "restart" or "updates");
        if (ConfirmDialog.Ask(_main, $"Préparer avec « {profile.Name} »", "Dans l'ordre :\n" + string.Join("\n", steps.Select((s, i) => $"{i + 1}. {s.Title}")), postes.Select(p => p.Name).ToList(), danger) is not { } names) return;
        if (App.Demo) { ShowDemoResults(); return; }

        _running = true; Steps();
        _done.Clear(); foreach (var n in names) _done[n] = new();
        void Put(string pc, string step) { var (st, d) = _main.Results.GetValueOrDefault(pc, ("ARRÊTÉE", "Pas de résultat.")); _done[pc].Add(new Line(step, st, d)); }
        var began = _main.Batch();
        try
        {
            var ok = await _main.RunAsync("Test de connexion", "Test-Poste", names, new { }, false, 24);
            var ready = names.Where(n => _main.Store.Find(n)?.State is "Prêt" or "WinRM fermé").ToList();
            foreach (var n in names.Except(ready)) _done[n].Add(new Line("Connexion", "ERREUR", $"{_main.Store.Find(n)?.State ?? "Inconnu"} : rien n'a été fait sur ce PC."));
            Report(false);
            foreach (var s in ok ? steps : new())
            {
                if (ready.Count == 0) break;
                // Lu avant le redémarrage : ensuite le PC ne répond plus.
                if (s.Key == "restart" && s.Kind == "action") await _main.RunAsync("Inventaire", "Get-Inventory", ready, new { }, false);
                ok = await StepAsync(s, ready);
                foreach (var n in ready) Put(n, s.Title);
                Report(false);
                if (!ok) break;
            }
            if (ok && ready.Count > 0 && !steps.Any(s => s.Key == "restart" && s.Kind == "action")) await _main.RunAsync("Inventaire", "Get-Inventory", ready, new { }, false);
            if (!ok) foreach (var n in ready) foreach (var s in steps.Skip(_done[n].Count)) _done[n].Add(new Line(s.Title, "NON FAIT", "Préparation arrêtée avant cette étape."));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _main.AddLog(LogLevel.Erreur, "Préparation interrompue : " + ex.Message); }
        finally
        {
            began.Dispose();
            _running = false; Steps(); Report(true);
            var again = _done.Values.Count(l => l.Any(x => x.Status is "ERREUR" or "ARRÊTÉE" or "NON FAIT"));
            _main.Notify("Préparation", again == 0 ? $"{_done.Count} PC prêt(s)" : $"{again} PC à revoir sur {_done.Count}", again > 0);
        }
    }

    static async Task<string> HashAsync(string file) { using var s = File.OpenRead(file); return Convert.ToHexString(await SHA256.HashDataAsync(s)); }

    async Task<bool> StepAsync(SetupStep s, List<string> pcs)
    {
        const string folder = @"%SystemRoot%\@@DOSSIER@@";
        var set = _main.Store.Settings;
        switch (s.Kind)
        {
            case "software":
                return await _main.RunAsync(s.Title, "Install-Package", pcs, new { Folder = folder, File = Path.GetFileName(s.Files[0]), s.Arguments, Sha256 = await HashAsync(s.Files[0]) }, true, 4, s.Files);
            case "anydesk":
                return await _main.RunAsync(s.Title, "Install-AnyDesk", pcs, new { Folder = folder, File = Path.GetFileName(set.AnyDeskInstaller), Sha256 = await HashAsync(set.AnyDeskInstaller), Secret = set.AnyDeskSecret }, true, 4, new[] { set.AnyDeskInstaller });
            case "script":
                return await _main.RunAsync(s.Title, "Invoke-CustomScript", pcs, new { Code = _main.Scripts.CodeOf(s.Key) ?? "" }, true, minutes: 60);
        }
        var a = SetupActions.Find(s.Key)!;
        object args = s.Key switch { "rdp" => new { Enable = true, Addresses }, "updates" => new { Ids = Array.Empty<string>() }, "restart" => new { Minutes = 2, Text = "Fin de la préparation du poste : redémarrage dans 2 minutes. Enregistrez votre travail." }, _ => new { } };
        return await _main.RunAsync(a.Title, a.Engine, pcs, args, true);
    }

    void Report(bool finished)
    {
        _report.Children.Clear();
        if (_done.Count == 0) return;
        var h = Ui.H2(finished ? "Bilan" : "En cours…"); h.FontSize = 18;
        _report.Children.Add(h);
        foreach (var (pc, lines) in _done)
        {
            var bad = lines.Count(l => l.Status is "ERREUR" or "ARRÊTÉE" or "NON FAIT"); var warn = lines.Count(l => l.Status == "ATTENTION");
            var badge = Ui.Badge(!finished ? $"{lines.Count} étape(s) faite(s)" : bad > 0 ? $"{bad} étape(s) à refaire" : warn > 0 ? $"Terminé, {warn} point(s) à voir" : "Prêt à livrer", !finished ? "neutral" : bad > 0 ? "error" : warn > 0 ? "warn" : "ok");
            badge.VerticalAlignment = VerticalAlignment.Center;
            var name = Ui.H2(pc); name.Margin = new Thickness(0, 0, 12, 0); name.VerticalAlignment = VerticalAlignment.Center;
            var head = Ui.Row(name, badge);
            if (_main.Store.Find(pc) is { } p) head.Children.Add(Ui.Button("Ouvrir la fiche", () => _main.OpenFiche(p), "Ghost"));
            var card = Ui.Stack(6, head);
            foreach (var l in lines)
            {
                var (text, kind) = l.Status switch { "OK" => ("Fait", "ok"), "ATTENTION" => ("À voir", "warn"), "NON FAIT" => ("Non fait", "neutral"), "ARRÊTÉE" => ("Arrêté", "error"), _ => ("Échec", "error") };
                var b = Ui.Badge(text, kind); b.Width = 82; b.Margin = new Thickness(0, 0, 6, 5); b.VerticalAlignment = VerticalAlignment.Top; ((TextBlock)b.Child).TextAlignment = TextAlignment.Center;
                card.Children.Add(new DockPanel { Children = { b, new TextBlock { Text = l.Step + (l.Detail.Length > 0 ? " : " + l.Detail : ""), TextWrapping = TextWrapping.Wrap, FontSize = 13.5, Margin = new Thickness(8, 3, 0, 0) } } });
            }
            _report.Children.Add(Ui.Card(card, margin: new Thickness(0, 0, 0, 10)));
        }
    }

    /// <summary>Bilan fictif du mode démonstration.</summary>
    public void ShowDemoResults()
    {
        _done.Clear();
        _done["PC-ATELIER-02"] = new() { new("Actualiser les GPO", "OK", "Stratégies de groupe actualisées."), new("Installer 7z2409-x64.msi", "OK", "7z2409-x64.msi : terminé."), new("Autoriser le réveil par le réseau", "OK", "Pris en compte au prochain redémarrage."), new("Installer les mises à jour Windows", "ATTENTION", "Un redémarrage est nécessaire.") };
        _done["PC-COMPTA-04"] = new() { new("Actualiser les GPO", "OK", "Stratégies de groupe actualisées."), new("Installer 7z2409-x64.msi", "ERREUR", "Une autre installation est en cours sur le poste. Réessayez plus tard."), new("Autoriser le réveil par le réseau", "OK", "Pris en compte au prochain redémarrage."), new("Installer les mises à jour Windows", "OK", "Rien à installer.") };
        Report(true);
        Dispatcher.BeginInvoke(() => ((FrameworkElement)_report.Children[^1]).BringIntoView());
    }
}
