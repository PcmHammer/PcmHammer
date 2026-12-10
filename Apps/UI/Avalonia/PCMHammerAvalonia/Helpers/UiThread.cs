using Avalonia.Threading;

namespace PCMHammerAvalonia.Helpers;

/// <summary>
/// PCM reads and writes run on a worker thread: device calls such as J2534 reads block until they
/// return, and on the UI thread they froze the window for the whole operation. Anything that opens
/// a window from inside one of those operations (a question, a file dialog) comes back to the UI
/// thread through here.
/// </summary>
internal static class UiThread
{
    public static Task<T> RunAsync<T>(Func<Task<T>> action)
    {
        return Dispatcher.UIThread.CheckAccess()
            ? action()
            : Dispatcher.UIThread.InvokeAsync(action);
    }
}
