using Microsoft.Win32;

namespace ClassicDeskClock;

internal sealed class ClockApp : ApplicationContext
{
    private readonly AppSettings _s = AppSettings.Load();
    private readonly ClockWindow _clock;
    private readonly NotifyIcon _tray;
    private readonly ContextMenuStrip _menu;
    private readonly System.Windows.Forms.Timer _frame = new();
    private readonly System.Windows.Forms.Timer _watchdog = new() { Interval = 2000 };
    private readonly System.Windows.Forms.Timer _ntp = new() { Interval = 6 * 3600 * 1000 };
    private ToolStripMenuItem _syncStatus = null!;
    private ToolStripMenuItem _tzCurrent = null!;
    private bool _syncing;
    private bool _tzDialogOpen;

    private static readonly (string Name, int Dip)[] Sizes = { ("小", 110), ("中", 150), ("大", 210), ("特大", 280) };
    private static readonly int[] Opacities = { 100, 80, 60, 40, 20 };
    private static readonly (string Name, int Minutes)[] QuickGmt =
    {
        ("GMT+8（北京 / 新加坡）", 480),
        ("GMT+9（东京 / 首尔）", 540),
        ("GMT+5:30（印度）", 330),
        ("GMT+0（伦敦标准）", 0),
        ("GMT-5（美东标准）", -300),
        ("GMT-8（美西标准）", -480),
    };

    public ClockApp(LayerMode? forcedLayer = null)
    {
        // Lets SystemEvents and async continuations marshal back to this UI thread.
        SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());

        if (forcedLayer is { } fl)
        {
            Log.Info($"Layer forced from command line: {fl}");
            _s.Layer = fl;
        }
        TimeService.ApplySettings(_s);
        Log.Info($"Settings: pos=({_s.X},{_s.Y}) sizeDip={_s.SizeDip} opacity={_s.OpacityPercent}% layer={_s.Layer} " +
                 $"seconds={(_s.ShowSeconds ? (_s.SweepSeconds ? "sweep" : "tick") : "hidden")} locked={_s.Locked} " +
                 $"tzMode={_s.TimeZoneMode} tz={TimeService.ZoneLabel()}");
        foreach (var sc in Screen.AllScreens)
            Log.Info($"Screen {sc.DeviceName} primary={sc.Primary} bounds={sc.Bounds} work={sc.WorkingArea} dpi={Native.DpiAtPoint(sc.Bounds.Location)}");

        EnsureVisiblePosition();
        _clock = new ClockWindow(_s);
        _clock.MenuRequested += ShowMenuAtCursor;
        _clock.Moved += SavePosition;
        _clock.Create();
        _clock.ApplyLayer(_s.Layer);

        _menu = BuildMenu();
        _tray = new NotifyIcon
        {
            Icon = MakeTrayIcon(),
            Text = "ClassicDesk Clock",
            ContextMenuStrip = _menu,
            Visible = true,
        };

        _frame.Tick += (_, _) => { _clock.Render(); ScheduleFrame(); };
        ScheduleFrame();
        _frame.Start();

        _watchdog.Tick += (_, _) => Watchdog();
        _watchdog.Start();

        _ntp.Tick += async (_, _) => await SyncNow();
        _ntp.Start();

        SystemEvents.TimeChanged += OnTimeChanged;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        SystemEvents.DisplaySettingsChanged += OnDisplayChanged;

        _ = SyncNow();
        Log.Info("Startup complete.");
    }

    // ---------- timing ----------

    private void ScheduleFrame()
    {
        var now = TimeService.Now;
        int interval;
        if (!_s.ShowSeconds)
            interval = 10_000 - (now.Second % 10 * 1000 + now.Millisecond); // minute hand: every 10s is plenty
        else if (_s.SweepSeconds)
            interval = 16;
        else
            interval = 1000 - now.Millisecond + 2; // land just after each true second
        _frame.Interval = Math.Max(10, interval);
    }

    private void Watchdog()
    {
        if (!_clock.IsAlive)
        {
            // Explorer restarted and took our child window with it: recreate.
            Log.Warn("Watchdog: clock window is gone (Explorer restart?). Recreating.");
            _clock.Create();
            _clock.ApplyLayer(_s.Layer);
            return;
        }
        if (_s.Layer == LayerMode.Desktop) _clock.EnsureDesktopAttached();
    }

    private async Task SyncNow()
    {
        if (_syncing) return;
        _syncing = true;
        try
        {
            Log.Info($"NTP sync starting: {string.Join(", ", _s.NtpServers)}");
            var ok = await TimeService.SyncAsync(_s.NtpServers);
            if (ok) Log.Info($"NTP sync OK via {TimeService.LastServer}, offset={TimeService.Offset.TotalMilliseconds:F1} ms");
            else Log.Warn("NTP sync failed on all servers -> offline mode");
            _clock.Render();
        }
        catch (Exception ex) { Log.Error("NTP sync error", ex); }
        finally { _syncing = false; }
    }

    private void OnTimeChanged(object? sender, EventArgs e)
    {
        Log.Info("System time/time zone changed.");
        TimeService.RefreshSystemZone();
        _ = SyncNow();
    }

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume) _ = SyncNow();
    }

    private void OnDisplayChanged(object? sender, EventArgs e)
    {
        if (!_clock.IsAlive) return;
        var b = _clock.ScreenBounds();
        Log.Info($"Display settings changed; clock at {b}");
        if (!IsVisibleOnAnyScreen(b))
        {
            _s.X = _s.Y = null;
            EnsureVisiblePosition();
            _clock.MoveTo(_s.X!.Value, _s.Y!.Value);
            _s.Save();
        }
        _clock.Render();
    }

    // ---------- position ----------

    private static bool IsVisibleOnAnyScreen(Rectangle r)
    {
        var probe = new Rectangle(r.X + r.Width / 4, r.Y + r.Height / 4, Math.Max(1, r.Width / 2), Math.Max(1, r.Height / 2));
        return Screen.AllScreens.Any(sc => sc.WorkingArea.IntersectsWith(probe));
    }

    private void EnsureVisiblePosition()
    {
        if (_s.X is { } x && _s.Y is { } y)
        {
            int est = _s.SizeDip * Native.DpiAtPoint(new Point(x, y)) / 96;
            if (IsVisibleOnAnyScreen(new Rectangle(x, y, est, est))) return;
            Log.Warn($"Saved position ({x},{y}) is not visible on any screen; resetting.");
        }
        var wa = Screen.PrimaryScreen!.WorkingArea;
        int px = _s.SizeDip * Native.DpiAtPoint(wa.Location) / 96;
        int margin = 40 * Native.DpiAtPoint(wa.Location) / 96;
        _s.X = wa.Right - px - margin;
        _s.Y = wa.Top + margin;
        Log.Info($"Default position on primary screen: ({_s.X},{_s.Y})");
    }

    private void SavePosition()
    {
        var b = _clock.ScreenBounds();
        _s.X = b.X;
        _s.Y = b.Y;
        Log.Info($"Position saved: ({b.X},{b.Y})");
        _s.Save();
    }

    private void ResetPosition()
    {
        _s.X = _s.Y = null;
        EnsureVisiblePosition();
        _clock.MoveTo(_s.X!.Value, _s.Y!.Value);
        _s.Save();
    }

    // ---------- menu ----------

    private void ShowMenuAtCursor()
    {
        _menu.Show(Cursor.Position);
        Native.SetForegroundWindow(_menu.Handle);
    }

    private ContextMenuStrip BuildMenu()
    {
        var m = new ContextMenuStrip();

        var size = new ToolStripMenuItem("大小");
        foreach (var (name, dip) in Sizes)
            size.DropDownItems.Add(Radio(name, () => _s.SizeDip == dip, () => _s.SizeDip = dip));

        var opacity = new ToolStripMenuItem("不透明度");
        foreach (var o in Opacities)
            opacity.DropDownItems.Add(Radio($"{o}%", () => _s.OpacityPercent == o, () => _s.OpacityPercent = o));

        var seconds = new ToolStripMenuItem("秒针");
        seconds.DropDownItems.Add(Radio("跳秒", () => _s.ShowSeconds && !_s.SweepSeconds, () => { _s.ShowSeconds = true; _s.SweepSeconds = false; }));
        seconds.DropDownItems.Add(Radio("扫秒（平滑）", () => _s.ShowSeconds && _s.SweepSeconds, () => { _s.ShowSeconds = true; _s.SweepSeconds = true; }));
        seconds.DropDownItems.Add(Radio("隐藏秒针", () => !_s.ShowSeconds, () => _s.ShowSeconds = false));

        var layer = new ToolStripMenuItem("层级");
        layer.DropDownItems.Add(Radio("贴合桌面（Win+D 不隐藏）", () => _s.Layer == LayerMode.Desktop, () => SetLayer(LayerMode.Desktop)));
        layer.DropDownItems.Add(Radio("置于底层", () => _s.Layer == LayerMode.Bottom, () => SetLayer(LayerMode.Bottom)));
        layer.DropDownItems.Add(Radio("窗口置顶", () => _s.Layer == LayerMode.Topmost, () => SetLayer(LayerMode.Topmost)));

        var tz = new ToolStripMenuItem("时区");
        _tzCurrent = new ToolStripMenuItem { Enabled = false };
        tz.DropDownItems.Add(_tzCurrent);
        tz.DropDownItems.Add(new ToolStripSeparator());
        tz.DropDownItems.Add(Radio("跟随系统时区", () => _s.TimeZoneMode == TimeZoneMode.System, () => ApplyTimeZone(TimeZoneMode.System, null, _s.FixedOffsetMinutes)));
        tz.DropDownItems.Add(new ToolStripMenuItem("选择时区 / 自定义 GMT 偏移…", null, (_, _) => OpenTimeZoneDialog()));
        tz.DropDownItems.Add(new ToolStripSeparator());
        foreach (var (name, mins) in QuickGmt)
            tz.DropDownItems.Add(Radio(name, () => _s.TimeZoneMode == TimeZoneMode.FixedOffset && _s.FixedOffsetMinutes == mins,
                () => ApplyTimeZone(TimeZoneMode.FixedOffset, null, mins)));

        var showDate = Check("显示日期与时区", () => _s.ShowDate, () => _s.ShowDate = !_s.ShowDate);
        var locked = Check("锁定位置", () => _s.Locked, () => _s.Locked = !_s.Locked);
        var autostart = Check("开机自动启动", AutoStart.IsEnabled, () => AutoStart.Set(!AutoStart.IsEnabled()));

        _syncStatus = new ToolStripMenuItem { Enabled = false };
        var syncNow = new ToolStripMenuItem("立即校时", null, async (_, _) => await SyncNow());

        m.Items.AddRange(new ToolStripItem[]
        {
            size, opacity, seconds, showDate, tz, layer,
            new ToolStripSeparator(),
            locked,
            new ToolStripMenuItem("重置位置", null, (_, _) => ResetPosition()),
            autostart,
            new ToolStripSeparator(),
            syncNow, _syncStatus,
            new ToolStripSeparator(),
            new ToolStripMenuItem("输出诊断信息", null, (_, _) => _clock.DumpState("menu")),
            new ToolStripMenuItem("退出", null, (_, _) => ExitThread()),
        });

        m.Opening += (_, _) =>
        {
            RefreshChecks(m.Items);
            _tzCurrent.Text = $"当前：{TimeService.ZoneLabel()}（{(_s.TimeZoneMode == TimeZoneMode.System ? "系统" : _s.TimeZoneMode == TimeZoneMode.FixedOffset ? "固定偏移" : "标准时区")}）";
            _syncStatus.Text = TimeService.Offline
                ? (TimeService.LastSyncUtc == null ? "离线模式（使用系统时间）" : "离线模式（沿用上次校准）")
                : $"已校准 {TimeService.LastServer}，偏移 {TimeService.Offset.TotalMilliseconds:+0;-0;0} ms";
        };
        return m;
    }

    private ToolStripMenuItem Radio(string text, Func<bool> isOn, Action apply) =>
        Item(text, isOn, () => { apply(); OnSettingChanged(); });

    private ToolStripMenuItem Check(string text, Func<bool> isOn, Action toggle) =>
        Item(text, isOn, () => { toggle(); OnSettingChanged(); });

    private static ToolStripMenuItem Item(string text, Func<bool> isOn, Action onClick)
    {
        var item = new ToolStripMenuItem(text) { Tag = isOn };
        item.Click += (_, _) => onClick();
        return item;
    }

    private static void RefreshChecks(ToolStripItemCollection items)
    {
        foreach (ToolStripItem it in items)
        {
            if (it is not ToolStripMenuItem mi) continue;
            if (mi.Tag is Func<bool> isOn) mi.Checked = isOn();
            if (mi.HasDropDownItems) RefreshChecks(mi.DropDownItems);
        }
    }

    private void ApplyTimeZone(TimeZoneMode mode, string? zoneId, int offsetMinutes)
    {
        _s.TimeZoneMode = mode;
        if (zoneId != null) _s.TimeZoneId = zoneId;
        _s.FixedOffsetMinutes = offsetMinutes;
        TimeService.ApplySettings(_s);
        Log.Info($"Timezone -> mode={_s.TimeZoneMode}, label={TimeService.ZoneLabel()}, id={_s.TimeZoneId}, offsetMin={_s.FixedOffsetMinutes}");
        OnSettingChanged();
    }

    private void OpenTimeZoneDialog()
    {
        if (_tzDialogOpen) return;
        _tzDialogOpen = true;
        try
        {
            using var dlg = new TimeZoneDialog(_s);
            if (dlg.ShowDialog() == DialogResult.OK)
                ApplyTimeZone(dlg.SelectedMode, dlg.SelectedTimeZoneId, dlg.SelectedOffsetMinutes);
        }
        finally { _tzDialogOpen = false; }
    }

    private void SetLayer(LayerMode mode)
    {
        Log.Info($"Menu: layer -> {mode}");
        _s.Layer = mode;
        _clock.ApplyLayer(mode);
    }

    private void OnSettingChanged()
    {
        _s.Save();
        _clock.Render();
        ScheduleFrame();
    }

    private static Icon MakeTrayIcon()
    {
        try
        {
            if (Environment.ProcessPath is { } exe && Icon.ExtractAssociatedIcon(exe) is { } icon)
                return icon;
        }
        catch { /* fallback to drawn icon */ }

        using var bmp = new Bitmap(32, 32, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(bmp))
        using (var r = new ClockRenderer())
        {
            g.Clear(Color.Transparent);
            r.Draw(g, 32, new DateTime(2000, 1, 1, 10, 10, 35), new AppSettings { ShowDate = false });
        }
        return Icon.FromHandle(bmp.GetHicon());
    }

    protected override void ExitThreadCore()
    {
        Log.Info("Exit requested.");
        _frame.Stop();
        _watchdog.Stop();
        _ntp.Stop();
        SystemEvents.TimeChanged -= OnTimeChanged;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
        if (_clock.IsAlive) SavePosition();
        _tray.Visible = false;
        _tray.Dispose();
        _clock.Dispose();
        base.ExitThreadCore();
    }
}

/// <summary>Unpackaged build: HKCU Run key. (MSIX build will need a StartupTask instead.)</summary>
internal static class AutoStart
{
    private const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Name = "ClassicDeskClock";

    public static bool IsEnabled()
    {
        using var k = Registry.CurrentUser.OpenSubKey(Key);
        return k?.GetValue(Name) is string;
    }

    public static void Set(bool on)
    {
        using var k = Registry.CurrentUser.CreateSubKey(Key);
        if (on) k.SetValue(Name, $"\"{Environment.ProcessPath}\"");
        else k.DeleteValue(Name, false);
    }
}
