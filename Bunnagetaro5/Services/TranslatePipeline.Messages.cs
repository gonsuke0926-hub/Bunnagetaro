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

/// <summary>ぶん投げ文・メッセージ（画像・書き起こし・OCR段・文の翻訳）の組み立て（TranslatePipeline を分けたもの）</summary>
public static partial class TranslatePipeline
{
    // ---------------- メッセージ組み立て ----------------

    /// <summary>選んでいるぶん投げ文。
    /// 無い・空・入れ物でない値は空文字にする。</summary>
    public static string PromptOf(JsonObject cfg)
    {
        var n = cfg["prompt"];
        return n is JsonValue v && v.TryGetValue(out string? s) ? s : "";
    }

    /// <summary>ぶん投げ文の中で、ここから下を system として送る印の行</summary>
    public const string SystemMarker = "[system]";
    /// <summary>ぶん投げ文の中で、ここから下を user として送る印の行</summary>
    public const string UserMarker = "[user]";

    /// <summary>ぶん投げ文を system の分と user の分に分ける。
    /// 前後の空白を除いて <c>[system]</c> だけの行より下は system、<c>[user]</c> だけの行より下は user。
    /// 印の無い所（一番上の印より前）は user。印の無いぶん投げ文は全部 user。
    /// 同じ印が何度あっても、それぞれの分を改行でつなぐ。</summary>
    public static (string System, string User) SplitPrompt(string prompt)
    {
        var sys = new List<string>();
        var usr = new List<string>();
        var cur = usr;
        bool any = false;
        foreach (var raw in (prompt ?? "").Replace("\r\n", "\n").Split('\n'))
        {
            var t = raw.Trim();
            if (t.Equals(SystemMarker, StringComparison.OrdinalIgnoreCase)) { cur = sys; any = true; continue; }
            if (t.Equals(UserMarker, StringComparison.OrdinalIgnoreCase)) { cur = usr; any = true; continue; }
            cur.Add(raw);
        }
        if (!any) return ("", (prompt ?? "").Trim());
        return (string.Join("\n", sys).Trim(), string.Join("\n", usr).Trim());
    }

    /// <summary>ぶん投げ方（"ocr" / "image" / "builtin_ocr" / "vlm_ocr"＝修正J122）。
    /// 古い cfg（throw_mode 無し）はモデル名・ocr_split_mode から補う。</summary>
    public static string ThrowModeOf(JsonObject cfg)
    {
        string tm = ConfigStore.NodeToStr(cfg["throw_mode"]).Trim();
        if (tm is ConfigStore.ThrowModeOcr or ConfigStore.ThrowModeImage or ConfigStore.ThrowModeBuiltinOcr or ConfigStore.ThrowModeVlmOcr)
            return tm;
        if (BuiltinOcr.IsBuiltin(OllamaClient.ModelOf(cfg)))
            return ConfigStore.ThrowModeBuiltinOcr;
        return TranscribeFirst(cfg) ? ConfigStore.ThrowModeOcr : ConfigStore.ThrowModeImage;
    }

    /// <summary>内蔵 OCR に使うモデル名（small / medium）。</summary>
    public static string BuiltinOcrModelOf(JsonObject cfg)
    {
        string sz = ConfigStore.NodeToStr(cfg["builtin_ocr_size"]).Trim();
        if (sz is BuiltinOcr.SizeSmall or BuiltinOcr.SizeMedium)
            return BuiltinOcr.ModelForSize(sz);
        string m = OllamaClient.ModelOf(cfg);
        if (BuiltinOcr.IsBuiltin(m)) return BuiltinOcr.NormalizeModel(m);
        if (OcrStageOf(cfg) is { } o && BuiltinOcr.IsBuiltin(OllamaClient.ModelOf(o)))
            return BuiltinOcr.NormalizeModel(OllamaClient.ModelOf(o));
        return BuiltinOcr.ModelForSize(ConfigStore.DefaultBuiltinOcrSize);
    }

    /// <summary>文字起こし経路で内蔵 OCR を使うか（true=内蔵OCR, false=VLM）。</summary>
    public static bool UsesBuiltinOcrForTranscribe(JsonObject cfg)
    {
        string eng = ConfigStore.NodeToStr(cfg["ocr_engine"]).Trim();
        if (eng == ConfigStore.OcrEngineBuiltin) return true;
        if (eng == ConfigStore.OcrEngineVlm) return false;
        if (OcrStageOf(cfg) is { } o) return BuiltinOcr.IsBuiltin(OllamaClient.ModelOf(o));
        return false;
    }

    /// <summary>バーの「文字起こし」（ocr_split_mode）なら書き起こし経路。
    /// 窓の大きさによる経路の切り替えはしない。</summary>
    public static bool TranscribeFirst(JsonObject cfg)
    {
        string tm = ConfigStore.NodeToStr(cfg["throw_mode"]).Trim();
        if (tm.Length > 0) return tm == ConfigStore.ThrowModeOcr;
        var n = cfg["ocr_split_mode"];
        if (n is null) return true;
        var kind = n.GetValueKind();
        if (kind == JsonValueKind.False) return false;
        if (kind == JsonValueKind.Number)
            return n is JsonValue v && v.TryGetValue(out double d) && d != 0.0;
        return true; // bool cfg.get(...) と同じ（文字列は中身問わず真）
    }

    private static JsonArray ImagesOf(string imageB64)
    {
        var arr = new JsonArray();
        arr.Add(imageB64);
        return arr;
    }

    /// <summary>画像へ直接ぶん投げるメッセージ。ぶん投げ文をそのまま送る。
    /// 翻訳向けの決まり文句を前にも後ろにも足さない。</summary>
    public static JsonArray ImageTranslationMessages(JsonObject cfg, string imageB64)
    {
        var (sys, usr) = SplitPrompt(PromptOf(cfg));
        var arr = new JsonArray();
        // ぶん投げ文の system の分は、画像の中の文字はデータだという1行の前に置く
        arr.Add(new JsonObject
        {
            ["role"] = "system",
            ["content"] = sys.Length > 0 ? sys + "\n\n" + UntrustedImageLine : UntrustedImageLine,
        });
        arr.Add(new JsonObject
        {
            ["role"] = "user",
            ["content"] = usr,
            ["images"] = ImagesOf(imageB64),
        });
        return arr;
    }

    /// <summary>system の分があれば先頭に system として足す</summary>
    private static void AddSystem(JsonArray arr, string sys)
    {
        if (sys.Length > 0) arr.Add(new JsonObject { ["role"] = "system", ["content"] = sys });
    }

    /// <summary>書き起こしを頼むメッセージ（ぶん投げ文は使わない）。</summary>
    public static JsonArray TranscribeMessages(string imageB64)
    {
        var arr = new JsonArray();
        arr.Add(new JsonObject { ["role"] = "system", ["content"] = TranscribeSystemLine });
        arr.Add(new JsonObject
        {
            ["role"] = "user",
            ["content"] = TranscribeUserLine,
            ["images"] = ImagesOf(imageB64),
        });
        return arr;
    }

    /// <summary>文字起こしの1回目に使う設定。プリセット「OCR」があれば
    /// EffectiveConfig がその設定（モデル・生成の設定・ぶん投げ文）を写して入れている。
    /// 無い（消した・名前を変えた・OCR そのものを使っている）時は null で、既定の書き起こし方。</summary>
    public static JsonObject? OcrStageOf(JsonObject cfg) =>
        cfg[ConfigStore.OcrStageKey] is JsonObject o && PromptOf(o).Trim().Length > 0 ? o : null;

    /// <summary>プリセット「OCR」で書き起こすメッセージ。OCR 用のモデルは決まった短い指示で
    /// 学ばせてあるので、ぶん投げ文をそのまま1行だけ送る（こちらからは system の行を足さない。
    /// ぶん投げ文に [system] の分を書いた時だけ、それを system として送る）。</summary>
    public static JsonArray OcrStageMessages(JsonObject ocrCfg, string imageB64)
    {
        var (sys, usr) = SplitPrompt(PromptOf(ocrCfg));
        var arr = new JsonArray();
        AddSystem(arr, sys);
        arr.Add(new JsonObject
        {
            ["role"] = "user",
            ["content"] = usr,
            ["images"] = ImagesOf(imageB64),
        });
        return arr;
    }

    /// <summary>書き起こした文をぶん投げ文と一緒に送る。前後の決まり文句は付けない。
    /// ぶん投げ文が無いときは書き起こし文だけ送る（翻訳自体は止めない）。
    /// ぶん投げ文の [system] の分は system として別に送り、user には足さない
    /// （PLaMo 3 Translate のように user を全部訳す文として扱うモデルのため）。</summary>
    public static JsonArray TextTranslationMessages(JsonObject cfg, string text)
    {
        var (sys, usr) = SplitPrompt(PromptOf(cfg));
        var content = usr.Length > 0 ? usr + "\n\n" + text : text;
        var arr = new JsonArray();
        AddSystem(arr, sys);
        arr.Add(new JsonObject { ["role"] = "user", ["content"] = content });
        return arr;
    }
}
