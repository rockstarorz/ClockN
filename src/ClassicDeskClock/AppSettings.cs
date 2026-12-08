using System.Text.Json;
using System.Text.Json.Serialization;

namespace ClassicDeskClock;

internal enum LayerMode { Desktop, Bottom, Topmost }

internal enum TimeZoneMode { System, Standard, FixedOffset }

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
    public TimeZoneMode TimeZoneMode { get; set; } = TimeZoneMode.System;
    public string? TimeZoneId { get; set; }
    public int FixedOffsetMinutes { get; set; } = 480; // GMT+8 default, 30-min steps in [-720, +840]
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
        int clamped = Math.Clamp(s.FixedOffsetMinutes, -720, 840);
        s.FixedOffsetMinutes = (int)Math.Round(clamped / 30.0) * 30;
        if (s.NtpServers is not { Length: > 0 }) s.NtpServers = new AppSettings().NtpServers;
        return s;
    }
}
