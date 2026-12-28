using System.Windows;
using System.Windows.Controls;

namespace ParcToolkit.Views;

public sealed class InputDialog : Window
{
    readonly TextBox _box;

    InputDialog(string title, string label, string initial)
    {
        Title = title;
        Width = 520;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        _box = new TextBox { Text = initial, Margin = new Thickness(0, 8, 0, 14), MinHeight = 32 };
        AutomationPropertiesHelper(label);
        var ok = new Button { Content = "Continuer", IsDefault = true, Style = (Style)Application.Current.FindResource("Primary"), Margin = new Thickness(0, 0, 8, 0), MinWidth = 100 };
        ok.Click += (_, _) => { DialogResult = true; };
        var cancel = new Button { Content = "Annuler", IsCancel = true, MinWidth = 90 };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        var root = new StackPanel { Margin = new Thickness(20) };
        root.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, FontSize = 14 });
        root.Children.Add(_box);
        root.Children.Add(buttons);
        Content = root;
        Loaded += (_, _) => { _box.Focus(); _box.SelectAll(); };
    }

    void AutomationPropertiesHelper(string label) =>
        System.Windows.Automation.AutomationProperties.SetName(_box, label);

    /// <summary>Renvoie la valeur saisie, ou null si l'utilisateur annule.</summary>
    public static string? Ask(Window owner, string title, string label, string initial)
    {
        var d = new InputDialog(title, label, initial) { Owner = owner };
        return d.ShowDialog() == true ? d._box.Text : null;
    }
}
