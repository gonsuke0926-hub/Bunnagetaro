using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Bunnagetaro5.Services;

namespace Bunnagetaro5.Pages;

/// <summary>設定ページの起動と終了（SettingsPage の partial class）。</summary>
public partial class SettingsPage
{
    internal CheckBox CloseToTrayCheck { get; private set; } = null!;
    internal CheckBox StartWithWindowsCheck { get; private set; } = null!;
    private bool _startupRevert;   // 失敗してチェックを戻す間は変更の聞き手を働かせない

    /// <summary>言語の欄の選び（設定の値と表示）。名前は言語によらず両方の言葉で出す（読めない言語のまま迷わないように）</summary>
    private static readonly (string Val, string Ja, string En)[] LangChoices =
    {
        (Lang.Auto, "自動（Windows の言語）", "Auto (Windows language)"),
        (Lang.Ja, "日本語", "日本語"),
        (Lang.En, "English", "English"),
    };

    internal ComboBox LanguageCombo { get; private set; } = null!;

    private void BuildLanguageSection(Panel host)
    {
        host.Children.Add(Section("言語 / Language"));
        LanguageCombo = new ComboBox { Width = 230, Name = "LanguageCombo" };
        LanguageCombo.ItemsSource = LangChoices.Select(c => Lang.T(c.Ja, c.En)).ToList();
        string cur = _cfg.Settings.UiLanguage;
        int idx = Array.FindIndex(LangChoices, c => c.Val == cur);
        LanguageCombo.SelectedIndex = idx < 0 ? 0 : idx;
        LanguageCombo.SelectionChanged += (_, _) =>
        {
            int i = LanguageCombo.SelectedIndex;
            if (i < 0 || i >= LangChoices.Length || _cfg.Settings.UiLanguage == LangChoices[i].Val) return;
            _cfg.Settings.UiLanguage = LangChoices[i].Val;
            SaveSoon();
        };
        var row = new SettingRow(Lang.T("画面の言語", "Display language"),
            Lang.T("再起動すると切り替わります / Takes effect after restart", "Takes effect after restart / 再起動すると切り替わります"),
            LanguageCombo);
        host.Children.Add(MakeGroupCard(row));
    }

    private void BuildStartupSection()
    {
        var host = Pane(CatSystem);
        BuildLanguageSection(host);
        host.Children.Add(Section(Lang.T("起動と終了", "Startup and exit")));

        // ×で閉じた時にトレイへしまうか（既定 OFF）
        CloseToTrayCheck = MakeSwitch("CloseToTrayChk", _cfg.Settings.CloseToTray);
        CloseToTrayCheck.Checked += (_, _) => { _cfg.Settings.CloseToTray = true; SaveSoon(); };
        CloseToTrayCheck.Unchecked += (_, _) => { _cfg.Settings.CloseToTray = false; SaveSoon(); };
        var closeToTrayRow = new SettingRow(Lang.T("×で閉じた時はタスクトレイにしまう", "Minimize to tray when closed with ×"),
            Lang.T("終了はトレイの右クリック「終了」から", "Use \"Quit\" in the tray's right-click menu to exit"),
            CloseToTrayCheck);

        // Windows の起動時にトレイで起動するか（既定 OFF）。ON の間、現ユーザーの Run に「exe --tray」を入れる
        StartWithWindowsCheck = MakeSwitch("StartWithWindowsChk", _cfg.Settings.StartWithWindows);
        StartWithWindowsCheck.Checked += (_, _) => SetStartWithWindows(true);
        StartWithWindowsCheck.Unchecked += (_, _) => SetStartWithWindows(false);
        var startRow = new SettingRow(Lang.T("Windows の起動時にトレイで起動する", "Start in the tray with Windows"),
            Lang.T("サインイン時に窓を出さず起動します", "Starts without a window when you sign in"),
            StartWithWindowsCheck);

        host.Children.Add(MakeGroupCard(closeToTrayRow, startRow));
    }

    /// <summary>Run への登録／削除をして、うまくいったら設定を保存する。失敗は Warning にしてチェックを元へ戻す（落とさない）</summary>
    private void SetStartWithWindows(bool on)
    {
        if (_startupRevert) return;
        try
        {
            if (on)
            {
                string? exe = Environment.ProcessPath;
                if (string.IsNullOrEmpty(exe)) throw new InvalidOperationException(Lang.T("exe の場所が分からない", "could not find the location of the exe"));
                StartupRegistration.Register(exe);
                AppLog.Info(Lang.T("startup: Windows の起動時にトレイで起動する設定を ON にした: ", "startup: turned ON starting in the tray at Windows startup: ") + exe);
            }
            else
            {
                StartupRegistration.Unregister();
                AppLog.Info(Lang.T("startup: Windows の起動時にトレイで起動する設定を OFF にした", "startup: turned OFF starting in the tray at Windows startup"));
            }
            _cfg.Settings.StartWithWindows = on;
            SaveSoon();
        }
        catch (Exception ex)
        {
            AppLog.Warning(Lang.T("startup: Run の" + (on ? "登録" : "削除") + "に失敗: ",
                                  "startup: failed to " + (on ? "register" : "unregister") + " Run: ") + ex.Message);
            _startupRevert = true;
            try { StartWithWindowsCheck.IsChecked = !on; }
            finally { _startupRevert = false; }
        }
    }
}
