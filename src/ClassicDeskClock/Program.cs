namespace ClassicDeskClock;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        Log.Init(console: args.Contains("--console", StringComparer.OrdinalIgnoreCase));
        Log.Info($"ClassicDesk Clock starting, pid={Environment.ProcessId}, OS={Environment.OSVersion}, args=[{string.Join(' ', args)}]");

        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Error("Unhandled exception", e.ExceptionObject as Exception);
        Application.ThreadException += (_, e) => Log.Error("UI thread exception", e.Exception);
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);

        using var mutex = new Mutex(true, @"Local\ClassicDeskClock.SingleInstance", out var created);
        if (!created)
        {
            Log.Warn("Another instance is already running (single-instance mutex held). Exiting.");
            return;
        }

        // Optional override for troubleshooting: --layer desktop|bottom|topmost
        LayerMode? forced = null;
        var i = Array.FindIndex(args, a => a.Equals("--layer", StringComparison.OrdinalIgnoreCase));
        if (i >= 0 && i + 1 < args.Length && Enum.TryParse<LayerMode>(args[i + 1], true, out var lm)) forced = lm;

        try
        {
            ApplicationConfiguration.Initialize();
            Application.Run(new ClockApp(forced));
        }
        catch (Exception ex)
        {
            Log.Error("Fatal", ex);
        }
        Log.Info("Exited.");
    }
}
