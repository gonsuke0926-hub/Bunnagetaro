using Bunnagetaro5.Services;
using System.Windows;
using System.Windows.Media;

namespace Bunnagetaro5.Views;

/// <summary>今開いている「直す窓」（式・表・表の元の文字）1つ分。モードレス（開いたままキャプチャ窓・バー・解答欄を触れる）。
/// 解答欄の側が「やめる」扱いで閉じたい時（新しいぶん投げ・答えの入れ替わり・解答欄が隠れた）に Abort を呼ぶ</summary>
internal sealed class EditSession
{
    internal Window Win { get; }
    private readonly Action<bool> _abort;

    /// <param name="win">直す窓</param>
    /// <param name="abort">外から「やめる」と言われた時の後始末（引数: 解答欄を元の答えへ戻すか）</param>
    internal EditSession(Window win, Action<bool> abort)
    {
        Win = win;
        _abort = abort;
    }

    /// <summary>もう終わった（OK・やめる・外からのやめる）</summary>
    internal bool Ended { get; private set; }

    /// <summary>窓が OK・やめるで閉じた（後始末は呼び出し側が済ませる）</summary>
    internal void Release()
    {
        Ended = true;
        if (ReferenceEquals(EditSessions.Active, this)) EditSessions.Active = null;
    }

    /// <summary>外から「やめる」: 解答欄を（restore なら元の答えへ）戻して窓を閉じる。ホスト・ログへは知らせない</summary>
    internal void Abort(bool restore)
    {
        if (Ended) return;
        Release();
        try { _abort(restore); }
        catch (Exception ex) { AppLog.Error("edit session abort", ex); }
        try { Win.Close(); }
        catch (Exception ex) { AppLog.Error("edit window close", ex); }
    }

    /// <summary>2つ目を開こうとした時に、今の窓を前に出す</summary>
    internal void BringToFront()
    {
        try
        {
            if (Win.WindowState == WindowState.Minimized) Win.WindowState = WindowState.Normal;
            Win.Activate();
        }
        catch (Exception ex) { AppLog.Error("edit window front", ex); }
    }

    /// <summary>窓を画面の上で (dxPx, dyPx)（物理px）だけ動かす。窓の座標は DIP なので、窓の倍率で割る</summary>
    internal void Shift(int dxPx, int dyPx)
    {
        double scale = 1.0;
        try { scale = Math.Max(0.5, VisualTreeHelper.GetDpi(Win).DpiScaleX); } catch { }
        var (dx, dy) = EditSessions.OffsetDip(dxPx, dyPx, scale);
        Win.Left += dx;
        Win.Top += dy;
    }
}

/// <summary>直す窓の置き場（同時に開けるのは1つ）と、キャプチャ窓に付いて動く仕組み</summary>
internal static class EditSessions
{
    /// <summary>今開いている直す窓（無ければ null）</summary>
    internal static EditSession? Active { get; set; }

    /// <summary>窓の中の解答欄が、キャプチャ窓を引いている間だけ隠れている（WindowVisibility が立てる）。
    /// その間の「隠れた」は、直す窓をやめる理由にしない</summary>
    internal static bool PanelHiddenByDrag { get; set; }

    private static Native.RECT? _lastCap;

    /// <summary>物理pxの動き量を、窓の倍率（1 DIP あたりの画素数）で DIP に直す</summary>
    internal static (double Dx, double Dy) OffsetDip(int dxPx, int dyPx, double dpiScale)
    {
        double s = dpiScale > 0 ? dpiScale : 1.0;
        return (dxPx / s, dyPx / s);
    }

    /// <summary>キャプチャ窓の今の（これから行く）矩形を渡す。前回からの左上の動き量だけ、開いている直す窓を動かす
    /// （動かしただけでも、左・上の縁を引いて大きさを変えた時も、左上が動いた分だけ付いていく）</summary>
    internal static void OnCaptureRect(Native.RECT now)
    {
        if (now.Left <= -30000 || now.Top <= -30000) return;   // 最小化された窓（-32000 の所へ行く）には付いていかない
        if (_lastCap is { } last && Active is { Ended: false } s)
        {
            int dx = now.Left - last.Left, dy = now.Top - last.Top;
            if (dx != 0 || dy != 0) s.Shift(dx, dy);
        }
        _lastCap = now;
    }

    /// <summary>キャプチャ窓の矩形を覚え直す（付いて動く基準。つなげた時・つなぎ直した時）</summary>
    internal static void ResetCaptureRect(Native.RECT? r) => _lastCap = r;

    /// <summary>テスト用: 開いている窓をやめて、状態を空にする</summary>
    internal static void ResetForTests()
    {
        Active?.Abort(true);
        Active = null;
        PanelHiddenByDrag = false;
        _lastCap = null;
    }
}
