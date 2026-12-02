using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Bunnagetaro5.Services;

/// <summary>
/// config.json の読み書きと、古い既定値の引っ越し。
///
/// 未知のキーも消さずに残すため、ファイル全体を JsonObject として
/// 保持する（trig_* のマージ再読込も不要になる）。
/// prompts（ぶん投げ文の一覧）と prompt_active（選んでいる名前）と prompt は
/// 常に結び直す（ぶん投げる側は prompt だけ読めばよい）。
/// </summary>
public sealed partial class ConfigStore
{
    public Paths Paths { get; }

    /// <summary>config.json の全体（未知のキーも含む）。直接触るのはここ。</summary>
    public JsonObject Root { get; private set; }

    /// <summary>Loadが実施した「既定値の引っ越し」の お知らせ（設定窓に一度出す）。</summary>
    public List<string> Migrations { get; } = new();

    /// <summary>起動時にconfig.jsonを読むことができたか（初回で無ければ true）。</summary>
    public bool HadSaved { get; private set; }

    /// <summary>config.json が壊れていて既定で起動した時の状態欄向け案内（正常なら null）。</summary>
    public string? LoadWarning { get; private set; }

    public const string DefaultBaseUrl = "http://localhost:11434";
    /// <summary>グローバル設定の既定モデル。空（既定のモデルはプリセットごとに持たせるため、グローバルは空）</summary>
    public const string DefaultModel = "";
    public const string DefaultPromptName = "翻訳";

    /// <summary>既定プリセットのモデル（翻訳・OCR・数式・表）</summary>
    public const string TranslatePresetModel = "hf.co/pfnet/plamo-3-translate-0.8b-GGUF:Q4_K_M";
    /// <summary>前の既定の OCR のモデル。旧名のプリセットの書き換え（presets_v5）や VLM 文字起こしの既定に使う</summary>
    public const string OcrPresetModel = "glm-ocr:latest";
    /// <summary>新しく作る設定の「OCR」プリセットのモデル（内蔵OCRはぶん投げ方へ移したため空）</summary>
    public const string OcrPresetDefaultModel = "";
    public const string FormulaPresetModel = "glm-ocr";
    public const string TablePresetModel = "hf.co/PaddlePaddle/PaddleOCR-VL-1.6-GGUF";
    public const string OcrPresetText = "Text Recognition:";
    public const string FormulaPresetText = "Formula Recognition:";
    public const string TablePresetText = "Table Recognition:";

    /// <summary>ぶん投げ方（文字起こし / 画像そのまま / 内蔵OCRのみ）</summary>
    public const string ThrowModeOcr = "ocr";
    public const string ThrowModeImage = "image";
    public const string ThrowModeBuiltinOcr = "builtin_ocr";
    /// <summary>修正J122: 前処理を VLM でして、AI処理はしない（VLM で読んだ文をそのまま出す）</summary>
    public const string ThrowModeVlmOcr = "vlm_ocr";

    private static readonly Regex SchemeRe = new("^[A-Za-z][A-Za-z0-9+.\\-]*://", RegexOptions.Compiled);
    private static readonly object SaveGate = new();

    /// <summary>型のある設定の窓口（変更通知つき）。使う側はこれを読み書きする</summary>
    public AppSettings Settings { get; }

    public ConfigStore(Paths paths)
    {
        Paths = paths;
        Root = DefaultConfig();
        Settings = new AppSettings(this);
    }

    // ---------------------------------------------------------------- 保存

    /// <summary>原子保存: config.&lt;pid&gt;.tmp へ全量書いて Flush(true) → 入れ替え。
    /// 入れ替え前は config.json.bak に残す。</summary>
    public void Save()
    {
        lock (SaveGate)
        {
            try
            {
                Directory.CreateDirectory(Paths.Root);
                string tmp = Paths.ConfigJson + "." + Environment.ProcessId + ".tmp";
                using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                using (var w = new Utf8JsonWriter(fs, new JsonWriterOptions
                {
                    Indented = true,
                    Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
                }))
                {
                    Root.WriteTo(w);
                    w.Flush();
                    fs.Flush(true); // fsync相当
                }
                if (File.Exists(Paths.ConfigJson))
                    File.Replace(tmp, Paths.ConfigJson, Paths.ConfigBak);
                else
                    File.Move(tmp, Paths.ConfigJson);
            }
            catch (Exception e)
            {
                AppLog.Error("config save failed", e);
            }
        }
    }

}
