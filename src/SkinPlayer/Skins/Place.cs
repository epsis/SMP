using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace SkinPlayer.Skins;

/// <summary>Window positions in real pixels, so that windows on screens with different scaling still keep together.</summary>
static class Place
{
    [StructLayout(LayoutKind.Sequential)] struct Rect { public int L, T, R, B; }
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out Rect r);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);

    public static (int X, int Y) Of(Window w) { GetWindowRect(new WindowInteropHelper(w).Handle, out var r); return (r.L, r.T); }
    [DllImport("user32.dll")] static extern IntPtr MonitorFromRect(ref Rect r, uint flags);
    /// <summary>True when a fair part of the window is on a screen that is there now.</summary>
    public static bool OnScreen(Window w)
    {
        var h = new WindowInteropHelper(w).Handle; if (h == IntPtr.Zero || !GetWindowRect(h, out var r)) return false;
        if (Environment.GetEnvironmentVariable("SKINPLAYER_OFFSCREEN") == "1") return r.L > -30000; // tests: the screen is a place nobody sees
        int x = Math.Min(40, (r.R - r.L) / 2), y = Math.Min(40, (r.B - r.T) / 2); r.L += x; r.R -= x; r.T += y; r.B -= y; if (r.R <= r.L) r.R = r.L + 1; if (r.B <= r.T) r.B = r.T + 1;
        return MonitorFromRect(ref r, 0) != IntPtr.Zero;
    }
    public static void By(Window w, int dx, int dy)
    {
        var h = new WindowInteropHelper(w).Handle; if (h == IntPtr.Zero) return; GetWindowRect(h, out var r);
        SetWindowPos(h, IntPtr.Zero, r.L + dx, r.T + dy, 0, 0, 0x0001 | 0x0004 | 0x0010 | 0x0200); // no size, no z-order, no activate, no owner z-order
    }
}
