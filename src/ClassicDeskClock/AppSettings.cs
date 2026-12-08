using System.Text.Json;
using System.Text.Json.Serialization;

namespace ClassicDeskClock;

internal enum LayerMode { Desktop, Bottom, Topmost }

internal sealed class AppSettings
{
    public int? X { get; set; }
    public int? Y { get; set; }
    public int SizeDip { get; set; } = 150;
    public int OpacityPercent { get; set; } = 100;
    public bool ShowSeconds { get; set; } = true;
    public bool SweepSeconds { get; set; }
    public bool ShowDate { get; set; } = true;
    public bool Locked { get; set; }
    public LayerMode Layer { get; set; } = LayerMode.Desktop;
    public string? TimeZoneId { get; set; }
    public string[] NtpServers { get; set; } = { "ntp.aliyun.com", "time.windows.com" };

    private static readonly string Dir =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ClassicDeskClock");
    private static readonly string FilePath = Path.Combine(Dir, "settings.json");
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return Sanitize(JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), Json) ?? new());
        }
        catch { /* corrupt file: fall back to defaults */ }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Dir);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json));
            File.Move(tmp, FilePath, true);
        }
        catch { /* non-fatal */ }
    }

    private static AppSettings Sanitize(AppSettings s)
    {
        s.SizeDip = Math.Clamp(s.SizeDip, 60, 600);
        s.OpacityPercent = Math.Clamp(s.OpacityPercent, 20, 100);
        if (s.NtpServers is not { Length: > 0 }) s.NtpServers = new AppSettings().NtpServers;
        return s;
    }
}
