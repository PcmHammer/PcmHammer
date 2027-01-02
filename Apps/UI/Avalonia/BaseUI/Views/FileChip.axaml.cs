using Avalonia;
using Avalonia.Controls;

namespace PcmSuite.Base.UI.Views;

/// <summary>
/// A chip for the <see cref="ShellHeader"/> that names the file a program has open. With no file it says "No file loaded"; with
/// one it shows the name, a "*" while there are changes not yet saved, and the summary (for example the module and OS ID) as a
/// tooltip. The program sets the three properties; the chip owns how they look, so every program shows a file the same way.
/// </summary>
public partial class FileChip : UserControl
{
    /// <summary>What the chip says when no file is open.</summary>
    public const string NoFileText = "No file loaded";

    /// <summary>The open file's name, or null or empty when none is open.</summary>
    public static readonly StyledProperty<string?> FileNameProperty =
        AvaloniaProperty.Register<FileChip, string?>(nameof(FileName));

    /// <summary>Whether the open file has changes that are not saved. Shown as a "*" after the name.</summary>
    public static readonly StyledProperty<bool> IsModifiedProperty =
        AvaloniaProperty.Register<FileChip, bool>(nameof(IsModified));

    /// <summary>One line about the open file, shown as a tooltip. Null or empty for none.</summary>
    public static readonly StyledProperty<string?> SummaryProperty =
        AvaloniaProperty.Register<FileChip, string?>(nameof(Summary));

    public FileChip() => InitializeComponent();

    public string? FileName
    {
        get => GetValue(FileNameProperty);
        set => SetValue(FileNameProperty, value);
    }

    public bool IsModified
    {
        get => GetValue(IsModifiedProperty);
        set => SetValue(IsModifiedProperty, value);
    }

    public string? Summary
    {
        get => GetValue(SummaryProperty);
        set => SetValue(SummaryProperty, value);
    }

    protected override void OnInitialized()
    {
        base.OnInitialized();
        Refresh();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == FileNameProperty || change.Property == IsModifiedProperty || change.Property == SummaryProperty)
            Refresh();
    }

    private void Refresh()
    {
        TextBlock? name = this.FindControl<TextBlock>("NameText");
        TextBlock? mark = this.FindControl<TextBlock>("MarkText");
        Avalonia.Controls.Shapes.Path? icon = this.FindControl<Avalonia.Controls.Shapes.Path>("Icon");
        if (name == null || mark == null || icon == null) return;

        bool hasFile = !string.IsNullOrWhiteSpace(FileName);
        name.Text = hasFile ? FileName : NoFileText;
        // Bound to the theme's brush, so the colour follows the theme and resolves even before the chip is in a window.
        string brush = hasFile ? "TextPrimaryBrush" : "MutedTextBrush";
        name.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable(brush));
        icon.Bind(Avalonia.Controls.Shapes.Shape.StrokeProperty, this.GetResourceObservable(brush));
        mark.IsVisible = hasFile && IsModified;
        ToolTip.SetTip(this, hasFile && !string.IsNullOrWhiteSpace(Summary) ? Summary : null);
    }
}
