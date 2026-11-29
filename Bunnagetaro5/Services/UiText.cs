using System.Windows;

namespace Bunnagetaro5.Services;

/// <summary>
/// XAML に直接書いてある画面の文字（<c>{x:Static svc:UiText.Xxx}</c> で読む）。
/// 言語は起動の時に決まるので、読むたびに今の言語の文字を返す。
/// </summary>
public static class UiText
{
    public static string MainTitle => Pages.AboutWindow.AppTitle;
    public static string OpenCapture => Lang.T("キャプチャ窓を開く", "Open capture window");
    public static string SnipDrag => Lang.T("範囲ドラッグ", "Select area");
    public static string KeepOnTop => Lang.T("前面固定", "Always on top");
    public static string Idle => Lang.T("待機中", "Idle");

    public static string DrawerMenu => Lang.T("メニュー", "Menu");
    public static string DrawerLog => Lang.T("ログ", "Log");
    public static string DrawerSettings => Lang.T("設定", "Settings");
    public static string DrawerHelp => Lang.T("使い方", "How to use");
    public static string DrawerOpenLogFolder => Lang.T("ログのフォルダを開く", "Open log folder");
    public static string DrawerAbout => Lang.T("バージョン情報", "About");

    public static string CopyAnswer => Lang.T("答えをすべてコピー", "Copy full answer");
    public static string CopyScreenshot => Lang.T("スクショをコピー", "Copy screenshot");
    public static string ThrowFailed => Lang.T("  ✗ぶん投げ失敗", "  ✗ Failed");
    public static string Throwing => Lang.T("  ぶん投げ中…", "  Throwing…");
    public static string ShowMore => Lang.T("▼ 続きを表示", "▼ Show more");
    public static string Collapse => Lang.T("▲ たたむ", "▲ Collapse");
    public static string NoLogYet => Lang.T("まだログはありません", "No log yet");
}
