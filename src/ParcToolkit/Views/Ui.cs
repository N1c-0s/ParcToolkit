using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ParcToolkit.Views;

/// <summary>Petits constructeurs d'interface partagés par les pages.</summary>
public static class Ui
{
    public static readonly Brush Soft = new SolidColorBrush(Color.FromRgb(0x5C, 0x5C, 0x5C));
    public static readonly Brush Line = new SolidColorBrush(Color.FromRgb(0xE0, 0xE0, 0xE0));

    public static TextBlock H1(string text) => new() { Text = text, FontSize = 24, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
    public static TextBlock H2(string text) => new() { Text = text, FontSize = 15.5, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 6), TextWrapping = TextWrapping.Wrap };
    public static TextBlock Small(string text) => new() { Text = text, FontSize = 12.5, Foreground = Soft, TextWrapping = TextWrapping.Wrap };
    public static TextBlock Body(string text) => new() { Text = text, FontSize = 14, TextWrapping = TextWrapping.Wrap };

    public static Border Card(UIElement child, Thickness? padding = null, Thickness? margin = null) => new()
    {
        Background = Brushes.White,
        BorderBrush = Line,
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(8),
        Padding = padding ?? new Thickness(16, 14, 16, 14),
        Margin = margin ?? new Thickness(0),
        Child = child,
    };

    public static Button Button(string text, Action onClick, string? style = null)
    {
        var b = new Button { Content = text, Margin = new Thickness(0, 0, 8, 0) };
        if (style != null) b.Style = (Style)Application.Current.FindResource(style);
        b.Click += (_, _) => onClick();
        return b;
    }

    public static Border Badge(string text, string kind)
    {
        var (bg, fg) = kind switch
        {
            "ok" => ("#DFF6DD", "#0E5C0E"),
            "warn" => ("#FFF4CE", "#6B4300"),
            "error" => ("#FDE7E9", "#A4262C"),
            _ => ("#F0F0F0", "#5C5C5C"),
        };
        return new Border
        {
            Background = (Brush)new BrushConverter().ConvertFromString(bg)!,
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(8, 2, 8, 2),
            Margin = new Thickness(0, 0, 6, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = new TextBlock { Text = text, FontSize = 12, Foreground = (Brush)new BrushConverter().ConvertFromString(fg)! },
        };
    }

    public static StackPanel Row(params UIElement[] children)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var c in children) p.Children.Add(c);
        return p;
    }

    public static StackPanel Stack(double gap, params UIElement[] children)
    {
        var p = new StackPanel();
        foreach (var c in children)
        {
            if (c is FrameworkElement fe && p.Children.Count > 0) fe.Margin = new Thickness(fe.Margin.Left, fe.Margin.Top + gap, fe.Margin.Right, fe.Margin.Bottom);
            p.Children.Add(c);
        }
        return p;
    }

    public static ScrollViewer Scroll(UIElement child) => new()
    {
        Content = child,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        Focusable = false,
    };

    /// <summary>Colonne de texte : points de suspension si trop long, valeur complète au survol.</summary>
    public static DataGridTextColumn Column(string header, string path, double width, double min = 70)
    {
        var style = new Style(typeof(TextBlock));
        style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
        style.Setters.Add(new Setter(FrameworkElement.ToolTipProperty, new System.Windows.Data.Binding(path) { Mode = System.Windows.Data.BindingMode.OneWay }));
        return new() { Header = header, Binding = new System.Windows.Data.Binding(path) { Mode = System.Windows.Data.BindingMode.OneWay }, Width = new DataGridLength(width, DataGridLengthUnitType.Star), MinWidth = min, ElementStyle = style };
    }

    /// <summary>Adresse IP cliquable ; le clic est traité par OnLink.</summary>
    public static DataGridHyperlinkColumn LinkColumn(string header, string path, double width, double min) =>
        new() { Header = header, Binding = new System.Windows.Data.Binding(path) { Mode = System.Windows.Data.BindingMode.OneWay }, Width = new DataGridLength(width, DataGridLengthUnitType.Star), MinWidth = min };

    public static void OnLink<T>(DataGrid grid, Action<T> open) where T : class =>
        grid.AddHandler(System.Windows.Documents.Hyperlink.ClickEvent, new RoutedEventHandler((_, e) => { if (e.OriginalSource is FrameworkContentElement { DataContext: T item }) { e.Handled = true; open(item); } }));

    /// <summary>Niveaux d'encre : une barre et un pourcentage par couleur, le nom complet au survol.</summary>
    public static readonly DataTemplate InkTemplate = (DataTemplate)System.Windows.Markup.XamlReader.Parse("""
        <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
          <ItemsControl ItemsSource="{Binding Inks}" Focusable="False">
            <ItemsControl.ItemsPanel><ItemsPanelTemplate><StackPanel Orientation="Horizontal"/></ItemsPanelTemplate></ItemsControl.ItemsPanel>
            <ItemsControl.ItemTemplate><DataTemplate>
              <StackPanel Orientation="Horizontal" Margin="0,0,10,0" ToolTip="{Binding Tip}">
                <TextBlock Text="{Binding Label}" FontWeight="SemiBold" FontSize="12" Width="12" VerticalAlignment="Center"/>
                <Border Width="42" Height="12" BorderBrush="#9A9A9A" BorderThickness="1" CornerRadius="2" VerticalAlignment="Center" Background="White">
                  <Border Width="{Binding BarWidth}" Background="{Binding Brush}" HorizontalAlignment="Left"/>
                </Border>
                <TextBlock Text="{Binding Text}" FontSize="12" Margin="4,0,0,0" MinWidth="34" VerticalAlignment="Center"/>
              </StackPanel>
            </DataTemplate></ItemsControl.ItemTemplate>
          </ItemsControl>
        </DataTemplate>
        """);

    public static TextBlock Label(string text) => new() { Text = text, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };

    public static T Named<T>(T e, string name) where T : DependencyObject { System.Windows.Automation.AutomationProperties.SetName(e, name); return e; }

    /// <summary>Ouvre une adresse dans le programme associé (navigateur, lecteur vidéo…).</summary>
    public static void Open(string url)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception ex) { MessageBox.Show($"Impossible d'ouvrir {url} : {ex.Message}", "Parc Toolkit"); }
    }
}
