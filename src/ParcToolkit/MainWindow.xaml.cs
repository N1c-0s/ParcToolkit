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
using ParcToolkit.Network;
using ParcToolkit.Services;
using ParcToolkit.Views;

namespace ParcToolkit;

public partial class MainWindow : Window
{
    public Store Store { get; } = new(App.Demo);
    readonly ObservableCollection<LogEntry> _log = new();
    readonly Dictionary<string, UserControl> _pages = new();
    CancellationTokenSource? _cts;
    /// <summary>Secours par PsExec accepté pour cette session.</summary>
    bool _fallback;
    readonly LockView _lock;
    bool _closing;
    /// <summary>Postes joints par PsExec pendant l'action en cours : WinRM y reste fermé.</summary>
    readonly HashSet<string> _via = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Réponse JSON d'un poste (services, processus…), pour la fiche ouverte.</summary>
    public event Action<string, string, JsonElement>? Data;
    public event Action<Poste>? PosteChanged;
    public event Action? NetworkChanged;

    public MainWindow()
    {
        InitializeComponent();
        var v = Assembly.GetExecutingAssembly().GetName().Version;
        Logo.Source = Art.Logo;
        VersionText.Text = $"Version {v?.ToString(3)}" + (App.Demo ? " · démo" : "");
        AccountText.Text = App.Demo ? @"EXEMPLE\admin.demo" : SessionLock.Account;
        AccountText.ToolTip = "Compte utilisé : " + AccountText.Text;
        LockButton.Content = NavLabel("Verrouiller");
        LockHost.Content = _lock = new LockView(this);
        LogList.ItemsSource = _log;

        _pages["Parc"] = new ParcPage(this);
        _pages["Relevé du matin"] = new MorningPage(this);
        _pages["Fiche"] = new FichePage(this);
        _pages["Scanner"] = new ScannerPage(this);
        _pages["Imprimantes"] = new PrinterPage(this);
        _pages["Téléphones IP"] = new DevicePage(this, "Téléphones IP", new[] { "Téléphone IP", "IPBX / Serveur SIP" }, "téléphone", true, false, ("Chercher sur le réseau", "Détecter les téléphones IP (SIP, SCCP)"), ("Chercher le standard (IPBX)", "IPBX / serveurs SIP (Asterisk, 3CX, FreePBX)"));
        _pages["Caméras"] = new DevicePage(this, "Caméras", new[] { "Caméra IP" }, "caméra", false, true, ("Chercher sur le réseau", "Détecter les caméras IP et NVR"), ("Chercher en ONVIF", "Caméras ONVIF (WS-Discovery, broadcast)"));
        _pages["Bornes Wi-Fi"] = new DevicePage(this, "Bornes Wi-Fi", new[] { "Borne Wi-Fi" }, "borne Wi-Fi", false, false, ("Chercher sur le réseau", "Détecter les bornes Wi-Fi"));
        _pages["Switchs"] = new SwitchPage(this);
        _pages["Serveurs"] = new ServerPage(this);
        _pages["Utilisateurs"] = new UsersPage(this);
        _pages["Logiciels"] = new SoftwarePage(this);
        _pages["Scripts"] = new ScriptPage(this);
        _pages["Nouveau PC"] = new SetupPage(this);
        _pages["Rapport"] = new ReportPage(this);
        _pages["Maintenance"] = new MaintenancePage(this);
        _pages["Journal"] = new JournalPage(this);
        _pages["Réglages"] = new SettingsPage(this);
        foreach (var (group, pages) in new[] {
            ("Parc", new[] { "Parc", "Relevé du matin", "Fiche", "Utilisateurs", "Serveurs" }),
            ("Réseau", new[] { "Imprimantes", "Téléphones IP", "Caméras", "Bornes Wi-Fi", "Switchs", "Scanner" }),
            ("Outils", new[] { "Nouveau PC", "Logiciels", "Maintenance", "Scripts", "Rapport", "Journal", "Réglages" }) })
        {
            Nav.Items.Add(new ListBoxItem { Content = group, IsEnabled = false, Focusable = false });
            foreach (var n in pages) Nav.Items.Add(Ui.Named(new ListBoxItem { Content = NavLabel(n), Tag = n }, n));
        }
        ShowPage("Parc");
        OpenLog(Store.Settings.LogOpen);
        SourceInitialized += (_, _) => TintTitleBar();
        _idle.Tick += (_, _) => { if (!Locked && Store.Settings.LockMinutes > 0 && SessionLock.Idle().TotalMinutes >= Store.Settings.LockMinutes) Lock(); };
        if (!App.Demo) _idle.Start();
        if (!App.Demo && Store.Settings.LockAtStart && !SessionLock.RunAsOther()) Lock();

        foreach (var p in Store.Problems) AddLog(LogLevel.Attention, p);
        AddLog(LogLevel.Info, App.Demo ? "Mode démonstration : postes fictifs, aucune action n'est lancée." : $"{Store.Postes.Count} fiche(s) chargée(s).");
        Closing += (_, e) =>
        {
            if (!_closing && _cts != null && MessageBox.Show(this, "Une action est en cours. Quitter quand même ?", "Parc Toolkit", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) { e.Cancel = true; return; }
            _cts?.Cancel();
            Store.SaveParc();
            Store.SaveNetwork();
        };
        if (App.CaptureDir != null) Loaded += async (_, _) => await CaptureAsync(App.CaptureDir);
    }

    // ---------------------------------------------------------------- Verrouillage
    readonly DispatcherTimer _idle = new() { Interval = TimeSpan.FromSeconds(10) };
    public bool Locked => LockHost.Visibility == Visibility.Visible;

    void Lock_Click(object sender, RoutedEventArgs e) => Lock();

    /// <summary>Cache toute l'application et referme les fenêtres ouvertes par « Annuler ». Une action en cours continue.</summary>
    public void Lock()
    {
        if (Locked) return;
        SessionLock.CloseSystemDialogs();
        foreach (var w in Application.Current.Windows.OfType<Window>().Where(w => w != this).ToList()) w.Close();
        Shell.Visibility = Visibility.Collapsed;
        LockHost.Visibility = Visibility.Visible;
        _lock.IsEnabled = true;
        _lock.Start();
    }

    public void Unlock()
    {
        LockHost.Visibility = Visibility.Collapsed;
        Shell.Visibility = Visibility.Visible;
        SearchBox.Focus();
    }

    /// <summary>Après trois erreurs : ferme, sans couper une action en cours.</summary>
    public async void CloseWhenIdle()
    {
        await Task.Delay(2500);
        while (_cts != null) await Task.Delay(1000);
        _closing = true;
        Close();
    }

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attribute, ref int value, int size);

    /// <summary>Barre de titre de la couleur du menu (Windows 11 ; sans effet ailleurs).</summary>
    void TintTitleBar()
    {
        var h = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        int back = 0x3B2610, text = 0xFFFFFF; // 0xBBVVRR
        _ = DwmSetWindowAttribute(h, 35, ref back, 4);
        _ = DwmSetWindowAttribute(h, 36, ref text, 4);
    }

    // ---------------------------------------------------------------- Navigation
    static StackPanel NavLabel(string n) => new() { Orientation = Orientation.Horizontal, Children = { Art.Icon(n), new TextBlock { Text = n, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center } } };

    void Nav_SelectionChanged(object sender, SelectionChangedEventArgs e) { if (Nav.SelectedItem is ListBoxItem { Tag: string k }) Page.Content = _pages[k]; }

    void SearchBox_TextChanged(object sender, TextChangedEventArgs e) { if (_pages.TryGetValue("Parc", out var p)) ((ParcPage)p).SetFilter(SearchBox.Text); }

    public void ShowPage(string key)
    {
        foreach (var i in Nav.Items.OfType<ListBoxItem>()) if (Equals(i.Tag, key)) i.IsSelected = true;
    }

    public void OpenFiche(Poste p) { ((FichePage)_pages["Fiche"]).Show(p); ShowPage("Fiche"); }

    public void OpenDevice(NetDevice d) { ((FichePage)_pages["Fiche"]).Show(d); ShowPage("Fiche"); }
    public void OpenUser(string login) { ((UsersPage)_pages["Utilisateurs"]).Find(login); ShowPage("Utilisateurs"); }
    public ScriptPage Scripts => (ScriptPage)_pages["Scripts"];
    public void AddPoste() => ((ParcPage)_pages["Parc"]).Add();
    public ScannerPage Scanner => (ScannerPage)_pages["Scanner"];
    public bool IsBusy => _cts != null;

    void SearchBox_KeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) Search(); }

    void Search()
    {
        var q = SearchBox.Text.Trim();
        if (q.Length == 0) return;
        var hits = Store.Find(q) is { } exact ? new List<Poste> { exact } : Store.Postes.Where(p => p.Matches(q)).ToList();
        if (hits.Count == 1) { OpenFiche(hits[0]); return; }
        if (hits.Count == 0)
        {
            // Pas un poste : téléphone, caméra, imprimante… vu par le scanner, sinon par un switch.
            if (Store.Network.Devices.Where(d => d.Matches(q)).ToList() is { Count: 1 } one) { OpenDevice(one[0]); return; }
            if (Store.Network.Devices.Any(d => d.Matches(q))) { ((ScannerPage)_pages["Scanner"]).SetFilter(q); ShowPage("Scanner"); return; }
            if (Store.Network.Ports.Any(p => p.Matches(q))) { ((SwitchPage)_pages["Switchs"]).SetFilter(q); ShowPage("Switchs"); return; }
        }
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
        LastText.Text = e.Text;
        LastText.ToolTip = $"{e.TimeText}  {e.Text}";
        (LogDot.Fill, LastText.Foreground) = level switch
        {
            LogLevel.Erreur => (Art.Color("#FF8A80"), Art.Color("#FFC2BC")),
            LogLevel.Attention => (Art.Color("#FFCC70"), Art.Color("#FFE0A8")),
            _ => (Art.Color("#5FD09A"), Art.Color("#DCE7F1")),
        };
    }

    void OpenLog(bool open)
    {
        LogList.Visibility = CopyLogButton.Visibility = ClearLogButton.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        LogButton.Content = open ? "Réduire" : "Voir le détail";
        if (open && _log.Count > 0) LogList.ScrollIntoView(_log[^1]);
    }

    void Log_Click(object sender, RoutedEventArgs e)
    {
        Store.Settings.LogOpen = LogList.Visibility != Visibility.Visible;
        OpenLog(Store.Settings.LogOpen);
        Store.SaveSettings();
    }

    /// <summary>Fin d'une action : les listes peuvent se retrier.</summary>
    public event Action? Finished;
    void Busy(bool on)
    {
        CancelButton.IsEnabled = on;
        CancelButton.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        if (!on) { BusyText.Text = ""; Finished?.Invoke(); }
    }

    void CopyLog_Click(object sender, RoutedEventArgs e)
    {
        var sb = new StringBuilder();
        foreach (var l in _log) sb.AppendLine($"{l.TimeText} [{l.LevelText}] {l.Text}");
        try { Clipboard.SetText(sb.ToString()); } catch (System.Runtime.InteropServices.COMException) { AddLog(LogLevel.Attention, "Presse-papiers occupé, réessayez."); }
    }
    void ClearLog_Click(object sender, RoutedEventArgs e) { _log.Clear(); LastText.Text = ""; }
    void Cancel_Click(object sender, RoutedEventArgs e) => _cts?.Cancel();

    // ---------------------------------------------------------------- Exécution
    public List<Poste> Checked => Store.Postes.Where(p => p.Checked).ToList();

    /// <summary>Résultat de la dernière action, par poste : OK, ATTENTION, ERREUR ou ARRÊTÉE, et la dernière ligne utile.</summary>
    public Dictionary<string, (string Status, string Detail)> Results { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Lance une action sur des postes en parallèle. record : l'inscrire au journal.</summary>
    /// <returns>true si l'action est allée au bout sans être arrêtée.</returns>
    public async Task<bool> RunAsync(string title, string engine, IReadOnlyList<string> computers, object args, bool record, int? throttle = null, IReadOnlyList<string>? files = null, int? minutes = null)
    {
        if (App.Demo) { AddLog(LogLevel.Info, $"Démonstration : « {title} » n'est pas lancé."); return false; }
        if (_cts != null) { MessageBox.Show(this, "Une action est déjà en cours.", "Parc Toolkit"); return false; }
        if (computers.Count == 0) { MessageBox.Show(this, "Cochez au moins un poste dans la page Parc.", "Parc Toolkit"); return false; }
        Results.Clear();
        var complete = false;
        var psexec = "";
        if (engine is not ("Get-AdComputers" or "Test-Poste" or "Enable-WinRm" or "Disable-WinRm") && computers.Count(c => Store.Find(c)?.State == "WinRM fermé") is > 0 and var closed)
        {
            if (!_fallback)
            {
                var a = MessageBox.Show(this, $"WinRM est fermé sur {closed} poste(s) choisi(s).\n\nPasser par PsExec pour ceux-là ? C'est plus lent, et l'antivirus peut le signaler.\n\nOui : utiliser PsExec, jusqu'à la fermeture de l'application.\nNon : essayer seulement WinRM.", title, MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
                if (a == MessageBoxResult.Cancel) return false;
                _fallback = a == MessageBoxResult.Yes;
            }
            if (_fallback)
            {
                if (await PsExecTool.GetAsync(this) is not { } exe) return false;
                psexec = exe;
                if (_cts != null) { MessageBox.Show(this, "Une action est déjà en cours.", "Parc Toolkit"); return false; }
            }
        }
        _via.Clear();
        _cts = new CancellationTokenSource();
        Busy(true);
        var done = 0;
        var pending = new HashSet<string>(computers, StringComparer.OrdinalIgnoreCase);
        var last = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        void Progress() => BusyText.Text = computers.Count == 1 ? title + "…" : $"{title} : {done} / {computers.Count}";
        void Record(string pc, string status, string details)
        {
            Results[pc] = (status, details);
            if (record) Store.AddJournal(new JournalEntry { Time = DateTime.Now, Technician = Store.Settings.Technician, Computer = pc, Action = title, Status = status, Details = details });
        }
        Progress();
        AddLog(LogLevel.Info, $"▶ {title}" + (computers.Count > 1 ? $" sur {computers.Count} postes" : ""), computers.Count == 1 ? computers[0] : "");
        void OnLine(EngineLine l)
        {
            if (l.Kind == "DONE")
            {
                if (!pending.Remove(l.Computer)) return;
                done++;
                Progress();
                Record(l.Computer, l.Text, last.GetValueOrDefault(l.Computer, ""));
                if (Store.Find(l.Computer) is { } p) { p.Changed(); PosteChanged?.Invoke(p); }
                return;
            }
            if (l.Kind == "VIA") { _via.Add(l.Computer); AddLog(LogLevel.Info, "WinRM fermé : passage par PsExec…", l.Computer); return; }
            if (l.Kind == "JSON") { OnJson(l.Computer, l.Text); return; }
            var level = l.Kind switch { "OK" => LogLevel.Ok, "ATTENTION" => LogLevel.Attention, "ERREUR" => LogLevel.Erreur, _ => LogLevel.Info };
            if (level != LogLevel.Info) last[l.Computer] = l.Text;
            AddLog(level, l.Text, l.Computer);
        }
        try
        {
            await Engine.RunAsync(engine, computers, args, throttle ?? Store.Settings.Throttle, psexec, files ?? Array.Empty<string>(), minutes ?? Engine.MinutesFor(engine), l => Dispatcher.BeginInvoke(() => OnLine(l)), _cts.Token);
            // Laisse passer les dernières lignes déjà en file avant de faire le bilan.
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
            Store.RefreshSameIp();
            foreach (var pc in pending) Record(pc, _cts.IsCancellationRequested ? "ARRÊTÉE" : "ERREUR", "Pas de résultat reçu.");
            complete = !_cts.IsCancellationRequested;
            if (!complete) AddLog(LogLevel.Attention, "Arrêté ici. Une commande déjà reçue par un poste peut s'y terminer.");
        }
        catch (Exception ex) { AddLog(LogLevel.Erreur, ex.Message); }
        finally
        {
            _cts.Dispose();
            _cts = null;
            Busy(false);
            try { Store.SaveParc(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AddLog(LogLevel.Erreur, "Fiches non enregistrées : " + ex.Message); }
        }
        return complete;
    }

    /// <summary>Travail réseau fait depuis ce PC (nmap, SNMP) : une seule action à la fois, bouton Arrêter actif.</summary>
    /// <returns>true si le travail est allé au bout sans être arrêté.</returns>
    public async Task<bool> RunLocalAsync(string title, Func<IProgress<string>, CancellationToken, Task<(string Status, string Details)>> work, bool record = true)
    {
        if (App.Demo) { AddLog(LogLevel.Info, $"Démonstration : « {title} » n'est pas lancé."); return false; }
        if (_cts != null) { MessageBox.Show(this, "Une action est déjà en cours.", "Parc Toolkit"); return false; }
        _cts = new CancellationTokenSource();
        Busy(true);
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
        finally { _cts.Dispose(); _cts = null; Busy(false); }
        AddLog(status switch { "OK" => LogLevel.Ok, "ERREUR" => LogLevel.Erreur, _ => LogLevel.Attention }, details);
        if (record) Store.AddJournal(new JournalEntry { Time = DateTime.Now, Technician = Store.Settings.Technician, Computer = "Réseau", Action = title, Status = status, Details = details });
        NetworkChanged?.Invoke();
        return status != "ARRÊTÉE";
    }

    /// <summary>Lit des imprimantes en SNMP : encres, compteur, état, et type de page web.</summary>
    public Task<bool> ReadPrintersAsync(IReadOnlyList<NetDevice> printers) => RunLocalAsync(printers.Count == 1 ? $"Relevé de {printers[0].Label}" : "Relevé des imprimantes", async (progress, ct) =>
    {
        var community = Store.PrinterCommunity();
        int done = 0, ok = 0;
        await Parallel.ForEachAsync(printers, new ParallelOptions { MaxDegreeOfParallelism = 8 }, async (d, _) =>
        {
            if (ct.IsCancellationRequested) return;
            PrinterStatus? s = null;
            var problem = "";
            var web = await WebAccess.ProbeAsync(d.Ip);
            try { s = await Task.Run(() => PrinterReader.Read(d.Ip, community)); }
            catch (SnmpException e) { problem = e.Message.StartsWith("Pas de réponse") ? web.Length > 0 ? "SNMP désactivé ou community différente" : "Éteinte ou injoignable" : e.Message; }
            catch (Exception e) { problem = e.Message; }
            await Dispatcher.InvokeAsync(() =>
            {
                if (web.Length > 0) d.Web = web;
                d.PrinterProblem = problem;
                if (s != null) { d.Printer = s; d.Seen = s.Read; d.Type = "Imprimante"; ok++; }
                else AddLog(LogLevel.Attention, problem, d.Label);
                progress.Report($"{++done} / {printers.Count}");
            });
        });
        return (ok == printers.Count ? "OK" : ok == 0 ? "ERREUR" : "ATTENTION", $"{ok} imprimante(s) lue(s) sur {printers.Count}.");
    });

    /// <summary>Lit des NAS en SNMP : place, disques, températures.</summary>
    public Task<bool> ReadNasAsync(IReadOnlyList<SavedNas> l) => RunLocalAsync("Relevé des NAS", async (progress, ct) =>
    {
        int done = 0, ok = 0;
        foreach (var n in l)
        {
            if (ct.IsCancellationRequested) break;
            progress.Report($"{++done} / {l.Count}");
            try { var c = n.ReadCommunity(); n.Status = await Task.Run(() => NasReader.Read(n.Host, c)); n.Problem = ""; ok++; }
            catch (SnmpException e) { n.Problem = e.Message.StartsWith("Pas de réponse") ? "Pas de réponse : SNMP désactivé, mauvaise community ou NAS éteint" : e.Message; AddLog(LogLevel.Attention, n.Problem, n.Host); }
            catch (Exception e) { n.Problem = e.Message; AddLog(LogLevel.Attention, e.Message, n.Host); }
        }
        Store.SaveNas();
        return (ok == l.Count ? "OK" : ok == 0 ? "ERREUR" : "ATTENTION", $"{ok} NAS lu(s) sur {l.Count}.");
    }, false);

    /// <summary>Quels appareils répondent maintenant : ping, sinon page web.</summary>
    public Task CheckOnlineAsync(IReadOnlyList<NetDevice> l, string what) => RunLocalAsync("Vérification : " + what, async (progress, ct) =>
    {
        int done = 0, up = 0;
        await Parallel.ForEachAsync(l, new ParallelOptions { MaxDegreeOfParallelism = 24 }, async (d, _) =>
        {
            if (ct.IsCancellationRequested) return;
            var ok = false;
            try { using var p = new System.Net.NetworkInformation.Ping(); ok = (await p.SendPingAsync(d.Ip, 1000)).Status == System.Net.NetworkInformation.IPStatus.Success; }
            catch (System.Net.NetworkInformation.PingException) { }
            var web = !ok || d.Web.Length == 0 ? await WebAccess.ProbeAsync(d.Ip) : "";
            await Dispatcher.InvokeAsync(() =>
            {
                if (web.Length > 0) { d.Web = web; ok = true; }
                d.Online = ok ? "Oui" : "Non";
                if (ok) { d.Seen = DateTime.Now; up++; }
                progress.Report($"{++done} / {l.Count}");
            });
        });
        return ("OK", $"{up} sur {l.Count} répondent.");
    }, false);

    /// <summary>Lit l'identifiant AnyDesk par C$, sans WinRM.</summary>
    public Task ReadAnyDeskAsync(IReadOnlyList<Poste> l) => RunLocalAsync("Lecture des identifiants AnyDesk", async (progress, ct) =>
    {
        int done = 0, found = 0, failed = 0;
        await Parallel.ForEachAsync(l, new ParallelOptions { MaxDegreeOfParallelism = 16 }, async (p, _) =>
        {
            if (ct.IsCancellationRequested) return;
            var problem = "";
            (string Id, string Alias, bool Portable) r = default;
            try { if (await AdminShare.ReachableAsync(p.Name, ct)) r = await Task.Run(() => AnyDeskConf.Read(p.Name)); else problem = "Éteint, ou partage de fichiers fermé (445 et 139)."; }
            catch (UnauthorizedAccessException) { problem = "Accès refusé au partage C$."; }
            catch (IOException e) { problem = e.Message; }
            await Dispatcher.InvokeAsync(() =>
            {
                progress.Report($"{++done} / {l.Count}");
                if (problem.Length > 0) { failed++; AddLog(LogLevel.Attention, problem, p.Name); return; }
                if (string.IsNullOrEmpty(r.Id)) { p.AnyDesk = null; AddLog(LogLevel.Info, "AnyDesk absent, ou jamais lancé.", p.Name); }
                else { found++; p.AnyDesk = new AnyDeskInfo { Id = r.Id, Alias = r.Alias, Portable = r.Portable, Version = p.AnyDesk?.Version ?? "", Running = p.AnyDesk?.Running ?? false }; AddLog(LogLevel.Ok, $"AnyDesk {r.Id}", p.Name); }
                p.Changed(); PosteChanged?.Invoke(p);
            });
        });
        Store.SaveParc();
        return (failed == 0 ? "OK" : "ATTENTION", $"{found} identifiant(s) lu(s) sur {l.Count}" + (failed > 0 ? $", {failed} poste(s) injoignable(s)." : "."));
    });

    public void OpenAnyDesk(Poste p)
    {
        if (p.AnyDesk?.Id is not { Length: > 0 } id || !id.All(char.IsAsciiDigit)) return;
        if (App.Demo) { AddLog(LogLevel.Info, $"Démonstration : ouvrirait AnyDesk vers {id}."); return; }
        var exe = new[] { Store.Settings.AnyDeskPath }.Concat(new[] { Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.ProgramFiles }.SelectMany(f =>
        {
            var root = Environment.GetFolderPath(f);
            return Directory.Exists(root) ? Directory.GetDirectories(root, "AnyDesk*").SelectMany(d => Directory.GetFiles(d, "AnyDesk*.exe")) : Array.Empty<string>();
        })).FirstOrDefault(File.Exists);
        if (exe == null) { MessageBox.Show(this, $"AnyDesk n'est pas installé sur ce PC.\n\nIdentifiant du poste : {id}\n\nSi vous utilisez la version portable, indiquez son chemin dans Réglages.", "AnyDesk"); return; }
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = false };
            psi.ArgumentList.Add(id);
            System.Diagnostics.Process.Start(psi);
            Store.AddJournal(new JournalEntry { Time = DateTime.Now, Technician = Store.Settings.Technician, Computer = p.Name, Action = "Connexion AnyDesk", Status = "OK", Details = "Ouverte vers " + id });
        }
        catch (System.ComponentModel.Win32Exception ex) { AddLog(LogLevel.Erreur, "AnyDesk : " + ex.Message, p.Name); }
    }

    /// <summary>Copie un installateur sur les postes, vérifie son empreinte, le lance sans fenêtre, puis nettoie.</summary>
    public async Task DeployAsync(IReadOnlyList<Poste> l)
    {
        if (l.Count == 0) { MessageBox.Show(this, "Cochez au moins un poste dans la page Parc.", "Parc Toolkit"); return; }
        if (DeployDialog.Ask(this, l) is not { } o) return;
        var names = (o.FirstOnly ? l.Take(1) : l).Select(p => p.Name).ToList();
        var main = Path.GetFileName(o.Files[0]);
        string hash;
        try { using var s = File.OpenRead(o.Files[0]); hash = Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(s)); }
        catch (IOException ex) { AddLog(LogLevel.Erreur, ex.Message); return; }
        if (await RunAsync("Installer " + main, "Install-Package", names, new { Folder = @"%SystemRoot%\@@DOSSIER@@", File = main, o.Arguments, Sha256 = hash }, true, 4, o.Files) && o.Refresh)
            await RunAsync("Inventaire", "Get-Inventory", names, new { }, false);
    }

    /// <summary>Installe AnyDesk s'il manque, et règle le mot de passe d'accès sans accord de l'utilisateur.</summary>
    public async Task InstallAnyDeskAsync(IReadOnlyList<Poste> l)
    {
        if (l.Count == 0) { MessageBox.Show(this, "Cochez au moins un poste.", "Parc Toolkit"); return; }
        if (AnyDeskDialog.Ask(this, l) is not { } o) return;
        var names = (o.FirstOnly ? l.Take(1) : l).Select(p => p.Name).ToList();
        string file = "", hash = "";
        if (o.File.Length > 0)
            try { file = Path.GetFileName(o.File); using var s = File.OpenRead(o.File); hash = Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(s)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AddLog(LogLevel.Erreur, ex.Message); return; }
        await RunAsync(file.Length > 0 ? "Installer AnyDesk" : "Mot de passe AnyDesk", "Install-AnyDesk", names, new { Folder = @"%SystemRoot%\@@DOSSIER@@", File = file, Sha256 = hash, o.Secret }, true, 4, file.Length > 0 ? new[] { o.File } : null);
    }

    public async Task UninstallAsync(string software, string version, IReadOnlyList<string> postes)
    {
        var extra = InputDialog.Ask(this, "Désinstaller " + software, "Options silencieuses, seulement si le programme en a besoin (souvent /S ou /VERYSILENT). Sinon, laissez vide.", "");
        if (extra == null) return;
        if (ConfirmDialog.Ask(this, "Désinstaller " + software, (version.Length > 0 ? $"Version {version}. " : "Toutes les versions de ce programme. ") + "Il sera retiré pour tous les utilisateurs du poste, sans fenêtre ni avertissement. S'il est ouvert, il peut se fermer.", postes.ToList(), true) is not { } names) return;
        if (await RunAsync("Désinstaller " + software, "Uninstall-Software", names, new { Name = software, Version = version, Arguments = extra.Trim() }, true, 6))
            await RunAsync("Inventaire", "Get-Inventory", names, new { }, false);
    }

    public async Task SetRemoteDesktopAsync(IReadOnlyList<Poste> l, bool enable)
    {
        var addr = (Store.Settings.AdminAddresses ?? "").Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries);
        if (enable && addr.Length == 0) { MessageBox.Show(this, "Indiquez d'abord les adresses d'administration dans Réglages : l'accès leur sera réservé.", "Parc Toolkit"); return; }
        var title = enable ? "Activer le Bureau à distance" : "Désactiver le Bureau à distance";
        var effect = enable
            ? $"Le Bureau à distance sera activé, avec authentification avant l'ouverture de session, et réservé à {string.Join(", ", addr)}.\nAvec ESET Endpoint Security, il faut aussi une règle ESET : entrant, TCP 3389, depuis cette adresse."
            : "Plus personne ne pourra ouvrir de Bureau à distance sur ces postes, y compris un utilisateur qui s'en sert de l'extérieur.";
        if (ConfirmDialog.Ask(this, title, effect, l.Select(p => p.Name).ToList(), !enable) is not { } names) return;
        if (await RunAsync(title, "Set-RemoteDesktop", names, new { Enable = enable, Addresses = addr }, true)) await RunAsync("Test de connexion", "Test-Poste", names, new { }, false, 24);
    }

    /// <summary>Allume des postes par le réseau, par groupes de cinq, puis attend qu'ils répondent.</summary>
    public async Task WakeAsync(IReadOnlyList<Poste> l)
    {
        if (l.Count == 0) { MessageBox.Show(this, "Cochez au moins un poste dans la page Parc.", "Parc Toolkit"); return; }
        var unknown = l.Where(p => Store.MacsOf(p).Count == 0).ToList();
        foreach (var p in unknown) AddLog(LogLevel.Attention, "Adresse MAC inconnue : il faut un inventaire ou un scan quand le poste est allumé.", p.Name);
        var known = l.Except(unknown).ToList();
        if (known.Count == 0) { MessageBox.Show(this, "L'adresse MAC de ces postes n'est pas connue.\n\nFaites un inventaire quand ils sont allumés : l'application s'en souviendra.", "Réveiller", MessageBoxButton.OK, MessageBoxImage.Information); return; }
        if (ConfirmDialog.Ask(this, "Réveiller", "Un signal d'allumage est envoyé par le réseau. Sans danger : un PC déjà allumé l'ignore.\nMarche sur les PC branchés par câble et réglés pour cela (Maintenance, « Autoriser le réveil par le réseau »), pas en Wi-Fi." + (known.Count > 5 ? "\nPar groupes de 5, pour ne pas tout démarrer d'un coup." : ""), known.Select(p => p.Name).ToList(), false) is not { } names) return;
        var targets = known.Where(p => names.Contains(p.Name)).ToList();
        var mine = WakePlan.MyNets();
        var hosts = Store.Postes.Select(p => new WakeHost(p.Name, p.Ip, p.State switch { "Prêt" => 2, "WinRM fermé" => 1, _ => 0 }, p.Inventory?.Laptop == true)).ToList();
        var sent = new List<Poste>();
        void Note(Poste p, string status, string text)
        {
            AddLog(status == "OK" ? LogLevel.Ok : status == "ERREUR" ? LogLevel.Erreur : LogLevel.Attention, text, p.Name);
            Store.AddJournal(new JournalEntry { Time = DateTime.Now, Technician = Store.Settings.Technician, Computer = p.Name, Action = "Réveiller", Status = status, Details = text });
        }
        foreach (var group in targets.Chunk(5))
        {
            // Adresse inconnue : on essaie depuis ce PC, sans promettre.
            foreach (var net in group.GroupBy(p => p.Ip.Length == 0 || WakePlan.InNets(p.Ip, mine) ? "" : p.Ip[..p.Ip.LastIndexOf('.')]))
            {
                var relays = net.Key.Length == 0 ? new List<string> { Environment.MachineName } : WakePlan.Relays(net.First().Ip, hosts, names).Take(3).ToList();
                if (relays.Count == 0) { foreach (var p in net) Note(p, "ERREUR", $"Aucun poste allumé connu dans son réseau ({net.Key}.x) pour envoyer le signal. Testez la connexion d'un PC de ce réseau, puis réessayez."); continue; }
                var macs = net.SelectMany(Store.MacsOf).Distinct().ToList();
                var ok = false;
                foreach (var relay in relays)
                {
                    if (!await RunAsync("Signal de réveil", "Send-Wake", new[] { relay }, new { Macs = macs }, false)) return;
                    if (ok = Results.TryGetValue(relay, out var res) && res.Status is "OK" or "ATTENTION") break;
                }
                if (ok) sent.AddRange(net); else foreach (var p in net) Note(p, "ERREUR", "Le signal n'a pas pu être envoyé.");
            }
            if (group.Length == 5 && sent.Count < targets.Count) await Task.Delay(TimeSpan.FromSeconds(10));
        }
        if (sent.Count == 0) return;
        var up = new HashSet<Poste>();
        var end = DateTime.Now.AddMinutes(4);
        var finished = await RunLocalAsync("Attente du démarrage", async (progress, ct) =>
        {
            while (up.Count < sent.Count && DateTime.Now < end && !ct.IsCancellationRequested)
            {
                progress.Report($"{up.Count} allumé(s) sur {sent.Count}");
                await Parallel.ForEachAsync(sent.Where(p => !up.Contains(p)).ToList(), new ParallelOptions { MaxDegreeOfParallelism = 16 }, async (p, _) =>
                {
                    var ok = false;
                    try { using var ping = new System.Net.NetworkInformation.Ping(); ok = (await ping.SendPingAsync(p.Name, 1500)).Status == System.Net.NetworkInformation.IPStatus.Success; }
                    catch (System.Net.NetworkInformation.PingException) { }
                    // Beaucoup de pare-feu refusent le ping : un partage de fichiers ouvert suffit.
                    if (!ok) ok = await AdminShare.ReachableAsync(p.Name, CancellationToken.None);
                    if (ok) lock (up) up.Add(p);
                });
                if (up.Count < sent.Count) try { await Task.Delay(8000, ct); } catch (TaskCanceledException) { }
            }
            return (up.Count == sent.Count ? "OK" : "ATTENTION", $"{up.Count} poste(s) allumé(s) sur {sent.Count}.");
        }, false);
        foreach (var p in up) Note(p, "OK", "Allumé.");
        foreach (var p in sent.Except(up)) Note(p, "ATTENTION", finished ? "Pas de réponse après 4 minutes. À vérifier : câble branché, réveil permis dans le BIOS, réglage « Autoriser le réveil par le réseau »." : "Attente arrêtée avant sa réponse.");
        if (up.Count > 0 && finished) await RunAsync("Test de connexion", "Test-Poste", up.Select(p => p.Name).ToList(), new { }, false, 24);
    }

    /// <summary>Copie de fichiers vers plusieurs postes, par C$ : WinRM n'est pas nécessaire.</summary>
    public async Task SendFilesAsync(IReadOnlyList<Poste> l)
    {
        if (l.Count == 0) { MessageBox.Show(this, "Cochez au moins un poste dans la page Parc.", "Parc Toolkit"); return; }
        if (SendDialog.Ask(this, l) is not { } o) return;
        var postes = o.FirstOnly ? l.Take(1).ToList() : l;
        await RunLocalAsync("Envoi de fichiers", async (progress, ct) =>
        {
            var sender = new FileSender();
            int done = 0, ok = 0;
            var names = string.Join(", ", o.Files.Select(Path.GetFileName));
            await Parallel.ForEachAsync(postes, new ParallelOptions { MaxDegreeOfParallelism = 4 }, async (p, _) =>
            {
                if (ct.IsCancellationRequested) return;
                var r = await AdminShare.ReachableAsync(p.Name, ct) ? await Task.Run(() => sender.SendAsync(p.Name, p.User, o.Files, o.Target, o.Folder, o.Replace, ct)) : new SendResult(false, "Éteint, ou partage de fichiers fermé (445 et 139).");
                await Dispatcher.InvokeAsync(() =>
                {
                    if (r.Ok) ok++;
                    AddLog(r.Ok ? LogLevel.Ok : LogLevel.Erreur, r.Message, p.Name);
                    Store.AddJournal(new JournalEntry { Time = DateTime.Now, Technician = Store.Settings.Technician, Computer = p.Name, Action = "Envoi de fichiers", Status = r.Ok ? "OK" : "ERREUR", Details = $"{names} : {r.Message}" });
                    progress.Report($"{++done} / {postes.Count}");
                });
            });
            return (ok == postes.Count ? "OK" : ok == 0 ? "ERREUR" : "ATTENTION", $"{ok} poste(s) servi(s) sur {postes.Count}.");
        }, false);
    }

    /// <summary>Ouvre la page d'administration d'un appareil, en http ou https selon ce qui répond.</summary>
    public async Task OpenWebAsync(NetDevice d)
    {
        if (App.Demo) { AddLog(LogLevel.Info, $"Démonstration : ouvrirait {(d.Web.Length > 0 ? d.Web : "http")}://{d.Ip}/"); return; }
        if (!System.Net.IPAddress.TryParse(d.Ip, out var ip)) return;
        if (d.Web.Length == 0) d.Web = await WebAccess.ProbeAsync(d.Ip);
        if (d.Web.Length == 0) { AddLog(LogLevel.Attention, $"Pas de page web : ni le port 80 ni le 443 ne répondent sur {d.Ip}.", d.Label); return; }
        Ui.Open($"{d.Web}://{ip}/");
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
            if (kind is "users" or "user") { Data?.Invoke(computer, kind, j); return; }
            if (Store.Find(computer) is not { } poste) return;
            if (kind == "test")
            {
                poste.State = j.GetProperty("State").GetString() ?? "";
                poste.User = j.GetProperty("User").GetString() ?? "";
                poste.RdpOpen = j.TryGetProperty("Rdp", out var rdp) ? rdp.GetBoolean() : null;
                if (j.GetProperty("Ip").GetString() is { Length: > 0 } ip) poste.Ip = ip;
                poste.Tested = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
            }
            else if (kind == "inventory")
            {
                poste.Inventory = j.Deserialize<Inventory>();
                if (!_via.Contains(computer)) poste.State = "Prêt";
                poste.User = poste.Inventory?.User ?? "";
                poste.AnyDesk = poste.Inventory?.AnyDesk;
                poste.Tested = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
            }
            else if (kind == "rdp") { if (poste.Inventory != null) poste.Inventory.RemoteDesktop = j.GetProperty("RemoteDesktop").Deserialize<RemoteDesktopInfo>(); poste.RdpOpen = null; }
            else if (kind == "server") { poste.Server = j.Deserialize<ServerInfo>(); poste.Tested = DateTime.Now.ToString("yyyy-MM-dd HH:mm"); if (!_via.Contains(computer)) poste.State = "Prêt"; }
            else if (kind == "anydesk") { poste.AnyDesk = j.GetProperty("AnyDesk").Deserialize<AnyDeskInfo>(); if (poste.Inventory != null) poste.Inventory.AnyDesk = poste.AnyDesk; }
            else if (kind == "health" && poste.Inventory is { } inv && j.Deserialize<Inventory>() is { } h)
            {
                (inv.LastBoot, inv.RebootPending, inv.User, inv.Disks, inv.PhysicalDisks, inv.Antivirus) = (h.LastBoot, h.RebootPending, h.User, h.Disks, h.PhysicalDisks, h.Antivirus);
                inv.Date = h.Date;
                poste.State = "Prêt"; poste.User = h.User; poste.Tested = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
            }
            else if (kind == "updates")
            {
                poste.PendingUpdates = j.GetProperty("Items").GetArrayLength();
                poste.UpdatesRead = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
                Data?.Invoke(computer, kind, j);
            }
            else Data?.Invoke(computer, kind ?? "", j);
            poste.Changed();
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException) { AddLog(LogLevel.Erreur, "Réponse illisible : " + ex.Message, computer); }
    }

    /// <summary>Action du catalogue : questions, confirmation avec la liste des postes, exécution.</summary>
    /// <param name="sid">Utilisateur visé par une action Office ; « connecte » = celui dont la session est ouverte.</param>
    public async Task RunActionAsync(ActionDef a, IReadOnlyList<Poste> postes, string sid = "connecte", string userName = "l'utilisateur connecté")
    {
        if (a.Single && postes.Count > 1) { MessageBox.Show(this, $"« {a.Title} » se lance sur un seul poste à la fois.", "Parc Toolkit"); return; }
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
            if (a.NeedsUser) effect += $"\n\nUtilisateur visé : {userName}.";
            foreach (var (k, v) in args) effect = effect.Replace("{" + k + "}", v.ToString());
            if (ConfirmDialog.Ask(this, a.Title, effect, names, a.Danger) is not { } chosen) return;
            names = chosen;
        }
        await RunAsync(a.Title, a.Engine, names, a.Office ? new { Sid = a.NeedsUser ? sid : "", Args = args } : args, true);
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
        // Taille normale de la fenêtre, même si l'écran de la machine de compilation est plus petit.
        Content = null;
        var canvas = new Canvas();
        canvas.Children.Add(Root);
        (Root.Width, Root.Height) = (1360, 860);
        Content = canvas;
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
        Poste[] on = Checked.ToArray();
        await Shot("01-parc");
        foreach (var p in on) p.Checked = false;
        await Shot("25-parc-sans-selection");
        foreach (var p in on) p.Checked = true;
        Lock(); await Shot("26-verrouille"); Unlock();
        ShowPage("Relevé du matin"); await Shot("02-releve");
        OpenFiche(Store.Find("PC-COMPTA-04")!);
        await Shot("03-fiche-pc");
        ((FichePage)_pages["Fiche"]).ShowTab(1); await Shot("17-fiche-office");
        ((FichePage)_pages["Fiche"]).ShowTab(0);
        ShowPage("Logiciels"); await Shot("18-logiciels");
        ShowPage("Scripts"); await Shot("19-scripts");
        AnyDeskDialog.Preview(this, Store.Postes.Take(1).ToList(), Path.Combine(dir, "21-anydesk.png"));
        ShowPage("Serveurs"); await Shot("22-serveurs");
        ((ServerPage)_pages["Serveurs"]).ShowTab(1); await Shot("27-serveurs-liste");
        ((ServerPage)_pages["Serveurs"]).ShowTab(3); await Shot("23-copies");
        ((ServerPage)_pages["Serveurs"]).ShowTab(4); await Shot("24-nas");
        ShowPage("Rapport"); await Shot("20-rapport");
        File.WriteAllText(Path.Combine(dir, "rapport.html"), ReportBuilder.Build(Store, new ReportOptions()));
        OpenDevice(Store.Network.Devices.First(d => d.Type == "Téléphone IP")); await Shot("04-fiche-telephone");
        OpenDevice(Store.Network.Devices.First(d => d.IsPrinter)); await Shot("05-fiche-imprimante");
        ShowPage("Imprimantes"); await Shot("06-imprimantes");
        ShowPage("Téléphones IP"); await Shot("13-telephones");
        ShowPage("Caméras"); await Shot("14-cameras");
        ShowPage("Bornes Wi-Fi"); await Shot("15-bornes");
        SendDialog.Preview(this, Checked, Path.Combine(dir, "16-envoi.png"));
        ShowPage("Scanner"); await Shot("07-scanner");
        ShowPage("Switchs"); await Shot("08-switchs");
        ((SwitchPage)_pages["Switchs"]).ShowSetup(); await Shot("09-snmp");
        ShowPage("Maintenance"); await Shot("10-maintenance");
        ShowPage("Journal"); await Shot("11-journal");
        ShowPage("Réglages"); await Shot("12-reglages");
        OpenLog(true); ShowPage("Parc"); await Shot("28-journal-deplie"); OpenLog(false);
        ShowPage("Utilisateurs"); await Shot("29-utilisateurs");
        ShowPage("Nouveau PC"); await Shot("30-nouveau-pc");
        ((SetupPage)_pages["Nouveau PC"]).ShowDemoResults(); await Shot("31-nouveau-pc-bilan");
        PasswordDialog.Preview(this, Path.Combine(dir, "32-mot-de-passe.png"));
        Application.Current.Shutdown();
    }
}
