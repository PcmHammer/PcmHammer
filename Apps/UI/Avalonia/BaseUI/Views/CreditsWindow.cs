using Avalonia;
using Avalonia.Controls;
using PcmSuite.Base.UI.Services;

namespace PcmSuite.Base.UI.Views;

/// <summary>Who to thank for what: one page, a section for each module (see <see cref="CreditsCatalog"/>).</summary>
public sealed class CreditsWindow : Window
{
    public CreditsWindow()
    {
        Title = "Credits";
        Width = 760; Height = 700; MinWidth = 420; MinHeight = 320;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        this[!BackgroundProperty] = this.GetResourceObservable("ShellGradientBrush").ToBinding();

        var view = new MarkdownView();
        view.Render(CreditsCatalog.BuildMarkdown());
        Content = view;
    }
}
