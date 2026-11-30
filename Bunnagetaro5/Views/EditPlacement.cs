using System.Windows;
using System.Windows.Media;

namespace Bunnagetaro5.Views;

/// <summary>直す窓（式・表）の置き場所。直している物（式・表）に重ならないよう、その下に出す。
/// 下に入らなければ上、どちらにも入らなければ画面の下の端に寄せる（重なっても画面の外へは出さない）</summary>
internal static class EditPlacement
{
    /// <summary>el の画面の上での四角（DIP）。測れなければ null</summary>
    internal static Rect? ScreenRectOf(FrameworkElement el)
    {
        try
        {
            if (PresentationSource.FromVisual(el) is not { CompositionTarget: { } ct } || el.ActualWidth <= 0) return null;
            var m = ct.TransformFromDevice;
            var p0 = m.Transform(el.PointToScreen(new Point(0, 0)));
            var p1 = m.Transform(el.PointToScreen(new Point(el.ActualWidth, el.ActualHeight)));
            return new Rect(p0, p1);
        }
        catch { return null; }
    }

    /// <summary>el の中の四角 local（el の座標）を画面の上の四角（DIP）にする</summary>
    internal static Rect? ToScreen(FrameworkElement el, Rect local)
    {
        try
        {
            if (PresentationSource.FromVisual(el) is not { CompositionTarget: { } ct }) return null;
            var m = ct.TransformFromDevice;
            var p0 = m.Transform(el.PointToScreen(local.TopLeft));
            var p1 = m.Transform(el.PointToScreen(local.BottomRight));
            return new Rect(p0, p1);
        }
        catch { return null; }
    }

    /// <summary>窓 w（Width・Height を決めた後）を、avoid に重ならない所へ置く。avoid が無ければ今のまま（持ち主の真ん中）</summary>
    internal static void Place(Window w, Rect? avoid)
    {
        if (avoid is not Rect r) return;
        double vl = SystemParameters.VirtualScreenLeft, vt = SystemParameters.VirtualScreenTop;
        double vr = vl + SystemParameters.VirtualScreenWidth, vb = vt + SystemParameters.VirtualScreenHeight;
        var (left, top) = Compute(r, w.Width, w.Height, new Rect(vl, vt, vr - vl, vb - vt));
        w.WindowStartupLocation = WindowStartupLocation.Manual;
        w.Left = left;
        w.Top = top;
    }

    /// <summary>置き場所の計算（テスト用に分けた）。下 → 上 → 画面の下の端</summary>
    internal static (double Left, double Top) Compute(Rect avoid, double width, double height, Rect screen)
    {
        const double gap = 8;
        double top = avoid.Bottom + gap;
        if (top + height > screen.Bottom)
        {
            double above = avoid.Top - gap - height;
            top = above >= screen.Top ? above : Math.Max(screen.Top, screen.Bottom - height);
        }
        double left = Math.Clamp(avoid.Left, screen.Left, Math.Max(screen.Left, screen.Right - width));
        return (left, top);
    }
}
