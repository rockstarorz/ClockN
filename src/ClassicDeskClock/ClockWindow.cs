using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using static ClassicDeskClock.Native;

namespace ClassicDeskClock;

/// <summary>
/// Per-pixel-alpha top-level layered window. Three layer modes:
///  Desktop – stays top-level (so DWM/UpdateLayeredWindow works reliably on Win10/11 24H2+),
///            pinned immediately above the desktop host (Progman/WorkerW with SHELLDLL_DefView)
///            and tracks foreground changes so Win+D keeps the clock visible while normal apps cover it.
///  Bottom  – pinned to HWND_BOTTOM (normal apps cover it; Win+D may cover it).
///  Topmost – always on top.
/// </summary>
internal sealed class ClockWindow : NativeWindow, IDisposable
{
    private readonly AppSettings _s;
    private readonly ClockRenderer _renderer = new();
    private readonly Surface _surface = new();
    private readonly WinEventDelegate _winEventCallback;
    private readonly System.Windows.Forms.Timer _followUpTimer = new();
    private IntPtr _fgHook;
    private IntPtr _minHook;
    private int _followUpStage;
    private int _lastSize;
    private bool _ulwFailed;
    private bool _updatingZOrder;

    public LayerMode ActualLayer { get; private set; } = LayerMode.Bottom;
    public event Action? Moved;
    public event Action? MenuRequested;

    public ClockWindow(AppSettings s)
    {
        _s = s;
        _winEventCallback = OnWinEvent;
        _followUpTimer.Tick += OnFollowUpTick;
    }

    public bool IsAlive => Handle != IntPtr.Zero && IsWindow(Handle);

    public void Create()
    {
        _lastSize = 0;
        _ulwFailed = false;
        Log.Info($"Creating window at saved/initial pos ({_s.X},{_s.Y}), sizeDip={_s.SizeDip}");
        CreateHandle(new CreateParams
        {
            Caption = "ClassicDesk Clock",
            Style = WS_POPUP,
            ExStyle = WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE,
            X = _s.X ?? 0,
            Y = _s.Y ?? 0,
            Width = 1,
            Height = 1,
        });
        Log.Info($"CreateHandle -> {Describe(Handle)}");
        Render();
        ShowWindow(Handle, SW_SHOWNOACTIVATE);
        DumpState("after create+show");
    }

    public void DumpState(string when)
    {
        if (!IsAlive) { Log.Warn($"[{when}] window handle is dead"); return; }
        GetWindowRect(Handle, out var rc);
        var style = (long)GetWindowLongPtr(Handle, GWL_STYLE);
        var ex = (long)GetWindowLongPtr(Handle, GWL_EXSTYLE);
        var host = DesktopHost.Find();
        var aboveHost = host != IntPtr.Zero ? GetWindow(host, GW_HWNDPREV) : IntPtr.Zero;
        Log.Info($"[{when}] hwnd={Describe(Handle)} rect=({rc.Left},{rc.Top})-({rc.Right},{rc.Bottom}) " +
                 $"visible={IsWindowVisible(Handle)} style=0x{style:X8} ex=0x{ex:X8} " +
                 $"layer={ActualLayer} dpi={DpiForWindow(Handle)} desktopHost={Describe(host)} aboveHost={Describe(aboveHost)}");
    }

    public Rectangle ScreenBounds()
    {
        GetWindowRect(Handle, out var rc);
        return Rectangle.FromLTRB(rc.Left, rc.Top, rc.Right, rc.Bottom);
    }

    public void MoveTo(int x, int y)
    {
        SetWindowPos(Handle, IntPtr.Zero, x, y, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
    }

    public void ApplyLayer(LayerMode mode)
    {
        if (!IsAlive) return;
        Log.Info($"ApplyLayer({mode}) requested, current={ActualLayer}");
        ActualLayer = mode;

        if (mode == LayerMode.Desktop)
        {
            InstallForegroundHook();
            SetZOrder(HWND_NOTOPMOST);
            SyncDesktopZOrder("apply");
        }
        else
        {
            RemoveForegroundHook();
            if (mode == LayerMode.Topmost)
            {
                SetZOrder(HWND_TOPMOST);
            }
            else
            {
                SetZOrder(HWND_NOTOPMOST);
                SetZOrder(HWND_BOTTOM);
            }
        }
        Render();
        DumpState($"after ApplyLayer({mode})");
    }

    /// <summary>Called periodically and on foreground changes to keep the clock right above DesktopHost.</summary>
    public void EnsureDesktopAttached()
    {
        if (!IsAlive || ActualLayer != LayerMode.Desktop) return;
        SyncDesktopZOrder("watchdog");
    }

    private void OnWinEvent(IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (!IsAlive || ActualLayer != LayerMode.Desktop) return;
        string tag = eventType switch
        {
            EVENT_SYSTEM_FOREGROUND => $"fg={Describe(hwnd)}",
            EVENT_SYSTEM_MINIMIZESTART => "minStart",
            EVENT_SYSTEM_MINIMIZEEND => "minEnd",
            _ => $"ev=0x{eventType:X}",
        };
        SyncDesktopZOrder(tag);

        // Win+D raises Progman/WorkerW asynchronously right after firing foreground/minimize events.
        // Schedule quick follow-ups at 30ms and 120ms so we catch the raise immediately instead of waiting 2s.
        if (eventType != EVENT_SYSTEM_FOREGROUND || hwnd == DesktopHost.Find())
            ScheduleFollowUp();
    }

    private void ScheduleFollowUp()
    {
        _followUpStage = 1;
        _followUpTimer.Stop();
        _followUpTimer.Interval = 30;
        _followUpTimer.Start();
    }

    private void OnFollowUpTick(object? sender, EventArgs e)
    {
        _followUpTimer.Stop();
        if (!IsAlive || ActualLayer != LayerMode.Desktop) return;
        if (_followUpStage == 1)
        {
            SyncDesktopZOrder("followUp-30ms");
            _followUpStage = 2;
            _followUpTimer.Interval = 90; // 30 + 90 = 120ms total
            _followUpTimer.Start();
        }
        else if (_followUpStage == 2)
        {
            _followUpStage = 0;
            SyncDesktopZOrder("followUp-120ms");
        }
    }

    /// <summary>
    /// Places the clock immediately above the desktop host (Progman/WorkerW with SHELLDLL_DefView):
    /// - Skips invisible helper windows (e.g. IME) when inspecting Z-order above desktopHost.
    /// - Normally desktopHost is at the bottom, so the clock stays below every app window.
    /// - On Win+D, Windows raises desktopHost above normal windows; placing the clock immediately
    ///   above desktopHost keeps it visible on the desktop while still below topmost windows (taskbar).
    /// </summary>
    private void SyncDesktopZOrder(string reason)
    {
        var host = DesktopHost.Find();
        if (host == IntPtr.Zero)
        {
            SetZOrder(HWND_BOTTOM);
            return;
        }

        // Walk upward from desktopHost, skipping invisible windows (like IME) until we hit
        // our own clock or the first visible window above the desktop.
        var above = GetWindow(host, GW_HWNDPREV);
        while (above != IntPtr.Zero && above != Handle && !IsWindowVisible(above))
            above = GetWindow(above, GW_HWNDPREV);

        bool selfTopmost = ((long)GetWindowLongPtr(Handle, GWL_EXSTYLE) & WS_EX_TOPMOST) != 0;
        if (IsIconic(Handle)) ShowWindow(Handle, SW_SHOWNOACTIVATE);

        // If desktopHost is raised (Win+D), no normal visible window sits above it (only null or TOPMOST windows like taskbar).
        // A non-topmost HWND_TOP cannot rise above a raised desktopHost in Win11, so we temporarily place the clock
        // in the topmost band (right below `above` if `above` is topmost, e.g. taskbar) until any normal window returns.
        bool desktopRaised = above == IntPtr.Zero ||
            (above != Handle && ((long)GetWindowLongPtr(above, GWL_EXSTYLE) & WS_EX_TOPMOST) != 0);

        if (above == Handle) return; // already immediately above desktopHost

        if (desktopRaised)
        {
            if (!selfTopmost) SetZOrder(HWND_TOPMOST);
            if (above != IntPtr.Zero) SetZOrder(above); // stay below taskbar / other topmost windows, above desktopHost
            if (reason != "watchdog")
                Log.Info($"Desktop Z-order synced ({reason}): Win+D raised -> TOPMOST below {(above == IntPtr.Zero ? "top" : Describe(above))}");
        }
        else
        {
            if (selfTopmost) SetZOrder(HWND_NOTOPMOST);
            SetZOrder(above); // insert right below `above`, i.e. immediately above `host`
            if (reason != "watchdog")
                Log.Info($"Desktop Z-order synced ({reason}): normal -> below {Describe(above)}");
        }
    }

    private void SetZOrder(IntPtr insertAfter)
    {
        _updatingZOrder = true;
        try
        {
            SetWindowPos(Handle, insertAfter, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_SHOWWINDOW);
        }
        finally
        {
            _updatingZOrder = false;
        }
    }

    private void InstallForegroundHook()
    {
        if (_fgHook == IntPtr.Zero)
        {
            _fgHook = SetWinEventHook(
                EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND,
                IntPtr.Zero, _winEventCallback, 0, 0,
                WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
            Log.Info($"Foreground hook installed: 0x{_fgHook.ToInt64():X}");
        }
        if (_minHook == IntPtr.Zero)
        {
            _minHook = SetWinEventHook(
                EVENT_SYSTEM_MINIMIZESTART, EVENT_SYSTEM_MINIMIZEEND,
                IntPtr.Zero, _winEventCallback, 0, 0,
                WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
            Log.Info($"Minimize hook installed: 0x{_minHook.ToInt64():X}");
        }
    }

    private void RemoveForegroundHook()
    {
        _followUpTimer.Stop();
        if (_fgHook != IntPtr.Zero) { UnhookWinEvent(_fgHook); _fgHook = IntPtr.Zero; }
        if (_minHook != IntPtr.Zero) { UnhookWinEvent(_minHook); _minHook = IntPtr.Zero; }
    }

    public void Render()
    {
        if (!IsAlive) return;
        int dpi = DpiForWindow(Handle);
        int size = Math.Max(32, (int)Math.Round(_s.SizeDip * dpi / 96.0));
        _surface.Ensure(size);
        _renderer.Draw(_surface.Graphics!, size, TimeService.Now, _s);
        _surface.Graphics!.Flush(System.Drawing.Drawing2D.FlushIntention.Sync);

        var sz = new SIZE { CX = size, CY = size };
        var src = new POINT();
        var blend = new BLENDFUNCTION
        {
            BlendOp = AC_SRC_OVER,
            SourceConstantAlpha = (byte)(255 * Math.Clamp(_s.OpacityPercent, 20, 100) / 100),
            AlphaFormat = AC_SRC_ALPHA,
        };
        var ok = UpdateLayeredWindow(Handle, IntPtr.Zero, IntPtr.Zero, ref sz, _surface.MemDC, ref src, 0, ref blend, ULW_ALPHA);
        if (!ok && !_ulwFailed) { _ulwFailed = true; Log.Win32($"UpdateLayeredWindow size={size} dpi={dpi} layer={ActualLayer}", false); }
        else if (ok && (_ulwFailed || size != _lastSize)) { _ulwFailed = false; Log.Info($"UpdateLayeredWindow OK size={size}px dpi={dpi} opacity={_s.OpacityPercent}% layer={ActualLayer}"); }
        _lastSize = size;
    }

    protected override void WndProc(ref Message m)
    {
        switch (m.Msg)
        {
            case WM_NCHITTEST:
                m.Result = _s.Locked ? HTCLIENT : HTCAPTION;
                return;
            case WM_MOUSEACTIVATE:
                m.Result = MA_NOACTIVATE;
                return;
            case WM_NCRBUTTONDOWN:
            case WM_RBUTTONDOWN:
            case WM_NCLBUTTONDBLCLK:
                return;
            case WM_NCRBUTTONUP:
            case WM_RBUTTONUP:
                MenuRequested?.Invoke();
                return;
            case WM_EXITSIZEMOVE:
                base.WndProc(ref m);
                Moved?.Invoke();
                return;
            case WM_WINDOWPOSCHANGING when !_updatingZOrder && ActualLayer != LayerMode.Topmost:
                var wp = Marshal.PtrToStructure<WINDOWPOS>(m.LParam);
                if (ActualLayer == LayerMode.Bottom)
                {
                    wp.hwndInsertAfter = HWND_BOTTOM;
                    wp.flags &= ~SWP_NOZORDER;
                }
                else
                {
                    // Desktop mode: prevent clicks/drags from popping the clock above app windows.
                    wp.flags |= SWP_NOZORDER;
                }
                Marshal.StructureToPtr(wp, m.LParam, false);
                break;
        }
        base.WndProc(ref m);
    }

    public void Dispose()
    {
        RemoveForegroundHook();
        _followUpTimer.Dispose();
        if (Handle != IntPtr.Zero) DestroyHandle();
        _surface.Dispose();
        _renderer.Dispose();
    }

    /// <summary>32bpp top-down DIB section shared by GDI+ (drawing) and UpdateLayeredWindow.</summary>
    private sealed class Surface : IDisposable
    {
        private IntPtr _hBitmap, _oldBitmap;
        private int _size;
        private Bitmap? _bitmap;
        public IntPtr MemDC { get; private set; }
        public Graphics? Graphics { get; private set; }

        public void Ensure(int size)
        {
            if (size == _size && Graphics != null) return;
            Dispose();
            var screen = GetDC(IntPtr.Zero);
            MemDC = CreateCompatibleDC(screen);
            ReleaseDC(IntPtr.Zero, screen);
            var bi = new BITMAPINFO { biSize = 40, biWidth = size, biHeight = -size, biPlanes = 1, biBitCount = 32 };
            _hBitmap = CreateDIBSection(MemDC, ref bi, 0, out var bits, IntPtr.Zero, 0);
            _oldBitmap = SelectObject(MemDC, _hBitmap);
            _bitmap = new Bitmap(size, size, size * 4, PixelFormat.Format32bppPArgb, bits);
            Graphics = Graphics.FromImage(_bitmap);
            _size = size;
        }

        public void Dispose()
        {
            Graphics?.Dispose(); Graphics = null;
            _bitmap?.Dispose(); _bitmap = null;
            if (MemDC != IntPtr.Zero)
            {
                SelectObject(MemDC, _oldBitmap);
                DeleteObject(_hBitmap);
                DeleteDC(MemDC);
                MemDC = IntPtr.Zero;
            }
            _size = 0;
        }
    }
}

internal static class DesktopHost
{
    /// <summary>Top-level shell window (Progman or WorkerW) that currently contains the desktop icon view.</summary>
    public static IntPtr Find()
    {
        IntPtr host = IntPtr.Zero;
        EnumWindows((h, _) =>
        {
            if (FindWindowEx(h, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero)
            {
                host = h;
                return false;
            }
            return true;
        }, IntPtr.Zero);
        return host;
    }
}
