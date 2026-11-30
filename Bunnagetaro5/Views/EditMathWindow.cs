using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Bunnagetaro5.Services;

namespace Bunnagetaro5.Views;

/// <summary>式を描けるかの確かめの結果。Ok でなければ Reason（描けない理由。無ければ null）と、
/// 理由が指す場所（欄の中身の頭から数えた位置と文字数。指していなければ SelStart が null）</summary>
internal sealed record RenderCheck(bool Ok, string? Reason = null, int? SelStart = null, int SelLength = 0);

/// <summary>式を直す窓。LaTeX の欄（囲みの $ などは外した中身）だけを出し、打つのが止まって少したつと
/// 解答欄の式へそのまま反映する（見本の欄は無い。本番の場所・本番の描き方で見る）。
/// モードレス（開いたまま他の窓を触れる）。OK（Ctrl+Enter）で ResultTex に中身を入れて閉じ、やめる（Esc・×）は null のまま閉じる（解答欄は呼び出し側が元へ戻す）。
/// 描けない式は欄の下に「描けません」を出す（それでも OK はできる）</summary>
internal sealed class EditMathWindow : Window
{
    /// <summary>打つのが止まってから解答欄へ反映するまでの間（ms）</summary>
    internal const int LiveDelayMs = 350;

    private readonly TextBox _box = new();
    private readonly TextBlock _note = new() { Visibility = Visibility.Collapsed, Foreground = Brushes.Firebrick, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _warn = new() { Visibility = Visibility.Collapsed, Foreground = Brushes.Firebrick, TextWrapping = TextWrapping.Wrap };
    private readonly Button _ok = new() { Content = "OK", Width = 84, IsDefault = false, Margin = new Thickness(0, 0, 8, 0) };
    private readonly string _openDelim, _closeDelim;
    private readonly Action<string>? _live;
    private readonly Func<string, Task<RenderCheck>>? _canRender;
    private readonly DispatcherTimer _timer;
    private int _gen;

    /// <summary>OK で閉じた時の直した中身（囲みは付かない）。やめた時は null</summary>
    internal string? ResultTex { get; private set; }

    /// <summary>描けない時の注意を出しているか（テスト用）</summary>
    internal bool CannotRenderShown => _note.Visibility == Visibility.Visible;

    /// <param name="tex">今の式の中身（囲み無し）</param>
    /// <param name="rawOld">今の式の原文字（囲みが壊れないかの確かめに使う）</param>
    /// <param name="avoid">重ねたくない四角（直している式。画面の DIP）</param>
    /// <param name="live">打つのが止まった時に、解答欄へ反映する（囲みと合う中身だけ渡す）</param>
    /// <param name="canRender">その中身を解答欄と同じ描き方で描けるか</param>
    internal EditMathWindow(Window? owner, string tex, string rawOld, Rect? avoid = null,
                            Action<string>? live = null, Func<string, Task<RenderCheck>>? canRender = null)
    {
        var d = AnswerEdit.SplitDelims(rawOld) ?? ("$", "", "$");
        _openDelim = d.Item1;
        _closeDelim = d.Item3;
        _live = live;
        _canRender = canRender;
        Title = Lang.T("式を直す", "Edit formula");
        Owner = owner;
        WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Width = 520;
        Height = 240;
        MinWidth = 360;
        MinHeight = 180;
        EditPlacement.Place(this, avoid);

        var grid = new Grid { Margin = new Thickness(12) };
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 60 });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        EditBoxMenu.Attach(_box);   // 再変換の候補を出さない
        _box.AcceptsReturn = true;
        _box.AcceptsTab = false;
        _box.TextWrapping = TextWrapping.Wrap;
        _box.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        _box.FontFamily = new FontFamily("Consolas, BIZ UDGothic, MS Gothic");
        _box.FontSize = 14;
        _box.Text = tex;
        _box.TextChanged += (_, _) => { SetMark(null); Refresh(); Restart(); };   // 打つと文字の位置がずれるので、波線は次に確かめるまで消す
        Grid.SetRow(_box, 0);
        grid.Children.Add(_box);

        var info = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        info.Children.Add(_note);
        info.Children.Add(_warn);
        info.Children.Add(new TextBlock
        {
            Text = Lang.T("打った式は解答欄にそのまま反映されます", "Changes appear in the answer as you type"),
            Foreground = Brushes.Gray, FontSize = 12, TextWrapping = TextWrapping.Wrap,
        });
        Grid.SetRow(info, 1);
        grid.Children.Add(info);

        var cancel = new Button { Content = Lang.T("やめる", "Cancel"), Width = 84 };   // Esc は下の PreviewKeyDown で受ける（IsCancel はモードレスでは使わない）
        _ok.Click += (_, _) => Accept();
        cancel.Click += (_, _) => { ResultTex = null; Close(); };
        var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
        btns.Children.Add(_ok);
        btns.Children.Add(cancel);
        Grid.SetRow(btns, 2);
        grid.Children.Add(btns);
        Content = grid;

        _timer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher) { Interval = TimeSpan.FromMilliseconds(LiveDelayMs) };
        _timer.Tick += (_, _) => { _timer.Stop(); _ = Tick(); };

        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { ResultTex = null; e.Handled = true; Close(); }
            else if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Control) != 0) { e.Handled = true; Accept(); }
        };
        Loaded += (_, _) => { EnsureAdorner(); _box.Focus(); _box.CaretIndex = _box.Text.Length; _ = CheckRender(_box.Text); };
        Closed += (_, _) => _timer.Stop();
        Refresh();
    }

    /// <summary>今の欄の中身が、元の囲みで包んで1つの式として読めるか</summary>
    internal bool Wrappable => AnswerEdit.IsSingleFormula(_openDelim + _box.Text + _closeDelim);

    private void Restart()
    {
        _timer.Stop();
        _timer.Start();
    }

    /// <summary>OK を押せるか・囲みと合わない注意（すぐ出す。描けるかは打つのが止まってから）</summary>
    internal void Refresh()
    {
        string tex = _box.Text;
        bool blank = tex.Trim().Length == 0;
        bool ok = !blank && Wrappable;
        _ok.IsEnabled = ok;
        if (!blank && !ok)
        {
            _warn.Text = Lang.T("この中身は式の囲みと合わず、答えの中で1つの式になりません（囲みと同じ記号を中に書かないでください）",
                "This text doesn't fit the formula's delimiters and won't stay a single formula in the answer (don't use the delimiter character inside)");
            _warn.Visibility = Visibility.Visible;
        }
        else _warn.Visibility = Visibility.Collapsed;
    }

    /// <summary>打つのが止まった: 解答欄へ反映し、描けるかを確かめる</summary>
    internal async Task Tick()
    {
        string tex = _box.Text;
        if (_ok.IsEnabled) _live?.Invoke(tex);
        await CheckRender(tex);
    }

    private async Task CheckRender(string tex)
    {
        int g = ++_gen;
        var res = new RenderCheck(true);
        if (tex.Trim().Length != 0 && _canRender is not null)
        {
            try { res = await _canRender(tex); }
            catch { res = new RenderCheck(false); }
        }
        if (g != _gen) return;   // その間にまた打った
        // 1行目はいつもの「描けません」。理由（KaTeX・WpfMath の言う文。英語のまま）があれば次の行に出す
        string head = Lang.T("この式は描けません", "Can't render this formula");
        _note.Text = res.Reason is { Length: > 0 } r ? head + "\n" + r : head;
        _note.Visibility = res.Ok ? Visibility.Collapsed : Visibility.Visible;
        // 理由が場所を指していれば、欄の中のその場所の文字の下に赤い波線を引く（欄の中身がその間に変わっていなければ）。
        // 選びはしない（打っている途中に選ぶと、続けて打った字でその所が消えるため）
        if (!res.Ok && res.SelStart is int st0 && _box.Text == tex && st0 >= 0 && tex.Length > 0)
        {
            int st = Math.Min(st0, tex.Length - 1);   // 式の最後（中身の外）を指す時は最後の1文字
            SetMark((st, Math.Clamp(res.SelLength, 1, tex.Length - st)));
        }
        else SetMark(null);
    }

    private MarkAdorner? _adorner;

    /// <summary>欄の中に赤い波線を引いている所（頭から数えた位置と文字数）。引いていなければ null</summary>
    internal (int Start, int Length)? ErrorMark { get; private set; }

    private void SetMark((int Start, int Length)? mark)
    {
        ErrorMark = mark;
        EnsureAdorner();
        _adorner?.InvalidateVisual();
    }

    /// <summary>波線の層を欄に重ねる（窓が出る前は重ねる所が無いので、Loaded でもう一度呼ぶ）</summary>
    private void EnsureAdorner()
    {
        if (_adorner is not null || AdornerLayer.GetAdornerLayer(_box) is not { } layer) return;
        _adorner = new MarkAdorner(_box, () => ErrorMark);
        layer.Add(_adorner);
    }

    /// <summary>欄の上に重ねて、ErrorMark の文字の下へ赤い波線を描く層（欄は TextBox なので文字に線を付けられない）。
    /// 文字の位置は描くたびに欄から測る。折り返して行をまたぐ時は行ごとに描く</summary>
    private sealed class MarkAdorner : Adorner
    {
        private readonly TextBox _tb;
        private readonly Func<(int Start, int Length)?> _mark;
        private static readonly Pen RedPen = MakePen();

        internal MarkAdorner(TextBox tb, Func<(int Start, int Length)?> mark) : base(tb)
        {
            _tb = tb;
            _mark = mark;
            IsHitTestVisible = false;
            tb.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, _) => InvalidateVisual()));
            tb.SizeChanged += (_, _) => InvalidateVisual();
        }

        private static Pen MakePen()
        {
            var p = new Pen(new SolidColorBrush(Color.FromRgb(0xE5, 0x39, 0x35)), 1);
            p.Freeze();
            return p;
        }

        protected override void OnRender(DrawingContext dc)
        {
            if (_mark() is not var (start, len) || start + len > _tb.Text.Length) return;
            dc.PushClip(new RectangleGeometry(new Rect(_tb.RenderSize)));
            // 文字ごとの四角を、同じ行のもの同士でつなげる
            double left = 0, right = 0, bottom = double.NaN, top = double.NaN;
            void Flush()
            {
                if (!double.IsNaN(bottom) && right > left) DrawWave(dc, left, right, bottom + 1);
                bottom = top = double.NaN;
            }
            for (int i = start; i < start + len; i++)
            {
                Rect a, b;
                try { a = _tb.GetRectFromCharacterIndex(i); b = _tb.GetRectFromCharacterIndex(i, true); }
                catch { continue; }
                if (a.IsEmpty || b.IsEmpty) continue;
                if (double.IsNaN(top) || Math.Abs(a.Top - top) > 1) { Flush(); left = a.Left; top = a.Top; }
                right = Math.Max(right, b.Left);
                bottom = double.IsNaN(bottom) ? a.Bottom : Math.Max(bottom, a.Bottom);
                if (right < left) right = left;
            }
            Flush();
            dc.Pop();
        }

        /// <summary>y を下の端にした、幅6・高さ3の山を並べた線（解答欄の波線と同じ大きさ）</summary>
        private static void DrawWave(DrawingContext dc, double x0, double x1, double y)
        {
            var g = new StreamGeometry();
            using (var c = g.Open())
            {
                c.BeginFigure(new Point(x0, y), false, false);
                bool up = true;
                for (double x = x0 + 3; x <= x1 + 0.01; x += 3, up = !up)
                    c.LineTo(new Point(x, up ? y - 3 : y), true, true);
            }
            g.Freeze();
            dc.DrawGeometry(null, RedPen, g);
        }
    }

    /// <summary>テスト用: 今の欄の中身で描けるかを確かめて表示を更新する</summary>
    internal Task CheckRenderForTest() => CheckRender(_box.Text);

    /// <summary>テスト用: 欄の中身・選択・注意の文</summary>
    internal TextBox Box => _box;
    internal string NoteText => _note.Text;

    internal void Accept()
    {
        if (!_ok.IsEnabled) return;
        _timer.Stop();
        ResultTex = _box.Text;
        Close();
    }
}
