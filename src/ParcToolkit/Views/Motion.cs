using System;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using ParcToolkit.Services;

namespace ParcToolkit.Views;

/// <summary>Règles communes : courtes, discrètes, et absentes si Windows a les animations désactivées.</summary>
public static class Motion
{
    public static bool On => SystemParameters.ClientAreaAnimation;

    public static DoubleAnimation Loop(double from, double to, double seconds, bool back = false)
    {
        var a = new DoubleAnimation(from, to, TimeSpan.FromSeconds(seconds)) { RepeatBehavior = RepeatBehavior.Forever, AutoReverse = back };
        Timeline.SetDesiredFrameRate(a, 30);
        return a;
    }

    /// <summary>Petite entrée en place ; l'élément a déjà son aspect final si rien ne bouge.</summary>
    public static void Enter(FrameworkElement e)
    {
        if (!On) return;
        var t = new TranslateTransform();
        e.RenderTransform = t;
        t.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(10, 0, TimeSpan.FromSeconds(0.3)) { EasingFunction = new CubicEase() });
        e.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.2, 1, TimeSpan.FromSeconds(0.3)));
    }

    /// <summary>« 12 s », « 3 min 05 s ».</summary>
    public static string Span(TimeSpan t) => t.TotalSeconds < 60 ? $"{(int)t.TotalSeconds} s" : t.TotalHours < 1 ? $"{(int)t.TotalMinutes} min {t.Seconds:00} s" : $"{(int)t.TotalHours} h {t.Minutes:00} min";
}

/// <summary>Repère d'avancement : en attente, en cours (tourne), réussi, à voir, échec.</summary>
public sealed class Mark : FrameworkElement
{
    public static readonly DependencyProperty KindProperty = DependencyProperty.Register(nameof(Kind), typeof(string), typeof(Mark), new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsRender, (d, _) => ((Mark)d).Update()));
    public string Kind { get => (string)GetValue(KindProperty); set => SetValue(KindProperty, value); }
    /// <summary>Couleurs pour le bandeau foncé.</summary>
    public bool OnDark { get; set; }

    readonly RotateTransform _turn = new();
    readonly ScaleTransform _pop = new(1, 1);

    public Mark()
    {
        RenderTransformOrigin = new Point(0.5, 0.5);
        RenderTransform = new TransformGroup { Children = { _pop, _turn } };
        IsVisibleChanged += (_, _) => Update();
    }

    void Update()
    {
        var move = IsVisible && Motion.On;
        _turn.BeginAnimation(RotateTransform.AngleProperty, move && Kind == "busy" ? Motion.Loop(0, 360, 0.9) : null);
        var pop = move && Kind is "ok" or "warn" or "err" ? new DoubleAnimation(0.5, 1, TimeSpan.FromSeconds(0.28)) { EasingFunction = new CubicEase() } : null;
        _pop.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
        _pop.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
    }

    static Pen Line(string color, double w, DashStyle? dash = null) => new(Art.Color(color), w) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round, DashCap = PenLineCap.Round, DashStyle = dash ?? DashStyles.Solid };

    protected override void OnRender(DrawingContext d)
    {
        var s = Math.Min(ActualWidth, ActualHeight) / 20;
        if (s <= 0) return;
        d.PushTransform(new ScaleTransform(s, s));
        var c = new Point(10, 10);
        switch (Kind)
        {
            case "wait": d.DrawEllipse(null, Line("#A9B7C6", 2, new DashStyle(new double[] { 1.2, 1.9 }, 0)), c, 8.6, 8.6); break;
            case "busy":
                d.DrawEllipse(null, Line(OnDark ? "#38506A" : "#CFE0F2", 3), c, 8, 8);
                d.DrawGeometry(null, Line(OnDark ? "#35C6FF" : "#0B66C3", 3), Geometry.Parse("M10,2 A8,8 0 0 1 18,10"));
                break;
            case "ok": d.DrawEllipse(Art.Color("#2B8A5B"), null, c, 10, 10); d.DrawGeometry(null, Line("#FFFFFF", 2.2), Geometry.Parse("M5.5,10.3 L8.5,13.3 L14.5,6.8")); break;
            case "warn": d.DrawEllipse(Art.Color("#F2B33D"), null, c, 10, 10); d.DrawGeometry(null, Line("#10263B", 2.4), Geometry.Parse("M10,5 V11 M10,14.5 V14.6")); break;
            case "err": d.DrawEllipse(Art.Color("#C8372D"), null, c, 10, 10); d.DrawGeometry(null, Line("#FFFFFF", 2.2), Geometry.Parse("M6.5,6.5 L13.5,13.5 M13.5,6.5 L6.5,13.5")); break;
        }
        d.Pop();
    }
}

/// <summary>Dans la fiche : votre PC, les trois carrés du logo, et le poste. Visible seulement pendant une action, et juste après.</summary>
public sealed class ActivityStrip : Border
{
    readonly Rectangle[] _squares = new Rectangle[3];
    readonly TranslateTransform[] _hops = new TranslateTransform[3];
    readonly Rectangle _screen = new() { Width = 68, Height = 40, RadiusX = 4, RadiusY = 4 };
    readonly Path _check = new() { Data = Geometry.Parse("M48,37 L57,46 L74,27"), Stroke = Brushes.White, StrokeThickness = 6, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round };
    readonly Rectangle _halo = new() { Width = 112, Height = 80, RadiusX = 20, RadiusY = 20, Fill = Art.Color("#7DB4EE"), RenderTransformOrigin = new Point(0.5, 0.5) };
    readonly ScaleTransform _breath = new(1, 1);
    readonly StackPanel _road;
    readonly FrameworkElement _mine;
    readonly TextBlock _title = new() { FontSize = 15.5, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
    readonly TextBlock _text = new() { FontSize = 14, Foreground = Ui.Soft, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
    Poste? _p;
    string _motion = "";

    public ActivityStrip()
    {
        Background = Art.Color("#F4F8FC"); BorderBrush = Ui.Line; BorderThickness = new Thickness(0, 1, 0, 0); Padding = new Thickness(20, 8, 16, 8);
        Visibility = Visibility.Collapsed;
        _road = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 10, 8) };
        for (var i = 0; i < 3; i++)
            _road.Children.Add(_squares[i] = new Rectangle { Width = 11, Height = 11, RadiusX = 2.5, RadiusY = 2.5, Margin = new Thickness(4, 0, 4, 0), RenderTransform = _hops[i] = new TranslateTransform() });
        _halo.RenderTransform = _breath;
        _mine = Screen(new Rectangle { Width = 68, Height = 40, RadiusX = 4, RadiusY = 4, Fill = Art.Color("#0B66C3") }, null, null);
        var row = Ui.Row(_mine, _road, Screen(_screen, _halo, _check));
        row.Margin = new Thickness(0, 0, 18, 0);
        DockPanel.SetDock(row, Dock.Left);
        Child = new DockPanel { Children = { row, new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { _title, _text } } } };
        System.Windows.Automation.AutomationProperties.SetLiveSetting(_title, System.Windows.Automation.AutomationLiveSetting.Polite);
        IsVisibleChanged += (_, _) => Move();
    }

    static FrameworkElement Screen(Rectangle inside, Rectangle? halo, Path? check)
    {
        var c = new Canvas { Width = 120, Height = 90 };
        void At(FrameworkElement e, double x, double y) { Canvas.SetLeft(e, x); Canvas.SetTop(e, y); c.Children.Add(e); }
        if (halo != null) At(halo, 4, -4);
        At(new Rectangle { Width = 84, Height = 56, RadiusX = 9, RadiusY = 9, Fill = Art.Color("#10263B") }, 18, 8);
        At(inside, 26, 16);
        if (check != null) c.Children.Add(check);
        c.Children.Add(new Path { Data = Geometry.Parse("M60,64 V78 M42,80 H78"), Stroke = Art.Color("#10263B"), StrokeThickness = 7, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });
        return new Viewbox { Width = 74, Height = 56, Child = c, VerticalAlignment = VerticalAlignment.Center };
    }

    /// <summary>Poste suivi ; null : rien.</summary>
    public void Follow(Poste? p)
    {
        if (_p != null) _p.PropertyChanged -= Changed;
        _p = p;
        if (p != null) p.PropertyChanged += Changed;
        Draw();
    }

    void Changed(object? s, PropertyChangedEventArgs e) { if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == nameof(Poste.RunText)) Draw(); }

    void Draw()
    {
        if (_p is not { } p || p.Run.Length == 0) { Visibility = Visibility.Collapsed; return; }
        Visibility = Visibility.Visible;
        var wake = p.RunWake;
        _mine.Visibility = _road.Visibility = wake ? Visibility.Collapsed : Visibility.Visible;
        var end = p.Run switch { "ok" => "#2B8A5B", "warn" => "#E39A1F", "err" => "#C8372D", "off" => "#A9B7C6", _ => "" };
        _screen.Fill = Art.Color(end.Length > 0 ? end : wake ? "#5C7187" : "#A9B7C6");
        _check.Visibility = p.Run == "ok" ? Visibility.Visible : Visibility.Collapsed;
        _title.Text = p.RunTitle;
        _text.Text = p.Run is "busy" ? string.Join(", ", new[] { p.RunDetail, Motion.Span(DateTime.Now - p.RunFrom) }.Where(x => x.Length > 0)) : p.Run == "wait" ? "En attente de son tour" : p.RunDetail;
        if (_motion != "road" || p.Run != "busy") foreach (var s in _squares) s.Fill = Art.Color(end.Length > 0 ? end : Motion.On || p.Run == "wait" ? "#C5D2DF" : "#0B66C3");
        _halo.Visibility = p.Run == "busy" && wake ? Visibility.Visible : Visibility.Collapsed;
        _halo.Opacity = 0.35;
        Move();
    }

    /// <summary>Lance ou arrête le mouvement, sans le recommencer à chaque seconde.</summary>
    void Move()
    {
        var want = !IsVisible || !Motion.On || _p?.Run != "busy" ? "" : _p.RunWake ? "wake" : "road";
        if (want == _motion) return;
        _motion = want;
        for (var i = 0; i < 3; i++)
        {
            if (want != "road") { _hops[i].BeginAnimation(TranslateTransform.YProperty, null); continue; }
            var hop = new DoubleAnimationUsingKeyFrames { RepeatBehavior = RepeatBehavior.Forever, Duration = TimeSpan.FromSeconds(1.2), BeginTime = TimeSpan.FromSeconds(i * 0.18), KeyFrames = { new LinearDoubleKeyFrame(0, KeyTime.FromPercent(0)), new LinearDoubleKeyFrame(-4, KeyTime.FromPercent(0.25)), new LinearDoubleKeyFrame(0, KeyTime.FromPercent(0.6)), new LinearDoubleKeyFrame(0, KeyTime.FromPercent(1)) } };
            Timeline.SetDesiredFrameRate(hop, 30);
            _hops[i].BeginAnimation(TranslateTransform.YProperty, hop);
            Colour(i);
        }
        _breath.BeginAnimation(ScaleTransform.ScaleXProperty, want == "wake" ? Motion.Loop(0.94, 1.05, 0.9, true) : null);
        _breath.BeginAnimation(ScaleTransform.ScaleYProperty, want == "wake" ? Motion.Loop(0.94, 1.05, 0.9, true) : null);
        _halo.BeginAnimation(OpacityProperty, want == "wake" ? Motion.Loop(0.12, 0.5, 0.9, true) : null);
    }

    void Colour(int i)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#C5D2DF"));
        _squares[i].Fill = b;
        Color C(string x) => (Color)ColorConverter.ConvertFromString(x);
        var a = new ColorAnimationUsingKeyFrames { RepeatBehavior = RepeatBehavior.Forever, Duration = TimeSpan.FromSeconds(1.2), BeginTime = TimeSpan.FromSeconds(i * 0.18), KeyFrames = { new LinearColorKeyFrame(C("#C5D2DF"), KeyTime.FromPercent(0)), new LinearColorKeyFrame(C("#0B66C3"), KeyTime.FromPercent(0.25)), new LinearColorKeyFrame(C("#C5D2DF"), KeyTime.FromPercent(0.65)), new LinearColorKeyFrame(C("#C5D2DF"), KeyTime.FromPercent(1)) } };
        Timeline.SetDesiredFrameRate(a, 30);
        b.BeginAnimation(SolidColorBrush.ColorProperty, a);
    }
}
