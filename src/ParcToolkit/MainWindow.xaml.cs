using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ParcToolkit.Services;
using ParcToolkit.Views;

namespace ParcToolkit;

public partial class MainWindow : Window
{
    public Store Store { get; } = new(App.Demo);
    readonly ObservableCollection<LogEntry> _log = new();
    readonly Dictionary<string, UserControl> _pages = new();
    CancellationTokenSource? _cts;

    /// <summary>Réponse JSON d'un poste (services, processus…), pour la fiche ouverte.</summary>
    public event Action<string, string, JsonElement>? Data;
    public event Action<Poste>? PosteChanged;
    public event Action? NetworkChanged;

    public MainWindow()
    {
        InitializeComponent();
        var v = Assembly.GetExecutingAssembly().GetName().Version;
        VersionText.Text = $"Version {v?.ToString(3)}" + (App.Demo ? " · démonstration" : "");
        AccountText.Text = $"Compte utilisé :\n{Environment.UserDomainName}\\{Environment.UserName}";
        LogList.ItemsSource = _log;

        _pages["Parc"] = new ParcPage(this);
        _pages["Fiche"] = new FichePage(this);
        _pages["Scanner"] = new ScannerPage(this);
        _pages["Switchs"] = new SwitchPage(this);
        _pages["Maintenance"] = new MaintenancePage(this);
        _pages["Journal"] = new JournalPage(this);
        _pages["Réglages"] = new SettingsPage(this);
        foreach (var n in _pages.Keys) Nav.Items.Add(new ListBoxItem { Content = n, Tag = n });
        Nav.SelectedIndex = 0;

        foreach (var p in Store.Problems) AddLog(LogLevel.Attention, p);
        AddLog(LogLevel.Info, App.Demo ? "Mode démonstration : postes fictifs, aucune action n'est lancée." : $"{Store.Postes.Count} fiche(s) chargée(s).");
        Closing += (_, e) =>
        {
            if (_cts != null && MessageBox.Show(this, "Une action est en cours. Quitter quand même ?", "Parc Toolkit", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) { e.Cancel = true; return; }
            _cts?.Cancel();
            Store.SaveParc();
            Store.SaveNetwork();
        };
        if (App.CaptureDir != null) Loaded += async (_, _) => await CaptureAsync(App.CaptureDir);
    }

    // ---------------------------------------------------------------- Navigation
    void Nav_SelectionChanged(object sender, SelectionChangedEventArgs e) { if (Nav.SelectedItem is ListBoxItem { Tag: string k }) Page.Content = _pages[k]; }

    public void ShowPage(string key)
    {
        foreach (var i in Nav.Items.OfType<ListBoxItem>()) if (Equals(i.Tag, key)) i.IsSelected = true;
    }

    public void OpenFiche(Poste p) { ((FichePage)_pages["Fiche"]).Show(p); ShowPage("Fiche"); }

    void SearchBox_KeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) Search(); }
    void Search_Click(object sender, RoutedEventArgs e) => Search();

    void Search()
    {
        var q = SearchBox.Text.Trim();
        if (q.Length == 0) return;
        var hits = Store.Find(q) is { } exact ? new List<Poste> { exact } : Store.Postes.Where(p => p.Matches(q)).ToList();
        if (hits.Count == 1) { OpenFiche(hits[0]); return; }
        if (hits.Count == 0)
        {
            // Pas un poste : téléphone, caméra, imprimante… vu par le scanner, sinon par un switch.
            if (Store.Network.Devices.Any(d => d.Matches(q))) { ((ScannerPage)_pages["Scanner"]).SetFilter(q); ShowPage("Scanner"); return; }
            if (Store.Network.Ports.Any(p => p.Matches(q))) { ((SwitchPage)_pages["Switchs"]).SetFilter(q); ShowPage("Switchs"); return; }
        }
        ((ParcPage)_pages["Parc"]).SetFilter(q);
        ShowPage("Parc");
        AddLog(hits.Count == 0 ? LogLevel.Attention : LogLevel.Info, hits.Count == 0 ? $"« {q} » : introuvable. Lancez un inventaire, un scan réseau ou un relevé des switchs pour compléter ce que l'application connaît." : $"« {q} » : {hits.Count} fiches.");
    }

    // ---------------------------------------------------------------- Journal en direct
    public void AddLog(LogLevel level, string message, string computer = "")
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(() => AddLog(level, message, computer)); return; }
        var e = new LogEntry(DateTime.Now, computer, level, message);
        _log.Add(e);
        if (_log.Count > 5000) _log.RemoveAt(0);
        LogList.ScrollIntoView(e);
    }

    void CopyLog_Click(object sender, RoutedEventArgs e)
    {
        var sb = new StringBuilder();
        foreach (var l in _log) sb.AppendLine($"{l.TimeText} [{l.LevelText}] {l.Text}");
        try { Clipboard.SetText(sb.ToString()); } catch (System.Runtime.InteropServices.COMException) { AddLog(LogLevel.Attention, "Presse-papiers occupé, réessayez."); }
    }
    void ClearLog_Click(object sender, RoutedEventArgs e) => _log.Clear();
    void Cancel_Click(object sender, RoutedEventArgs e) => _cts?.Cancel();

    // ---------------------------------------------------------------- Exécution
    public List<Poste> Checked => Store.Postes.Where(p => p.Checked).ToList();

    /// <summary>Lance une action sur des postes en parallèle. record : l'inscrire au journal.</summary>
    public async Task RunAsync(string title, string engine, IReadOnlyList<string> computers, object args, bool record, int? throttle = null)
    {
        if (App.Demo) { AddLog(LogLevel.Info, $"Démonstration : « {title} » n'est pas lancé."); return; }
        if (_cts != null) { MessageBox.Show(this, "Une action est déjà en cours.", "Parc Toolkit"); return; }
        if (computers.Count == 0) { MessageBox.Show(this, "Cochez au moins un poste dans la page Parc.", "Parc Toolkit"); return; }
        _cts = new CancellationTokenSource();
        CancelButton.IsEnabled = true;
        var done = 0;
        var pending = new HashSet<string>(computers, StringComparer.OrdinalIgnoreCase);
        var last = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        void Busy() => BusyText.Text = computers.Count == 1 ? title + "…" : $"{title} : {done} / {computers.Count}";
        void Record(string pc, string status, string details)
        {
            if (record) Store.AddJournal(new JournalEntry { Time = DateTime.Now, Technician = Store.Settings.Technician, Computer = pc, Action = title, Status = status, Details = details });
        }
        Busy();
        AddLog(LogLevel.Info, $"▶ {title}" + (computers.Count > 1 ? $" sur {computers.Count} postes" : ""), computers.Count == 1 ? computers[0] : "");
        void OnLine(EngineLine l)
        {
            if (l.Kind == "DONE")
            {
                if (!pending.Remove(l.Computer)) return;
                done++;
                Busy();
                Record(l.Computer, l.Text, last.GetValueOrDefault(l.Computer, ""));
                if (Store.Find(l.Computer) is { } p) { p.Changed(); PosteChanged?.Invoke(p); }
                return;
            }
            if (l.Kind == "JSON") { OnJson(l.Computer, l.Text); return; }
            var level = l.Kind switch { "OK" => LogLevel.Ok, "ATTENTION" => LogLevel.Attention, "ERREUR" => LogLevel.Erreur, _ => LogLevel.Info };
            if (level != LogLevel.Info) last[l.Computer] = l.Text;
            AddLog(level, l.Text, l.Computer);
        }
        try
        {
            await Engine.RunAsync(engine, computers, args, throttle ?? Store.Settings.Throttle, l => Dispatcher.BeginInvoke(() => OnLine(l)), _cts.Token);
            // Laisse passer les dernières lignes déjà en file avant de faire le bilan.
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
            foreach (var pc in pending) Record(pc, _cts.IsCancellationRequested ? "ARRÊTÉE" : "ERREUR", "Pas de résultat reçu.");
            if (_cts.IsCancellationRequested) AddLog(LogLevel.Attention, "Arrêté ici. Une commande déjà reçue par un poste peut s'y terminer.");
        }
        catch (Exception ex) { AddLog(LogLevel.Erreur, ex.Message); }
        finally
        {
            _cts.Dispose();
            _cts = null;
            CancelButton.IsEnabled = false;
            BusyText.Text = "";
            try { Store.SaveParc(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AddLog(LogLevel.Erreur, "Fiches non enregistrées : " + ex.Message); }
        }
    }

    /// <summary>Travail réseau fait depuis ce PC (nmap, SNMP) : une seule action à la fois, bouton Arrêter actif.</summary>
    public async Task RunLocalAsync(string title, Func<IProgress<string>, CancellationToken, Task<(string Status, string Details)>> work)
    {
        if (App.Demo) { AddLog(LogLevel.Info, $"Démonstration : « {title} » n'est pas lancé."); return; }
        if (_cts != null) { MessageBox.Show(this, "Une action est déjà en cours.", "Parc Toolkit"); return; }
        _cts = new CancellationTokenSource();
        CancelButton.IsEnabled = true;
        BusyText.Text = title + "…";
        AddLog(LogLevel.Info, "▶ " + title);
        string status, details;
        try
        {
            (status, details) = await work(new Progress<string>(p => { if (_cts != null) BusyText.Text = $"{title} : {p}"; }), _cts.Token);
            if (_cts.IsCancellationRequested) status = "ARRÊTÉE";
            Store.Network.Refresh();
            Store.SaveNetwork();
        }
        catch (Exception ex) { (status, details) = ("ERREUR", ex.Message); }
        finally { _cts.Dispose(); _cts = null; CancelButton.IsEnabled = false; BusyText.Text = ""; }
        AddLog(status switch { "OK" => LogLevel.Ok, "ERREUR" => LogLevel.Erreur, _ => LogLevel.Attention }, details);
        Store.AddJournal(new JournalEntry { Time = DateTime.Now, Technician = Store.Settings.Technician, Computer = "Réseau", Action = title, Status = status, Details = details });
        NetworkChanged?.Invoke();
    }

    public void NotifyNetwork() { Store.Network.Refresh(); Store.SaveNetwork(); NetworkChanged?.Invoke(); }

    void OnJson(string computer, string text)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            var j = doc.RootElement;
            var kind = j.GetProperty("Kind").GetString();
            if (kind == "ad")
            {
                var n = 0;
                foreach (var c in j.GetProperty("Computers").EnumerateArray())
                {
                    var name = c.GetProperty("Name").GetString() ?? "";
                    if (name.Length == 0) continue;
                    var known = Store.Find(name);
                    var p = known ?? Store.GetOrAdd(name);
                    if (known == null) n++;
                    p.Os = c.GetProperty("Os").GetString() ?? "";
                    p.Ou = c.GetProperty("Ou").GetString() ?? "";
                    p.Description = c.GetProperty("Description").GetString() ?? "";
                    p.LastLogon = c.GetProperty("LastLogon").GetString() ?? "";
                    p.Changed();
                }
                AddLog(LogLevel.Ok, $"{n} nouvelle(s) fiche(s).");
                return;
            }
            if (Store.Find(computer) is not { } poste) return;
            if (kind == "test")
            {
                poste.State = j.GetProperty("State").GetString() ?? "";
                poste.User = j.GetProperty("User").GetString() ?? "";
                if (j.GetProperty("Ip").GetString() is { Length: > 0 } ip) poste.Ip = ip;
                poste.Tested = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
            }
            else if (kind == "inventory")
            {
                poste.Inventory = j.Deserialize<Inventory>();
                poste.State = "Prêt";
                poste.User = poste.Inventory?.User ?? "";
                poste.Tested = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
            }
            else Data?.Invoke(computer, kind ?? "", j);
            poste.Changed();
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException) { AddLog(LogLevel.Erreur, "Réponse illisible : " + ex.Message, computer); }
    }

    /// <summary>Action du catalogue : questions, confirmation avec la liste des postes, exécution.</summary>
    public async Task RunActionAsync(ActionDef a, IReadOnlyList<Poste> postes)
    {
        if (postes.Count == 0) { MessageBox.Show(this, "Cochez au moins un poste dans la page Parc.", "Parc Toolkit"); return; }
        var args = new Dictionary<string, object>(a.Args);
        foreach (var i in a.Inputs)
        {
            var v = InputDialog.Ask(this, a.Title, i.Label, i.Default)?.Trim();
            if (v == null) return;
            if (v.Length == 0) { MessageBox.Show(this, "Cette valeur est obligatoire.", "Parc Toolkit"); return; }
            if (i.Key == "Minutes")
            {
                if (!int.TryParse(v, out var min) || min is < 1 or > 1440) { MessageBox.Show(this, "Indiquez un nombre entre 1 et 1440.", "Parc Toolkit"); return; }
                args[i.Key] = min;
            }
            else args[i.Key] = v;
        }
        var names = postes.Select(p => p.Name).ToList();
        if (a.Confirm != null)
        {
            var effect = a.Confirm;
            foreach (var (k, v) in args) effect = effect.Replace("{" + k + "}", v.ToString());
            if (ConfirmDialog.Ask(this, a.Title, effect, names, a.Danger) is not { } chosen) return;
            names = chosen;
        }
        await RunAsync(a.Title, a.Engine, names, args, true);
    }

    public Task TestAsync(IReadOnlyList<Poste> l) => RunAsync("Test de connexion", "Test-Poste", l.Select(p => p.Name).ToList(), new { }, false, 24);
    public Task InventoryAsync(IReadOnlyList<Poste> l) => RunAsync("Inventaire", "Get-Inventory", l.Select(p => p.Name).ToList(), new { }, true);

    public async Task WinRmAsync(IReadOnlyList<Poste> l, bool enable)
    {
        if (l.Count == 0) { MessageBox.Show(this, "Cochez au moins un poste dans la page Parc.", "Parc Toolkit"); return; }
        var addr = (Store.Settings.AdminAddresses ?? "").Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries);
        var effect = enable
            ? "PsExec se connecte avec votre compte, active WinRM en SYSTEM, puis l'application vérifie la connexion.\n" +
              (addr.Length > 0 ? $"Pare-feu des postes : WinRM accessible seulement depuis {string.Join(", ", addr)}. Un poste où WinRM servait déjà à un autre serveur ne répondra plus à ce serveur." : "Pare-feu : aucune restriction d'adresse (voir Réglages).")
            : "WinRM sera arrêté et fermé dans le pare-feu. L'application ne pourra plus agir sur ces postes. Les serveurs sont ignorés.";
        var title = enable ? "Activer WinRM (PsExec)" : "Désactiver WinRM (PsExec)";
        if (ConfirmDialog.Ask(this, title, effect, l.Select(p => p.Name).ToList(), !enable) is not { } names) return;
        if (App.Demo) return;
        if (await PsExecTool.GetAsync(this) is not { } psexec) return;
        await RunAsync(title, enable ? "Enable-WinRm" : "Disable-WinRm", names, new { PsExec = psexec, Addresses = addr }, true, 4);
    }

    // ---------------------------------------------------------------- Captures de contrôle
    async Task CaptureAsync(string dir)
    {
        Directory.CreateDirectory(dir);
        async Task Shot(string name)
        {
            await Task.Delay(400);
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
            var b = new RenderTargetBitmap((int)Root.ActualWidth, (int)Root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            b.Render(Root);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(b));
            using var f = File.Create(Path.Combine(dir, name + ".png"));
            enc.Save(f);
        }
        await Shot("1-parc");
        OpenFiche(Store.Find("PC-COMPTA-04")!);
        await Shot("2-fiche");
        ShowPage("Scanner"); await Shot("3-scanner");
        ShowPage("Switchs"); await Shot("4-switchs");
        ((SwitchPage)_pages["Switchs"]).ShowSetup(); await Shot("5-snmp");
        ShowPage("Maintenance"); await Shot("6-maintenance");
        ShowPage("Journal"); await Shot("7-journal");
        ShowPage("Réglages"); await Shot("8-reglages");
        Application.Current.Shutdown();
    }
}
