using System.Text;

namespace Bunnagetaro5.Services;

/// <summary>表の元の文の形（直した表を同じ形で書き戻すため）</summary>
public enum TableFormat { Otsl, Html, Markdown }

/// <summary>読み間違えた式・表を直す時の、文字の上の作業（窓を持たない純粋な関数。テストしやすいよう分けてある）。
/// 式は「MathText.Split の何番目の区切れ目か」で、表は「何番目の表か」で、元の文のその所だけを置き換える</summary>
public static class AnswerEdit
{
    // ---------------- 式 ----------------

    /// <summary>式の原文字（$..$・$$..$$・\[..\]・\(..\)）を、始まり・中身・終わりに分ける。読めなければ null</summary>
    public static (string Open, string Tex, string Close)? SplitDelims(string raw)
    {
        if (raw.Length >= 4 && raw.StartsWith("$$", StringComparison.Ordinal) && raw.EndsWith("$$", StringComparison.Ordinal))
            return ("$$", raw[2..^2], "$$");
        if (raw.Length >= 2 && raw[0] == '$' && raw[^1] == '$') return ("$", raw[1..^1], "$");
        if (raw.Length >= 4 && raw.StartsWith("\\[", StringComparison.Ordinal) && raw.EndsWith("\\]", StringComparison.Ordinal))
            return ("\\[", raw[2..^2], "\\]");
        if (raw.Length >= 4 && raw.StartsWith("\\(", StringComparison.Ordinal) && raw.EndsWith("\\)", StringComparison.Ordinal))
            return ("\\(", raw[2..^2], "\\)");
        return null;
    }

    /// <summary>直した中身を、元と同じ囲みで包み直す（oneLine=true は改行を空白にする）</summary>
    public static string Rewrap(string oldRaw, string newTex, bool oneLine = false)
    {
        var d = SplitDelims(oldRaw) ?? ("$", "", "$");
        if (oneLine) newTex = newTex.Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ');
        return d.Item1 + newTex + d.Item3;
    }

    /// <summary>この原文字を答えの中に置いても、ちょうど1つの式として読まれるか（中に閉じの印があって壊れる時は false）。
    /// \( \) は MathText の対象ではないので、囲みが読めて中身が空でなければ true</summary>
    public static bool IsSingleFormula(string raw)
    {
        if (raw.StartsWith("\\(", StringComparison.Ordinal))
            return SplitDelims(raw) is { Tex: var t } && t.Trim().Length > 0 && !t.Contains("\\)", StringComparison.Ordinal);
        var segs = MathText.Split(raw);
        return segs.Count == 1 && segs[0].Kind != MathSegKind.Text && segs[0].Raw == raw;
    }

    /// <summary>model（parts があれば、表の前後の文字の部分だけを見る。表の中の式は数えない）の中の、
    /// 原文字が raw の式の数</summary>
    public static int CountFormulas(string model, IReadOnlyList<AnswerPart>? parts, string raw)
    {
        int n = 0;
        foreach (var (_, text) in TextSources(model, parts))
            foreach (var s in MathText.Split(text))
                if (s.Kind != MathSegKind.Text && s.Raw == raw) n++;
        return n;
    }

    /// <summary>model の、k 番目（0 から）の raw の式を newRaw に置き換えた文。見つからなければ null。
    /// 同じ式が2回出ても、k 番目の方だけが変わる</summary>
    public static string? ReplaceFormula(string model, IReadOnlyList<AnswerPart>? parts, string raw, int k, string newRaw)
    {
        int seen = 0;
        foreach (var (start, text) in TextSources(model, parts))
        {
            int pos = 0;
            foreach (var s in MathText.Split(text))
            {
                if (s.Kind != MathSegKind.Text && s.Raw == raw && seen++ == k)
                {
                    int at = start + pos;
                    if (at + raw.Length > model.Length || string.CompareOrdinal(model, at, raw, 0, raw.Length) != 0) return null;
                    return string.Concat(model.AsSpan(0, at), newRaw, model.AsSpan(at + raw.Length));
                }
                pos += s.Raw.Length;
            }
        }
        return null;
    }

    /// <summary>式を探す元の文字: parts が無ければ model 全体、あれば TextPart の文字と model の中の位置</summary>
    private static IEnumerable<(int Start, string Text)> TextSources(string model, IReadOnlyList<AnswerPart>? parts)
    {
        if (parts is null) { yield return (0, model); yield break; }
        var starts = PartStarts(model, parts);
        for (int i = 0; i < parts.Count; i++)
            if (parts[i] is TextPart tp && starts[i] >= 0) yield return (starts[i], tp.Text);
    }

    // ---------------- 表 ----------------

    /// <summary>parts の各部分（TextPart の文字・TablePart の Raw）が model の中で始まる位置。
    /// 表の前後の文字は表と接する側の改行を削ってあるので、つなげても model にならない。順に探して位置を出す。
    /// 見つからない部分は -1</summary>
    public static int[] PartStarts(string model, IReadOnlyList<AnswerPart> parts)
    {
        var res = new int[parts.Count];
        int pos = 0;
        for (int i = 0; i < parts.Count; i++)
        {
            string s = parts[i] is TextPart tp ? tp.Text : ((TablePart)parts[i]).Raw;
            int at = model.IndexOf(s, pos, StringComparison.Ordinal);
            res[i] = at;
            if (at >= 0) pos = at + s.Length;
        }
        return res;
    }

    /// <summary>model の、tableIndex 番目（0 から）の表の文を newRaw に置き換えた文。見つからなければ null</summary>
    public static string? ReplaceTable(string model, IReadOnlyList<AnswerPart> parts, int tableIndex, string newRaw)
    {
        var starts = PartStarts(model, parts);
        int t = 0;
        for (int i = 0; i < parts.Count; i++)
        {
            if (parts[i] is not TablePart tb) continue;
            if (t++ != tableIndex) continue;
            if (starts[i] < 0) return null;
            return string.Concat(model.AsSpan(0, starts[i]), newRaw, model.AsSpan(starts[i] + tb.Raw.Length));
        }
        return null;
    }

    /// <summary>model の、brokenIndex 番目（0 から）の「表として読めなかった元の文字」（TextPart の BrokenError が付いた物）を
    /// newRaw に置き換えた文。見つからなければ null</summary>
    public static string? ReplaceBroken(string model, IReadOnlyList<AnswerPart> parts, int brokenIndex, string newRaw)
    {
        var starts = PartStarts(model, parts);
        int t = 0;
        for (int i = 0; i < parts.Count; i++)
        {
            if (parts[i] is not TextPart { BrokenError: not null } tp) continue;
            if (t++ != brokenIndex) continue;
            if (starts[i] < 0) return null;
            return string.Concat(model.AsSpan(0, starts[i]), newRaw, model.AsSpan(starts[i] + tp.Text.Length));
        }
        return null;
    }

    /// <summary>表の元の文の形（先頭の様子で見分ける）</summary>
    public static TableFormat FormatOf(string raw)
    {
        string t = raw.TrimStart();
        if (t.StartsWith("<table", StringComparison.OrdinalIgnoreCase)) return TableFormat.Html;
        if (t.StartsWith('<')) return TableFormat.Otsl;
        return TableFormat.Markdown;
    }

    /// <summary>直したセルの文字を入れた表（形はそのまま）。texts[i] が Cells[i] の新しい文字</summary>
    public static TableGrid WithCellTexts(TableGrid g, IReadOnlyList<string> texts)
    {
        var cells = new List<TableCellInfo>();
        for (int i = 0; i < g.Cells.Count; i++) cells.Add(g.Cells[i] with { Text = i < texts.Count ? texts[i] : g.Cells[i].Text });
        return new TableGrid(g.Rows, g.Cols, cells);
    }

    /// <summary>表を文にする（形は format。oneLine=true は改行を含まない1行にする）</summary>
    public static string GridToText(TableGrid g, TableFormat format, bool oneLine = false) => format switch
    {
        TableFormat.Otsl => GridToOtsl(g, oneLine),
        TableFormat.Html => GridToHtml(g, oneLine),
        _ => GridToMarkdown(g),
    };

    public static string GridToHtml(TableGrid g, bool oneLine = false)
    {
        string s = g.ToHtml(plain: true);
        return oneLine ? s.Replace("\n", "") : s;
    }

    /// <summary>OTSL: 行ごとに、結合の左上は文字があれば fcel・無ければ ecel、結合された所は lcel（左へ）・ucel（上へ）・xcel（両方）。
    /// セルの中の改行は \n（2文字）。行の終わりは nl</summary>
    public static string GridToOtsl(TableGrid g, bool oneLine = false)
    {
        var owner = new TableCellInfo?[g.Rows, g.Cols];
        foreach (var c in g.Cells)
            for (int r = c.Row; r < c.Row + c.RowSpan && r < g.Rows; r++)
                for (int k = c.Col; k < c.Col + c.ColSpan && k < g.Cols; k++) owner[r, k] = c;
        var sb = new StringBuilder();
        for (int r = 0; r < g.Rows; r++)
        {
            if (r > 0 && !oneLine) sb.Append('\n');
            for (int k = 0; k < g.Cols; k++)
            {
                var c = owner[r, k];
                if (c is null) { sb.Append("<ecel>"); continue; }
                bool top = r == c.Row, left = k == c.Col;
                if (top && left)
                {
                    if (c.Text.Length == 0) sb.Append("<ecel>");
                    else sb.Append("<fcel>").Append(c.Text.Replace("\r\n", "\n").Replace("\n", "\\n"));
                }
                else if (top) sb.Append("<lcel>");
                else if (left) sb.Append("<ucel>");
                else sb.Append("<xcel>");
            }
            sb.Append("<nl>");
        }
        return sb.ToString();
    }

    /// <summary>Markdown の表（結合は無いので、行・列の形のまま。見出しは1行目）。
    /// セルの中の改行は &lt;br&gt;、| は \|（式の中は触らない）。行ごとに改行する</summary>
    public static string GridToMarkdown(TableGrid g)
    {
        var cell = new string?[g.Rows, g.Cols];
        foreach (var c in g.Cells)
            if (c.Row < g.Rows && c.Col < g.Cols) cell[c.Row, c.Col] = MdCell(c.Text);
        var sb = new StringBuilder();
        for (int r = 0; r < g.Rows; r++)
        {
            if (r > 0) sb.Append('\n');
            sb.Append('|');
            for (int k = 0; k < g.Cols; k++) sb.Append(' ').Append(cell[r, k] ?? "").Append(" |");
            if (r == 0)
            {
                sb.Append('\n').Append('|');
                for (int k = 0; k < g.Cols; k++) sb.Append(" --- |");
            }
        }
        return sb.ToString();
    }

    private static string MdCell(string t)
    {
        var sb = new StringBuilder();
        foreach (var seg in MathText.Split(t.Replace("\r\n", "\n")))
        {
            if (seg.Kind != MathSegKind.Text) { sb.Append(seg.Raw.Replace("\n", " ")); continue; }
            sb.Append(seg.Raw.Replace("|", "\\|").Replace("\n", "<br>"));
        }
        return sb.ToString();
    }

    /// <summary>文字 s の中の、k 番目（0 から）の raw を newRaw に置き換える（表のセルの中の式用）。無ければ null</summary>
    public static string? ReplaceNth(string s, string raw, int k, string newRaw)
    {
        int pos = 0;
        for (int i = 0; ; i++)
        {
            int at = s.IndexOf(raw, pos, StringComparison.Ordinal);
            if (at < 0) return null;
            if (i == k) return string.Concat(s.AsSpan(0, at), newRaw, s.AsSpan(at + raw.Length));
            pos = at + raw.Length;
        }
    }
}
