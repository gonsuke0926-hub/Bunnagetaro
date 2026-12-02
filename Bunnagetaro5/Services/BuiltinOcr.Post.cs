using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace Bunnagetaro5.Services;

/// <summary>前処理・後処理の決まった計算（モデル無しでテストできるよう分けた）</summary>
internal static class PpOcrPost
{
    /// <summary>rec.yml の character_dict を読む。[0] は CTC の空き（blank）、末尾に空白を足す（PaddleOCR の use_space_char）。
    /// 比べ方は必ず Ordinal（言語の規則で比べると、半角の濁点「ﾞ」などの行を「  - 」で始まらないと見て
    /// 一覧をそこで打ち切り、後ろの約900字と空白が抜ける）</summary>
    internal static string[] ParseDict(IEnumerable<string> ymlLines)
    {
        var chars = new List<string> { "" };
        bool inDict = false;
        foreach (var raw in ymlLines)
        {
            if (raw.StartsWith("  character_dict:", StringComparison.Ordinal)) { inDict = true; continue; }
            if (!inDict) continue;
            if (!raw.StartsWith("  - ", StringComparison.Ordinal))
            {
                if (!raw.StartsWith("   ", StringComparison.Ordinal)) inDict = false;
                continue;
            }
            var v = raw.Substring(4);
            if (v.Length >= 2 && v[0] == '\'' && v[^1] == '\'') v = v[1..^1].Replace("''", "'");
            else if (v.Length >= 2 && v[0] == '"' && v[^1] == '"') v = Regex.Unescape(v[1..^1]);
            chars.Add(v);
        }
        chars.Add(" ");
        return chars.ToArray();
    }

    /// <summary>det に入れる大きさ（短い辺が 64 未満なら広げ、長い辺は 4000 まで。32 の倍数）</summary>
    internal static (int W, int H) DetSize(int w, int h)
    {
        double ratio = 1.0;
        int mn = Math.Min(w, h), mx = Math.Max(w, h);
        if (mn < PpOcrEngine.DetLimitMin) ratio = (double)PpOcrEngine.DetLimitMin / mn;
        if (mx * ratio > PpOcrEngine.DetLimitMax) ratio = (double)PpOcrEngine.DetLimitMax / mx;
        int rw = Math.Max(32, (int)Math.Round(w * ratio / 32) * 32);
        int rh = Math.Max(32, (int)Math.Round(h * ratio / 32) * 32);
        return (rw, rh);
    }

    /// <summary>
    /// DB の後処理（横書きの画面向けに簡単にした形）: 確率が DetThresh を超える画素のつながり（8近傍）ごとに
    /// 外接矩形を取り、平均の確率が BoxThresh 未満なら捨て、UnclipRatio で広げて元の画像の座標へ戻す。
    /// </summary>
    internal static List<Rectangle> Boxes(ReadOnlySpan<float> prob, int rw, int rh, int w, int h)
    {
        int plane = rw * rh;
        var seen = new bool[plane];
        var outBoxes = new List<Rectangle>();
        var q = new Queue<int>();
        double fx = (double)w / rw, fy = (double)h / rh;
        for (int i = 0; i < plane; i++)
        {
            if (seen[i] || prob[i] <= PpOcrEngine.DetThresh) continue;
            int x0 = int.MaxValue, y0 = int.MaxValue, x1 = -1, y1 = -1;
            q.Enqueue(i);
            seen[i] = true;
            while (q.Count > 0)
            {
                int p = q.Dequeue(), x = p % rw, y = p / rw;
                if (x < x0) x0 = x;
                if (x > x1) x1 = x;
                if (y < y0) y0 = y;
                if (y > y1) y1 = y;
                for (int dy = -1; dy <= 1; dy++)
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int nx = x + dx, ny = y + dy;
                        if (nx < 0 || ny < 0 || nx >= rw || ny >= rh) continue;
                        int ni = ny * rw + nx;
                        if (!seen[ni] && prob[ni] > PpOcrEngine.DetThresh) { seen[ni] = true; q.Enqueue(ni); }
                    }
            }
            int bw = x1 - x0 + 1, bh = y1 - y0 + 1;
            if (Math.Min(bw, bh) < 3) continue;
            double s = 0;
            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++) s += prob[y * rw + x];
            if (s / (bw * bh) < PpOcrEngine.BoxThresh) continue;
            double d = bw * bh * PpOcrEngine.UnclipRatio / (2.0 * (bw + bh));
            int X0 = Math.Clamp((int)Math.Floor((x0 - d) * fx), 0, w - 1);
            int Y0 = Math.Clamp((int)Math.Floor((y0 - d) * fy), 0, h - 1);
            int X1 = Math.Clamp((int)Math.Ceiling((x1 + 1 + d) * fx), X0 + 1, w);
            int Y1 = Math.Clamp((int)Math.Ceiling((y1 + 1 + d) * fy), Y0 + 1, h);
            outBoxes.Add(Rectangle.FromLTRB(X0, Y0, X1, Y1));
        }
        return outBoxes;
    }

    /// <summary>CTC の読み取り（毎コマいちばん確からしい文字を取り、blank と続けて同じ文字を落とす）</summary>
    internal static string CtcDecode(ReadOnlySpan<float> o, int T, int C, string[] dict)
    {
        var sb = new StringBuilder();
        int prev = -1;
        for (int t = 0; t < T; t++)
        {
            int best = ArgMax(o.Slice(t * C, C));
            if (best != 0 && best != prev && best < dict.Length) sb.Append(dict[best]);
            prev = best;
        }
        return sb.ToString().Trim();
    }

    private static int ArgMax(ReadOnlySpan<float> row)
    {
        int n = row.Length;
        if (n == 0) return 0;
        int best = 0;
        float bv = row[0];
        int c = 1;
        int vecLen = Vector<float>.Count;
        if (n >= vecLen)
        {
            var vBest = new Vector<float>(bv);
            int limit = n - vecLen;
            for (c = 0; c <= limit; c += vecLen)
            {
                var v = new Vector<float>(row.Slice(c, vecLen));
                if (!Vector.GreaterThan(v, vBest).Equals(Vector<int>.Zero))
                {
                    for (int k = 0; k < vecLen; k++)
                    {
                        float val = row[c + k];
                        if (val > bv) { bv = val; best = c + k; }
                    }
                    vBest = new Vector<float>(bv);
                }
            }
        }
        for (; c < n; c++)
        {
            float val = row[c];
            if (val > bv) { bv = val; best = c; }
        }
        return best;
    }

    /// <summary>箱を行にまとめる: 上から順に、前の行の最初の箱と高さが半分以上重なれば同じ行。行の中は左から、空白でつなぐ</summary>
    internal static List<string> GroupLines(List<Rectangle> boxes, List<string> texts) =>
        GroupLineItems(boxes, texts).Select(l => l.S).ToList();

    /// <summary>GroupLines と同じまとめ方で、行の文と、行の箱を全部囲む矩形を返す</summary>
    internal static List<(Rectangle R, string S)> GroupLineItems(List<Rectangle> boxes, List<string> texts)
    {
        var items = boxes.Zip(texts).Where(p => p.Second.Length > 0)
            .OrderBy(p => p.First.Y + p.First.Height / 2.0).ThenBy(p => p.First.X).ToList();
        var lines = new List<List<(Rectangle R, string S)>>();
        foreach (var (r, s) in items)
        {
            var last = lines.LastOrDefault();
            if (last is not null)
            {
                var lr = last[0].R;
                int ov = Math.Min(lr.Bottom, r.Bottom) - Math.Max(lr.Top, r.Top);
                if (ov > Math.Min(lr.Height, r.Height) / 2) { last.Add((r, s)); continue; }
            }
            lines.Add(new() { (r, s) });
        }
        return lines.Select(l => (
            l.Select(x => x.R).Aggregate(Rectangle.Union),
            string.Join(" ", l.OrderBy(x => x.R.X).Select(x => x.S)))).ToList();
    }

    /// <summary>検出した文字の四角を、レイアウトのモデルの区画に入れて段落にする（位置の反映の時だけ）。
    /// 決まりはこれだけ: 四角は「いちばん重なる区画」に入れる（四角の半分以上が重なる時。どこにも入らない四角は、従来の段落のつなぎで後ろに足す）。
    /// 区画の中は同じ高さの四角を1行にし（GroupLineItems）、上から順につなぐ（英字どうしは空白、ほかは何も挟まない）。
    /// 表・図などの区画（LayoutRegion.KeepLines）は行をつながず、1行ずつ別のまとまりにする（表の行・列を1つの文にしない）。
    /// 文の無い区画（絵だけなど）は使わない。並びは区画の読む順番（モデルが出す）</summary>
    internal static List<(Rectangle R, string S)> AssignToRegions(List<Rectangle> boxes, List<string> texts, IReadOnlyList<LayoutRegion> regions)
    {
        var inRegion = regions.Select(_ => (B: new List<Rectangle>(), T: new List<string>())).ToList();
        var restB = new List<Rectangle>();
        var restT = new List<string>();
        for (int i = 0; i < boxes.Count; i++)
        {
            if (texts[i].Length == 0) continue;
            var b = boxes[i];
            double area = Math.Max(1.0, (double)b.Width * b.Height);
            int best = -1;
            double bestOv = 0;
            for (int k = 0; k < regions.Count; k++)
            {
                var it = Rectangle.Intersect(b, regions[k].R);
                double ov = it.IsEmpty ? 0 : (double)it.Width * it.Height;
                if (ov > bestOv) { bestOv = ov; best = k; }
            }
            if (best >= 0 && bestOv >= area * 0.5)
            {
                inRegion[best].B.Add(b);
                inRegion[best].T.Add(texts[i]);
            }
            else
            {
                restB.Add(b);
                restT.Add(texts[i]);
            }
        }
        var outList = new List<(Rectangle R, string S)>();
        for (int k = 0; k < regions.Count; k++)
        {
            if (inRegion[k].B.Count == 0) continue;
            var lines = GroupLineItems(inRegion[k].B, inRegion[k].T);
            if (regions[k].KeepLines)
            {
                outList.AddRange(lines);
                continue;
            }
            var sb = new StringBuilder();
            foreach (var (_, s) in lines)
            {
                if (sb.Length > 0) sb.Append(JoinChar(sb[^1].ToString(), s.TrimStart()[..1]));
                sb.Append(s.Trim());
            }
            outList.Add((regions[k].R, sb.ToString()));
        }
        if (restB.Count > 0) outList.AddRange(JoinParagraphItems(GroupLineItems(restB, restT)));
        return outList;
    }

    /// <summary>区画の中で行をつなぐ時に挟む文字（英字どうしは空白、ほかは何も挟まない）</summary>
    private static string JoinChar(string ae, string bs) => Latin.IsMatch(ae) && Latin.IsMatch(bs) ? " " : "";

    // 文の終わりの印（これで終わる行は、次の行とつなげない）
    private static readonly Regex SentenceEnd = new(@"[.!?:;。！？：；…」』）)\]]$", RegexOptions.Compiled);
    // 箇条書き・番号の始まり（これで始まる行は、前の行とつなげない）
    private static readonly Regex ListStart = new(@"^([-–—•・*●○■□▪◦‣⁃※]|\d{1,3}[.)、]|[(（]\d{1,3}[)）])", RegexOptions.Compiled);
    private static readonly Regex Cjk = new(@"[　-ヿ㐀-鿿豈-﫿＀-￯]", RegexOptions.Compiled);
    private static readonly Regex Latin = new(@"[A-Za-z0-9À-ɏ,'""’”-]", RegexOptions.Compiled);

    /// <summary>
    /// 画面の折り返しで切れた行を、段落の1行につなぐ（訳す前の書き起こしだけに使う）。
    /// 内蔵の OCR は画面の見た目の1行を1行で返すので、1つの文が何行にも分かれ、訳（ふつう段落で1行）で上書きすると
    /// 原文の行が下に残っていた。つなぐのは、次の行がすぐ下・同じくらいの高さと左端で、前の行が右端まで届き、
    /// 文の終わりの印で終わらず、次の行が箇条書きで始まらず、つなぎ目の両側が同じ文字の種類（英字どうし・日本語どうし）の時だけ。
    /// 英字どうしは空白、日本語どうしは何も挟まずにつなぐ。
    /// </summary>
    internal static List<string> JoinParagraphs(List<(Rectangle R, string S)> lines) =>
        JoinParagraphItems(lines).Select(p => p.S).ToList();

    /// <summary>JoinParagraphs と同じつなぎ方で、段落の文と、段落の行を全部囲む矩形を返す</summary>
    internal static List<(Rectangle R, string S)> JoinParagraphItems(List<(Rectangle R, string S)> lines)
    {
        var outLines = new List<(Rectangle R, string S)>();
        if (lines.Count == 0) return outLines;
        string cur = lines[0].S;
        var prev = lines[0].R;
        var box = lines[0].R;
        for (int i = 1; i < lines.Count; i++)
        {
            var (r, s) = lines[i];
            string? glue = Glue(prev, cur, r, s);
            if (glue is not null)
            {
                cur = cur + glue + s;
                box = Rectangle.Union(box, r);
            }
            else
            {
                outLines.Add((box, cur));
                cur = s;
                box = r;
            }
            prev = r;
        }
        outLines.Add((box, cur));
        return outLines;
    }

    /// <summary>a（今までの段落の最後の行）と b をつなぐなら間に挟む文字（"" か " "）、つながないなら null</summary>
    private static string? Glue(Rectangle a, string aText, Rectangle b, string bText)
    {
        if (aText.Length == 0 || bText.Length == 0) return null;
        int h = Math.Min(a.Height, b.Height);
        if (h <= 0 || Math.Max(a.Height, b.Height) > h * 1.4) return null;   // 字の大きさが違う（見出しなど）
        int gap = b.Top - a.Bottom;
        if (gap > h * 0.8 || gap < -h / 2) return null;                       // 段落の間が空いている・重なっている
        if (Math.Abs(a.Left - b.Left) > h * 2) return null;                   // 左端がそろっていない
        if (a.Right + h * 3 < b.Right) return null;                           // 前の行が次の行より短い（見出し・段落の最後の行）
        if (a.Width < h * 8) return null;                                     // 前の行がそもそも短い（ラベル・ボタンの字）
        if (SentenceEnd.IsMatch(aText.TrimEnd())) return null;
        if (ListStart.IsMatch(bText.TrimStart())) return null;
        string ae = aText.TrimEnd()[^1..], bs = bText.TrimStart()[..1];
        if (Latin.IsMatch(ae) && Latin.IsMatch(bs)) return " ";
        if (Cjk.IsMatch(ae) && Cjk.IsMatch(bs)) return "";
        return null;
    }

    internal static byte[] Crop(byte[] bgr, int w, Rectangle r)
    {
        var o = new byte[r.Width * r.Height * 3];
        for (int y = 0; y < r.Height; y++)
            Buffer.BlockCopy(bgr, ((r.Y + y) * w + r.X) * 3, o, y * r.Width * 3, r.Width * 3);
        return o;
    }

    /// <summary>反時計回りに 90 度（numpy の rot90 と同じ向き）</summary>
    internal static (byte[] Px, int W, int H) Rotate90Ccw(byte[] px, int w, int h)
    {
        var o = new byte[px.Length];
        // 新しい画像は幅 h・高さ w。新(x', y') = 元(x = w-1-y', y = x')
        for (int y2 = 0; y2 < w; y2++)
            for (int x2 = 0; x2 < h; x2++)
            {
                int sx = w - 1 - y2, sy = x2;
                Buffer.BlockCopy(px, (sy * w + sx) * 3, o, (y2 * h + x2) * 3, 3);
            }
        return (o, h, w);
    }

    /// <summary>双線形の拡大縮小（OpenCV の INTER_LINEAR と同じ画素の中心合わせ）</summary>
    internal static byte[] ResizeBilinear(byte[] src, int w, int h, int nw, int nh)
    {
        var o = new byte[nw * nh * 3];
        double sx = (double)w / nw, sy = (double)h / nh;
        var xa3 = new int[nw];
        var xb3 = new int[nw];
        var axArr = new double[nw];
        for (int x = 0; x < nw; x++)
        {
            double fx = (x + 0.5) * sx - 0.5;
            int x0 = (int)Math.Floor(fx);
            axArr[x] = fx - x0;
            xa3[x] = Math.Clamp(x0, 0, w - 1) * 3;
            xb3[x] = Math.Clamp(x0 + 1, 0, w - 1) * 3;
        }
        int w3 = w * 3, nw3 = nw * 3;
        void Row(int y)
        {
            double fy = (y + 0.5) * sy - 0.5;
            int y0 = (int)Math.Floor(fy);
            double ay = fy - y0;
            double ay1 = 1 - ay;
            int ya3 = Math.Clamp(y0, 0, h - 1) * w3;
            int yb3 = Math.Clamp(y0 + 1, 0, h - 1) * w3;
            int dstRow = y * nw3;
            for (int x = 0; x < nw; x++)
            {
                double ax = axArr[x], ax1 = 1 - ax;
                int i00 = ya3 + xa3[x], i01 = ya3 + xb3[x];
                int i10 = yb3 + xa3[x], i11 = yb3 + xb3[x];
                int dst = dstRow + x * 3;
                for (int c = 0; c < 3; c++)
                {
                    double v = ay1 * (ax1 * src[i00 + c] + ax * src[i01 + c])
                             + ay * (ax1 * src[i10 + c] + ax * src[i11 + c]);
                    o[dst + c] = (byte)Math.Clamp((int)Math.Round(v), 0, 255);
                }
            }
        }
        if (nw * nh >= 16384) Parallel.For(0, nh, new ParallelOptions { MaxDegreeOfParallelism = PpOcrEngine.WorkerThreads }, Row);
        else for (int y = 0; y < nh; y++) Row(y);
        return o;
    }
}
