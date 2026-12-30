using Avalonia;
using Avalonia.Controls;
using PcmSuite.Base.UI.Services;

namespace PcmSuite.Base.UI.Views;

/// <summary>The manual, one tab for each module's part (see <see cref="HelpCatalog"/>), drawn without a web view so menus and dialogs are never hidden behind it.</summary>
public sealed class HelpWindow : Window
{
    public HelpWindow()
    {
        Title = "Help";
        Width = 940; Height = 780; MinWidth = 520; MinHeight = 360;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        this[!BackgroundProperty] = this.GetResourceObservable("ShellGradientBrush").ToBinding();

        var tabs = new TabControl();
        foreach (var part in HelpCatalog.All)
        {
            Control content;
            try
            {
                var view = new MarkdownView();
                view.Render(part.ReadMarkdown());
                content = view;
            }
            catch (Exception ex)
            {
                content = new TextBlock
                {
                    Text = $"The {part.Title} help could not be shown: {ex.Message}",
                    Margin = new Thickness(16),
                    TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                };
            }

            tabs.Items.Add(new TabItem { Header = part.Title, Content = content });
        }

        Content = tabs;
    }
}
