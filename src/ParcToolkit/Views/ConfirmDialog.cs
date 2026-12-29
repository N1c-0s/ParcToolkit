using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace ParcToolkit.Views;

/// <summary>Confirmation avec l'effet, la liste des postes, et l'essai sur un seul poste.</summary>
public sealed class ConfirmDialog : Window
{
    List<string>? _result;

    ConfirmDialog(string title, string effect, List<string> computers, bool danger)
    {
        Title = title;
        Width = 560;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        var list = new ListBox { Style = (Style)Application.Current.FindResource("PlainList"), ItemsSource = computers, MaxHeight = 180, FontSize = 13.5 };
        System.Windows.Automation.AutomationProperties.SetName(list, "Postes concernés");
        var root = Ui.Stack(12, Ui.H1(title), Ui.Body(effect), Ui.H2(computers.Count == 1 ? "Poste concerné" : $"{computers.Count} postes concernés"), list);
        root.Margin = new Thickness(22);

        var go = Ui.Button(computers.Count == 1 ? "Lancer" : $"Lancer sur les {computers.Count} postes", () => { _result = computers; DialogResult = true; }, danger ? "Danger" : "Primary");
        // Action sensible sur beaucoup de postes : recopier leur nombre évite le clic machinal.
        if (danger && computers.Count > 5)
        {
            go.IsEnabled = false;
            var box = new TextBox { Width = 90, HorizontalAlignment = HorizontalAlignment.Left };
            System.Windows.Automation.AutomationProperties.SetName(box, "Nombre de postes");
            box.TextChanged += (_, _) => go.IsEnabled = box.Text.Trim() == computers.Count.ToString();
            root.Children.Add(Ui.Stack(6, Ui.Body("Pour confirmer, tapez le nombre de postes concernés :"), box));
            ((FrameworkElement)root.Children[^1]).Margin = new Thickness(0, 12, 0, 0);
        }
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
        buttons.Children.Add(go);
        if (computers.Count > 1) buttons.Children.Add(Ui.Button($"Essayer sur {computers[0]}", () => { _result = computers.Take(1).ToList(); DialogResult = true; }));
        buttons.Children.Add(new Button { Content = "Annuler", IsCancel = true });
        root.Children.Add(buttons);
        Content = root;
    }

    /// <summary>Postes sur lesquels lancer l'action, ou null si annulé.</summary>
    public static List<string>? Ask(Window owner, string title, string effect, List<string> computers, bool danger)
    {
        var d = new ConfirmDialog(title, effect, computers, danger) { Owner = owner };
        return d.ShowDialog() == true ? d._result : null;
    }
}
