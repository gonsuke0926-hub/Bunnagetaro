using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Bunnagetaro5.Services;

/// <summary>既定値（既定の設定・既定のプリセット・プリセット名や既定の文）（ConfigStore を分けたもの）</summary>
public sealed partial class ConfigStore
{
    /// <summary>修正J122: 前処理（VLM）の生成の値のキーと、AI処理の同じ意味のキー</summary>
    public static readonly (string Vlm, string Ai)[] VlmGenKeys =
    {
        ("ocr_vlm_num_ctx", "ollama_num_ctx"), ("ocr_vlm_num_predict", "ollama_num_predict"),
        ("ocr_vlm_temperature", "ollama_temperature"), ("ocr_vlm_keep_alive_min", "ollama_keep_alive_min"),
    };

    /// <summary>修正J122: VLM で読む時の設定にする（前処理の生成の値を ollama_* へ写す）</summary>
    public static void ApplyVlmGen(JsonObject target, JsonObject src)
    {
        foreach (var (v, a) in VlmGenKeys)
            if (src.TryGetPropertyValue(v, out var n) && n is not null) target[a] = n.DeepClone();
    }
    /// <summary>文字起こしの方法（内蔵OCR / VLM）</summary>
    public const string OcrEngineBuiltin = "builtin";
    public const string OcrEngineVlm = "vlm";
    /// <summary>内蔵OCRモデルの既定（small）</summary>
    public const string DefaultBuiltinOcrSize = BuiltinOcr.SizeSmall;

    /// <summary>プリセットが「グローバル設定を使う」を外した時に専用で持つキー。
    /// グローバルにも同じキーがある物だけ。
    /// モデルは入れない: モデルはいつもプリセットごとに持つ（プリセットの "model"）</summary>
    public static readonly string[] PresetKeys =
    {
        "throw_mode", "ocr_split_mode", "ocr_engine", "builtin_ocr_size", "builtin_ocr_layout",
        "ocr_vlm_model", "ocr_vlm_prompt", "clip_answer",
        "ocr_vlm_num_ctx", "ocr_vlm_num_predict", "ocr_vlm_temperature", "ocr_vlm_keep_alive_min",   // 修正J122
        "ollama_num_ctx", "ollama_num_predict", "ollama_temperature",
        "ollama_keep_alive_min", "ollama_think",
        "result_place", "convert_otsl_table", "convert_html_table",
        "convert_latex_math", "convert_markdown", "show_follow_row", "allow_edit_answer",
    };

    /// <summary>v4.5の既定プリセット設定（表・数式・文字の形は画像そのまま＋コピー）。</summary>
    private static JsonObject ImagePresetSettings() => new()
    {
        ["throw_mode"] = ThrowModeImage,
        ["ocr_split_mode"] = false,
        ["clip_answer"] = true,
    };

    public const string DefaultPrompt =
        "[system]\n[plamo-translate]\ntarget_lang=ja";

    /// <summary>言語が English の時の既定の「翻訳」の指示（PLaMo の target_lang を en にする。修正J151）</summary>
    public const string DefaultPromptEn =
        "[system]\n[plamo-translate]\ntarget_lang=en";

    /// <summary>今の言語の既定の「翻訳」の指示。初めて起動した時の既定と「指示を既定に戻す」だけが使う
    /// （今あるプリセットは書き換えない。引っ越しの比較には日本語の DefaultPrompt を使う）</summary>
    public static string DefaultPromptNow => Lang.IsEn ? DefaultPromptEn : DefaultPrompt;

    /// <summary>既定のプリセット4つの「印」（日本語の名前）。presets_offered に残す値で、言語によらず同じ</summary>
    private static readonly string[] CanonPresetNames = { "翻訳", "OCR", "数式", "表" };
    private static readonly string[] EnPresetNames = { "Translate", "OCR", "Formula", "Table" };

    /// <summary>既定のプリセット（0=翻訳 1=OCR 2=数式 3=表）の、その言語での名前</summary>
    public static string PresetNameFor(int index, bool en) => en ? EnPresetNames[index] : CanonPresetNames[index];

    /// <summary>名前（日本語でも English でも）が既定のプリセットのどれか。無ければ -1</summary>
    public static int DefaultPresetIndexOf(string name)
    {
        for (int i = 0; i < CanonPresetNames.Length; i++)
            if (name == CanonPresetNames[i] || name == EnPresetNames[i]) return i;
        return -1;
    }

    /// <summary>その名前（日本語でも English でも）に当たる既定のプリセットの新しい写し（今の言語の名前・指示）。無ければ null</summary>
    public static JsonObject? DefaultPresetFor(string name)
    {
        int i = DefaultPresetIndexOf(name);
        return i < 0 ? null : (JsonObject)DefaultPresets()[i]!.DeepClone();
    }

    /// <summary>画像を読むモデル向けの多言語→日本語の翻訳文（v3.3〜v5.0 の既定）。
    /// 「翻訳」の既定は PLaMo（専用のモデルと文字起こし付き）になったが、古い config の
    /// グローバル設定のモデル（画像を読むモデル）へ送る文はこちら。PLaMo 用の3行を
    /// 画像のモデルへ送ると訳さないため、引っ越しではこちらを使う</summary>
    public const string DefaultImagePrompt =
        "Translate every readable line of text in the image into natural Japanese, " +
        "whatever language it is written in. Do not copy the original text into the " +
        "answer. Preserve proper names and short UI labels only when they should " +
        "remain unchanged. If the visible text is already Japanese, reproduce it " +
        "unchanged. Translate only text that is visibly present in " +
        "this image. Do not infer missing content, reconstruct an article, or add facts. Output " +
        "only the Japanese translation of the visible text; do not explain or summarize.";

    /// <summary>v3.3で既定文を「あらゆる言語→日本語」へ広げた。旧既定文がそのまま
    /// 入っている人だけを差し替えるための比較用。</summary>
    public const string OldPromptEn =
        "Translate every readable English sentence in the image from English into natural Japanese. " +
        "Do not copy English sentences into the answer. Preserve proper names and short UI labels " +
        "only when they should remain unchanged. Translate only text that is visibly present in " +
        "this image. Do not infer missing content, reconstruct an article, or add facts. Output " +
        "only the Japanese translation of the visible text; do not explain or summarize.";

    /// <summary>LaTeX プリセットの既定文（$$ ... $$ で囲ませて数式として表示する）</summary>
    public const string DefaultLatexPrompt =
        "Convert the mathematical expressions in the image into LaTeX. Reproduce them " +
        "exactly as shown; do not solve, simplify, or explain them. Write each equation " +
        "on its own line wrapped in $$ ... $$. Use LaTeX commands such as \\nabla, \\cdot, " +
        "\\times, \\partial, \\frac, \\rho, \\mathbf. Never use Unicode math symbols like " +
        "∇ · × ∂ ρ. Output nothing else.";

    /// <summary>LaTeX プリセットの旧既定文（引っ越し比較用）</summary>
    public const string OldLatexPrompt =
        "Convert the mathematical expressions in the image into LaTeX. Reproduce them " +
        "exactly as shown; do not solve, simplify, or explain them. Put each separate " +
        "equation on its own line. Output only the LaTeX code, without $ or \\[ \\] " +
        "delimiters and without code fences.";

    // ---------------------------------------------------------------- 既定値

    /// <summary>config.json の既定値。</summary>
    public static JsonObject DefaultConfig()
    {
        var cfg = new JsonObject
        {
            ["base_url"] = DefaultBaseUrl,
            ["base_url_list"] = new JsonArray { DefaultBaseUrl },
            ["model"] = DefaultModel,
            ["model_list"] = new JsonArray(),
            ["mode"] = "manual",
            ["main_topmost"] = false,
            ["capture_width"] = 640,
            ["capture_height"] = 400,
            ["capture_x"] = null,
            ["capture_y"] = null,
            ["main_geometry"] = "",
            ["main_zoomed"] = false,
            ["strip_width"] = 520,
            ["strip_height"] = 140,
            ["chrome_offset_x"] = null,
            ["chrome_offset_y"] = null,
            ["chrome_linked"] = true,
            ["chrome_passthru"] = false,
            ["strip_offset_x"] = 0,
            ["prompt"] = DefaultPromptNow,
            ["prompt_active"] = PresetNameFor(0, Lang.IsEn),
            ["prompts"] = DefaultPresets(),
            ["save_shots"] = false,
            ["shots_dir"] = "",
            ["overlay_bg"] = "#202020",
            ["overlay_fg"] = "#f5f5f5",
            ["overlay_alpha"] = PanelStyle.DefaultAlpha,
            // 外窓（枠の外に出す解答欄）の色と不透明度。枠の中とは別
            ["strip_bg"] = PanelStyle.DefaultBg,
            ["strip_fg"] = PanelStyle.DefaultFg,
            ["strip_alpha"] = PanelStyle.DefaultStripAlpha,
            ["overlay_font_family"] = "",
            ["overlay_font_size"] = 12,
            ["result_place"] = "inside",
            ["convert_otsl_table"] = true,
            ["convert_html_table"] = true,
            ["convert_latex_math"] = true,
            ["convert_markdown"] = true,
            ["show_follow_row"] = false,
            ["allow_edit_answer"] = true,
            ["latex_copy"] = "plain",
            ["answer_para_spacing"] = PanelStyle.DefaultParaSpacing,
            ["answer_line_spacing"] = PanelStyle.DefaultLineSpacing,
            ["capture_border_color"] = "#0067C0",
            ["capture_border_alpha"] = 0.7,
            ["capture_border_px"] = 4,
            ["throw_mode"] = ThrowModeOcr,
            ["ocr_split_mode"] = true,
            ["ocr_engine"] = OcrEngineBuiltin,
            ["builtin_ocr_size"] = DefaultBuiltinOcrSize,
            ["builtin_ocr_layout"] = false,   // 内蔵 OCR の時、読み取った位置に並べる
            // 位置の反映の細かい値（全体で1つ。設定ページの「位置の反映（内蔵OCR）」）
            ["layout_text_bg"] = true,   // 区画の所だけに背景（マスク）
            ["layout_drop_inside"] = true,   // 大きい区画の中にほぼ入っている小さい区画を捨てる
            ["layout_score_thresh"] = LayoutParams.Default.ScoreThresh,   // 区画判定のしきい値
            ["layout_batch_chars"] = LayoutParams.Default.BatchChars,
            ["layout_label_words"] = LayoutParams.Default.LabelWords,
            ["layout_label_chars"] = LayoutParams.Default.LabelChars,
            ["ocr_vlm_model"] = OcrPresetModel,
            ["ocr_vlm_prompt"] = OcrPresetText,
            ["clip_answer"] = false,
            ["trig_poll_interval"] = TrigParams.DefaultInterval,
            ["trig_change_ratio"] = 0.01,
            ["trig_stable_ratio"] = 0.005,
            ["trig_stable_samples"] = 2,
            ["trig_cooldown"] = TrigParams.DefaultCooldown,
            ["quick_enabled"] = false,
            ["quick_button"] = "wheel",
            ["quick_key"] = "",
            ["quick_min_w"] = 30,
            ["quick_min_h"] = 30,
            ["quick_chatter_ms"] = 30,
            ["hotkey"] = "",
            ["snip_hotkey"] = "",
            ["esc_close_capture"] = true,
            ["presets_v5"] = true,
            ["presets_offered"] = new JsonArray("翻訳", "OCR", "数式", "表"),
            // Ollama 関連の既定値
            ["ollama_num_ctx"] = 8192,
            ["ollama_num_predict"] = 4096,
            ["ollama_temperature"] = 0.0,
            ["ollama_keep_alive_min"] = 30,
            // 前処理（VLM で読む）の生成の値。AI処理（ollama_*）とは別
            ["ocr_vlm_num_ctx"] = 8192,
            ["ocr_vlm_num_predict"] = 4096,
            ["ocr_vlm_temperature"] = 0.0,
            ["ocr_vlm_keep_alive_min"] = 30,
            ["ollama_think"] = "auto",
            ["allow_capture_overlay"] = false,
            ["close_to_tray"] = false,
            ["start_with_windows"] = false,
            ["tray_hint_shown"] = false,
            ["ui_language"] = Lang.Auto,   // 画面・ログの言語（auto = Windows の言語）。再起動で効く
        };
        return cfg;
    }

    /// <summary>既定の「翻訳」プリセット（PLaMo・文字起こし付き）の新しい写し。一覧が空の時の穴埋め用</summary>
    public static JsonObject DefaultTranslatePreset() => (JsonObject)DefaultPresets()[0]!.DeepClone();

    /// <summary>DEFAULT_PRESETS（翻訳・OCR・数式・表）。毎回新しい写しを返す。</summary>
    public static JsonArray DefaultPresets() => new()
    {
        new JsonObject
        {
            ["name"] = PresetNameFor(0, Lang.IsEn),
            ["use_global"] = false,
            ["model"] = TranslatePresetModel,
            ["settings"] = new JsonObject
            {
                ["throw_mode"] = ThrowModeOcr,
                ["ocr_split_mode"] = true,
                ["ocr_engine"] = OcrEngineBuiltin,
                ["builtin_ocr_size"] = DefaultBuiltinOcrSize,
                ["builtin_ocr_layout"] = true,   // 既定の「翻訳」は位置の反映 ON
                ["ocr_vlm_model"] = OcrPresetModel,
                ["ocr_vlm_prompt"] = OcrPresetText,
                ["clip_answer"] = false,
            },
            ["text"] = DefaultPromptNow,
        },
        new JsonObject
        {
            ["name"] = PresetNameFor(1, Lang.IsEn), ["use_global"] = false, ["model"] = OcrPresetDefaultModel,
            ["settings"] = new JsonObject
            {
                ["throw_mode"] = ThrowModeBuiltinOcr,
                ["ocr_split_mode"] = false,
                ["builtin_ocr_size"] = DefaultBuiltinOcrSize,
                ["builtin_ocr_layout"] = true,   // 既定の「OCR」は位置の反映 ON
                ["clip_answer"] = false,
                ["convert_markdown"] = false,   // 読んだ文字の * # | をそのまま出す
            },
            ["text"] = OcrPresetText,
        },
        new JsonObject
        {
            ["name"] = PresetNameFor(2, Lang.IsEn), ["use_global"] = false, ["model"] = FormulaPresetModel, ["settings"] = ImagePresetSettings(),
            ["text"] = FormulaPresetText,
        },
        new JsonObject
        {
            ["name"] = PresetNameFor(3, Lang.IsEn), ["use_global"] = false, ["model"] = TablePresetModel, ["settings"] = ImagePresetSettings(),
            ["text"] = TablePresetText,
        },
    };
}
