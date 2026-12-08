using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;

namespace ClassicDeskClock;

/// <summary>Network-corrected time and timezone management. Never touches the Windows system clock.</summary>
internal static class TimeService
{
    public static TimeSpan Offset { get; private set; }
    public static TimeZoneMode Mode { get; private set; } = TimeZoneMode.System;
    public static TimeZoneInfo Zone { get; private set; } = TimeZoneInfo.Local;
    public static DateTime? LastSyncUtc { get; private set; }
    public static string? LastServer { get; private set; }
    public static bool Offline { get; private set; } = true;

    public static DateTime UtcNow => DateTime.UtcNow + Offset;
    public static DateTime Now => TimeZoneInfo.ConvertTimeFromUtc(UtcNow, Zone);

    public static void ApplySettings(AppSettings s)
    {
        Mode = s.TimeZoneMode;
        switch (s.TimeZoneMode)
        {
            case TimeZoneMode.FixedOffset:
                Zone = CreateFixedZone(s.FixedOffsetMinutes);
                break;
            case TimeZoneMode.Standard when !string.IsNullOrWhiteSpace(s.TimeZoneId):
                try
                {
                    Zone = TimeZoneInfo.FindSystemTimeZoneById(s.TimeZoneId);
                }
                catch
                {
                    Log.Warn($"Unknown TimeZoneId '{s.TimeZoneId}', falling back to system timezone.");
                    Mode = TimeZoneMode.System;
                    Zone = TimeZoneInfo.Local;
                }
                break;
            default:
                Mode = TimeZoneMode.System;
                Zone = TimeZoneInfo.Local;
                break;
        }
    }

    public static TimeZoneInfo CreateFixedZone(int offsetMinutes)
    {
        int clamped = Math.Clamp(offsetMinutes, -720, 840);
        var off = TimeSpan.FromMinutes(clamped);
        string name = FormatOffset("GMT", off);
        return TimeZoneInfo.CreateCustomTimeZone($"Fixed_{clamped}", off, name, name);
    }

    public static string FormatOffset(string prefix, TimeSpan off)
    {
        if (off == TimeSpan.Zero) return $"{prefix}+0";
        var sign = off < TimeSpan.Zero ? "-" : "+";
        var abs = off.Duration();
        return abs.Minutes == 0 ? $"{prefix}{sign}{abs.Hours}" : $"{prefix}{sign}{abs.Hours}:{abs.Minutes:00}";
    }

    public static string ZoneLabel()
    {
        var utc = UtcNow;
        if (Mode == TimeZoneMode.FixedOffset)
            return FormatOffset("GMT", Zone.BaseUtcOffset);

        var off = Zone.GetUtcOffset(utc);
        var text = FormatOffset("UTC", off);
        return Zone.IsDaylightSavingTime(utc) ? text + " DST" : text;
    }

    public static void RefreshSystemZone()
    {
        TimeZoneInfo.ClearCachedData();
        if (Mode == TimeZoneMode.System) Zone = TimeZoneInfo.Local;
    }

    /// <summary>Tries each server in order. On failure keeps the last known offset (0 if never synced).</summary>
    public static async Task<bool> SyncAsync(IEnumerable<string> servers)
    {
        foreach (var server in servers)
        {
            try
            {
                Offset = await QueryOffsetAsync(server);
                LastSyncUtc = DateTime.UtcNow;
                LastServer = server;
                Offline = false;
                return true;
            }
            catch { /* try next server */ }
        }
        Offline = true;
        return false;
    }

    private static async Task<TimeSpan> QueryOffsetAsync(string host, int samples = 4, int timeoutMs = 2000)
    {
        var addrs = await Dns.GetHostAddressesAsync(host);
        var ip = addrs.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork) ?? addrs[0];
        using var udp = new UdpClient(ip.AddressFamily);
        udp.Connect(ip, 123);

        TimeSpan? best = null;
        var bestDelay = TimeSpan.MaxValue;
        for (var i = 0; i < samples; i++)
        {
            try
            {
                var req = new byte[48];
                req[0] = 0x1B; // LI=0, VN=3, Mode=3 (client)
                var t1 = DateTime.UtcNow;
                await udp.SendAsync(req, req.Length);
                using var cts = new CancellationTokenSource(timeoutMs);
                var res = await udp.ReceiveAsync(cts.Token);
                var t4 = DateTime.UtcNow;

                var d = res.Buffer;
                if (d.Length < 48 || (d[0] & 7) != 4 || d[1] == 0 || d[1] > 15) continue;
                var t2 = ReadTimestamp(d, 32);
                var t3 = ReadTimestamp(d, 40);
                var delay = (t4 - t1) - (t3 - t2);
                if (delay < bestDelay)
                {
                    bestDelay = delay;
                    best = ((t2 - t1) + (t3 - t4)) / 2;
                }
            }
            catch (OperationCanceledException) { }
            if (i < samples - 1) await Task.Delay(100);
        }
        if (best is not { } offset) throw new TimeoutException($"NTP {host} no response");
        if (offset.Duration() > TimeSpan.FromDays(1)) throw new InvalidDataException("NTP offset implausible");
        return offset;
    }

    private static DateTime ReadTimestamp(byte[] b, int o)
    {
        ulong sec = BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(o));
        ulong frac = BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(o + 4));
        var ticks = (long)(sec * TimeSpan.TicksPerSecond + ((frac * TimeSpan.TicksPerSecond) >> 32));
        return new DateTime(1900, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddTicks(ticks);
    }
}
