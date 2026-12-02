using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Bunnagetaro5.Services;

/// <summary>ぶん投げに使う設定（今のプリセット・実効の設定・プリセットの一覧）（ConfigStore を分けたもの）</summary>
public sealed partial class ConfigStore
{
    // ---------------------------------------------------------------- ぶん投げに使う設定

    /// <summary>今使っているプリセット（prompts の1件）。無ければ null。</summary>
    public JsonObject? ActivePreset()
    {
        string name = NodeToStr(Root["prompt_active"]);
        if (Root["prompts"] is not JsonArray arr) return null;
        foreach (var n in arr)
            if (n is JsonObject p && NodeToStr(p["name"]) == name)
                return p;
        return null;
    }

    /// <summary>ぶん投げに使う設定。使っているプリセットが「グローバル設定を使う」を
    /// 外していれば、そのプリセットの設定をグローバルの上へ重ねる。
    /// 読むだけの写しで、ディスクへ書く物ではない。</summary>
    public JsonObject EffectiveConfig()
    {
        var p = ActivePreset();
        var outObj = ConfigFor(p, withPrompt: false);   // 使っている物のぶん投げ文は Root["prompt"] のまま
        // 文字起こし（VLM）の設定は、プリセット自身の ocr_vlm_model / ocr_vlm_prompt から組み立てる
        if (TranslatePipeline.ThrowModeOf(outObj) == ThrowModeOcr && !TranslatePipeline.UsesBuiltinOcrForTranscribe(outObj))
        {
            string vlmModel = NodeToStr(outObj["ocr_vlm_model"]).Trim();
            if (vlmModel.Length > 0)
            {
                var vlm = (JsonObject)outObj.DeepClone();
                vlm["model"] = vlmModel;
                string vp = NodeToStr(outObj["ocr_vlm_prompt"]).Trim();
                vlm["prompt"] = vp.Length > 0 ? vp : OcrPresetText;
                ApplyVlmGen(vlm, outObj);   // 修正J122: 前処理の生成の値
                outObj[OcrStageKey] = vlm;
            }
        }
        // 修正J122: 前処理を VLM でして AI処理はしない時は、VLM のモデル・指示・前処理の生成の値をそのまま使う
        // （ぶん投げ・前提チェック・温めは、この写しの "model" を見る）
        if (TranslatePipeline.ThrowModeOf(outObj) == ThrowModeVlmOcr)
        {
            string vm = NodeToStr(outObj["ocr_vlm_model"]).Trim();
            outObj["model"] = vm.Length > 0 ? vm : OcrPresetModel;
            string vp = NodeToStr(outObj["ocr_vlm_prompt"]).Trim();
            outObj["prompt"] = vp.Length > 0 ? vp : OcrPresetText;
            ApplyVlmGen(outObj, (JsonObject)outObj.DeepClone());
        }
        return outObj;
    }

    /// <summary>文字起こしに使うプリセットの名前</summary>
    public const string OcrPresetName = "OCR";
    /// <summary>EffectiveConfig の写しの中で、文字起こし用の設定を入れるキー（ディスクへは書かない）</summary>
    public const string OcrStageKey = "_ocr_stage";

    private JsonObject? PresetNamed(string name)
    {
        if (Root["prompts"] is not JsonArray arr) return null;
        foreach (var n in arr)
            if (n is JsonObject p && NodeToStr(p["name"]) == name)
                return p;
        return null;
    }

    /// <summary>いま有効なプリセット（use_global=false のときは専用設定、それ以外はグローバル）から 1 キー読む</summary>
    public JsonNode? EffectiveNode(string key)
    {
        string active = NodeToStr(Root["prompt_active"]);
        var p = PresetNamed(active);
        if (p is not null && key == "model") return JsonValue.Create(PresetModel(p));
        if (p is not null && p["use_global"] is JsonValue ug && ug.GetValueKind() == JsonValueKind.False &&
            p["settings"] is JsonObject st && st.TryGetPropertyValue(key, out var pv) && pv is not null)
            return pv;
        return Root.TryGetPropertyValue(key, out var rv) ? rv : null;
    }

    /// <summary>いま有効なプリセットを反映した表示場所（"inside" / "outside"）</summary>
    public string EffectiveResultPlace() =>
        NodeToStr(EffectiveNode("result_place")) == "outside" ? "outside" : "inside";

    /// <summary>いま有効なプリセットを反映した真偽値</summary>
    public bool EffectiveBool(string key, bool def = true) =>
        EffectiveNode(key) is JsonValue jv && jv.GetValueKind() is JsonValueKind.True or JsonValueKind.False
            ? jv.GetValueKind() == JsonValueKind.True
            : def;

    /// <summary>プリセット1件をぶん投げに使う設定にする（グローバルの写し＋専用の設定＋そのぶん投げ文）。</summary>
    private JsonObject ConfigFor(JsonObject? p, bool withPrompt)
    {
        var outObj = (JsonObject)Root.DeepClone();
        if (p is null) return outObj;
        if (p["use_global"] is JsonValue ug && ug.GetValueKind() == JsonValueKind.False &&
            p["settings"] is JsonObject st)
        {
            foreach (var kv in st)
                if (PresetKeys.Contains(kv.Key))
                    outObj[kv.Key] = kv.Value?.DeepClone();
        }
        // モデルは「グローバル設定を使う」に関係なく、いつもそのプリセットの物
        outObj["model"] = PresetModel(p);
        if (withPrompt) outObj["prompt"] = p["text"]?.DeepClone();
        return outObj;
    }

    /// <summary>prompts を C#のオブジェクトとして眺める（設定窓・履歴用）。</summary>
    public List<Models.Preset> Presets()
    {
        var list = new List<Models.Preset>();
        if (Root["prompts"] is not JsonArray arr) return list;
        foreach (var n in arr)
        {
            if (n is not JsonObject p) continue;
            var pre = new Models.Preset
            {
                Name = NodeToStr(p["name"]),
                Text = NodeToStr(p["text"]),
                UseGlobal = !(p["use_global"] is JsonValue ug && ug.GetValueKind() == JsonValueKind.False),
                Model = PresetModel(p),
            };
            if (p["settings"] is JsonObject st)
                foreach (var kv in st) pre.Settings[kv.Key] = kv.Value?.DeepClone();
            list.Add(pre);
        }
        return list;
    }
}
