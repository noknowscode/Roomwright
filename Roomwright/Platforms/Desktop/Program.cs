using Uno.UI.Hosting;

namespace Roomwright;

internal class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        App.InitializeLogging();

        var host = UnoPlatformHostBuilder.Create()
            .App(() => new App())
            .UseX11(x11 =>
            {
                // Headless test runs (Xvfb): the GPU backends present a frame only after input, so live
                // render progress looks frozen in screenshots. ROOMWRIGHT_X11_BACKEND=Software fixes that.
                if (Enum.TryParse<X11RenderingBackend>(Environment.GetEnvironmentVariable("ROOMWRIGHT_X11_BACKEND"), ignoreCase: true, out var backend))
                {
                    x11.ForceRenderingBackend(backend);
                }
            })
            .UseLinuxFrameBuffer()
            .UseMacOS()
            .UseWin32()
            .Build();

        host.Run();
    }
}
