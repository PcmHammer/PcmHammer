using Avalonia.Controls;

namespace PcmSuite.Base.UI.Views;

/// <summary>A read-only window for details such as the calibration's properties.</summary>
public partial class InfoWindow : Window
{
    public InfoWindow() => InitializeComponent();

    public InfoWindow(string title, string body) : this()
    {
        Title = title;
        HeadingText.Text = title;
        BodyText.Text = body;
        CloseButton.Click += (_, _) => Close();
    }
}
