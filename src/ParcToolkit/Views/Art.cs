using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace ParcToolkit.Views;

/// <summary>Dessins de l'application : icônes du menu et appareils. Tracés maison, aucune image externe.</summary>
public static class Art
{
    static readonly Dictionary<string, string[]> Icons = new()
    {
        ["Parc"] = new[] { "rect:3,4,18,12,2", "M8,20 h8 M12,16 v4" },
        ["Relevé du matin"] = new[] { "M4,18 h16 M7,18 a5,5 0 0 1 10,0 M12,5 v3 M4.5,9 l2,2 M19.5,9 l-2,2 M8,21.5 h8" },
        ["Fiche"] = new[] { "rect:4,3,16,18,2", "M8,8 h8 M8,12 h8 M8,16 h5" },
        ["Utilisateurs"] = new[] { "circle:12,8,4", "M4,21 c1,-5 4,-7 8,-7 s7,2 8,7" },
        ["Serveurs"] = new[] { "rect:3,4,18,7,2", "rect:3,13,18,7,2", "M7,7.5 h.01 M7,16.5 h.01" },
        ["Imprimantes"] = new[] { "M6,9 V3 h12 v6 M6,18 H4 v-7 h16 v7 h-2 M7,14 h10 v7 H7 z" },
        ["Téléphones IP"] = new[] { "M5,4 h4 l2,5 -2.5,1.5 a11,11 0 0 0 5,5 L15,13 l5,2 v4 a2,2 0 0 1 -2,2 A15,15 0 0 1 3,6 a2,2 0 0 1 2,-2" },
        ["Caméras"] = new[] { "rect:2,7,13,10,2", "M15,11 l6,-3 v8 l-6,-3" },
        ["Bornes Wi-Fi"] = new[] { "M2,9 a15,15 0 0 1 20,0 M5.5,12.5 a10,10 0 0 1 13,0 M9,16 a5,5 0 0 1 6,0 M12,19.5 h.01" },
        ["Switchs"] = new[] { "rect:2,8,20,8,2", "M6,12 h.01 M10,12 h.01 M14,12 h.01 M18,12 h.01" },
        ["Scanner"] = new[] { "circle:12,12,9", "circle:12,12,4", "M12,12 l6,-6" },
        ["Logiciels"] = new[] { "M12,3 l8,4.5 v9 L12,21 l-8,-4.5 v-9 z M4,7.5 l8,4.5 8,-4.5 M12,12 v9" },
        ["Maintenance"] = new[] { "M14,7 a4,4 0 0 1 5,-4 l-2.5,2.5 2,2 L21,5 a4,4 0 0 1 -5,5 L8,18 a2.1,2.1 0 0 1 -3,-3 z" },
        ["Scripts"] = new[] { "rect:3,4,18,16,2", "M7,9 l3,3 -3,3 M12.5,15 H17" },
        ["Rapport"] = new[] { "rect:4,3,16,18,2", "M8,16 v-3 M12,16 V8 M16,16 v-5" },
        ["Nouveau PC"] = new[] { "rect:3,4,18,12,2", "M8,20 h8 M12,16 v4 M12,7 v6 M9,10 h6" },
        ["Journal"] = new[] { "circle:12,12,9", "M12,7 v5 l3,2" },
        ["Réglages"] = new[] { "M4,7 h9 M17,7 h3 M4,17 h3 M11,17 h9", "circle:15,7,2", "circle:9,17,2" },
        ["Verrouiller"] = new[] { "rect:5,11,14,10,2", "M8,11 V7 a4,4 0 0 1 8,0 v4" },
    };

    static Geometry Parse(string s)
    {
        double[] N(string x) => x.Split(',').Select(v => double.Parse(v, CultureInfo.InvariantCulture)).ToArray();
        if (s.StartsWith("rect:")) { var r = N(s[5..]); return new RectangleGeometry(new Rect(r[0], r[1], r[2], r[3]), r[4], r[4]); }
        if (s.StartsWith("circle:")) { var c = N(s[7..]); return new EllipseGeometry(new Point(c[0], c[1]), c[2], c[2]); }
        return Geometry.Parse(s);
    }

    public static Brush Color(string hex) { var b = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!; b.Freeze(); return b; }

    /// <summary>Icône du menu : elle prend la couleur du texte qui l'entoure.</summary>
    public static FrameworkElement Icon(string name, double size = 19)
    {
        var g = new GeometryGroup { FillRule = FillRule.Nonzero };
        foreach (var s in Icons[name]) g.Children.Add(Parse(s));
        var p = new Path { Data = g, StrokeThickness = 1.7, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round };
        p.SetBinding(System.Windows.Shapes.Shape.StrokeProperty, new System.Windows.Data.Binding { Path = new PropertyPath(TextBlock.ForegroundProperty), RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.Self) });
        return new Viewbox { Width = size, Height = size, Child = new Canvas { Width = 24, Height = 24, Children = { p } } };
    }

    static ImageSource Draw(double w, double h, params (string Shape, string? Fill, string? Stroke, double Width)[] items)
    {
        var d = new DrawingGroup();
        d.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, w, h))));
        foreach (var i in items)
        {
            var pen = i.Stroke == null ? null : new Pen(Color(i.Stroke), i.Width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
            d.Children.Add(new GeometryDrawing(i.Fill == null ? null : Color(i.Fill), pen, Parse(i.Shape)));
        }
        var img = new DrawingImage(d);
        img.Freeze();
        return img;
    }

    /// <summary>Le P dont la boucle est un écran, et trois carrés pour les postes. Même dessin que Assets/logo.svg.</summary>
    public static readonly ImageSource Logo = MakeLogo();
    static ImageSource MakeLogo()
    {
        var p = new DrawingGroup { Transform = new TransformGroup { Children = { new SkewTransform(-9, 0), new ScaleTransform(0.91, 0.91), new TranslateTransform(9.2, 3) } } };
        void Add(string shape, string color) => p.Children.Add(new GeometryDrawing(Color(color), null, Parse(shape)));
        Add("F0 M20,11 H40.5 A14.5,14.5 0 0 1 40.5,40 H29.5 V53.5 H20 Z M29.5,19 V32 H43 A3.5,3.5 0 0 0 46.5,28.5 V22.5 A3.5,3.5 0 0 0 43,19 Z", "#FFFFFF");
        Add("M29,18.5 V32.5 H43 A4,4 0 0 0 47,28.5 V22.5 A4,4 0 0 0 43,18.5 Z", "#35C6FF");
        Add("rect:11.5,11,6,6,1.2", "#35C6FF"); Add("rect:4.5,18.5,6,6,1.2", "#4AA3F5"); Add("rect:11.5,26,6,6,1.2", "#4AA3F5");
        var back = new LinearGradientBrush(((SolidColorBrush)Color("#1F58AC")).Color, ((SolidColorBrush)Color("#12305F")).Color, 90);
        var img = new DrawingImage(new DrawingGroup { Children = { new GeometryDrawing(back, null, Parse("rect:0,0,64,64,15")), p } });
        img.Freeze();
        return img;
    }

    static readonly Dictionary<string, ImageSource> Cache = new();
    static ImageSource Cached(string key, Func<ImageSource> make) { if (!Cache.TryGetValue(key, out var i)) Cache[key] = i = make(); return i; }

    static string KindOf(Poste p) => p.IsServer ? "s" : p.Inventory?.Laptop == true ? "p" : "f";

    /// <summary>Petit dessin pour les listes ; l'écran prend la couleur de l'état.</summary>
    public static ImageSource Small(Poste p) => Small(KindOf(p), p.Level);
    static ImageSource Small(string kind, string level) => Cached($"small {kind} {level}", () =>
    {
        const double w = 2.3;
        var line = level is "off" or "none" ? "#7C8C9D" : "#2A3F56";
        var fill = level switch { "err" => "#F9C6C1", "warn" => "#FFE0A3", "ok" => kind == "s" ? "#E4E0F7" : "#D5E8FA", _ => "#EDF1F5" };
        return kind switch
        {
            "s" => Draw(50, 40, ("rect:6,4,38,14,2.5", fill, line, w), ("rect:6,22,38,14,2.5", fill, line, w), ("M12.5,11 h.01 M12.5,29 h.01 M29,11 h8 M29,29 h8", null, line, w)),
            "p" => Draw(50, 40, ("rect:10,5,30,21,2.5", fill, line, w), ("M3,34 h44 l-5,-8 H8 z", "#FFFFFF", line, w)),
            _ => Draw(50, 40, ("rect:5,4,40,25,3", fill, line, w), ("M25,29 v7 M17,36 h16", null, line, w)),
        };
    });

    /// <summary>Grand dessin pour la fiche.</summary>
    public static ImageSource Big(Poste p) => Cached("big " + KindOf(p) + p.Level, () =>
    {
        const string line = "#2A3F56"; const double w = 2.2;
        var scr = p.Level switch { "err" => "#F0A79F", "warn" => "#FBD48C", "ok" => "#7DB6EE", _ => "#C4CFDA" };
        return KindOf(p) switch
        {
            "s" => Draw(104, 80, ("rect:14,8,76,19,4", "#FFFFFF", line, w), ("rect:14,31,76,19,4", "#FFFFFF", line, w), ("rect:14,54,76,19,4", "#FFFFFF", line, w), ("M24,17.5 h.01 M24,40.5 h.01 M24,63.5 h.01", null, p.Level == "err" ? "#C8372D" : "#2B8A5B", 5), ("M56,17.5 h24 M56,40.5 h24 M56,63.5 h24", null, line, w)),
            "p" => Draw(112, 80, ("rect:22,10,68,46,4", "#FFFFFF", line, w), ("rect:28,16,56,34,2", scr, null, 0), ("M10,68 h92 l-10,-12 H20 z", "#FFFFFF", line, w), ("M48,63 h16", null, line, w)),
            _ => Draw(104, 80, ("rect:8,8,62,42,4", "#FFFFFF", line, w), ("rect:14,14,50,30,2", scr, null, 0), ("M39,50 v14 M26,66 h26", null, line, w), ("rect:78,14,20,52,3", "#FFFFFF", line, w), ("M83,22 h10 M83,28 h10 M88,56 h.01", null, line, w)),
        };
    });

    public static readonly ImageSource Phone = Draw(56, 44, ("rect:12,6,32,32,4", "#E1EEFB", "#2A3F56", 2), ("M18,12 v20 M25,13 h13 v8 H25 z M26,27 h2 M31,27 h2 M36,27 h2", null, "#2A3F56", 2));
    public static readonly ImageSource Switch = Draw(56, 44, ("rect:3,14,50,18,3", "#E1EEFB", "#2A3F56", 2), ("M10,23 h.01 M17,23 h.01 M24,23 h.01 M31,23 h.01 M38,23 h.01 M45,23 h.01", null, "#2A3F56", 2.6));
    public static readonly ImageSource Folder = Draw(60, 48, ("M8,12 h16 l5,5 h23 v24 H8 z", "#FFE9C2", "#2A3F56", 2));
    public static readonly ImageSource NasSmall = Draw(60, 48, ("rect:8,6,44,36,4", "#D9EFEB", "#2A3F56", 2), ("M15,12 v24 M25,12 v24 M35,12 v24 M45,12 v24", null, "#2A3F56", 2));
    public static readonly ImageSource Shield = Draw(84, 84, ("M42,8 l28,10 v20 c0,18 -12,31 -28,38 C26,69 14,56 14,38 V18 z", "#DDF3E6", "#1F7A4D", 4.5), ("M30,41 l9,9 17,-19", null, "#1F7A4D", 4.5));
    public static readonly ImageSource ShieldBad = Draw(84, 84, ("M42,8 l28,10 v20 c0,18 -12,31 -28,38 C26,69 14,56 14,38 V18 z", "#FCE0DD", "#B3261E", 4.5), ("M42,26 v18 M42,56 h.01", null, "#B3261E", 5.5));
    public static readonly ImageSource ShieldUnknown = Draw(84, 84, ("M42,8 l28,10 v20 c0,18 -12,31 -28,38 C26,69 14,56 14,38 V18 z", "#EDF1F5", "#66788B", 4.5), ("M30,42 h24", null, "#66788B", 4.5));
    public static readonly ImageSource Clock = Draw(84, 84, ("circle:42,42,32", "#E1EEFB", "#0B66C3", 4.5), ("M42,24 v19 l12,8", null, "#0B66C3", 4.5));
    public static readonly ImageSource ClockLate = Draw(84, 84, ("circle:42,42,32", "#FFF3DC", "#B36A00", 4.5), ("M42,24 v19 l12,8", null, "#B36A00", 4.5));
    public static readonly ImageSource Done = Draw(84, 84, ("circle:42,42,34", "#DDF3E6", "#1F7A4D", 4.5), ("M27,43 l11,11 20,-23", null, "#1F7A4D", 5));

    public static ImageSource Cube(string level) => Cached("cube " + level, () => Draw(40, 36, ("M20,3 l15,7.5 v15 L20,33 5,25.5 v-15 z", level switch { "ok" => "#BFE6D1", "warn" => "#FBD48C", _ => "#DCE4EC" }, "#2A3F56", 2), ("M5,10.5 l15,7.5 15,-7.5 M20,18 v15", null, "#2A3F56", 2)));

    /// <summary>NAS vu de face, une baie par disque ; une baie en défaut est colorée.</summary>
    public static ImageSource Nas(IReadOnlyList<bool> bad)
    {
        var n = Math.Clamp(bad.Count, 1, 12);
        double w = 24 + n * 30;
        var l = new List<(string, string?, string?, double)> { ($"rect:3,3,{(w - 6).ToString(CultureInfo.InvariantCulture)},144,11", "#F1F5F8", "#2A3F56", 2.4) };
        for (var i = 0; i < n; i++)
        {
            var on = i < bad.Count;
            l.Add(($"rect:{15 + i * 30},16,24,102,4", !on ? "#E3EAF1" : bad[i] ? "#F3A79F" : "#BFE6D1", "#2A3F56", 2.4));
            l.Add(($"M{27 + i * 30},107 h.01", null, "#2A3F56", 3));
        }
        l.Add(("M17,133 h30", null, "#2A3F56", 2.4));
        return Draw(w, 150, l.ToArray());
    }

    /// <summary>Jauge en anneau avec le pourcentage au centre.</summary>
    public static ImageSource Ring(double percent, string color)
    {
        percent = Math.Clamp(percent, 0, 100);
        var d = new DrawingGroup();
        d.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, 84, 84))));
        d.Children.Add(new GeometryDrawing(null, new Pen(Color("#DEE6EE"), 10), new EllipseGeometry(new Point(42, 42), 34, 34)));
        var pen = new Pen(Color(color), 10) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        if (percent >= 99.5) d.Children.Add(new GeometryDrawing(null, pen, new EllipseGeometry(new Point(42, 42), 34, 34)));
        else if (percent > 0.5)
        {
            var a = percent / 100 * 2 * Math.PI;
            var f = new PathFigure { StartPoint = new Point(42, 8) };
            f.Segments.Add(new ArcSegment(new Point(42 + 34 * Math.Sin(a), 42 - 34 * Math.Cos(a)), new Size(34, 34), 0, percent > 50, SweepDirection.Clockwise, true));
            d.Children.Add(new GeometryDrawing(null, pen, new PathGeometry(new[] { f })));
        }
        var t = new FormattedText($"{Math.Round(percent)} %", CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal), 19, Color("#12202E"), 1);
        d.Children.Add(new GeometryDrawing(Color("#12202E"), null, t.BuildGeometry(new Point(42 - t.Width / 2, 42 - t.Height / 2))));
        var img = new DrawingImage(d);
        img.Freeze();
        return img;
    }

    public static Image Picture(ImageSource s, double width, double height, string? name = null)
    {
        var i = new Image { Source = s, Width = width, Height = height };
        if (name != null) System.Windows.Automation.AutomationProperties.SetName(i, name);
        return i;
    }
}
