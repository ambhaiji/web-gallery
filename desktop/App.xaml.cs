using Microsoft.UI.Xaml;
using WebGallery.Admin.Services;

namespace WebGallery.Admin;

public partial class App : Application
{
    private Mutex? _singleInstanceMutex;
    private MainWindow? _mainWindow;

    public App()
    {
        InitializeComponent();
        UnhandledException += (_, e) =>
        {
            try
            {
                var logPath = Path.Combine(AppPaths.DataDir, "crash.log");
                File.AppendAllText(logPath, $"[{DateTime.Now:O}] {e.Message}{Environment.NewLine}{e.Exception}{Environment.NewLine}{Environment.NewLine}");
            }
            catch { }
        };
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _singleInstanceMutex = new Mutex(initiallyOwned: true, "Local\\WebGalleryAdminSingleInstance", out var createdNew);
        if (!createdNew)
        {
            TrayIconService.BroadcastShowExistingWindow();
            Environment.Exit(0);
            return;
        }

        var startMinimized = Environment.GetCommandLineArgs()
            .Any(a => a.Equals("--minimized", StringComparison.OrdinalIgnoreCase));

        _mainWindow = new MainWindow(startMinimized);
        if (!startMinimized)
            _mainWindow.Activate();
    }
}
