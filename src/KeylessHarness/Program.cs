using System.Runtime.InteropServices;

namespace KeylessHarness;

public static class Program
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);

    public static void ReportFatal(string message)
    {
        try { Console.Error.WriteLine(message); } catch { }
        try
        {
            var dir = Path.Combine(App.Home, ".keyless");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "startup-error.log"), $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}\n");
        }
        catch { }
        if (OperatingSystem.IsWindows() && !Terminal.TtyOut)
        {
            try { MessageBoxW(IntPtr.Zero, message, "keyless", 0x10 /* MB_ICONERROR */); } catch { }
        }
    }

    [STAThread]
    public static int Main(string[] argv)
    {
        // "keyless bridge …" is the bridge of the "connect" skill (Blender, Roblox Studio)
        if (argv.Length > 0 && argv[0] == "bridge") return Bridge.Run(argv.Skip(1).ToArray());

        // Keep the local SDK available to this process and every child started later.
        ChildProc.ConfigureLocalDotnetPath();
        Terminal.Init();
        var a = Args.Parse(argv, out var exit);
        if (a == null) return exit ?? 0;
        var app = new App();
        App.Loop.Start();
        var hasDisplay = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY"))
            || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"));
        var desktopMode = a.Ui && hasDisplay && (a.Window ?? (App.SEA || (OperatingSystem.IsWindows() && !Terminal.TtyOut)));
        if (desktopMode)
        {
            a.Window = true;
            try
            {
                App.Loop.InvokeAsync(async () => app.Init(a)).GetAwaiter().GetResult();
                return Desktop.DesktopHost.Run(app);
            }
            catch (Exception e)
            {
                ReportFatal($"keyless could not start:\n\n{e.Message}");
                return 1;
            }
        }
        try
        {
            App.Loop.InvokeAsync(async () => { app.Init(a); await app.Start(); }).GetAwaiter().GetResult();
        }
        catch (Exception e)
        {
            ReportFatal($"keyless could not start:\n\n{e.Message}");
            return 1;
        }
        Thread.Sleep(Timeout.Infinite); // the program ends through Shutdown()
        return 0;
    }
}
