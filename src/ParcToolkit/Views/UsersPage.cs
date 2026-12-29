using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media.Imaging;
using ParcToolkit.Services;

namespace ParcToolkit.Views;

/// <summary>Utilisateurs de l'Active Directory : état, groupes, postes, déverrouillage et mot de passe.</summary>
public sealed class UsersPage : UserControl
{
    readonly MainWindow _main;
    readonly List<AdUser> _users = new();
    ListCollectionView _view;
    readonly TextBox _filter = Ui.Named(new TextBox { Width = 300, MinHeight = 34, VerticalContentAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0), Tag = "Nom, identifiant, service, poste" }, "Filtrer les utilisateurs");
    readonly WrapPanel _levels = new() { Margin = new Thickness(0, 6, 0, 0) };
    readonly DataGrid _grid = Ui.Named(new DataGrid { SelectionMode = DataGridSelectionMode.Single, RowHeight = 36, RowStyle = (Style)Application.Current.FindResource("PosteRow") }, "Utilisateurs");
    readonly StackPanel _detail = new();
    readonly TextBlock _note = Ui.Small("");
    FrameworkElement? _side;
    string _level = "", _read = "";

    static readonly (string Level, string Label, string Color)[] Levels = { ("err", "verrouillés ou expirés", "#C8372D"), ("warn", "mot de passe à changer", "#E39A1F"), ("ok", "actifs", "#2B8A5B"), ("off", "désactivés", "#A9B7C6") };

    sealed class ByUrgency : System.Collections.IComparer
    {
        public int Compare(object? a, object? b) => a is AdUser x && b is AdUser y ? x.LevelRank != y.LevelRank ? x.LevelRank - y.LevelRank : string.Compare(x.Name, y.Name, StringComparison.CurrentCultureIgnoreCase) : 0;
    }

    public UsersPage(MainWindow main)
    {
        _main = main;
        _view = MakeView();
        _grid.Columns.Add(Ui.Column("Nom", nameof(AdUser.Name), 1.5, 140));
        _grid.Columns.Add(Ui.Column("Identifiant", nameof(AdUser.Login), 1, 100));
        _grid.Columns.Add(Ui.Column("Service", nameof(AdUser.Service), 1.1, 90));
        _grid.Columns.Add(new DataGridTemplateColumn { Header = "État", CellTemplate = (DataTemplate)Application.Current.FindResource("StateCell"), Width = new DataGridLength(1.9, DataGridLengthUnitType.Star), MinWidth = 190, SortMemberPath = nameof(AdUser.LevelRank), CanUserSort = true });
        _grid.Columns.Add(Ui.Column("Poste", nameof(AdUser.Computers), 1.2, 110));
        _grid.SelectionChanged += (_, _) => Detail();
        _filter.TextChanged += (_, _) => Refresh();
        main.Data += (_, kind, j) =>
        {
            if (kind == "users") Load(j.GetProperty("Users").Deserialize<List<AdUser>>() ?? new());
            if (kind == "user" && j.GetProperty("User").Deserialize<AdUser>() is { } u && _users.FindIndex(x => x.Dn == u.Dn) is >= 0 and var i) { _users[i] = u; Link(); Refresh(); Select(u.Login); }
        };
        main.PosteChanged += _ => { if (!main.IsBusy) Link(); };

        var bar = new WrapPanel { Children = { Ui.Button("Lire l'Active Directory", async () => await main.RunAsync("Lecture des utilisateurs", "Get-AdUsers", new[] { "-" }, new { }, false), "Primary"), _filter, _note } };
        _note.VerticalAlignment = VerticalAlignment.Center;
        var top = Ui.Stack(8, Ui.H1("Utilisateurs"), bar, _levels);
        top.Margin = new Thickness(0, 0, 0, 10);
        var side = Ui.Scroll(_detail); side.Width = 366; side.Margin = new Thickness(14, 0, 0, 0);
        var root = new DockPanel();
        DockPanel.SetDock(top, Dock.Top); DockPanel.SetDock(side, Dock.Right);
        root.Children.Add(top); root.Children.Add(side); root.Children.Add(Empty.Over(_grid, () => _users.Count == 0
            ? Empty.Page("users", "La liste n'est pas encore lue", "Vous verrez les comptes verrouillés et les mots de passe qui expirent. La liste n'est jamais enregistrée sur ce PC.", ("Lire l'Active Directory", async () => await main.RunAsync("Lecture des utilisateurs", "Get-AdUsers", new[] { "-" }, new { }, false)))
            : Empty.Page("search", "Aucun utilisateur trouvé", "Essayez un nom, un identifiant, un service ou un nom de poste.", ("Tout afficher", () => { _level = ""; _filter.Text = ""; Refresh(); }))));
        _side = side;
        Content = root;
        if (App.Demo) { Load(DemoData.Users()); Select("c.leroy"); } else { Refresh(); Detail(); }
    }

    ListCollectionView MakeView() => new(_users) { Filter = o => o is AdUser u && u.Matches(_filter.Text.Trim()) && (_level.Length == 0 || u.Level == _level), CustomSort = new ByUrgency() };

    void Load(List<AdUser> l)
    {
        _users.Clear(); _users.AddRange(l);
        _read = DateTime.Now.ToString("HH:mm");
        Link(); Refresh();
    }

    /// <summary>Relie chaque utilisateur aux postes où il était connecté à leur dernière lecture.</summary>
    void Link()
    {
        var by = _main.Store.Postes.Where(p => p.User.Length > 0).GroupBy(p => p.UserShort, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => string.Join(", ", g.Select(p => p.Name)), StringComparer.OrdinalIgnoreCase);
        foreach (var u in _users) u.Computers = by.GetValueOrDefault(u.Login, "");
    }

    AdUser? Current => _grid.SelectedItem as AdUser;

    void Refresh()
    {
        var keep = Current?.Login;
        _view = MakeView();
        _grid.ItemsSource = _view;
        if (keep != null) _grid.SelectedItem = _users.FirstOrDefault(u => u.Login == keep && _view.Contains(u));
        _note.Text = _users.Count == 0 ? "Rien n'est lu sans votre clic." : $"{_view.Count} affiché(s) sur {_users.Count}, lu à {_read}.";
        _levels.Children.Clear();
        if (_users.Count > 0)
            foreach (var (level, label, color) in Levels)
            {
                var n = _users.Count(u => u.Level == level);
                var b = Ui.Button("", () => { _level = _level == level ? "" : level; Refresh(); }, "Ghost");
                b.Content = Ui.Row(new System.Windows.Shapes.Ellipse { Width = 10, Height = 10, Fill = Art.Color(color), VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock { Text = n.ToString(), FontSize = 18, FontWeight = FontWeights.Bold, Margin = new Thickness(8, 0, 6, 0) }, new TextBlock { Text = label, FontWeight = FontWeights.Normal, FontSize = 14, Foreground = Ui.Soft, VerticalAlignment = VerticalAlignment.Center });
                b.Foreground = (System.Windows.Media.Brush)FindResource("Ink"); b.Padding = new Thickness(10, 3, 12, 4); b.Margin = new Thickness(0, 0, 6, 0);
                if (_level == level) { b.Background = Art.Color("#DCEAF9"); b.BorderBrush = Art.Color("#0B66C3"); }
                _levels.Children.Add(Ui.Named(b, $"{n} {label}"));
            }
        Detail();
    }

    void Select(string login) { if (_users.FirstOrDefault(u => u.Login.Equals(login, StringComparison.OrdinalIgnoreCase)) is { } u && _view.Contains(u)) { _grid.SelectedItem = u; _grid.ScrollIntoView(u); } }

    /// <summary>Appelé depuis la fiche d'un poste.</summary>
    public void Find(string login) { _level = ""; _filter.Text = login; Refresh(); Select(login); }

    void Detail()
    {
        _detail.Children.Clear();
        if (_side != null) _side.Visibility = _users.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (Current is not { } u)
        {
            _detail.Children.Add(Ui.Card(Ui.Body(_users.Count == 0 ? "Cliquez sur « Lire l'Active Directory » pour voir les comptes, ceux qui sont verrouillés et les mots de passe qui expirent.\n\nLa liste reste en mémoire : elle n'est pas enregistrée sur ce PC." : "Choisissez un utilisateur dans la liste.")));
            return;
        }
        var name = Ui.H1(u.Name); name.FontSize = 21;
        var state = Ui.Badge(u.StateText, u.Level switch { "err" => "error", "warn" => "warn", "ok" => "ok", _ => "neutral" });
        var initials = string.Concat(u.Name.Split(' ', '-').Where(w => w.Length > 0).Take(2).Select(w => char.ToUpper(w[0])));
        var face = new Border { Width = 54, Height = 54, CornerRadius = new CornerRadius(27), Background = Art.Color("#E1EEFB"), Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Top, Child = new TextBlock { Text = initials, FontSize = 19, FontWeight = FontWeights.SemiBold, Foreground = Art.Color("#0A4F98"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
        var head = new DockPanel { Children = { face, Ui.Stack(5, name, state) } };
        var buttons = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
        if (u.Locked) buttons.Children.Add(Ui.Button("Déverrouiller", async () => await UnlockAsync(u), "Primary"));
        if (!u.Admin) buttons.Children.Add(Ui.Button("Nouveau mot de passe…", async () => await ResetAsync(u), u.Locked ? null : "Primary"));
        var card = Ui.Stack(0, head);
        if (u.AlertText != u.StateText) { var a = Ui.Small(u.AlertText); a.Margin = new Thickness(0, 10, 0, 0); card.Children.Add(a); }
        card.Children.Add(buttons);
        if (u.Admin) { var a = Ui.Small("Compte administrateur, ou qui l'a été : son mot de passe se change dans la console Active Directory."); a.Margin = new Thickness(0, 10, 0, 0); card.Children.Add(a); }
        _detail.Children.Add(Ui.Card(card, margin: new Thickness(0, 0, 0, 12)));

        var expires = u.NeverExpires ? "Jamais (réglé sur le compte)" : u.PasswordExpires.Length > 0 ? Dates.Fr(u.PasswordExpires) + (u.DaysToExpire is { } d ? $", dans {d} jour(s)" : "") : "";
        var postes = _main.Store.Postes.Where(p => p.UserShort.Equals(u.Login, StringComparison.OrdinalIgnoreCase)).ToList();
        if (postes.Count > 0)
        {
            var l = Ui.Stack(6, Ui.H2("Sur quel poste"));
            foreach (var p in postes)
            {
                var b = Ui.Button(p.Name, () => _main.OpenFiche(p)); b.HorizontalAlignment = HorizontalAlignment.Left; b.ToolTip = "Ouvrir la fiche";
                l.Children.Add(Ui.Row(b, new TextBlock { Text = p.Tested.Length > 0 ? "vu le " + Dates.Fr(p.Tested) : "", FontSize = 13, Foreground = Ui.Soft, VerticalAlignment = VerticalAlignment.Center }));
            }
            _detail.Children.Add(Ui.Card(l, margin: new Thickness(0, 0, 0, 12)));
        }
        var cards = new StackPanel();
        FichePage.AddCard(cards, "Compte", new (string, string?)[] { ("Identifiant", u.Login), ("Courriel", u.Mail), ("Téléphone", u.Phone), ("Fonction", u.Title), ("Service", u.Department), ("Dossier AD", u.Ou), ("Description", u.Description), ("Mot de passe", u.MustChange ? "À changer à la prochaine session" : u.PasswordSet.Length > 0 ? "Changé le " + Dates.Fr(u.PasswordSet) : ""), ("Il expire", expires), ("Connexion", u.LastLogon.Length > 0 ? $"Vers le {u.LastLogonText} (à 14 jours près)" : "Jamais, ou inconnue"), ("Fin du compte", Dates.Fr(u.AccountExpires)) });
        FichePage.AddCard(cards, $"Groupes ({u.Groups.Count})", new (string, string?)[] { ("Membre de", u.Groups.Count > 0 ? string.Join("\n", u.Groups) : "Aucun, sauf le groupe principal") });
        foreach (FrameworkElement x in cards.Children) { x.Width = double.NaN; x.Margin = new Thickness(0, 0, 0, 12); }
        _detail.Children.Add(cards);
    }

    async System.Threading.Tasks.Task RunAsync(string title, string engine, AdUser u, object args)
    {
        if (!await _main.RunAsync(title + " : " + u.Login, engine, new[] { "-" }, args, false) && !_main.Results.ContainsKey("-")) return;
        var (status, detail) = _main.Results.GetValueOrDefault("-", ("ERREUR", "Pas de résultat reçu."));
        _main.Store.AddJournal(new JournalEntry { Time = DateTime.Now, Technician = _main.Store.Settings.Technician, Computer = "Utilisateur " + u.Login, Action = title, Status = status, Details = detail });
        if (status != "OK") MessageBox.Show(_main, detail, title, MessageBoxButton.OK, status == "ERREUR" ? MessageBoxImage.Error : MessageBoxImage.Warning);
    }

    System.Threading.Tasks.Task UnlockAsync(AdUser u) => RunAsync("Déverrouiller le compte", "Unlock-AdUser", u, new { u.Dn, u.Login });

    async System.Threading.Tasks.Task ResetAsync(AdUser u)
    {
        if (PasswordDialog.Ask(_main, u) is not { } o) return;
        await RunAsync("Nouveau mot de passe", "Reset-AdPassword", u, new { u.Dn, u.Login, o.Secret, o.MustChange, o.Unlock });
    }
}

public sealed record PasswordOptions(string Secret, bool MustChange, bool Unlock);

/// <summary>Nouveau mot de passe d'un utilisateur : visible ici pour pouvoir le dicter, chiffré dès la sortie.</summary>
public sealed class PasswordDialog : Window
{
    PasswordOptions? _result;

    PasswordDialog(AdUser u)
    {
        Title = "Nouveau mot de passe";
        Width = 540; SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.NoResize; ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var box = Ui.Named(new TextBox { Text = AdUser.NewPassword(), Width = 260, MaxLength = 120, FontSize = 16, MinHeight = 38, VerticalContentAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) }, "Nouveau mot de passe");
        var copied = Ui.Small("");
        var copy = Ui.Button("Copier", () => { try { Clipboard.SetText(box.Text); copied.Text = "Copié."; } catch (System.Runtime.InteropServices.COMException) { copied.Text = "Presse-papiers occupé, réessayez."; } });
        var other = Ui.Button("Un autre", () => { box.Text = AdUser.NewPassword(); copied.Text = ""; });
        var must = new CheckBox { Content = "Il devra le changer à sa prochaine ouverture de session", IsChecked = !u.NeverExpires, IsEnabled = !u.NeverExpires };
        var unlock = new CheckBox { Content = "Déverrouiller aussi le compte", IsChecked = true, Visibility = u.Locked ? Visibility.Visible : Visibility.Collapsed };
        var go = Ui.Button("Changer le mot de passe", () =>
        {
            var p = box.Text;
            if (p.Length < 8 || p != p.Trim()) { MessageBox.Show(this, "Au moins 8 caractères, sans espace au début ni à la fin. Le domaine peut en demander plus.", Title, MessageBoxButton.OK, MessageBoxImage.Warning); return; }
            _result = new PasswordOptions(SavedSwitch.Protect(p), must.IsChecked == true, u.Locked && unlock.IsChecked == true);
            DialogResult = true;
        }, "Primary");
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { go, new Button { Content = "Annuler", IsCancel = true } } };
        var root = Ui.Stack(11, Ui.H1("Nouveau mot de passe"), Ui.Body($"Pour {u.Name} ({u.Login}). Vérifiez d'abord que c'est bien cette personne qui le demande."),
            Ui.Row(box, copy, other), copied, must, unlock,
            Ui.Small("Notez-le ou copiez-le maintenant : il ne sera plus affiché, ni écrit dans le journal. Il remplace l'ancien tout de suite. Un PC portable hors du réseau garde l'ancien jusqu'à sa prochaine connexion au domaine."), buttons);
        root.Margin = new Thickness(22);
        Content = root;
    }

    public static PasswordOptions? Ask(Window owner, AdUser u) { var d = new PasswordDialog(u) { Owner = owner }; return d.ShowDialog() == true ? d._result : null; }

    /// <summary>Image de contrôle pour la compilation automatique.</summary>
    public static void Preview(Window owner, string file)
    {
        var d = new PasswordDialog(DemoData.Users().First(u => u.Locked)) { Owner = owner };
        d.Show(); d.UpdateLayout();
        var c = (FrameworkElement)d.Content;
        var b = new RenderTargetBitmap((int)c.ActualWidth + 44, (int)c.ActualHeight + 44, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        b.Render(Ui.Flat(b)); b.Render(c);
        d.Close();
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(b));
        using var s = System.IO.File.Create(file);
        enc.Save(s);
    }
}
