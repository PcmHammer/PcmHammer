using Avalonia.Controls;
using PCMHammerAvalonia.ViewModels;

namespace PCMHammerAvalonia.Views.DialogBoxes;

public partial class AdvancedSettingsView : UserControl
{
    private TaskCompletionSource<bool>? _brickAnswer;

    public AdvancedSettingsView()
    {
        InitializeComponent();

        BrickYes.Click += (_, _) => Answer(true);
        BrickNo.Click += (_, _) => Answer(false);

        DataContextChanged += (_, _) =>
        {
            if (DataContext is SettingsViewModel viewModel)
            {
                viewModel.ConfirmCrossFlashing = AskBrickRiskAsync;
            }
        };
    }

    // The same question as WinForms. Nothing is accepted until Yes is pressed.
    private Task<bool> AskBrickRiskAsync()
    {
        _brickAnswer = new TaskCompletionSource<bool>();
        BrickPrompt.IsVisible = true;
        return _brickAnswer.Task;
    }

    private void Answer(bool accepted)
    {
        BrickPrompt.IsVisible = false;
        _brickAnswer?.TrySetResult(accepted);
    }
}
