using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using PcmSuite.Base.UI.Services;
using PCMLoggerAvalonia.ViewModels;
using PCMLoggerAvalonia.Views;

namespace PCMLoggerAvalonia;

// Qualify Avalonia.Application: on the android target Android.App.Application is also in scope.
public partial class App : global::Avalonia.Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // Desktop: host MainView in a Window, inside the shared frame. MainView inherits the window's DataContext.
            AppIdentity.Name = "PcmLogger";
            MainWindowViewModel.SharedTheme = true;
            ThemeSettings.DefaultStyle = ThemeSettings.Classic;
            ThemeSettings.Apply(ThemeSettings.Load());
            MainWindowViewModel viewModel = new();
            desktop.MainWindow = new MainWindow
            {
                DataContext = viewModel,
            };
            ConnectAfterStartup(viewModel);
        }
        else if (ApplicationLifetime is IActivityApplicationLifetime activity)
        {
            // Android: mobile-optimized shell (drawer + bottom tabs) instead of the desktop tab strip.
            // One view model for the life of the process. Android keeps the process when Back closes the screen, and
            // a second view model could not open the adapter the first one still holds.
            MainWindowViewModel? viewModel = null;
            MobileMainView? view = null;
            activity.MainViewFactory = () =>
            {
                if (view != null)
                {
                    view.DataContext = null;
                }

                bool first = viewModel == null;
                view = new MobileMainView { DataContext = viewModel ??= new MainWindowViewModel() };
                if (first)
                {
                    ConnectAfterStartup(viewModel);
                }

                return view;
            };
        }
        else if (ApplicationLifetime is ISingleViewApplicationLifetime singleView)
        {
            // Other single-view platforms: MainView is the root control (no Window).
            MainWindowViewModel viewModel = new();
            singleView.MainView = new MainView { DataContext = viewModel };
            ConnectAfterStartup(viewModel);
        }

        base.OnFrameworkInitializationCompleted();
    }

    // Posted, so that the screen is drawn before the connection starts.
    private static void ConnectAfterStartup(MainWindowViewModel viewModel) =>
        Dispatcher.UIThread.Post(viewModel.ConnectSavedDeviceAtStartup, DispatcherPriority.Background);
}
