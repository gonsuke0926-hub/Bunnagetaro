using System.Runtime.InteropServices;

namespace Bunnagetaro5.Services;

// GDI（gdi32）の宣言。FrameSurface・QuickMarker・ScreenShot にあった物。宣言の付け方は元のまま。
public static partial class Native
{
    [StructLayout(LayoutKind.Sequential)] internal struct BITMAPINFO { public int Size, W, H; public short Planes, Bpp; public int Comp, SizeImg, XPpm, YPpm, ClrUsed, ClrImp; }

    [DllImport("gdi32.dll")] internal static extern bool DeleteObject(IntPtr o);
    [DllImport("gdi32.dll")] internal static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] internal static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] internal static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
    [DllImport("gdi32.dll")] internal static extern IntPtr CreateDIBSection(IntPtr dc, ref BITMAPINFO bmi, uint usage, out IntPtr bits, IntPtr section, uint offset);
}
