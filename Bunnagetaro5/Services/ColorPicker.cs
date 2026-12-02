using System;
using System.Runtime.InteropServices;

namespace Bunnagetaro5.Services;

/// <summary>
/// Windowsの色選択ダイアログ（comdlg32 の ChooseColor）。
/// 選ぶと #rrggbb、取り消しは null。
/// </summary>
public static class ColorPicker
{
    internal delegate IntPtr CcHookProc(IntPtr hdlg, uint uiMsg, IntPtr wParam, IntPtr lParam);

    private const uint CC_RGBINIT = 0x00000001;    // 今の色から始める
    private const uint CC_FULLOPEN = 0x00000002;   // 詳細パレットを開いたまま
    private const uint CC_ENABLEHOOK = 0x00000010; // フック有効化（自動テスト用）
    private const uint CC_ANYCOLOR = 0x00000100;

    // 「定義色」16枠はアプリの起動中ずっと同じ物を使う（Windows標準の挙動）
    private static readonly uint[] CustomColors = new uint[16];

    /// <summary>comdlg32 の CommDlgExtendedError（宣言は Native。テストがこの名前で呼ぶので窓口だけ残す）</summary>
    internal static uint CommDlgExtendedError() => Native.CommDlgExtendedError();

    public static string? Pick(IntPtr owner, string? initial) => Pick(owner, initial, null);

    internal static string? Pick(IntPtr owner, string? initial, CcHookProc? hook)
    {
        var handle = GCHandle.Alloc(CustomColors, GCHandleType.Pinned);
        try
        {
            uint flags = CC_RGBINIT | CC_FULLOPEN | CC_ANYCOLOR;
            if (hook is not null) flags |= CC_ENABLEHOOK;

            var cc = new Native.CHOOSECOLOR
            {
                lStructSize = (uint)Marshal.SizeOf<Native.CHOOSECOLOR>(),
                hwndOwner = owner,
                lpCustColors = handle.AddrOfPinnedObject(),
                Flags = flags,
                rgbResult = ColorUtil.ToColorRef(initial) ?? 0u,
                lpfnHook = hook,
            };
            bool ok = Native.ChooseColorW(ref cc);
            GC.KeepAlive(hook);
            if (!ok) return null;
            return ColorUtil.FromColorRef(cc.rgbResult);
        }
        finally
        {
            handle.Free();
        }
    }
}
