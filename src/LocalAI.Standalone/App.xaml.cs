using System.Windows;

using System.Windows.Threading;

using System.IO;

namespace LocalAI.Standalone;

public partial class App : Application
{
    public App()
    {
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
    }

    private static void WriteDiagnostic(Exception exception) => File.AppendAllText(
        Path.Combine(Path.GetTempPath(), "LocalAI.Standalone.startup.log"),
        $"{DateTimeOffset.UtcNow:O}{Environment.NewLine}{exception}{Environment.NewLine}");

    private static void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        WriteDiagnostic(e.Exception);
        MessageBox.Show(e.Exception.ToString(), "LocalAI startup error", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }

    private static void OnUnhandledException(object? sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception exception) WriteDiagnostic(exception);
    }

    private static void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        WriteDiagnostic(e.Exception);
        e.SetObserved();
    }
}
