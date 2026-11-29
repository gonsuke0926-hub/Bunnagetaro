using System.Globalization;
using System.IO;
using System.Text.Json.Nodes;

namespace Bunnagetaro5.Services;

/// <summary>
/// 画面・ログの言語（日本語 / English）。起動の時に1回だけ決める（切り替えは再起動で効く）。
/// 文字はその場で両方を書く: <c>Lang.T("日本語", "English")</c>。
/// 設定のキー <c>ui_language</c> は "auto"（Windows の言語。日本語なら日本語、それ以外は English）・"ja"・"en"。
/// </summary>
public static class Lang
{
    public const string Auto = "auto", Ja = "ja", En = "en";

    /// <summary>今の言語は English か（既定は日本語。テストは日本語で動く）</summary>
    public static bool IsEn { get; private set; }

    /// <summary>今の言語のコード（"ja" / "en"）</summary>
    public static string Code => IsEn ? En : Ja;

    /// <summary>今の言語の方の文字を返す</summary>
    public static string T(string ja, string en) => IsEn ? en : ja;

    /// <summary>設定の値（auto / ja / en）から言語を決める。auto は Windows の表示言語を見る</summary>
    public static string Resolve(string? setting, CultureInfo? ui = null)
    {
        string s = (setting ?? "").Trim().ToLowerInvariant();
        if (s == Ja || s == En) return s;
        var c = ui ?? CultureInfo.InstalledUICulture;
        return c.TwoLetterISOLanguageName == Ja ? Ja : En;
    }

    /// <summary>言語を決める（起動時。テストでは英語を確かめる時だけ使い、終わったら日本語へ戻す）</summary>
    public static void Set(string code) => IsEn = code == En;

    /// <summary>設定ファイルを読み込む前に、ui_language だけ覗いて言語を決める
    /// （初めて起動した時の既定プリセットを、その言語で作るため）。読めなければ auto</summary>
    public static void InitFromConfigFile(string configJsonPath)
    {
        string? setting = null;
        try
        {
            if (File.Exists(configJsonPath)
                && JsonNode.Parse(File.ReadAllText(configJsonPath)) is JsonObject o
                && o["ui_language"] is JsonValue v && v.TryGetValue<string>(out var str))
                setting = str;
        }
        catch { /* 壊れた設定は ConfigStore.Load が扱う。ここでは auto */ }
        Set(Resolve(setting));
    }
}
