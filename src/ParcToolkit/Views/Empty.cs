using System;
using System.Collections.Specialized;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ParcToolkit.Views;

/// <summary>Page ou liste vide : un dessin, pourquoi c'est vide, et quoi faire.</summary>
public static class Empty
{
    const string N = "#10263B", B = "#0B66C3", C = "#35C6FF", L = "#C9DAEB", G = "#9DB4CB", F = "#EAF1F8", W = "#FFFFFF";

    static DrawingGroup Drawing(string name)
    {
        var d = new DrawingGroup();
        void Add(Geometry g, string? fill, string? stroke = null, double w = 0, bool dash = false) => d.Children.Add(new GeometryDrawing(fill == null ? null : Art.Color(fill),
            stroke == null ? null : new Pen(Art.Color(stroke), w) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round, DashCap = PenLineCap.Round, DashStyle = dash ? new DashStyle(new double[] { 1.8, 2 }, 0) : DashStyles.Solid }, g));
        void Rect(double x, double y, double w, double h, double r, string? fill, string? stroke = null, double sw = 0, bool dash = false) => Add(new RectangleGeometry(new Rect(x, y, w, h), r, r), fill, stroke, sw, dash);
        void Round(double x, double y, double r, string? fill, string? stroke = null, double sw = 0) => Add(new EllipseGeometry(new Point(x, y), r, r), fill, stroke, sw);
        void Path(string p, string? fill, string? stroke = null, double sw = 0, bool dash = false) => Add(Geometry.Parse(p), fill, stroke, sw, dash);
        Add(new RectangleGeometry(new Rect(0, 0, 280, 170)), "#00FFFFFF");
        if (name != "search") Add(new EllipseGeometry(new Point(140, 152), 122, 12), F);
        switch (name)
        {
            case "parc":
                foreach (var x in new double[] { 16, 192 }) { Rect(x, 64, 72, 50, 8, null, G, 4, true); Path($"M{x + 36},116 V134 M{x + 22},136 H{x + 50}", null, G, 4, true); }
                Rect(88, 34, 104, 74, 11, N); Rect(97, 43, 86, 56, 5, C); Path("M140,108 V136 M116,140 H164", null, N, 9); Path("M140,57 V85 M126,71 H154", null, W, 7);
                break;
            case "users":
                foreach (var x in new double[] { 66, 214 }) { Round(x, 72, 20, L); Path($"M{x - 36},142 C{x - 36},116 {x - 20},100 {x},100 C{x + 20},100 {x + 36},116 {x + 36},142 Z", L); }
                Round(140, 52, 27, N); Path("M90,146 C90,110 112,88 140,88 C168,88 190,110 190,146 Z", B, W, 5); Path("M129,88 L140,106 L151,88 Z", W); Path("M140,104 L134,113 L140,137 L146,113 Z", C);
                break;
            case "print":
                Rect(98, 14, 84, 58, 5, L); Rect(62, 54, 156, 72, 14, N); Round(194, 74, 6, C); Rect(86, 92, 108, 9, 4.5, B);
                Path("M96,97 H184 V147 A5,5 0 0 1 179,152 H101 A5,5 0 0 1 96,147 Z", W, G, 3); Path("M112,118 H168 M112,133 H146", null, L, 6);
                break;
            case "log":
                Rect(76, 14, 116, 138, 11, B); Rect(92, 14, 100, 138, 9, W, B, 4); Path("M110,46 H174 M110,70 H174 M110,94 H174 M110,118 H144", null, L, 6);
                var pen = new DrawingGroup { Transform = new TransformGroup { Children = { new RotateTransform(28), new TranslateTransform(200, 62) } } };
                pen.Children.Add(new GeometryDrawing(Art.Color(C), null, new RectangleGeometry(new Rect(-9, -30, 18, 76), 3, 3)));
                pen.Children.Add(new GeometryDrawing(Art.Color(N), null, new RectangleGeometry(new Rect(-9, -40, 18, 16), 5, 5)));
                pen.Children.Add(new GeometryDrawing(Art.Color(N), null, Geometry.Parse("M-9,46 H9 L0,64 Z")));
                d.Children.Add(pen);
                break;
            case "calm":
                Rect(40, 26, 122, 86, 12, N); Rect(50, 36, 102, 66, 5, "#2B8A5B"); Path("M101,112 V140 M74,144 H128", null, N, 10); Path("M81,70 L95,84 L122,54", null, W, 9);
                Path("M236,104 H243 A14,14 0 0 1 243,132 H234", null, B, 7); Path("M186,96 H238 V132 A16,16 0 0 1 222,148 H202 A16,16 0 0 1 186,132 Z", B);
                Path("M200,84 C194,76 206,72 200,63 M220,84 C214,76 226,72 220,63", null, G, 5);
                break;
            default:
                Rect(38, 18, 172, 134, 12, F);
                for (var i = 0; i < 3; i++) { Rect(54, 36 + 32 * i, 22, 16, 4, L); Rect(86, 39 + 32 * i, new double[] { 104, 76, 92 }[i], 10, 5, L); }
                Path("M202,118 L236,152", null, N, 15); Round(172, 88, 42, W, B, 10); Path("M160,80 A12.5,12.5 0 1 1 178,91 C174,93.5 172,95.5 172,100 M172,111 V111.2", null, N, 7);
                break;
        }
        d.Freeze();
        return d;
    }

    public static FrameworkElement Page(string drawing, string title, string text, params (string Label, Action Do)[] buttons)
    {
        var img = new DrawingImage(Drawing(drawing)); img.Freeze();
        var t = Ui.H2(title); t.FontSize = 21; t.TextAlignment = TextAlignment.Center; t.Margin = new Thickness(0, 12, 0, 4);
        var b = new TextBlock { Text = text, FontSize = 15, Foreground = Ui.Soft, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, LineHeight = 22, Margin = new Thickness(0, 0, 0, 16) };
        var bar = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center };
        for (var i = 0; i < buttons.Length; i++) { var x = Ui.Button(buttons[i].Label, buttons[i].Do, i == 0 ? "Primary" : null); x.Margin = new Thickness(4); bar.Children.Add(x); }
        var stack = new StackPanel { MaxWidth = 470, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(16) };
        foreach (var e in new UIElement[] { new Image { Source = img, Width = 230, Height = 140 }, t, b, bar }) stack.Children.Add(e);
        return new Border { Background = Brushes.White, BorderBrush = Ui.Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Child = Ui.Scroll(stack) };
    }

    /// <summary>Met la page vide à la place de la liste, tant que celle-ci n'a aucune ligne.</summary>
    public static Grid Over(DataGrid grid, Func<FrameworkElement> make)
    {
        var host = new ContentControl { Focusable = false, HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch, Visibility = Visibility.Collapsed };
        void Set()
        {
            var empty = grid.Items.Count == 0;
            var was = host.Visibility == Visibility.Visible;
            grid.Visibility = empty ? Visibility.Hidden : Visibility.Visible;
            host.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
            host.Content = empty ? make() : null;
            if (empty && !was && host.Content is FrameworkElement e && host.IsVisible) Motion.Enter(e);
        }
        ((INotifyCollectionChanged)grid.Items).CollectionChanged += (_, _) => Set();
        grid.Loaded += (_, _) => Set();
        return new Grid { Children = { grid, host } };
    }

    /// <summary>Image de contrôle pour la compilation automatique : tous les dessins.</summary>
    public static void Preview(string file)
    {
        var g = new System.Windows.Controls.Primitives.UniformGrid { Columns = 3, Width = 1260, Height = 860, Background = Art.Color("#EEF2F6") };
        void A() { }
        foreach (var e in new[] {
            Page("parc", "Votre parc est encore vide", "Chargez la liste des ordinateurs du domaine. Rien n'est modifié sur les postes.", ("Charger l'Active Directory", A), ("Ajouter un poste", A)),
            Page("users", "La liste n'est pas encore lue", "Vous verrez les comptes verrouillés et les mots de passe qui expirent.", ("Lire l'Active Directory", A)),
            Page("print", "Aucune imprimante connue", "Un scan du réseau les trouve et les range ici.", ("Chercher sur le réseau", A)),
            Page("log", "Le journal est vide", "Chaque action que vous lancez s'inscrira ici.", ("Aller au parc", A)),
            Page("search", "Aucun poste pour « COMPAT »", "Essayez avec un nom d'utilisateur ou une adresse IP.", ("Effacer la recherche", A)),
            Page("calm", "Rien d'urgent", "Vous pouvez prendre un café.", ("Voir tous les postes", A)) }) { e.Margin = new Thickness(8); g.Children.Add(e); }
        g.Measure(new Size(1260, 860)); g.Arrange(new Rect(0, 0, 1260, 860)); g.UpdateLayout();
        var b = new RenderTargetBitmap(1260, 860, 96, 96, PixelFormats.Pbgra32); b.Render(g);
        var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(b));
        using var s = File.Create(file); enc.Save(s);
    }
}
