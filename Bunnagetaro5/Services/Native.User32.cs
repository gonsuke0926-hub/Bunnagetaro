using System.Runtime.InteropServices;

namespace Bunnagetaro5.Services;

// Win32（user32 / kernel32）の宣言のうち、いろいろなファイルに散らばっていた物をここへ集めた。
// 宣言の付け方（EntryPoint・CharSet・SetLastError・引数の型）は元のまま。
// 同じ関数でも付け方が違った物は、別の名前で両方残してある（違いは各宣言のコメント）。
public static partial class Native
{
    // ---------------- 窓の作成・メッセージループ（QuickMarker・SnipOverlay・AnswerStrip） ----------------

    internal delegate IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wp, IntPtr lp);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct WNDCLASSEX
    {
        public int cbSize; public uint style; public IntPtr lpfnWndProc; public int cbClsExtra, cbWndExtra;
        public IntPtr hInstance, hIcon, hCursor, hbrBackground;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpszMenuName;
        [MarshalAs(UnmanagedType.LPWStr)] public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct MSG
    {
        public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public int ptX, ptY;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] internal static extern ushort RegisterClassEx(ref WNDCLASSEX c);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    internal static extern IntPtr CreateWindowEx(uint ex, string cls, string name, uint style, int x, int y, int w, int h,
        IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
    /// <summary>メッセージの型が uint の形（QuickMarker・SnipOverlay の元の形）。EntryPoint 無し・CharSet 既定のまま</summary>
    [DllImport("user32.dll")] internal static extern IntPtr DefWindowProc(IntPtr h, uint m, IntPtr w, IntPtr l);
    /// <summary>メッセージの型が int の形（AnswerStrip の元の形）。EntryPoint 無し・CharSet 既定のまま</summary>
    [DllImport("user32.dll")] internal static extern IntPtr DefWindowProc(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] internal static extern bool DestroyWindow(IntPtr h);
    [DllImport("user32.dll")] internal static extern void PostQuitMessage(int code);
    /// <summary>元は EntryPoint 無しの宣言（名前が PostMessage。QuickMarker の元の形）。Native.PostMessage は PostMessageW で別物</summary>
    [DllImport("user32.dll", EntryPoint = "PostMessage")] internal static extern bool PostMessageNoEntry(IntPtr h, int m, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] internal static extern int GetMessage(out MSG m, IntPtr h, uint min, uint max);
    [DllImport("user32.dll")] internal static extern bool PeekMessage(out MSG m, IntPtr h, uint min, uint max, uint remove);
    [DllImport("user32.dll")] internal static extern bool TranslateMessage(ref MSG m);
    [DllImport("user32.dll")] internal static extern IntPtr DispatchMessage(ref MSG m);
    [DllImport("user32.dll")] internal static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] internal static extern IntPtr SetFocus(IntPtr h);
    [DllImport("user32.dll")] internal static extern IntPtr SetCapture(IntPtr h);
    [DllImport("user32.dll")] internal static extern IntPtr GetCapture();
    /// <summary>元は EntryPoint 無しの宣言（名前が LoadCursor。SnipOverlay の元の形）。Native.LoadCursor は LoadCursorW で別物</summary>
    [DllImport("user32.dll", EntryPoint = "LoadCursor")] internal static extern IntPtr LoadCursorNoEntry(IntPtr inst, IntPtr name);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] internal static extern IntPtr GetModuleHandle(string? name);
    [DllImport("user32.dll")] internal static extern short GetAsyncKeyState(int vKey);

    // ---------------- 重ね窓（UpdateLayeredWindow。FrameSurface・QuickMarker） ----------------

    [StructLayout(LayoutKind.Sequential)] internal struct SIZE { public int W, H; }
    [StructLayout(LayoutKind.Sequential)] internal struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }

    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct UPDATELAYEREDWINDOWINFO
    {
        public uint cbSize;
        public IntPtr hdcDst;
        public POINT* pptDst;
        public SIZE* psize;
        public IntPtr hdcSrc;
        public POINT* pptSrc;
        public uint crKey;
        public BLENDFUNCTION* pblend;
        public uint dwFlags;
        public RECT* prcDirty;
    }

    [DllImport("user32.dll", SetLastError = true)]
    internal static extern bool UpdateLayeredWindow(IntPtr h, IntPtr hdcDst, ref POINT pptDst, ref SIZE psize, IntPtr hdcSrc, ref POINT pptSrc, uint crKey, ref BLENDFUNCTION pblend, uint flags);
    [DllImport("user32.dll", EntryPoint = "UpdateLayeredWindow", SetLastError = true)]
    internal static extern bool UpdateLayeredWindowAlpha(IntPtr h, IntPtr hdcDst, IntPtr pptDst, IntPtr psize, IntPtr hdcSrc, IntPtr pptSrc, uint crKey, ref BLENDFUNCTION pblend, uint flags);
    [DllImport("user32.dll", SetLastError = true)]
    internal static extern bool UpdateLayeredWindowIndirect(IntPtr h, ref UPDATELAYEREDWINDOWINFO ulwi);

    // ---------------- 低レベルフック・メッセージ（QuickInputWatcher） ----------------

    [StructLayout(LayoutKind.Sequential)]
    internal struct PointL { public int x, y; }

    /// <summary>QuickInputWatcher の元の形のメッセージ（wParam が UIntPtr。QuickMarker 用の MSG とは別）</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct Msg
    {
        public IntPtr hwnd;
        public uint message;
        public UIntPtr wParam;
        public IntPtr lParam;
        public PointL pt;
        public uint time;
    }

    internal delegate IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    internal static extern IntPtr SetWindowsHookExW(int idHook, HookProc lpfn, IntPtr hmod, uint dwThreadId);
    [DllImport("user32.dll", SetLastError = true)]
    internal static extern bool UnhookWindowsHookEx(IntPtr hhk);
    [DllImport("user32.dll")]
    internal static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")]
    internal static extern bool PeekMessageW(out Msg lpMsg, IntPtr hWnd, uint minMsg, uint maxMsg, uint remove);
    [DllImport("user32.dll")]
    internal static extern bool TranslateMessage(ref Msg lpMsg);
    [DllImport("user32.dll")]
    internal static extern IntPtr DispatchMessageW(ref Msg lpMsg);
    [DllImport("user32.dll")]
    internal static extern uint MsgWaitForMultipleObjectsEx(uint count, IntPtr handles, uint ms, uint msgFilter, uint flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    internal static extern IntPtr GetModuleHandleW(string? name);

    // ---------------- 環境情報（EnvInfo） ----------------

    [DllImport("user32.dll")] internal static extern IntPtr GetThreadDpiAwarenessContext();
    [DllImport("user32.dll")] internal static extern int GetAwarenessFromDpiAwarenessContext(IntPtr ctx);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct MONITORINFOEX
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szDevice;
    }

    internal delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdc, ref RECT rect, IntPtr data);

    [DllImport("user32.dll")]
    internal static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc cb, IntPtr data);

    /// <summary>MONITORINFOEX を取る形（EnvInfo の元の形。Native の private な GetMonitorInfo は MONITORINFO 用で別物）</summary>
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    internal static extern bool GetMonitorInfoW(IntPtr hMonitor, ref MONITORINFOEX info);

    [DllImport("shcore.dll")]
    internal static extern int GetDpiForMonitor(IntPtr hMonitor, int dpiType, out uint dpiX, out uint dpiY);

    // ---------------- タスクバーの見張り（TaskbarFront） ----------------

    internal delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);
    [DllImport("user32.dll")] internal static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventProc proc, uint pid, uint tid, uint flags);
    [DllImport("user32.dll")] internal static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("user32.dll")] internal static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] internal static extern IntPtr GetWindow(IntPtr h, uint cmd);
    [DllImport("user32.dll")] internal static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string? name);

    // ---------------- 色選択・フォルダ選択・メモリ（ColorPicker・FolderPicker・ShotArchive） ----------------

    // Win32 tagCHOOSECOLORW の並び順（rgbResult → lpCustColors → Flags）。
    // 順序が異なると x64 で構造体サイズが 72 にならず CDERR_STRUCTSIZE で開かない。
    [StructLayout(LayoutKind.Sequential)]
    internal struct CHOOSECOLOR
    {
        public uint lStructSize;
        public IntPtr hwndOwner;
        public IntPtr hInstance;
        public uint rgbResult;
        public IntPtr lpCustColors;
        public uint Flags;
        public IntPtr lCustData;
        public ColorPicker.CcHookProc? lpfnHook;
        public IntPtr lpTemplateName;
    }

    [DllImport("comdlg32.dll", CharSet = CharSet.Unicode, SetLastError = true,
               EntryPoint = "ChooseColorW")]
    internal static extern bool ChooseColorW(ref CHOOSECOLOR lpcc);

    [DllImport("comdlg32.dll")]
    internal static extern uint CommDlgExtendedError();

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct BROWSEINFO
    {
        public IntPtr hwndOwner;
        public IntPtr pidlRoot;
        public string pszDisplayName;
        public string lpszTitle;
        public uint ulFlags;
        public IntPtr lpfn;
        public IntPtr lParam;
        public int iImage;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    internal static extern IntPtr SHBrowseForFolderW(ref BROWSEINFO lpbi);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    internal static extern bool SHGetPathFromIDListW(IntPtr pidl, IntPtr pszPath);

    [DllImport("ole32.dll")]
    internal static extern IntPtr CoTaskMemFree(IntPtr pv);

    [StructLayout(LayoutKind.Sequential)]
    internal sealed class MemoryStatusEx
    {
        public uint dwLength;   // Marshal.SizeOf の値填入（MSVC の sizeof(MEMORYSTATUSEX) と同じ）
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GlobalMemoryStatusEx([In, Out] MemoryStatusEx lpBuffer);
}
