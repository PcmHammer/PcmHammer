using Avalonia.Controls;

namespace PcmSuite.Base.UI.Services;

/// <summary>A whole screen a module gives a program that hosts several (the Suite's flasher): its screen and the menu that goes in the menu bar.</summary>
public interface IModulePage
{
    /// <summary>The menu bar entry and the name of the page.</summary>
    string Title { get; }

    /// <summary>The page itself.</summary>
    Control View { get; }

    /// <summary>The module's menu for the shell's module-menu slot.</summary>
    MenuItem Menu { get; }
}

/// <summary>
/// The pages programs add for the host window to show next to its own (tables and logger). The program that composes the modules registers them before its window is
/// created; the window shows the page when its menu is used. Empty in a program with a single module.
/// </summary>
public static class ModulePages
{
    private static readonly List<IModulePage> Pages = new();

    public static IReadOnlyList<IModulePage> All => Pages;

    /// <summary>Adds a page. A page with the same title is replaced, so registering twice is harmless.</summary>
    public static void Add(IModulePage page)
    {
        Pages.RemoveAll(p => p.Title == page.Title);
        Pages.Add(page);
    }
}
