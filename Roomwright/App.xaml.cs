using Microsoft.Extensions.Logging;
using Uno.Resizetizer;

namespace Roomwright;

public partial class App : Application
{
    public App()
    {
        this.InitializeComponent();
        // Keep the editor alive through a failing handler and leave a trace for diagnosis.
        UnhandledException += (_, e) =>
        {
            Console.Error.WriteLine($"Unhandled: {e.Exception}");
            e.Handled = true;
        };
    }

    protected Window? MainWindow { get; private set; }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        MainWindow = new Window { Title = "Roomwright" };
        // The drafting-table layout needs room: open at a comfortable desktop size. A browser tab
        // keeps its own size (resizing it throws on WebAssembly).
        if (!OperatingSystem.IsBrowser())
        {
            MainWindow.AppWindow.Resize(new Windows.Graphics.SizeInt32(1440, 900));
        }
#if DEBUG
        // Headless verification runs (Xvfb) set ROOMWRIGHT_NO_STUDIO to skip the Studio connection.
        if (Environment.GetEnvironmentVariable("ROOMWRIGHT_NO_STUDIO") is null)
        {
            MainWindow.UseStudio();
        }
#endif

        if (MainWindow.Content is not Frame rootFrame)
        {
            rootFrame = new Frame();
            MainWindow.Content = rootFrame;
            rootFrame.NavigationFailed += OnNavigationFailed;
        }

        if (rootFrame.Content == null)
        {
            rootFrame.Navigate(typeof(MainPage), args.Arguments);
        }

        MainWindow.SetWindowIcon();
        MainWindow.Activate();
    }

    // xaml-lint: allow codebehind - the root Frame is created in code at launch; it has no XAML surface to bind to.
    private static void OnNavigationFailed(object sender, NavigationFailedEventArgs e)
    {
        throw new InvalidOperationException($"Failed to load {e.SourcePageType.FullName}: {e.Exception}");
    }

    /// <summary>Uno Platform logging, in Debug builds only: its setup costs startup time.</summary>
    public static void InitializeLogging()
    {
#if DEBUG
        var factory = LoggerFactory.Create(builder =>
        {
#if __WASM__
            builder.AddProvider(new global::Uno.Extensions.Logging.WebAssembly.WebAssemblyConsoleLoggerProvider());
#else
            builder.AddConsole();
#endif

            builder.SetMinimumLevel(LogLevel.Information);
            builder.AddFilter("Uno", LogLevel.Warning);
            builder.AddFilter("Windows", LogLevel.Warning);
            builder.AddFilter("Microsoft", LogLevel.Warning);
        });

        global::Uno.Extensions.LogExtensionPoint.AmbientLoggerFactory = factory;

#if HAS_UNO
        global::Uno.UI.Adapter.Microsoft.Extensions.Logging.LoggingAdapter.Initialize();
#endif
#endif
    }
}
