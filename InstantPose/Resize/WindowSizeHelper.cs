using FFXIVClientStructs.FFXIV.Client.Graphics.Kernel;
using System;
using System.ComponentModel;
using System.Drawing;
using System.Numerics;
using System.Runtime.InteropServices;

namespace InstantPose.Resize;

//Fully managed implementation of the window resizing logic from https://github.com/ProjectMimer/xivr
public unsafe class WindowSizeHelper : IResizeSurface
{
    private readonly WindowSearchHelper _windowSearchHelper;

    [DllImport("user32.dll")]
    static extern bool AdjustWindowRect(ref Rect lpRect, uint dwStyle, bool bMenu);

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, UInt32 uFlags);

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool GetWindowRect(IntPtr hWnd, out Rect lpRect);

    [DllImport("user32.dll")]
    static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool GetWindowPlacement(IntPtr hWnd, ref WindowPlacement lpwndpl);

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool SetWindowPlacement(IntPtr hWnd, ref WindowPlacement lpwndpl);

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool GetClientRect(IntPtr hWnd, out Rect lpRect);

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool ClientToScreen(IntPtr hWnd, ref NativePoint lpPoint);

    [DllImport("user32.dll")]
    static extern IntPtr MonitorFromPoint(NativePoint point, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    static extern bool GetMonitorInfo(IntPtr hMonitor, ref MonitorInfo lpmi);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int SendMessageA(IntPtr hWnd, int wMsg, int wParam, int lParam);

    [DllImport("user32.dll", EntryPoint = "GetWindowLong")]
    static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    private IntPtr _gameWindowHandle = IntPtr.Zero;
    private bool _hasCenterAnchor;
    private long _centerAnchorX2;
    private long _centerAnchorY2;
    private Rect _lastAppliedWindowRect;

    public WindowSizeHelper(WindowSearchHelper windowSearchHelper)
    {
        _windowSearchHelper = windowSearchHelper;
    }

    public void SetWindowSize(int width, int height)
    {
        EnsureGameWindowHandle();

        // SetWindowPos does nothing to a minimised window: there the bounds it is shown again with are read and set.
        bool minimised = IsIconic(_gameWindowHandle);
        var placement = new WindowPlacement { Length = (uint)Marshal.SizeOf<WindowPlacement>() };
        if (!GetWindowRect(_gameWindowHandle, out var currentWindowRect) || (minimised && !GetWindowPlacement(_gameWindowHandle, ref placement)))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Unable to get the game window position");
        if (minimised)
            currentWindowRect = placement.Normal;

        // Keep an exact, doubled center coordinate so alternating between odd and
        // even dimensions cannot introduce a one-pixel drift. If the window has
        // been moved or resized externally, begin anchoring from its new center.
        if (!_hasCenterAnchor || !HaveEqualBounds(currentWindowRect, _lastAppliedWindowRect))
        {
            _centerAnchorX2 = (long)currentWindowRect.Left + currentWindowRect.Right;
            _centerAnchorY2 = (long)currentWindowRect.Top + currentWindowRect.Bottom;
            _hasCenterAnchor = true;
        }

        //Resize window
        Rect clientRect = new Rect(0, 0, width, height);
        if (!AdjustWindowRect(ref clientRect, (uint)GetWindowLongPtr(_gameWindowHandle, (int)GWL.GWL_STYLE), false))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Unable to calculate window borders");

        int cx = clientRect.Right - clientRect.Left;
        int cy = clientRect.Bottom - clientRect.Top;
        int x = checked((int)FloorDivideByTwo(_centerAnchorX2 - cx));
        int y = checked((int)FloorDivideByTwo(_centerAnchorY2 - cy));

        placement.ShowCommand = 7; // SW_SHOWMINNOACTIVE: it stays minimised
        placement.Normal = new Rect(x, y, x + cx, y + cy);
        if (minimised ? !SetWindowPlacement(_gameWindowHandle, ref placement)
            : !SetWindowPos(_gameWindowHandle, IntPtr.Zero, x, y, cx, cy, (uint)(SetWindowPosFlags.SWP_NOACTIVATE | SetWindowPosFlags.SWP_NOZORDER | SetWindowPosFlags.SWP_FRAMECHANGED)))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Unable to resize and reposition the game window");

        Device* dev = Device.Instance();
        if (dev == null) throw new InvalidOperationException("Game graphics device is unavailable");
        dev->NewWidth = (uint)width;
        dev->NewHeight = (uint)height;
        dev->RequestResolutionChange = 1;

        // Minimised, the client area the game would read on this message is empty.
        if (!minimised)
            SendMessageA(_gameWindowHandle, 0x0232, 0, 0); //WM_EXITSIZEMOVE

        // Record the actual bounds so a manual move can be detected before the
        // next resize. Fall back to the requested bounds if this read fails.
        if (minimised || !GetWindowRect(_gameWindowHandle, out _lastAppliedWindowRect))
            _lastAppliedWindowRect = new Rect(x, y, x + cx, y + cy);
    }

    public Size GetWindowSize()
    {
        Device* dev = Device.Instance();
        if (dev == null) return Size.Empty;
        return new Size((int)dev->Width, (int)dev->Height);
    }

    public bool IsResizePending => Device.Instance() == null || Device.Instance()->RequestResolutionChange != 0;

    public bool TryGetGeometry(out ScreenGeometry geometry)
    {
        geometry = default;
        try
        {
            EnsureGameWindowHandle();
            var origin = new NativePoint();
            if (!GetClientRect(_gameWindowHandle, out var client) || !ClientToScreen(_gameWindowHandle, ref origin))
                return false;
            if (!GetWindowRect(_gameWindowHandle, out var window)) return false;
            // A huge window can overlap a neighbouring monitor more than its own.
            // Use its anchored center, not the largest intersection, to choose one.
            var center = new NativePoint
            {
                X = (int)(((long)window.Left + window.Right) / 2),
                Y = (int)(((long)window.Top + window.Bottom) / 2),
            };
            var monitor = MonitorFromPoint(center, 2);
            var info = new MonitorInfo { Size = (uint)Marshal.SizeOf<MonitorInfo>() };
            if (monitor == IntPtr.Zero || !GetMonitorInfo(monitor, ref info)) return false;
            var render = GetWindowSize();
            if (render.Width <= 0 || render.Height <= 0 || client.Width <= 0 || client.Height <= 0) return false;
            geometry = new ScreenGeometry(render, new Vector2(origin.X, origin.Y), client.Size, info.Monitor);
            return geometry.VisibleDesktop.Width > 0 && geometry.VisibleDesktop.Height > 0;
        }
        catch { return false; }
    }

    public bool TryGetVisibleRenderArea(out VisibleArea area)
    {
        area = default;
        if (!TryGetGeometry(out var geometry)) return false;
        var visible = geometry.VisibleDesktop;
        var topLeft = geometry.DesktopToRender(new Vector2(visible.Left, visible.Top));
        var bottomRight = geometry.DesktopToRender(new Vector2(visible.Right, visible.Bottom));
        int left = (int)MathF.Round(topLeft.X);
        int top = (int)MathF.Round(topLeft.Y);
        area = new VisibleArea(left, top, (int)MathF.Round(bottomRight.X) - left, (int)MathF.Round(bottomRight.Y) - top);
        return area.Width > 0 && area.Height > 0;
    }

    private void EnsureGameWindowHandle()
    {
        if (_gameWindowHandle != IntPtr.Zero)
            return;

        _gameWindowHandle = _windowSearchHelper.FindWindowHandle();
        if (_gameWindowHandle == IntPtr.Zero)
            throw new Exception("Unable to find window handle");
    }

    private static long FloorDivideByTwo(long value)
    {
        return value >= 0 || value % 2 == 0 ? value / 2 : (value - 1) / 2;
    }

    private static bool HaveEqualBounds(Rect left, Rect right)
    {
        return left.Left == right.Left && left.Top == right.Top &&
               left.Right == right.Right && left.Bottom == right.Bottom;
    }
}

[StructLayout(LayoutKind.Sequential)]
internal struct NativePoint
{
    public int X;
    public int Y;
}

[StructLayout(LayoutKind.Sequential)]
internal struct WindowPlacement
{
    public uint Length;
    public uint Flags;
    public uint ShowCommand;
    public NativePoint MinPosition;
    public NativePoint MaxPosition;
    public Rect Normal;
}

[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
internal struct MonitorInfo
{
    public uint Size;
    public Rect Monitor;
    public Rect WorkArea;
    public uint Flags;
}

//The following code was taken from http://pinvoke.net
[StructLayout(LayoutKind.Sequential)]
public struct Rect
{
    public int Left, Top, Right, Bottom;

    public Rect(int left, int top, int right, int bottom)
    {
        Left = left;
        Top = top;
        Right = right;
        Bottom = bottom;
    }

    public Rect(System.Drawing.Rectangle r) : this(r.Left, r.Top, r.Right, r.Bottom) { }

    public int X
    {
        get { return Left; }
        set { Right -= (Left - value); Left = value; }
    }

    public int Y
    {
        get { return Top; }
        set { Bottom -= (Top - value); Top = value; }
    }

    public int Height
    {
        get { return Bottom - Top; }
        set { Bottom = value + Top; }
    }

    public int Width
    {
        get { return Right - Left; }
        set { Right = value + Left; }
    }

    public System.Drawing.Point Location
    {
        get { return new System.Drawing.Point(Left, Top); }
        set { X = value.X; Y = value.Y; }
    }

    public System.Drawing.Size Size
    {
        get { return new System.Drawing.Size(Width, Height); }
        set { Width = value.Width; Height = value.Height; }
    }

    public static implicit operator System.Drawing.Rectangle(Rect r)
    {
        return new System.Drawing.Rectangle(r.Left, r.Top, r.Width, r.Height);
    }

    public static implicit operator Rect(System.Drawing.Rectangle r)
    {
        return new Rect(r);
    }

    public static bool operator ==(Rect r1, Rect r2)
    {
        return r1.Equals(r2);
    }

    public static bool operator !=(Rect r1, Rect r2)
    {
        return !r1.Equals(r2);
    }

    public bool Equals(Rect r)
    {
        return r.Left == Left && r.Top == Top && r.Right == Right && r.Bottom == Bottom;
    }

    public override bool Equals(object? obj)
    {
        if (obj is Rect)
            return Equals((Rect)obj);
        else if (obj is System.Drawing.Rectangle)
            return Equals(new Rect((System.Drawing.Rectangle)obj));
        return false;
    }

    public override int GetHashCode()
    {
        return ((System.Drawing.Rectangle)this).GetHashCode();
    }

    public override string ToString()
    {
        return string.Format(System.Globalization.CultureInfo.CurrentCulture, "{{Left={0},Top={1},Right={2},Bottom={3}}}", Left, Top, Right, Bottom);
    }
}
