using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using PCMHammerAvalonia.Helpers;
using PCMHammerAvalonia.ViewModels;
using PCMHammerAvalonia.Views;
using PcmSuite.Base.UI.Services;

namespace PCMHammerAvalonia;

// Qualify Avalonia.Application: on the android target Android.App.Application is also in scope.
public partial class App : global::Avalonia.Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
#if DEBUG
        this.AttachDeveloperTools();
#endif
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // The options must be known before the main window starts, because it acts on them while it starts.
            CommandLineOptions.Current = CommandLineOptions.Parse(desktop.Args);
            // The shared frame owns the look: its name, and the plain Classic style until the person picks another.
            AppIdentity.Name = "PcmHammer";
            ThemeSettings.DefaultStyle = ThemeSettings.Classic;
            ThemeSettings.Apply(ThemeSettings.Load());
            desktop.MainWindow = new MainWindow();
        }
        else if (ApplicationLifetime is IActivityApplicationLifetime singleViewFactoryApplicationLifetime)
        {
            // Mobile hosts the same functional flasher view model as the desktop window (its
            // parameterless ctor needs no owning Window), so Select Device / Read / Write etc. work.
            // One view model for the life of the process. Back closes the screen but not the process, and a second
            // view model could not open the adapter that the first one still holds.
            MainWindowViewModel? viewModel = null;
            MainView? view = null;
            singleViewFactoryApplicationLifetime.MainViewFactory = () =>
            {
                if (view != null)
                {
                    view.DataContext = null;   // the old screen stops listening to the view model
                }

                return view = new MainView { DataContext = viewModel ??= new MainWindowViewModel() };
            };
        }
        else if (ApplicationLifetime is ISingleViewApplicationLifetime singleViewPlatform)
        {
            singleViewPlatform.MainView = new MainView
            {
                DataContext = new MainWindowViewModel()
            };
        }

        base.OnFrameworkInitializationCompleted();
    }
}