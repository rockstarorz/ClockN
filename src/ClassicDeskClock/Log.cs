using System.Runtime.InteropServices;
using System.Text;

namespace ClassicDeskClock;

/// <summary>Diagnostic log: %AppData%\ClassicDeskClock\log.txt, and the parent console when started with --console.</summary>
internal static class Log
{
    private static readonly object Gate = new();
    private static StreamWriter? _file;
    private static bool _console;

    public static string FilePath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ClassicDeskClock", "log.txt");

    [DllImport("kernel32.dll")] private static extern bool AttachConsole(int pid);

    public static void Init(bool console)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            _file = new StreamWriter(FilePath, append: false, Encoding.UTF8) { AutoFlush = true };
        }
        catch { /* logging must never crash the app */ }

        if (console && AttachConsole(-1))
        {
            var stdout = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
            Console.OutputEncoding = Encoding.UTF8;
            Console.SetOut(stdout);
            _console = true;
            Console.WriteLine();
        }
        Info($"log file: {FilePath}");
    }

    public static void Info(string msg) => Write("INFO", msg);
    public static void Warn(string msg) => Write("WARN", msg);
    public static void Error(string msg, Exception? ex = null) => Write("ERR ", ex == null ? msg : $"{msg}: {ex}");

    /// <summary>Logs a Win32 call result with GetLastError when it failed.</summary>
    public static void Win32(string what, bool ok)
    {
        if (ok) Info($"{what} -> OK");
        else Warn($"{what} -> FAILED, GetLastError={Marshal.GetLastWin32Error()}");
    }

    private static void Write(string level, string msg)
    {
        var line = $"{DateTime.Now:HH:mm:ss.fff} [{level}] {msg}";
        lock (Gate)
        {
            try { _file?.WriteLine(line); } catch { }
            if (_console) try { Console.WriteLine(line); } catch { }
        }
    }
}
