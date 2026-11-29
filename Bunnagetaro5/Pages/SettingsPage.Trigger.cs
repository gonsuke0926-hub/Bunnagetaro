using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Bunnagetaro5.Services;

namespace Bunnagetaro5.Pages;

/// <summary>設定ページの自動トリガ（SettingsPage の partial class）。</summary>
public partial class SettingsPage
{
    // ================= 自動トリガ =================

    private void BuildTrigSection()
    {
        var host = Pane(CatInput);
        host.Children.Add(Section(Lang.T("自動トリガ", "Auto trigger")));

        _modeChk = MakeSwitch("ModeChk", _cfg.Settings.Mode == "auto");
        _modeChk.Checked += (_, _) => { if (_filling) return; WriteSelf(() => _cfg.Settings.Mode = "auto"); SaveSoon(); };
        _modeChk.Unchecked += (_, _) => { if (_filling) return; WriteSelf(() => _cfg.Settings.Mode = "manual"); SaveSoon(); };
        var trigOnRow = new SettingRow(Lang.T("自動トリガ", "Auto trigger"), Lang.T("画面の変化が止まったら自動でぶん投げます", "Throws automatically when the screen stops changing"), _modeChk);

        _trigNums.Clear();
        var t1 = AddNum(null, Lang.T("画面をのぞく間隔（秒）", "Check interval (s)"), "trig_poll_interval", 0.2, 10.0, false, TrigParams.DefaultInterval, () => _cfg.Root, null);
        var t2 = AddNum(null, Lang.T("動いたと見る変化の割合", "Motion threshold (change ratio)"), "trig_change_ratio", 0.0, 1.0, false, 0.01, () => _cfg.Root, null);
        var t3 = AddNum(null, Lang.T("静止だと見る変化の割合", "Stillness threshold (change ratio)"), "trig_stable_ratio", 0.0, 0.5, false, 0.005, () => _cfg.Root, null);
        var t4 = AddNum(null, Lang.T("静止が続く回数", "Still checks in a row"), "trig_stable_samples", 1, 100, true, 2, () => _cfg.Root, null);
        var t5 = AddNum(null, Lang.T("自動トリガの最短間隔（秒）", "Minimum interval between auto triggers (s)"), "trig_cooldown", 0.0, 60.0, false, TrigParams.DefaultCooldown, () => _cfg.Root, null);
        _trigNums.AddRange([t1, t2, t3, t4, t5]);

        var expStack = new StackPanel();
        expStack.Children.Add(t1.Row.AsGrouped());
        expStack.Children.Add(MakeDivider());
        expStack.Children.Add(t2.Row.AsGrouped());
        expStack.Children.Add(MakeDivider());
        expStack.Children.Add(t3.Row.AsGrouped());
        expStack.Children.Add(MakeDivider());
        expStack.Children.Add(t4.Row.AsGrouped());
        expStack.Children.Add(MakeDivider());
        expStack.Children.Add(t5.Row.AsGrouped());

        host.Children.Add(MakeGroupCard(trigOnRow, MakeExpertWrap(expStack, withTopDivider: true)));
        host.Children.Add(MakeExpertWrap(Subtle(Lang.T("動き・静止の判定しきい値", "Thresholds for moving / still detection"))));
    }
}

