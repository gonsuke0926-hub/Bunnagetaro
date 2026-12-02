using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Bunnagetaro5.Services;
using Bunnagetaro5.Session;
using WpfMath.Controls;

namespace Bunnagetaro5.Views;

/// <summary>本文の文書（FlowDocument）の組み立て・差し替え・追記・式の差分組み（AnswerView を分けたもの）</summary>
public partial class AnswerView
{
    /// <summary>本文を組み直すたびに新しい世代にする。前の世代の式の順番待ちは取り消す
    /// （使い回されたカード・画面から外れたカードの式を描く順番待ちに残さない）</summary>
    private CancellationTokenSource _docCts = new();

    private void NewDocGen()
    {
        _tailMark = null;   // 組み直したら前の文書の印は使えない
        _mdRendered = null;
        _mathImgs.Clear();
        var old = _docCts;
        _docCts = new CancellationTokenSource();
        try { old.Cancel(); } catch { }
        old.Dispose();
    }

    private bool AtBottom() =>
        _body.ExtentHeight <= _body.ViewportHeight ||
        _body.ExtentHeight - (_body.VerticalOffset + _body.ViewportHeight) <= 2.0;

    private void ReplaceDoc(string text)
    {
        _tablesShown = false;
        _otslHtmlShown = false;
        _tableParts = null;
        NewDocGen();
        _body.Document.Blocks.Clear();
        _needNewPara = false;
        _tailSingleNewline = false;
        _segs = SplitMath(text);
        _docMath = _segs.Exists(x => x.Kind != MathSegKind.Text);
        // 式が載った文書だけ、埋め込みUI（FormulaControl）への入力を生かす。
        // 式の右クリックメニューに必要。無い間は従来通り完全に文字扱い
        _body.IsDocumentEnabled = _docMath;
        if (_convertMarkdown)
        {
            MdRender(text, _segs);
            return;
        }
        if (!_docMath)
        {
            AppendPlainText(text);
            ApplyParagraphMargins();
            return;
        }
        BuildMathDoc();
    }

    /// <summary>ストリーの末尾足し。閉じ記号待ちの文字列が続くだけ
    /// （区切れ目の末尾Textが伸びただけ）なら文書を組み直さず追記。
    /// 閉じ記号が来て式に差し替わる段だけ一度組み直す</summary>
    private void AppendBody(string add)
    {
        if (_tablesShown)
        {
            ReplaceDoc(_model);   // 表に組み替えた後に続きが来たら文字の文書へ戻す（_model は全文）
            return;
        }
        if (_convertMarkdown)
        {
            MdRender(_model, SplitMath(_model));   // 変わった塊から後ろだけ組み直す
            return;
        }
        var ns = SplitMath(_model);
        if (TailOnlyGrew(_segs, ns))
        {
            AppendPlainText(add);
            ApplyParagraphMargins();
            _segs = ns;
            return;
        }
        // 閉じ記号が来て区切れ目が変わっても、前の方が同じなら末尾だけ組み直す
        if (_docMath && TryRebuildFromMark(ns)) return;
        NewDocGen();
        _body.Document.Blocks.Clear();
        _needNewPara = false;
        _tailSingleNewline = false;
        _segs = ns;
        _docMath = ns.Exists(x => x.Kind != MathSegKind.Text);
        _body.IsDocumentEnabled = _docMath;   // 式の右クリック入力
        if (!_docMath)
        {
            AppendPlainText(_model);
            ApplyParagraphMargins();
        }
        else BuildMathDoc();
    }

    private void AppendPlainText(string text)
    {
        var curPara = _body.Document.Blocks.LastBlock as Paragraph;
        AppendTextSegment(text, ref curPara, ref _needNewPara, ref _tailSingleNewline);
    }

    /// <summary>改行1つ（\n）は同じ段落内の LineBreak、空行（\n\n 以上）だけを段落の切れ目にする。
    /// 空の段落は作らない。ストリーミング中の書き足しでも同じ規則になる</summary>
    private void AppendTextSegment(string text, ref Paragraph? curPara, ref bool needNewPara, ref bool tailSingleNewline)
    {
        var doc = _body.Document;
        int i = 0;
        while (i < text.Length)
        {
            char c = text[i];
            if (c == '\r') { i++; continue; }
            if (c == '\n')
            {
                if (!needNewPara)
                {
                    if (tailSingleNewline)
                    {
                        if (curPara is not null && curPara.Inlines.LastInline is LineBreak lb)
                            curPara.Inlines.Remove(lb);
                        tailSingleNewline = false;
                        needNewPara = true;
                    }
                    else if (curPara is not null && curPara.Inlines.Count > 0)
                    {
                        curPara.Inlines.Add(new LineBreak());
                        tailSingleNewline = true;
                    }
                }
                i++;
                continue;
            }
            int start = i;
            while (i < text.Length && text[i] != '\n' && text[i] != '\r') i++;
            tailSingleNewline = false;
            if (needNewPara || curPara is null)
            {
                curPara = new Paragraph();
                doc.Blocks.Add(curPara);
                needNewPara = false;
            }
            curPara.Inlines.Add(new Run(text.Substring(start, i - start)));
        }
    }

    private void ApplyParagraphMargins()
    {
        var blocks = _body.Document.Blocks;
        for (var b = blocks.FirstBlock; b is not null; b = b.NextBlock)
        {
            if (b is Table tbl)
            {
                tbl.Margin = b.NextBlock is null ? new Thickness(0) : new Thickness(0, 0, 0, _paraSpacingPx);
                continue;
            }
            if (b is not Paragraph p) continue;
            if (p.Tag is MdTag mt)
            {
                p.Margin = MdMargin(mt, b);
                continue;
            }
            if (p.Tag is string tag && tag == DisplayMathTag)
            {
                p.Margin = new Thickness(0, _displayMathMarginPx, 0, _displayMathMarginPx);
                continue;
            }
            bool lastOrBeforeDp = b.NextBlock is null ||
                                  (b.NextBlock is Paragraph np && np.Tag is string nt && nt == DisplayMathTag);
            p.Margin = lastOrBeforeDp ? new Thickness(0) : new Thickness(0, 0, 0, _paraSpacingPx);
        }
    }

    private static bool TailOnlyGrew(List<MathSeg> oldS, List<MathSeg> newS)
    {
        if (newS.Count == 0) return false;
        if (oldS.Count == 0) return newS is [{ Kind: MathSegKind.Text }];
        if (newS.Count != oldS.Count) return false;
        for (int i = 0; i < oldS.Count - 1; i++)
            if (oldS[i] != newS[i]) return false;
        var (o, nw) = (oldS[^1], newS[^1]);
        return o.Kind == MathSegKind.Text && nw.Kind == MathSegKind.Text &&
               nw.Raw.StartsWith(o.Raw, StringComparison.Ordinal);
    }

    /// <summary>式込みの本文を組み直す。文中の式は本文の行の中へ InlineUIContainer、
    /// 独立行の式（$$..$$・\[..\]）は行を分けて中央寄せ。色・字の大きさは
    /// 解答欄に合わせる。表示できない式はRunで原文字のまま</summary>
    private void BuildMathDoc()
    {
        Paragraph? curPara = null;
        _needNewPara = false;
        _tailSingleNewline = false;
        AddSegs(_segs, ref curPara, markBase: 0);
        ApplyParagraphMargins();
    }

    /// <summary>区切れ目の列の「最後の Text の手前」（最後が式なら末尾）の文書の状態。
    /// ストリーミングで閉じ記号が来て区切れ目が変わっても、そこまでの区切れ目が同じなら、
    /// 文書を全部組み直さず、ここまで戻して残りだけ組み足す（式・文が多い長い答えで1回ごとに全部作り直していた）</summary>
    private sealed class TailMark
    {
        public int SegIndex;              // この番号の区切れ目から先を組み足す
        public Block? LastBlock;          // 印を付けた時の最後の段落（無ければ null）
        public int BlockCount;
        public int LastInlines;           // LastBlock が段落なら、その中の数
        public Paragraph? CurPara;
        public bool NeedNewPara, TailSingleNewline;
    }

    private TailMark? _tailMark;

    private void MarkTail(int segIndex, Paragraph? curPara)
    {
        var blocks = _body.Document.Blocks;
        var last = blocks.LastBlock;
        _tailMark = new TailMark
        {
            SegIndex = segIndex,
            LastBlock = last,
            BlockCount = blocks.Count,
            LastInlines = (last as Paragraph)?.Inlines.Count ?? 0,
            CurPara = curPara,
            NeedNewPara = _needNewPara,
            TailSingleNewline = _tailSingleNewline,
        };
    }

    /// <summary>印の所まで文書を戻し、ns の残りだけ組み足す。使えない時は false（呼び手が全部組み直す。
    /// 途中まで戻した後に false でも、呼び手が Blocks.Clear() から作り直すので見た目は壊れない）</summary>
    private bool TryRebuildFromMark(List<MathSeg> ns)
    {
        var m = _tailMark;
        if (m is null || m.SegIndex > _segs.Count || m.SegIndex > ns.Count) return false;
        for (int i = 0; i < m.SegIndex; i++)
            if (_segs[i] != ns[i]) return false;
        var doc = _body.Document;
        if (m.LastBlock is not null && !ReferenceEquals(m.LastBlock.Parent, doc)) return false;
        _tailMark = null;
        while (doc.Blocks.LastBlock is { } lb && !ReferenceEquals(lb, m.LastBlock)) doc.Blocks.Remove(lb);
        if (doc.Blocks.Count != m.BlockCount) return false;
        if (m.LastBlock is Paragraph p)
        {
            while (p.Inlines.Count > m.LastInlines) p.Inlines.Remove(p.Inlines.LastInline);
            // 続きの「\n」や独立行の式が、印の前の段落の末尾の改行を外していたら戻す
            if (m.TailSingleNewline && p.Inlines.Count == m.LastInlines - 1) p.Inlines.Add(new LineBreak());
            if (p.Inlines.Count != m.LastInlines) return false;
        }
        var curPara = m.CurPara;
        _needNewPara = m.NeedNewPara;
        _tailSingleNewline = m.TailSingleNewline;
        AddSegs(ns.GetRange(m.SegIndex, ns.Count - m.SegIndex), ref curPara, markBase: m.SegIndex);
        _segs = ns;
        _docMath = ns.Exists(x => x.Kind != MathSegKind.Text);
        _body.IsDocumentEnabled = _docMath;
        ApplyParagraphMargins();
        return true;
    }

    /// <summary>markBase: 0 以上なら、最後の Text の手前（最後が式なら末尾）に印を付ける（segs[0] の番号）</summary>
    private void AddSegs(List<MathSeg> segs, ref Paragraph? curPara, int markBase = -1)
    {
        var doc = _body.Document;
        for (int si = 0; si < segs.Count; si++)
        {
            var seg = segs[si];
            if (seg.Kind == MathSegKind.Text)
            {
                if (markBase >= 0 && si == segs.Count - 1) MarkTail(markBase + si, curPara);
                AppendTextSegment(seg.Raw, ref curPara, ref _needNewPara, ref _tailSingleNewline);
                continue;
            }
            Inline item;
            if (MathRenderer.Active)
            {
                item = MakeKatexInline(seg);   // 画像があれば画像、無ければ原文字で出して描き終わったら差し替え
            }
            else
            {
                var fc = MakeFormula(seg);
                if (fc is null)
                {
                    _tailSingleNewline = false;
                    if (_needNewPara || curPara is null)
                    {
                        curPara = new Paragraph();
                        doc.Blocks.Add(curPara);
                        _needNewPara = false;
                    }
                    curPara.Inlines.Add(MakeBrokenRun(seg.Raw));   // 表示できない式は元の文字のまま（赤い波線・直せる）
                    continue;
                }
                item = new InlineUIContainer(fc);
            }
            if (seg.Kind == MathSegKind.Display)
            {
                if (_tailSingleNewline && curPara is not null && curPara.Inlines.LastInline is LineBreak lb)
                    curPara.Inlines.Remove(lb);
                _tailSingleNewline = false;
                _needNewPara = false;
                curPara = null;
                var dp = new Paragraph { TextAlignment = TextAlignment.Center, Tag = DisplayMathTag };
                dp.Inlines.Add(item);
                doc.Blocks.Add(dp);
            }
            else
            {
                _tailSingleNewline = false;
                if (_needNewPara || curPara is null)
                {
                    curPara = new Paragraph();
                    doc.Blocks.Add(curPara);
                    _needNewPara = false;
                }
                curPara.Inlines.Add(item);
                if (MathRenderer.Active)
                {
                    // 文中の式の直後に、行の下を広げるつっかえ棒（描き終わる前は高さ0。差し替え時に合わせる）
                    curPara.Inlines.Add(MakeMathSpacer());
                    if (item is InlineUIContainer { Child: SnapImage sim } && _natSizes.TryGetValue(sim, out var n)) ApplyFit(sim, n);
                }
            }
        }
        if (markBase >= 0 && (segs.Count == 0 || segs[^1].Kind != MathSegKind.Text))
            MarkTail(markBase + segs.Count, curPara);
    }
}
