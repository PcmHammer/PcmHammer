using Avalonia.Controls;
using PcmHacking;
using PCMHammerAvalonia.ViewModels;

namespace PCMHammerAvalonia.Views.DialogBoxes;

public partial class WriteOperationDialogBox : Window
{
    private readonly WriteTypeViewModel _viewModel;

    public PcmType SelectedPCMType { get; set; }
    public WriteType SelectedWriteType { get; set; }
    public bool SuppressOSIDWarning { get; set; }

    public WriteOperationDialogBox() : this(null, WritePlan.DefaultWriteType())
    {
    }

    public WriteOperationDialogBox(OSIDInfo? detected, WriteType requested)
    {
        InitializeComponent();

        _viewModel = new WriteTypeViewModel(detected, requested);
        DataContext = _viewModel;

        _viewModel.RequestClose += () => Close(false);
        _viewModel.RequestAcceptandClose += AcceptAndClose;
    }

    private void AcceptAndClose()
    {
        SelectedPCMType = _viewModel.SelectedPCMType;
        SelectedWriteType = _viewModel.SelectedWriteType;
        SuppressOSIDWarning = _viewModel.SuppressOSIDWarning;
        Close(true);
    }
}
