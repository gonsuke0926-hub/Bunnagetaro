using System.Collections.Generic;
using System.ComponentModel;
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
using System.Windows.Shapes;
using System.Windows.Threading;
using Bunnagetaro5.Services;

namespace Bunnagetaro5.Pages;

/// <summary>設定の画面で共通に使う小さな部品（区切り線・スイッチ・選び欄・注記・数値欄）（SettingsPage を分けたもの）</summary>
public partial class SettingsPage
{
    private static Border MakeDivider() => new()
    {
        Height = 1,
        Background = SettingRow.DividerBrush(),
        Margin = new Thickness(14, 0, 14, 0),
        SnapsToDevicePixels = true,
    };

    private Border MakeGroupCard(params UIElement[] items)
    {
        var card = new Border { Margin = new Thickness(0, 0, 0, 12) };
        if (Application.Current?.TryFindResource("Card") is Style st)
            card.Style = st;
        else
        {
            card.Background = Brushes.White;
            card.BorderBrush = SettingRow.CardBorderBrush();
            card.BorderThickness = new Thickness(1);
            card.CornerRadius = new CornerRadius(8);
        }
        card.Padding = new Thickness(0);

        var stack = new StackPanel();
        bool needDividerBeforeNext = false;
        foreach (var item in items)
        {
            if (item is SettingRow sr) sr.AsGrouped();
            bool isExpert = item is Border b && _expertWraps.Contains(b);
            if (!isExpert && needDividerBeforeNext)
                stack.Children.Add(MakeDivider());
            stack.Children.Add(item);
            if (!isExpert) needDividerBeforeNext = !(item is Border hb && Equals(hb.Tag, GroupHeadingTag));
        }
        card.Child = stack;
        return card;
    }

    private TextBlock Section(string title, bool first = false)
    {
        var tb = new TextBlock { Text = title, Margin = new Thickness(2, first ? 2 : 14, 0, 8) };
        if (Application.Current?.TryFindResource("SectionHeading") is Style st)
            tb.Style = st;
        else
        {
            tb.FontSize = 16;
            tb.FontWeight = FontWeights.SemiBold;
        }
        return tb;
    }

    /// <summary>ON/OFF トグルスイッチ（実体は CheckBox なので既存の IsChecked / Checked / Unchecked がそのまま動く）</summary>
    private static CheckBox MakeSwitch(string name, bool isChecked = false)
    {
        var chk = new CheckBox
        {
            Name = name,
            IsChecked = isChecked,
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (Application.Current?.TryFindResource("ToggleSwitch") is Style st)
            chk.Style = st;
        return chk;
    }

    /// <summary>セグメント選択ピル内の1項目（実体は RadioButton）</summary>
    private static RadioButton MakeSegRadio(string? name, string label, string group, bool isChecked = false)
    {
        var rb = new RadioButton
        {
            Content = label,
            GroupName = group,
            IsChecked = isChecked,
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (!string.IsNullOrEmpty(name)) rb.Name = name;
        if (Application.Current?.TryFindResource("SegmentedRadio") is Style st)
            rb.Style = st;
        return rb;
    }

    /// <summary>セグメント選択ピルの入れ物</summary>
    private static Border MakeSegGroup(params RadioButton[] buttons)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var b in buttons) row.Children.Add(b);
        return new Border
        {
            Background = SettingRow.SegTrackBrush(),
            BorderBrush = SettingRow.CardBorderBrush(),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(2),
            VerticalAlignment = VerticalAlignment.Center,
            SnapsToDevicePixels = true,
            Child = row,
        };
    }

    // ================= 共通の小さな部品 =================

    private static string S(JsonNode? n) => ConfigStore.NodeToStr(n);

    private static (string Val, string Lab)[] ThinkChoices => new (string, string)[]   // 名前は言語で変わるので毎回作る
    {
        ("auto", Lang.T("モデル任せ", "Model default")), ("on", Lang.T("考える", "Think")), ("off", Lang.T("考えない（速い）", "Don't think (fast)")),
    };

    private static (string Lab, string Val)[] QuickButtonLabels => new (string, string)[]
    {
        (Lang.T("ホイールクリック（中央）", "Wheel click (middle)"), "wheel"),
        (Lang.T("マウス「戻る」ボタン", "Mouse Back button"), "back"),
        (Lang.T("マウス「進む」ボタン", "Mouse Forward button"), "forward"),
        (Lang.T("戻る・進む 両方", "Both Back and Forward"), "both"),
        (Lang.T("使わない（OFF）", "Off"), "off"),
    };

    private static string CollapseWs(string s) => Regex.Replace(s, @"\s+", " ").Trim();

    private TextBlock Subtle(string text)
    {
        var tb = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 2, 0, 8) };
        if (Application.Current?.TryFindResource("SubtleText") is Style st)
            tb.Style = st;
        else
        {
            tb.FontSize = 12;
            tb.Foreground = new SolidColorBrush(Color.FromRgb(0x61, 0x61, 0x61));
        }
        return tb;
    }

    private TextBlock DangerNote(string text)
    {
        return new TextBlock
        {
            Text = text,
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12,
            Foreground = SettingRow.DangerBrush(),
            Margin = new Thickness(2, 4, 0, 8),
        };
    }

    /// <summary>数値欄（範囲外は保存せず Danger 縁＋「○〜○の数値」）。</summary>
    private sealed class NumCtl
    {
        public TextBox Box = null!;
        public SettingRow Row = null!;
        public double Lo, Hi;
        public bool IsInt;
        public string Key = "";
        public string RangeText = "";
        public double Def;                       // config に無い時の表示（既定値）
        public Func<JsonObject?> Scope = null!;  // 書き込み先（触れない状態なら null）
        public Action? AfterWrite;               // プリセット専用なら WritePresets
        public bool Invalid;
        public bool Clamp;                       // 範囲外は赤にせず範囲へ寄せて表示する

        public void Load(JsonObject src)
        {
            JsonNode? n = src.TryGetPropertyValue(Key, out var v) ? v : null;
            if (!TryGet(n, out _)) n = JsonValue.Create(Def);
            Box.Text = Fmt(n);
        }

        private string Fmt(JsonNode? n)
        {
            if (!TryGet(n, out double d)) return "";
            if (IsInt) return ((long)Math.Round(d)).ToString(CultureInfo.InvariantCulture);
            string s = d.ToString(CultureInfo.InvariantCulture);
            return s.Contains('.') ? s : s + ".0";
        }

        private static bool TryGet(JsonNode? n, out double d)
        {
            d = 0;
            if (n is not JsonValue jv) return false;
            var k = jv.GetValueKind();
            if (k is not (JsonValueKind.Number or JsonValueKind.String)) return false;
            return double.TryParse(jv.ToJsonString().Trim('"'), NumberStyles.Float, CultureInfo.InvariantCulture, out d);
        }

        public void Commit(SettingsPage page)
        {
            string t = Box.Text.Trim();
            if (Clamp && double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out double cv)
                && (cv < Lo || cv > Hi))
            {
                cv = Math.Min(Hi, Math.Max(Lo, cv));
                Box.Text = Fmt(JsonValue.Create(cv));
                t = Box.Text;
            }
            if (!double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) || v < Lo || v > Hi)
            {
                Invalid = true;
                Box.BorderBrush = SettingRow.DangerBrush();
                Row.SetDesc(Lang.T(RangeText + "の数値", "Enter a number: " + RangeText));
                return;
            }
            if (Box.BorderBrush != null && !Box.BorderBrush.Equals(SettingRow.NormalBorderBrush()))
                Box.BorderBrush = SettingRow.NormalBorderBrush();
            Row.SetDesc(RangeText);
            Invalid = false;
            JsonObject? scope = Scope();
            if (scope is null) return;
            JsonNode? cur = scope.TryGetPropertyValue(Key, out var x) ? x : null;
            if (IsInt)
            {
                long r = (long)Math.Round(v, MidpointRounding.AwayFromZero);
                if (cur is JsonValue cj && cj.GetValueKind() == JsonValueKind.Number && cj.ToString() == r.ToString(CultureInfo.InvariantCulture))
                    return;
                if (ReferenceEquals(scope, page._cfg.Root))
                    page.WriteSelf(() => page._cfg.Settings.WriteNode(Key, JsonValue.Create((int)r)));
                else
                    scope[Key] = (int)r;
            }
            else
            {
                if (TryGet(cur, out double old) && old == v) return;
                if (ReferenceEquals(scope, page._cfg.Root))
                    page.WriteSelf(() => page._cfg.Settings.WriteNode(Key, JsonValue.Create(v)));
                else
                    scope[Key] = v;
            }
            AfterWrite?.Invoke();
            page.SaveSoon();
        }
    }

    private NumCtl AddNum(Panel? into, string name, string key, double lo, double hi, bool isInt, double def,
                          Func<JsonObject?> scope, Action? afterWrite, string? boxName = null)
    {
        string dash = Lang.T("〜", "–");
        string range = isInt
            ? ((long)lo).ToString(CultureInfo.InvariantCulture) + dash + ((long)hi).ToString(CultureInfo.InvariantCulture)
            : lo.ToString(CultureInfo.InvariantCulture) + dash + hi.ToString(CultureInfo.InvariantCulture);
        var box = new TextBox { Width = 104, HorizontalContentAlignment = HorizontalAlignment.Right };
        if (boxName is not null) box.Name = boxName;
        var n = new NumCtl { Box = box, Key = key, Lo = lo, Hi = hi, IsInt = isInt, RangeText = range, Scope = scope, AfterWrite = afterWrite };
        var row = new SettingRow(name, range, box);
        if (boxName is not null) row.Name = boxName + "Row";
        n.Row = row;
        n.Def = def;
        var s0 = scope();
        if (s0 is not null) n.Load(s0);
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) n.Commit(this); };
        BindCommitOnFocusLoss(box, () => n.Commit(this));
        if (into is not null) into.Children.Add(row);
        return n;
    }
}
