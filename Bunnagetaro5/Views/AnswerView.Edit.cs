using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using Bunnagetaro5.Services;
using WpfMath.Controls;

namespace Bunnagetaro5.Views;

/// <summary>読み間違えた式・表を右クリックの「直す…」で直す（AnswerView を分けたもの）。
/// 窓（EditMathWindow・EditTableWindow）で打つのが止まるたびに、答えの元の文（_model）のその所だけを置き換えて
/// 解答欄へそのまま反映する（見本の欄は無い）。OK で確定してホスト（IAnswerHost.AnswerEdited）へ知らせ、ログの条目も
/// 書き換えてもらう。やめたら元の答えへ戻す。自動コピー（clip_answer）はしない。
/// 位置の反映の区画（子の AnswerView）で直した時は、親の _model のその行（区画）だけを置き換える</summary>
public partial class AnswerView
{
    /// <summary>直せるか（設定 allow_edit_answer。プリセットごと。ApplyStyle で更新）</summary>
    private bool _allowEdit = true;

    /// <summary>位置の反映の区画なら、その親</summary>
    private AnswerView? _layoutParent;

    /// <summary>テスト用の差し込み口。入れておくと窓を出さずに、この関数の返した文字で直す
    /// （式: (持ち主の窓, 今の中身, 原文字) → 直した中身、やめるなら null）</summary>
    internal static Func<Window?, string, string, string?>? EditMathOverride;

    /// <summary>テスト用の差し込み口（表: (持ち主の窓, 表) → Cells と同じ並びの新しい文字、やめるなら null）</summary>
    internal static Func<Window?, TableGrid, IReadOnlyList<string>?>? EditTableOverride;

    /// <summary>テスト用の差し込み口（直している間の反映を確かめる）。入れておくと窓を出さずに、
    /// (反映する関数) → 窓の結果 を呼ぶ。式は string、表は IReadOnlyList&lt;string&gt;</summary>
    internal static Func<Action<string>, string?>? EditMathLiveOverride;
    internal static Func<Action<IReadOnlyList<string>>, IReadOnlyList<string>?>? EditTableLiveOverride;

    /// <summary>テスト用: 直している間に解答欄を描き直した直後に呼ぶ（その時点で式が文字のままになっていないかを確かめる）</summary>
    internal static Action<AnswerView>? AfterLivePreviewForTest;

    /// <summary>今この解答欄で「直す」を出してよいか。ログのカード・吸い込み中・OTSL を HTML の文字で見せている間は出さない</summary>
    internal bool CanEdit =>
        _allowEdit && !_logMode && !_otslHtmlShown && _ghosts.Count == 0 &&
        (_layoutParent is null || (_layoutParent._ghosts.Count == 0 && !_layoutParent._logMode));

    private Window? OwnerWindow => Window.GetWindow(this);

    // ---------------- メニュー ----------------

    /// <summary>式の右クリックメニューに足す「直す…」（設定が OFF の間は開いた時に隠す）</summary>
    private MenuItem MakeEditFormulaItem(ContextMenu menu, object el, string raw)
    {
        var mi = new MenuItem { Header = Lang.T("直す…", "Edit…") };
        mi.Click += (_, _) => EditFormula(el, raw);
        menu.Opened += (_, _) => mi.Visibility = CanEdit ? Visibility.Visible : Visibility.Collapsed;
        return mi;
    }

    private bool _rightClickWired;
    private Point _rightClickPos;

    /// <summary>本文の右クリックメニューに「表を直す…」を足す（表の上で右クリックした時だけ出る）</summary>
    private void AddTableEditItem(ContextMenu menu)
    {
        if (!_rightClickWired)
        {
            _rightClickWired = true;
            _body.PreviewMouseRightButtonDown += (_, e) => _rightClickPos = e.GetPosition(_body);
        }
        var mi = new MenuItem { Header = Lang.T("表を直す…", "Edit table…") };
        Table? target = null;
        mi.Click += (_, _) => { if (target is not null) EditTable(target); };
        menu.Items.Add(mi);
        menu.Opened += (_, _) =>
        {
            target = CanEdit && _tablesShown ? TableAt(_rightClickPos) : null;
            mi.Visibility = target is null ? Visibility.Collapsed : Visibility.Visible;
        };
    }

    private Table? TableAt(Point p)
    {
        var tp = _body.GetPositionFromPoint(p, true);
        DependencyObject? d = tp?.Parent;
        while (d is not null)
        {
            if (d is Table t) return t;
            d = LogicalTreeHelper.GetParent(d);
        }
        return null;
    }

    // ---------------- 式 ----------------

    /// <summary>式の部品 el（InlineUIContainer の中の絵・FormulaControl、または描けずに文字のまま出ている Run。原文字 raw）を直す</summary>
    private void EditFormula(object el, string raw)
    {
        if (!CanEdit) return;
        Inline? iuc = el is Run or BrokenMathSpan ? (Inline)el : el is FrameworkElement fe && LogicalTreeHelper.GetParent(fe) is InlineUIContainer c ? c : null;
        if (iuc is null) { EditFailed(); return; }
        var d = AnswerEdit.SplitDelims(raw);
        if (d is null) { EditFailed(); return; }

        TableCell? cell = null;
        for (DependencyObject? p = iuc; p is not null; p = LogicalTreeHelper.GetParent(p))
            if (p is TableCell tc) { cell = tc; break; }
        var build = cell is not null ? CellFormulaBuilder(cell, iuc, raw) : FormulaBuilder(iuc, raw);
        if (build is null) { EditFailed(); return; }
        string status = Lang.T("式を直しました", "Edited the formula");

        if (EditMathOverride is { } ov)
        {
            string? tex = ov(OwnerWindow, d.Value.Tex, raw);
            if (tex is not null) Finish(build(tex), _model, status);
            return;
        }
        if (EditMathLiveOverride is { } lov)
        {
            RunLiveEdit<string>(live => lov(live), build, status);
            return;
        }
        bool display = d.Value.Open is "$$" or "\\[";
        var avoid = el is FrameworkElement afe ? EditPlacement.ScreenRectOf(afe) : el is Run or BrokenMathSpan ? RunScreenRect((TextElement)el) : null;
        string tex0 = d.Value.Tex;
        OpenLiveEditWindow<string, EditMathWindow>(
            live => new EditMathWindow(OwnerWindow, tex0, raw, avoid, live, t => CanRenderAsync(t, display)),
            w => w.ResultTex, build, status);
    }

    /// <summary>文字のまま出ている Run の、画面の上での四角（DIP。何行にまたがっても全体）。測れなければ null</summary>
    private Rect? RunScreenRect(TextElement run)
    {
        try
        {
            var a = run.ContentStart.GetCharacterRect(LogicalDirection.Forward);
            var b = run.ContentEnd.GetCharacterRect(LogicalDirection.Backward);
            if (a.IsEmpty || b.IsEmpty) return null;
            double left = Math.Min(a.Left, b.Left), right = Math.Max(a.Right, b.Right);
            if (b.Top > a.Top + 1) { left = 0; right = _body.ActualWidth; }   // 行をまたぐ時は本文の幅いっぱい
            return EditPlacement.ToScreen(_body, new Rect(new Point(left, a.Top), new Point(Math.Max(left, right), Math.Max(a.Top, b.Bottom))));
        }
        catch { return null; }
    }

    /// <summary>本文の中の式（原文字 raw の iuc）を、窓の中身から作り直した答えの文を返す関数（今の答えの文を元にする）</summary>
    private Func<string, string?>? FormulaBuilder(Inline iuc, string raw)
    {
        var parts = _tablesShown ? _tableParts : null;
        string orig = _model;
        bool one = _layoutItemMode;
        int total = AnswerEdit.CountFormulas(orig, parts, raw);
        int k = IndexAmong(_body.Document.Blocks, iuc, raw, skipTables: true, out int inDoc);
        // 画面の式の数と文字の式の数が合わない（コードの中の式など）時は、1つしか無ければそれ、複数なら直さない
        if (k < 0 || inDoc != total) k = total == 1 ? 0 : -1;
        if (k < 0) return null;
        return tex =>
        {
            string newRaw = AnswerEdit.Rewrap(raw, tex, oneLine: one);
            return AnswerEdit.IsSingleFormula(newRaw) ? AnswerEdit.ReplaceFormula(orig, parts, raw, k, newRaw) : null;
        };
    }

    /// <summary>表のセルの中の式を、窓の中身から作り直した答えの文を返す関数</summary>
    private Func<string, string?>? CellFormulaBuilder(TableCell cell, Inline iuc, string raw)
    {
        if (cell.Tag is not TableCellInfo info) return null;
        DependencyObject? row = LogicalTreeHelper.GetParent(cell);
        DependencyObject? group = row is null ? null : LogicalTreeHelper.GetParent(row);
        if ((group is null ? null : LogicalTreeHelper.GetParent(group)) is not Table table || table.Tag is not TableGrid g) return null;
        int ti = TableIndexOf(table);
        var parts = _tableParts;
        if (ti < 0 || parts is null) return null;
        var tp = parts.OfType<TablePart>().ElementAtOrDefault(ti);
        if (tp is null) return null;
        string orig = _model;
        bool one = _layoutItemMode;
        int k = Math.Max(0, IndexAmong(cell.Blocks, iuc, raw, skipTables: false, out _));
        return tex =>
        {
            string newRaw = AnswerEdit.Rewrap(raw, tex, oneLine: one);
            if (!AnswerEdit.IsSingleFormula(newRaw)) return null;
            string? nt = AnswerEdit.ReplaceNth(info.Text, raw, k, newRaw);
            if (nt is null) return null;
            var ng = AnswerEdit.WithCellTexts(g, g.Cells.Select(c => ReferenceEquals(c, info) ? nt : c.Text).ToList());
            return AnswerEdit.ReplaceTable(orig, parts, ti, AnswerEdit.GridToText(ng, AnswerEdit.FormatOf(tp.Raw), oneLine: one));
        };
    }

    /// <summary>その中身を、解答欄と同じ描き方（KaTeX。使えなければ WpfMath）で描けるか</summary>
    internal async Task<RenderCheck> CanRenderAsync(string tex, bool display)
    {
        string t = MathText.TagForDisplay(tex);
        if (MathRenderer.Active)
        {
            var (fg, font, _) = MathParams();
            if (await MathRenderer.RenderAsync(t, display, fg, null, font, 1.0) is not null) return new RenderCheck(true);
            // KaTeX が通さなかった: その理由（英語のまま）と場所。窓に収まらないなど式の性質でない失敗は理由なし
            if (MathRenderer.ErrorFor(t, display) is not { } err) return new RenderCheck(false);
            var (reason, start, len) = MathRenderer.ParseKatexError(err);
            // 場所は KaTeX に渡した文字の頭から数える。\tag の置き換えで文字がずれた時は、間違った所を選ばず何も選ばない
            return new RenderCheck(false, reason, t == tex ? start : null, len);
        }
        try
        {
            var fc = new FormulaControl { Formula = t };
            return fc.HasError ? new RenderCheck(false, WpfMathReason(fc)) : new RenderCheck(true);
        }
        catch (Exception ex) { return new RenderCheck(false, ex.Message); }
    }

    /// <summary>WpfMath が式を読めなかった時の理由（例外の文。無ければ null）</summary>
    internal static string? WpfMathReason(FormulaControl fc)
    {
        try { return fc.Errors.FirstOrDefault()?.Message; }
        catch { return null; }
    }

    /// <summary>blocks の中で、原文字が raw の式の部品を文書の順に数えて、target の前にいくつあるか（見つからなければ -1）。
    /// total に、blocks の中の raw の式の数。文字の Run（描き終わる前・描けなかった式）も数える</summary>
    private static int IndexAmong(IEnumerable<Block> blocks, Inline target, string raw, bool skipTables, out int total)
    {
        int count = 0, found = -1;
        void Walk(IEnumerable<Inline> inlines)
        {
            foreach (var il in inlines)
            {
                if (il is Span sp && il is not BrokenMathSpan) { Walk(sp.Inlines); continue; }
                bool hit = il switch
                {
                    BrokenMathSpan b => b.Raw == raw,
                    InlineUIContainer { Child: FrameworkElement fe } => fe is SnapImage or FormulaControl && fe.Tag is string s && s == raw,
                    Run r => r.Text == raw,
                    _ => false,
                };
                if (!hit) continue;
                if (ReferenceEquals(il, target)) found = count;
                count++;
            }
        }
        void WalkBlocks(IEnumerable<Block> bs)
        {
            foreach (var b in bs)
            {
                if (b is Paragraph p) Walk(p.Inlines);
                else if (b is Table t && !skipTables)
                    foreach (var rg in t.RowGroups) foreach (var r in rg.Rows) foreach (var c in r.Cells) WalkBlocks(c.Blocks);
            }
        }
        WalkBlocks(blocks);
        total = count;
        return found;
    }

    // ---------------- 表 ----------------

    private int TableIndexOf(Table t)
    {
        int i = 0;
        foreach (var b in _body.Document.Blocks)
        {
            if (b is not Table) continue;
            if (ReferenceEquals(b, t)) return i;
            i++;
        }
        return -1;
    }

    private void EditTable(Table t) => EditTableByIndex(TableIndexOf(t));

    /// <summary>tableIndex 番目の表のセルの文字を、窓で直す。直したら true</summary>
    internal bool EditTableByIndex(int tableIndex)
    {
        if (!CanEdit || !_tablesShown || _tableParts is null || tableIndex < 0) return false;
        var parts = _tableParts;
        var tp = parts.OfType<TablePart>().ElementAtOrDefault(tableIndex);
        if (tp is null) return false;
        string orig = _model;
        bool one = _layoutItemMode;
        var before = tp.Grid.Cells.Select(c => c.Text).ToList();
        string? Build(IReadOnlyList<string> texts)
        {
            var norm = texts.Select(s => s.Replace("\r\n", "\n").Replace('\r', '\n')).ToList();
            if (norm.SequenceEqual(before)) return orig;
            var ng = AnswerEdit.WithCellTexts(tp.Grid, norm);
            return AnswerEdit.ReplaceTable(orig, parts, tableIndex, AnswerEdit.GridToText(ng, AnswerEdit.FormatOf(tp.Raw), oneLine: one));
        }
        string status = Lang.T("表を直しました", "Edited the table");
        if (EditTableOverride is { } ov)
        {
            var texts = ov(OwnerWindow, tp.Grid);
            return texts is not null && Finish(Build(texts), orig, status);
        }
        if (EditTableLiveOverride is { } lov)
            return RunLiveEdit<IReadOnlyList<string>>(live => lov(live), Build, status);
        var avoid = TableScreenRect(tableIndex);
        OpenLiveEditWindow<IReadOnlyList<string>, EditTableWindow>(
            live => new EditTableWindow(OwnerWindow, tp.Grid, avoid, live), w => w.ResultTexts, Build, status);
        return false;
    }

    /// <summary>テスト用の差し込み口（表として読めなかった表の元の文字: (持ち主の窓, 今の元の文字, 理由) → 直した元の文字、やめるなら null）</summary>
    internal static Func<Window?, string, string?, string?>? EditTableTextOverride;
    /// <summary>テスト用の差し込み口（直している間の反映を確かめる）。(反映する関数) → 窓の結果</summary>
    internal static Func<Action<string>, string?>? EditTableTextLiveOverride;

    /// <summary>brokenIndex 番目の「表として読めなかった表の元の文字」（段落 para）を、元の文字そのままの欄の窓で直す。
    /// 読めたら解答欄はその場で表になる。直したら true（窓を出す時はすぐ false で戻る）</summary>
    internal bool EditBrokenTable(int brokenIndex, Paragraph? para = null)
    {
        if (!CanEdit || !_tablesShown || _tableParts is null || brokenIndex < 0) return false;
        var parts = _tableParts;
        var tp = parts.OfType<TextPart>().Where(p => p.BrokenError is not null).ElementAtOrDefault(brokenIndex);
        if (tp is null) return false;
        string orig = _model;
        bool one = _layoutItemMode;
        string? Build(string text)
        {
            string t = text.Replace("\r\n", "\n").Replace('\r', '\n');
            if (one) t = OneLine(t);   // 区画は1行
            if (t == tp.Text) return orig;
            return AnswerEdit.ReplaceBroken(orig, parts, brokenIndex, t);
        }
        string status = Lang.T("表の元の文字を直しました", "Edited the table source");
        if (EditTableTextOverride is { } ov)
        {
            string? t = ov(OwnerWindow, tp.Text, tp.BrokenError);
            return t is not null && Finish(Build(t), orig, status);
        }
        if (EditTableTextLiveOverride is { } lov)
            return RunLiveEdit<string>(live => lov(live), Build, status);
        var avoid = para is null ? null : RunScreenRect(para);
        bool otsl = _convertOtslTable && _convertHtmlTable, html = _convertHtmlTable, md = _convertMarkdown;
        OpenLiveEditWindow<string, EditTableTextWindow>(
            live => new EditTableTextWindow(OwnerWindow, tp.Text, tp.BrokenError, avoid, live, t => TableText.CheckTable(t, otsl, html, md)),
            w => w.ResultText, Build, status);
        return false;
    }

    /// <summary>tableIndex 番目の表の、画面の上での四角（DIP）。測れなければ null</summary>
    private Rect? TableScreenRect(int tableIndex)
    {
        try
        {
            var t = _body.Document.Blocks.OfType<Table>().ElementAtOrDefault(tableIndex);
            if (t is null) return null;
            var a = t.ContentStart.GetCharacterRect(LogicalDirection.Forward);
            var b = t.ContentEnd.GetCharacterRect(LogicalDirection.Backward);
            if (a.IsEmpty || b.IsEmpty) return null;
            return EditPlacement.ToScreen(_body, new Rect(new Point(0, a.Top), new Point(_body.ActualWidth, Math.Max(a.Top, b.Bottom))));
        }
        catch { return null; }
    }

    // ---------------- 直している間（解答欄へそのまま反映） ----------------

    /// <summary>窓を開き、打つのが止まるたびに解答欄へ反映する。OK なら確定（ホスト・ログへ知らせる）、
    /// やめたら元の答えへ戻す。open は「反映する関数」を受け取って窓を出し、結果（やめたら null）を返す。直したら true</summary>
    private sealed class LiveEdit<T> where T : class
    {
        private readonly AnswerView _v;
        private readonly string _orig;
        private readonly Func<T, string?> _build;
        private readonly string _status;
        private bool _shown, _ended;
        private int _gen;

        internal LiveEdit(AnswerView v, Func<T, string?> build, string status)
        {
            _v = v;
            _orig = v._model;
            _build = build;
            _status = status;
        }

        /// <summary>打つのが止まった: 新しい式は先に KaTeX で描いてキャッシュへ入れてから解答欄を描き直す（描き直しで一瞬
        /// LaTeX の文字が見えないように）。描いている間にまた打ったら、古い方は捨てる</summary>
        internal async void Live(T val)
        {
            if (_ended) return;
            string? nm = _build(val);
            if (nm is null || nm == _v._model) return;
            int g = ++_gen;
            await _v.PrerenderMathAsync(nm);
            if (_ended || g != _gen) return;
            _v.PreviewEdit(nm);
            _shown = true;
            AfterLivePreviewForTest?.Invoke(_v);
        }

        /// <summary>外から「やめる」（新しいぶん投げ・答えの入れ替わり・解答欄が隠れた）。restore なら元の答えへ戻す。ホスト・ログへは知らせない</summary>
        internal void Abort(bool restore)
        {
            if (_ended) return;
            _ended = true;
            _gen++;
            if (restore && _shown) _v.PreviewEdit(_orig);
        }

        /// <summary>窓が閉じた。result が null ならやめる。確定したら true</summary>
        internal bool Finish(T? result)
        {
            if (_ended) return false;
            _ended = true;
            _gen++;
            if (result is null)
            {
                if (_shown) _v.PreviewEdit(_orig);
                return false;
            }
            string? final = _build(result);
            if (final is null || final == _orig)
            {
                if (_shown) _v.PreviewEdit(_orig);
                if (final is null) _v.EditFailed();
                return false;
            }
            _ = _v.CommitAfterPrerender(final, _status);
            return true;
        }
    }

    /// <summary>窓を出さずに直す時（テストの差し込み口）。run は「反映する関数」を受け取って、結果（やめたら null）を返す。直したら true</summary>
    private bool RunLiveEdit<T>(Func<Action<T>, T?> run, Func<T, string?> build, string status) where T : class
    {
        var le = new LiveEdit<T>(this, build, status);
        return le.Finish(run(le.Live));
    }

    /// <summary>直す窓をモードレスで開く（開いたまま、キャプチャ窓・バー・解答欄を触れる）。このメソッドはすぐ戻る。
    /// 窓は打つのが止まるたびに live で解答欄へ反映し、閉じた時に結果（OK なら中身・やめるなら null）で確定／元へ戻す。
    /// 同時に開けるのは1つだけ: もう開いていたら、その窓を前に出して何もしない。
    /// 新しいぶん投げ・答えの入れ替わり・解答欄が隠れた時は、AbortEdit が「やめる」扱いで閉じる</summary>
    private void OpenLiveEditWindow<T, TWin>(Func<Action<T>, TWin> create, Func<TWin, T?> result, Func<T, string?> build, string status)
        where T : class where TWin : Window
    {
        if (EditSessions.Active is { Ended: false } cur) { cur.BringToFront(); return; }
        var le = new LiveEdit<T>(this, build, status);
        var win = create(le.Live);
        var session = new EditSession(win, restore => le.Abort(restore));
        EditSessions.Active = session;
        _editSession = session;
        win.Closed += (_, _) =>
        {
            if (session.Ended) return;   // 外から「やめる」で閉じた（後始末は済んでいる）
            session.Release();
            if (ReferenceEquals(_editSession, session)) _editSession = null;
            le.Finish(result(win));
        };
        win.Show();
    }

    private EditSession? _editSession;

    /// <summary>この解答欄で直している窓があれば「やめる」で閉じる。restore なら解答欄を元の答えへ戻す
    /// （答えが入れ替わる時は戻さない: 入れ替わった新しい答えをそのまま見せる）。ホスト・ログへは知らせない</summary>
    internal void AbortEdit(bool restore)
    {
        var s = _editSession;
        if (s is null) return;
        _editSession = null;
        s.Abort(restore);
    }

    /// <summary>直している窓が開いているか（テスト用）</summary>
    internal bool EditWindowOpen => _editSession is { Ended: false };

    private async Task CommitAfterPrerender(string final, string status)
    {
        string before = _model;
        await PrerenderMathAsync(final);
        if (_model != before) return;   // 描いている間に答えが入れ替わった（新しいぶん投げなど）: 古い直しで上書きしない
        CommitEdit(final, status);
    }

    /// <summary>答えの文 model の中の式（本文・表のセル）のうち、まだキャッシュに無い物を、解答欄と同じ引数で先に描いておく。
    /// KaTeX を使っていない・式の変換が OFF なら何もしない（すぐ終わる）。長くかかる時は2秒で待つのをやめる</summary>
    private Task PrerenderMathAsync(string model)
    {
        if (!MathRenderer.Active || !_convertLatexMath) return Task.CompletedTask;
        var (fg, font, scale) = MathParams();
        var todo = new List<(string Tex, bool Display)>();
        void Add(MathSeg s)
        {
            bool display = s.Kind == MathSegKind.Display;
            if (!MathRenderer.TryGetCached(s.Tex, display, fg, null, font, scale, out _) && !todo.Contains((s.Tex, display)))
                todo.Add((s.Tex, display));
        }
        List<AnswerPart> parts;
        bool otsl = _convertOtslTable && _convertHtmlTable;
        try
        {
            parts = TableText.MayContainTable(model, otsl, _convertHtmlTable, _convertMarkdown)
                ? TableText.Parse(model, null, otsl, _convertHtmlTable, _convertMarkdown)
                : new List<AnswerPart> { new TextPart(model) };
        }
        catch { parts = new List<AnswerPart> { new TextPart(model) }; }
        foreach (var part in parts)
        {
            if (part is TextPart tp)
            {
                foreach (var s in SplitMath(tp.Text)) if (s.Kind != MathSegKind.Text) Add(s);
            }
            else if (part is TablePart tb)
            {
                foreach (var c in tb.Grid.Cells)
                    foreach (var line in c.Text.Split('\n'))
                        if (CellMath.HasMath(line))
                            foreach (var g in CellMath.Split(line))
                                if (g.Kind == CellSegKind.Math) Add(new MathSeg(MathSegKind.Inline, g.Raw, MathText.TagForDisplay(g.Text)));
            }
        }
        if (todo.Count == 0) return Task.CompletedTask;
        var all = Task.WhenAll(todo.Select(t => MathRenderer.RenderAsync(t.Tex, t.Display, fg, null, font, scale, scale / DisplaySuperSample)));
        return Task.WhenAny(all, Task.Delay(2000));
    }

    /// <summary>窓を出さずに直す時（テストの差し込み口）。作れなければ「直せませんでした」。直したら true</summary>
    private bool Finish(string? newModel, string orig, string status)
    {
        if (newModel is null) { EditFailed(); return false; }
        if (newModel == orig) return false;
        CommitEdit(newModel, status);
        return true;
    }

    // ---------------- 書き戻し ----------------

    private void EditFailed() => _host.SetStatus(Lang.T("直せませんでした", "Could not edit this"));

    private static string OneLine(string s) => s.Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ');

    /// <summary>直している途中の答えを解答欄に出す（ホスト・ログへは知らせない）。区画なら親のその行も</summary>
    private void PreviewEdit(string newModel)
    {
        if (_layoutItemMode)
        {
            if (_layoutParent is null) return;
            newModel = OneLine(newModel);   // 1区画＝1行
            ApplyEditedLocal(newModel);
            _layoutParent.SetLayoutItemText(this, newModel);
        }
        else ApplyEditedLocal(newModel);
    }

    /// <summary>直した答えの文にする。区画なら親のその行も置き換え、描き直してホストへ知らせる（自動コピーはしない）</summary>
    private void CommitEdit(string newModel, string status)
    {
        if (_layoutItemMode)
        {
            if (_layoutParent is null) return;
            newModel = OneLine(newModel);   // 1区画＝1行
            ApplyEditedLocal(newModel);
            if (_layoutParent.SetLayoutItemText(this, newModel)) _host.AnswerEdited(_layoutParent._model);
        }
        else
        {
            ApplyEditedLocal(newModel);
            _host.AnswerEdited(newModel);
        }
        _host.SetStatus(status);
    }

    private void ApplyEditedLocal(string newModel)
    {
        double keep = _body.VerticalOffset;
        _target = newModel;
        _model = newModel;
        _bodyDirty = false;
        ReplaceDoc(newModel);
        ApplyTables();
        _body.ScrollToVerticalOffset(keep);
    }

    /// <summary>位置の反映の区画 child の文が変わった。親の _model のその行だけを置き換えて並べ直す。置き換えたら true</summary>
    private bool SetLayoutItemText(AnswerView child, string text)
    {
        int i = _layoutViews.IndexOf(child);
        if (i < 0) return false;
        var lines = _model.Split('\n');
        if (lines.Length != _layoutViews.Count) return false;
        lines[i] = text;
        _model = string.Join("\n", lines);
        _target = _model;
        _layoutRawTexts[i] = text;
        _bodyDirty = true;   // 見えない本文は、位置の反映を外す時に _model から作り直す
        PlaceLayout(remeasure: false, onlyIndices: new[] { i });
        return true;
    }
}
