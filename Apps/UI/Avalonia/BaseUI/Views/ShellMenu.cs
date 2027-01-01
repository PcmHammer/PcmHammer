using System;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;

namespace PcmSuite.Base.UI.Views;

/// <summary>
/// The menu bar every PcmSuite program shares. The Base owns the bar: which menus there are and
/// their order (File, Edit, View, Configuration, the module menus, Tools, the panel items, Credits, Help, About).
/// A host or module only fills the slots with its own items; an empty slot leaves its menu out,
/// so a program without a Flasher, Logger or Tuner simply has no such menu.
/// </summary>
public class ShellMenu : Menu
{
    /// <summary>Opens the Credits window; the Base owns the Credits menu item.</summary>
    public static readonly StyledProperty<ICommand?> CreditsCommandProperty =
        AvaloniaProperty.Register<ShellMenu, ICommand?>(nameof(CreditsCommand));

    /// <summary>Opens the About window; the Base owns the About menu item.</summary>
    public static readonly StyledProperty<ICommand?> AboutCommandProperty =
        AvaloniaProperty.Register<ShellMenu, ICommand?>(nameof(AboutCommand));

    private bool _built;

    public ICommand? CreditsCommand
    {
        get => GetValue(CreditsCommandProperty);
        set => SetValue(CreditsCommandProperty, value);
    }

    public ICommand? AboutCommand
    {
        get => GetValue(AboutCommandProperty);
        set => SetValue(AboutCommandProperty, value);
    }

    /// <summary>Keeps the stock Menu look.</summary>
    protected override Type StyleKeyOverride => typeof(Menu);

    /// <summary>Items of the File menu.</summary>
    public Controls FileItems { get; } = new();

    /// <summary>Items of the Edit menu.</summary>
    public Controls EditItems { get; } = new();

    /// <summary>Items of the View menu.</summary>
    public Controls ViewItems { get; } = new();

    /// <summary>Items of the Configuration menu (connection, settings).</summary>
    public Controls ConfigurationItems { get; } = new();

    /// <summary>The module menus (Flasher, Logger, Tuner), each a top-level item, in this order.</summary>
    public Controls ModuleMenus { get; } = new();

    /// <summary>Items of the Tools menu.</summary>
    public Controls ToolsItems { get; } = new();

    /// <summary>Top-level items that open a panel, such as Output Log and Change History.</summary>
    public Controls PanelItems { get; } = new();

    /// <summary>Items of the Help menu.</summary>
    public Controls HelpItems { get; } = new();

    public override void EndInit()
    {
        base.EndInit();
        if (_built) return;
        _built = true;

        AddMenu("_File", FileItems);
        AddMenu("_Edit", EditItems);
        AddMenu("_View", ViewItems);
        AddMenu("_Configuration", ConfigurationItems);
        _moduleStart = Items.Count;
        foreach (var item in ModuleMenus) Items.Add(item);
        _moduleCount = ModuleMenus.Count;
        // A module may add its menu after the shell has loaded (a host builds it in code), so the slot stays in step.
        ModuleMenus.CollectionChanged += (_, _) => SyncModuleMenus();
        AddMenu("_Tools", ToolsItems);
        foreach (var item in PanelItems) Items.Add(item);
        Items.Add(CommandItem("_Credits", CreditsCommandProperty));
        AddMenu("_Help", HelpItems);
        Items.Add(CommandItem("_About", AboutCommandProperty));
    }

    private int _moduleStart;
    private int _moduleCount;

    private void SyncModuleMenus()
    {
        for (int i = 0; i < _moduleCount; i++) Items.RemoveAt(_moduleStart);
        int n = 0;
        foreach (var item in ModuleMenus) Items.Insert(_moduleStart + n++, item);
        _moduleCount = n;
    }

    private MenuItem CommandItem(string header, StyledProperty<ICommand?> command)
    {
        var item = new MenuItem { Header = header };
        item.Bind(MenuItem.CommandProperty, this.GetBindingObservable(command));
        return item;
    }

    private void AddMenu(string header, Controls children)
    {
        if (children.Count == 0) return;
        var menu = new MenuItem { Header = header };
        foreach (var child in children) menu.Items.Add(child);
        Items.Add(menu);
    }
}
