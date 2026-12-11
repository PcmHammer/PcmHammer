using Avalonia.Controls;

namespace PCMHammerAvalonia.Views.DialogBoxes;

/// <summary>
/// The Brute Force content, factored out so it can be hosted in a Window (desktop) or in a
/// ContentDialog overlay (Android single-view, which has no Window). Binds to a
/// <see cref="ViewModels.BruteForceViewModel"/> supplied as its DataContext.
/// </summary>
public partial class BruteForceView : UserControl
{
    public BruteForceView()
    {
        InitializeComponent();
    }
}
