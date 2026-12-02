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

/// <summary>左メニューとカテゴリ別パネル（メニューの項目・切り替え・アイコンフォントの有無）（SettingsPage を分けたもの）</summary>
public partial class SettingsPage
{
    private static bool HasIconFont()
    {
        foreach (var f in Fonts.SystemFontFamilies)
        {
            if (f.Source == "Segoe Fluent Icons" || f.Source == "Segoe MDL2 Assets")
                return true;
        }
        return false;
    }

    // ================= 左サイドメニューとカテゴリ切り替え =================

    private void BuildNavAndPanes()
    {
        var specs = new (string Key, string Title, string Glyph, bool Bottom)[]
        {
            (CatAi,      Lang.T("AI接続", "LLM connection"),         "\uE774", false),
            (CatPresets, Lang.T("プリセット", "Presets"),     "\uE8FD", false),
            (CatDisplay, Lang.T("表示・枠", "Display"),       "\uE790", false),
            (CatInput,   Lang.T("操作・ホットキー", "Controls"), "\uE765", false),
            (CatSystem,  Lang.T("記録・起動", "Files & startup"),     "\uE74E", false),
            (CatHelp,    Lang.T("使い方", "How to use"),         "\uE897", true),
        };

        foreach (var (key, title, glyph, bottom) in specs)
        {
            var pane = new StackPanel { Name = "Pane_" + key, Visibility = Visibility.Collapsed };
            _catPanels[key] = pane;
            BodyPanel.Children.Add(pane);

            var nav = MakeNavItem(key, title, glyph);
            _navEntries[key] = nav;
            if (bottom) NavBottomPanel.Children.Add(nav.Root);
            else NavTopPanel.Children.Add(nav.Root);
        }
    }

    private NavEntry MakeNavItem(string key, string title, string glyph)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var mark = new Rectangle
        {
            Width = 3,
            RadiusX = 1.5,
            RadiusY = 1.5,
            Margin = new Thickness(0, 6, 0, 6),
            Fill = SettingRow.AccentBrush(),
            Visibility = Visibility.Collapsed,
        };
        Grid.SetColumn(mark, 0);
        grid.Children.Add(mark);

        TextBlock? icon = null;
        if (_hasIconFont)
        {
            icon = new TextBlock
            {
                Text = glyph,
                FontSize = 14,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(7, 0, 7, 0),
                TextWrapping = TextWrapping.NoWrap,
            };
            if (Application.Current?.TryFindResource("IconFont") is FontFamily icf)
                icon.FontFamily = icf;
            Grid.SetColumn(icon, 1);
            grid.Children.Add(icon);
        }

        var label = new TextBlock
        {
            Text = title,
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(_hasIconFont ? 0 : 10, 0, 8, 0),
            TextWrapping = TextWrapping.NoWrap,
        };
        Grid.SetColumn(label, 2);
        grid.Children.Add(label);

        var root = new Border
        {
            Name = "Nav_" + key,
            Height = 36,
            CornerRadius = new CornerRadius(6),
            Margin = new Thickness(0, 0, 0, 2),
            Background = Brushes.Transparent,
            Cursor = Cursors.Hand,
            Child = grid,
        };
        root.MouseEnter += (_, _) =>
        {
            if (CurrentCategory != key)
                root.Background = Application.Current?.TryFindResource("SurfaceHover") as Brush ?? Brushes.WhiteSmoke;
        };
        root.MouseLeave += (_, _) =>
        {
            if (CurrentCategory != key)
                root.Background = Brushes.Transparent;
        };
        root.MouseLeftButtonUp += (_, _) => SelectCategory(key);
        return new NavEntry(root, mark, icon, label);
    }

    /// <summary>左サイドメニューのカテゴリを切り替える</summary>
    public void SelectCategory(string key)
    {
        if (!_catPanels.ContainsKey(key)) return;
        CurrentCategory = key;
        foreach (var (k, pane) in _catPanels)
            pane.Visibility = k == key ? Visibility.Visible : Visibility.Collapsed;

        var activeBg = Application.Current?.TryFindResource("AccentSoft") as Brush
                       ?? new SolidColorBrush(Color.FromRgb(0xD6, 0xE8, 0xF8));
        var activeFg = Application.Current?.TryFindResource("AccentSoftText") as Brush
                       ?? new SolidColorBrush(Color.FromRgb(0x00, 0x46, 0x7F));
        var normalFg = Application.Current?.TryFindResource("Text") as Brush
                       ?? new SolidColorBrush(Color.FromRgb(0x1B, 0x1B, 0x1B));
        var subtleFg = SettingRow.SubtleBrush();

        foreach (var (k, entry) in _navEntries)
        {
            bool active = k == key;
            entry.Root.Background = active ? activeBg : Brushes.Transparent;
            entry.Mark.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
            entry.Label.Foreground = active ? activeFg : normalFg;
            entry.Label.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
            if (entry.Icon is not null)
                entry.Icon.Foreground = active ? SettingRow.AccentBrush() : subtleFg;
        }
        BodyScroll.ScrollToVerticalOffset(0);
    }

    private StackPanel Pane(string key) => _catPanels[key];
}
