using Avalonia.Controls;
using Avalonia.Interactivity;

namespace PcmSuite.Base.UI.Views;

public partial class PromptWindow : Window
{
    public PromptWindow() : this("Input", "", "") { }

    public PromptWindow(string title, string message, string defaultValue)
    {
        InitializeComponent();
        Title = title;
        TitleText.Text = title.ToUpperInvariant();
        MessageText.Text = message;
        ValueBox.Text = defaultValue;
        // The window is not on screen yet in here, so the box can only take the keyboard once it opens.
        Opened += (_, _) =>
        {
            ValueBox.Focus();
            ValueBox.SelectAll();
        };
        KeyDown += (_, e) =>
        {
            if (e.Key != Avalonia.Input.Key.Enter) return;
            e.Handled = true;
            Close(ValueBox.Text);
        };
    }

    private void Ok_Click(object? sender, RoutedEventArgs e) => Close(ValueBox.Text);

    private void Cancel_Click(object? sender, RoutedEventArgs e) => Close(null);
}
