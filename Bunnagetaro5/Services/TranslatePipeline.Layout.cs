using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Bunnagetaro5.Services;

/// <summary>位置の反映（区画ごとの翻訳・バッチ分け）と、書き起こし文の上書きの速さ（長さの比率）（TranslatePipeline を分けたもの）</summary>
public static partial class TranslatePipeline
{
    // ---------------- 位置の反映 ----------------

    /// <summary>位置の反映が ON か（プリセットごとのキー builtin_ocr_layout。VLM の経路でも効く。キーの名前はそのまま）</summary>
    public static bool LayoutOf(JsonObject cfg) =>
        cfg["builtin_ocr_layout"] is JsonValue v && v.GetValueKind() == JsonValueKind.True;

    /// <summary>VLM で位置の反映をする。区画（レイアウトのモデル）を見つけて onLayout に渡し
    /// （解答欄はその所をマスクする）、区画ごとに切り抜いた画像を VLM に1つずつ頼む（上から読む順に。並べて同時には頼まない）。
    /// onDelta には「1行＝1区画」の全体を流す（頼んでいる区画は途中の答え、まだの区画は空）。答えは区画ごとに1行にする。
    /// 区画が見つからない・モデルが使えない時は null（呼んだ所が今までの丸ごとの経路で続ける）</summary>
    private static async Task<List<OcrBlock>?> ReadRegionsWithVlmAsync(JsonObject reqCfg, Func<string, JsonArray> messages,
        string imageB64, Action<string>? onDelta, Action<string>? onThinking, CancellationToken ct, double deltaMinIntervalSec,
        Dictionary<string, object?>? diag, List<Dictionary<string, object?>> calls, int numPredict,
        Action<IReadOnlyList<OcrBlock>>? onLayout)
    {
        var (regions, crops) = await BuiltinOcr.DetectRegionCropsAsync(imageB64, ct, diag, (float)LayoutParams.From(reqCfg).ScoreThresh, LayoutParams.DropInsideOf(reqCfg));
        if (regions.Count == 0) return null;
        onLayout?.Invoke(regions);
        var texts = new string[regions.Count];
        for (int i = 0; i < texts.Length; i++) texts[i] = "";
        string Compose() => string.Join("\n", texts);
        for (int i = 0; i < regions.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            int k = i;
            var ans = await OllamaClient.StreamChatAsync(reqCfg, messages(crops[k]),
                d => { texts[k] = OneLine(d); onDelta?.Invoke(Compose()); },
                onThinking, ct, numPredict, deltaMinIntervalSec, calls);
            texts[k] = OneLine(ans);
            onDelta?.Invoke(Compose());
        }
        if (diag is not null) diag["vlm_layout_regions"] = regions.Count;
        return regions.Select((b, i) => b with { Text = texts[i] }).ToList();
    }

    /// <summary>段落の文を1行にする（改行は空白。1行＝1段落の約束を崩さない）</summary>
    public static string OneLine(string s) =>
        System.Text.RegularExpressions.Regex.Replace(s.Replace("\r", ""), @"\s*\n\s*", " ").Trim();

    /// <summary>まとめて頼む1つの塊（Start 番目から Count 段落）。Translate=false は訳さずそのまま出す</summary>
    public sealed record LayoutBatch(int Start, int Count, bool Translate);

    /// <summary>まとめて頼む塊の文字数の目安（参考: sonoba の README。約240文字。設定の layout_batch_chars）</summary>
    public static int LayoutBatchChars => LayoutParams.Default.BatchChars;

    private static readonly System.Text.RegularExpressions.Regex UrlOnly =
        new(@"^(https?://|www\.)\S+$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    private static readonly System.Text.RegularExpressions.Regex NoSpaceScript =
        new(@"[\p{IsHiragana}\p{IsKatakana}\p{IsCJKUnifiedIdeographs}\p{IsHangulSyllables}]");

    /// <summary>訳す物か。文字（\p{L}）が無い（数字・記号だけ）・URL だけの段落は訳さない</summary>
    public static bool NeedsTranslation(string s)
    {
        string t = s.Trim();
        if (t.Length == 0 || UrlOnly.IsMatch(t)) return false;
        return t.Any(char.IsLetter);
    }

    /// <summary>短いラベルか（まとめると訳が別の場所に入りやすいので1つずつ頼む）。
    /// 空白で区切る言葉は3語以下、日本語・中国語・韓国語は8文字以下</summary>
    public static bool IsShortLabel(string s, LayoutParams? p = null)
    {
        p ??= LayoutParams.Default;   // 語数・文字数は設定の値
        string t = s.Trim();
        if (NoSpaceScript.IsMatch(t)) return t.Length <= p.LabelChars;
        return t.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length <= p.LabelWords;
    }

    /// <summary>段落を上から順に塊へ分ける。訳さない物・短いラベルは1つずつ、ほかは合わせて約240文字まで1つの塊</summary>
    public static List<LayoutBatch> LayoutBatches(IReadOnlyList<string> src, LayoutParams? p = null)
    {
        p ??= LayoutParams.Default;
        var res = new List<LayoutBatch>();
        int i = 0;
        while (i < src.Count)
        {
            if (!NeedsTranslation(src[i])) { res.Add(new LayoutBatch(i, 1, false)); i++; continue; }
            if (IsShortLabel(src[i], p)) { res.Add(new LayoutBatch(i, 1, true)); i++; continue; }
            int start = i, len = 0;
            while (i < src.Count && NeedsTranslation(src[i]) && !IsShortLabel(src[i], p)
                   && (i == start || len + src[i].Length <= p.BatchChars))
            {
                len += src[i].Length;
                i++;
            }
            res.Add(new LayoutBatch(start, i - start, true));
        }
        return res;
    }

    /// <summary>段落（1行ずつ）を塊ごとに訳す。塊は「1行＝1段落」で1回に頼み、返った行の数が合わなければ
    /// その塊だけ1段落ずつ頼み直す。onDelta には「1行＝1段落」の全体を流し、訳の途中は段落ごとに
    /// 原文を上書きする（MergeRetryStream を段落ごとに使う）。訳が空の段落は原文のまま</summary>
    private static async Task<string> TranslateLayoutAsync(JsonObject cfg, List<string> src,
        Action<string>? onDelta, Action<string>? onThinking, CancellationToken ct, double deltaMinIntervalSec,
        Dictionary<string, object?>? diag, List<Dictionary<string, object?>> calls, int numPredict)
    {
        int n = src.Count;
        var done = new string?[n];
        double lenRatio = LengthRatioOf(cfg);
        var batches = LayoutBatches(src, LayoutParams.From(cfg));
        int retries = 0;
        if (diag is not null)
        {
            diag["layout_blocks"] = n;
            diag["layout_batches"] = batches.Count(b => b.Translate);
        }

        string Compose(int bs, int bc, string[]? partial)
        {
            var lines = new string[n];
            for (int i = 0; i < n; i++)
            {
                if (done[i] is { } d) lines[i] = d;
                else if (partial is not null && i >= bs && i < bs + bc && i - bs < partial.Length)
                    lines[i] = TextUtil.MergeRetryStream(src[i], OneLine(partial[i - bs]), lenRatio);
                else lines[i] = src[i];
            }
            return string.Join("\n", lines);
        }

        async Task<string> Ask(string text, int bs, int bc)
        {
            Action<string>? onPart = onDelta is null ? null : partial =>
            {
                var parts = bc == 1 ? new[] { partial } : partial.Replace("\r", "").Split('\n');
                onDelta(Compose(bs, bc, parts));
            };
            return (await OllamaClient.StreamChatAsync(cfg, TextTranslationMessages(cfg, text),
                onPart, onThinking, ct, numPredict, deltaMinIntervalSec, calls)).Trim();
        }

        foreach (var b in batches)
        {
            if (ct.IsCancellationRequested) throw new OllamaCancelledException();
            if (!b.Translate)
            {
                done[b.Start] = src[b.Start];
                continue;
            }
            string res = await Ask(string.Join("\n", src.Skip(b.Start).Take(b.Count)), b.Start, b.Count);
            var outLines = res.Replace("\r", "").Split('\n').Select(x => x.Trim()).Where(x => x.Length > 0).ToArray();
            if (b.Count == 1)
            {
                // 1段落だけの塊は、訳が何行でも1行にまとめて使う（取り違えは起きない）
                string one = OneLine(res);
                done[b.Start] = one.Length > 0 ? one : src[b.Start];
            }
            else if (outLines.Length == b.Count)
            {
                for (int k = 0; k < b.Count; k++) done[b.Start + k] = OneLine(outLines[k]);
            }
            else
            {
                // 行の数が合わない（つながった・増えた）: 取り違えないよう、この塊だけ1段落ずつ頼み直す
                retries++;
                for (int k = 0; k < b.Count; k++)
                {
                    if (ct.IsCancellationRequested) throw new OllamaCancelledException();
                    string one = OneLine(await Ask(src[b.Start + k], b.Start + k, 1));
                    done[b.Start + k] = one.Length > 0 ? one : src[b.Start + k];
                    onDelta?.Invoke(Compose(0, 0, null));
                }
            }
            onDelta?.Invoke(Compose(0, 0, null));
        }
        if (diag is not null) diag["layout_retries"] = retries;
        return string.Join("\n", done.Select((d, i) => d ?? src[i]));
    }

    // ---------------- 書き起こし文の上書きの速さ ----------------

    /// <summary>cfg の写しの中で、覚えた長さの比率を入れるキー（ディスクへは書かない。呼び手が入れる）</summary>
    public const string LengthRatioKey = "_len_ratio";

    /// <summary>覚えた比率を使う時に見る、直近の訳の数</summary>
    public const int LengthRatioRecent = 10;

    /// <summary>cfg に入っている比率。無い・おかしい時は 1（今までの1文字ずつの上書き）</summary>
    public static double LengthRatioOf(JsonObject cfg) =>
        cfg[LengthRatioKey] is JsonValue v && v.TryGetValue(out double d) && d > 0 && !double.IsInfinity(d) ? d : 1.0;

    /// <summary>ログの条目（新→古）から「書き起こし文の長さ ÷ 訳文の長さ」を覚える。
    /// 同じ翻訳モデルで、書き起こし経路が通った直近 recent 件だけを見る（言語を変えたら数回でなじむ）。
    /// 1回だけの外れに引きずられないよう、訳文の長さで重みを付けた中央値を使う
    /// （短い文ほど比率がぶれるので軽く扱う）。見つからなければ 1。</summary>
    public static double LearnedLengthRatio(IEnumerable<JsonObject> entries, string? model,
        int recent = LengthRatioRecent)
    {
        var samples = new List<(double Ratio, int Weight)>();
        foreach (var e in entries)
        {
            if (samples.Count >= recent) break;
            if (LogStore.GetStr(e, "status") != "ok") continue;
            if ((LogStore.GetStr(e, "model") ?? "") != (model ?? "")) continue;
            if (e["diag"] is not JsonObject d) continue;
            string? pipe = LogStore.GetStr(d, "pipeline");
            int src = 0, dst = 0;
            if (pipe == "ocr_split" && d["chunks"] is JsonArray chunks)
            {
                foreach (var c in chunks)
                {
                    if (c is not JsonObject co) continue;
                    if (co["src"] is JsonValue sv && sv.TryGetValue(out string? s)) src += s.Trim().Length;
                    if (co["dst"] is JsonValue dv && dv.TryGetValue(out string? t)) dst += t.Trim().Length;
                }
            }
            else if (pipe == "ocr_layout")
            {
                // 位置の反映（ocr_layout）も原文（diag.ocr_text）と訳文（entry.text）の長さ比から学習する
                src = (LogStore.GetStr(d, "ocr_text") ?? "").Trim().Length;
                dst = (LogStore.GetStr(e, "text") ?? "").Trim().Length;
            }
            else continue;
            if (src == 0 || dst == 0) continue;
            samples.Add(((double)src / dst, dst));
        }
        if (samples.Count == 0) return 1.0;
        samples.Sort((a, b) => a.Ratio.CompareTo(b.Ratio));
        long total = samples.Sum(s => (long)s.Weight);
        long acc = 0;
        foreach (var s in samples)
        {
            acc += s.Weight;
            if (acc * 2 >= total) return s.Ratio;
        }
        return samples[^1].Ratio;
    }
}
