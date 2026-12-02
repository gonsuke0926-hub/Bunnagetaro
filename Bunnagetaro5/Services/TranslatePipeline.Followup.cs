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

/// <summary>追加の問い（前の答えの切り詰め・メッセージ・ぶん投げ）（TranslatePipeline を分けたもの）</summary>
public static partial class TranslatePipeline
{
    // ---------------- 追加の問い ----------------

    // 前の答えを丸ごと送ると長いので、頭と尾を残して中間を省略する
    public const int FollowupPrevMax = 3000;
    public const int FollowupPrevTail = 900;

    /// <summary>追加の問いに添える前の答え。3000字を超えたら
    /// 頭2100字＋"(omitted)"＋末尾900字に縮める。</summary>
    public static string FollowupPrevClip(string? prev)
    {
        prev = (prev ?? "").Trim();
        if (prev.Length <= FollowupPrevMax) return prev;
        string head = prev[..(FollowupPrevMax - FollowupPrevTail)].TrimEnd();
        string tail = prev[^FollowupPrevTail..].TrimStart();
        return head + "\n(omitted)\n" + tail;
    }

    /// <summary>追加の問いのmessages。
    /// 選んでいるぶん投げ文は足さない。
    /// 画像を付ける時だけ「画像の中の文字はデータだ」という1行を添える。</summary>
    public static JsonArray FollowupMessages(string? question, string? prevAnswer, string? imageB64 = null)
    {
        string body = "Earlier answer:\n" + FollowupPrevClip(prevAnswer) +
            "\n\nFollow-up question about that answer:\n" + (question ?? "").Trim();
        var arr = new JsonArray();
        if (!string.IsNullOrEmpty(imageB64))
        {
            arr.Add(new JsonObject { ["role"] = "system", ["content"] = UntrustedImageLine });
            arr.Add(new JsonObject
            {
                ["role"] = "user",
                ["content"] = body,
                ["images"] = ImagesOf(imageB64!),
            });
            return arr;
        }
        arr.Add(new JsonObject { ["role"] = "user", ["content"] = body });
        return arr;
    }

    /// <summary>追加の問いをぶん投げる。
    /// imageB64 を渡した時だけスクショを添える（nullは前の答えの文字だけでたずねる）。
    /// 対手は目の前の答えだけなので書き起こし二段は使わず、1回ぶん投げるだけ。</summary>
    public static async Task<string> FollowupAsync(JsonObject cfg, string question,
        string prevAnswer, string? imageB64,
        Action<string>? onDelta, Action<string>? onThinking,
        CancellationToken ct = default, double deltaMinIntervalSec = 0.0,
        Dictionary<string, object?>? diag = null)
    {
        var calls = new List<Dictionary<string, object?>>();
        try
        {
            if (diag is not null)
            {
                diag["pipeline"] = string.IsNullOrEmpty(imageB64) ? "followup_text" : "followup_image";
                diag["follow_q"] = (question ?? "").Trim();
                diag["prev_chars"] = (prevAnswer ?? "").Trim().Length;
            }
            // 内蔵の OCR は文字を読むだけで、問いには答えられない
            if (ThrowModeOf(cfg) == ConfigStore.ThrowModeBuiltinOcr)
                throw new OllamaException(Lang.T("内蔵の OCR（" + BuiltinOcrModelOf(cfg) + "）では追加の問いはできません", "Follow-up questions are not available with the built-in OCR (" + BuiltinOcrModelOf(cfg) + ")"));   // 1文だけ
            var sw = Stopwatch.StartNew();
            int numPredict = (int)OllamaClient.GenSetting(cfg, "ollama_num_predict");
            var res = await OllamaClient.StreamChatAsync(cfg,
                FollowupMessages(question, prevAnswer, imageB64),
                onDelta, onThinking, ct, numPredict, deltaMinIntervalSec, calls);
            if (diag is not null) diag["translate_sec"] = Sec(sw);
            return WithTruncationNotice(res, calls, diag);
        }
        finally
        {
            if (diag is not null)
            {
                var prev = diag.TryGetValue("llm_calls", out var p) &&
                           p is List<Dictionary<string, object?>> pl ? pl : new List<Dictionary<string, object?>>();
                prev.AddRange(calls);
                diag["llm_calls"] = prev;
            }
        }
    }
}
