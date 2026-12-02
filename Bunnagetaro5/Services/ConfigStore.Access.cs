using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Bunnagetaro5.Services;

/// <summary>型付きの読み書き（GetStr・SetInt など）と URL の補助（ConfigStore を分けたもの）</summary>
public sealed partial class ConfigStore
{
    // ---------------------------------------------------------------- 型付きアクセサ

    public JsonNode? GetRaw(string key) => Root.TryGetPropertyValue(key, out var v) ? v : null;
    private static JsonNode? GetRaw(JsonObject o, string key) => o.TryGetPropertyValue(key, out var v) ? v : null;

    public string GetStr(string key, string def = "")
    {
        if (!Root.TryGetPropertyValue(key, out var v) || v is null) return def;
        string s = NodeToStr(v);
        return s;
    }

    public bool GetBool(string key, bool def)
    {
        if (GetRaw(key) is JsonValue v && v.TryGetValue(out bool b)) return b;
        return def;
    }

    public int GetInt(string key, int def)
    {
        if (TryNum(Root, key, out double d)) return (int)Math.Round(d, MidpointRounding.AwayFromZero);
        return def;
    }

    public double GetDouble(string key, double def)
    {
        if (TryNum(Root, key, out double d)) return d;
        return def;
    }

    /// <summary>capture_x 等の「数かnull」。キー無し・nullなら null。</summary>
    public int? GetIntOrNull(string key)
    {
        var v = GetRaw(key);
        if (v is null) return null;
        if (TryNum(Root, key, out double d)) return (int)Math.Round(d, MidpointRounding.AwayFromZero);
        return null;
    }

    public void Set(string key, JsonNode? value) => Root[key] = value?.DeepClone();
    public void SetStr(string key, string value) => Root[key] = value;
    public void SetBool(string key, bool value) => Root[key] = value;
    public void SetInt(string key, int value) => Root[key] = value;
    public void SetDouble(string key, double value) => Root[key] = value;
    public void SetNull(string key) => Root[key] = null;

    private static bool TryNum(JsonObject o, string key, out double value)
    {
        value = 0;
        var v = GetRaw(o, key);
        // 解析直後のJsonValueと、C#から作ったJsonValueで内部表現が違うため、
        // 種類だけ見て文字列経由で数値にする（"120"・120・120.5・数字文字列を拾う）
        if (v is not JsonValue jv) return false;
        var kind = jv.GetValueKind();
        if (kind != JsonValueKind.Number && kind != JsonValueKind.String) return false;
        return double.TryParse(jv.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }

    /// <summary>JsonNode → 文字列（Pythonの str() 相当）。nullは空文字。</summary>
    public static string NodeToStr(JsonNode? v)
    {
        if (v is null) return "";
        if (v is JsonValue jv)
        {
            if (jv.TryGetValue(out string? s)) return s;
            return jv.ToString();
        }
        return v.ToJsonString();
    }

    private static string CollapseWs(string s) => Regex.Replace(s, @"\s+", " ").Trim();

    // ---------------------------------------------------------------- URL補助

    /// <summary>"localhost:11434"等のスキーム無しURLへ http:// を補う。
    /// 部分一致でなく先頭から本物のスキーム接頭辞を見る。</summary>
    public static string NormBase(string u)
    {
        u = (u ?? "").Trim();
        if (!SchemeRe.IsMatch(u)) u = "http://" + u;
        return u;
    }

    /// <summary>URLから接続先ホストを安全に取る。不正（バックスラッシュ・
    /// netloc空・不正ポート等）は全部 null に揃える。</summary>
    public static string? SafeHost(string? url)
    {
        try
        {
            string u = (url ?? "").Trim();
            if (u.Contains('\\')) return null;
            var uri = new Uri(u);
            if (string.IsNullOrEmpty(uri.Host)) return null;
            return uri.Host.ToLowerInvariant();
        }
        catch (UriFormatException) { return null; }
        catch (Exception) { return null; }
    }
}
