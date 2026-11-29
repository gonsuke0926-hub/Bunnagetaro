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

/// <summary>設定ページの記録（SettingsPage の partial class）。</summary>
public partial class SettingsPage
{
    // ================= 記録 =================

    private void BuildRecordSection()
    {
        var host = Pane(CatSystem);
        host.Children.Add(Section(Lang.T("記録", "Saved files"), first: true));

        _saveShotsChk = MakeSwitch("SaveShotsChk", _cfg.Settings.SaveShots);
        _saveShotsChk.Checked += (_, _) => { _cfg.Settings.SaveShots = true; SaveSoon(); };
        _saveShotsChk.Unchecked += (_, _) => { _cfg.Settings.SaveShots = false; SaveSoon(); };
        var saveShotsRow = new SettingRow(
            Lang.T("スクショの控えを残す", "Keep copies of screenshots"),
            Lang.T("撮るたびに shots フォルダへ保存します", "Saves to the shots folder on every capture"),
            _saveShotsChk);

        _shotsBox = new TextBox { Width = 200, Text = _cfg.Settings.ShotsDir, Name = "ShotsBox" };
        _shotsBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) CommitShotsDir(); };
        BindCommitOnFocusLoss(_shotsBox, CommitShotsDir);
        var sdBtn = new Button { Content = Lang.T("参照...", "Browse..."), Margin = new Thickness(6, 0, 0, 0), Name = "ShotsPick" };
        sdBtn.Click += (_, _) =>
        {
            IntPtr hwnd = new WindowInteropHelper(Window.GetWindow(this)).Handle;
            string? dir = FolderPicker.Pick(hwnd, Lang.T("スクショ保存フォルダ", "Screenshot folder"));
            if (dir is not null) { _shotsBox.Text = dir; CommitShotsDir(); }
        };
        var sdPanel = new StackPanel { Orientation = Orientation.Horizontal };
        sdPanel.Children.Add(_shotsBox);
        sdPanel.Children.Add(sdBtn);
        var shotsRow = new SettingRow(Lang.T("撮影記録の保存先", "Screenshot folder"),
            Lang.T("空なら既定: ", "Empty uses the default: ") + _cfg.Paths.DefaultShotsDir, sdPanel);

        var openBtn = new Button
        {
            Content = new TextBlock { Text = _cfg.Paths.ConfigJson, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap },
            MaxWidth = 360,
            Name = "OpenConfigFolder",
        };
        openBtn.Click += (_, _) =>
        {
            try
            {
                Process.Start(new ProcessStartInfo("explorer.exe", "\"" + _cfg.Paths.Root + "\"") { UseShellExecute = true });
            }
            catch (Exception ex) { AppLog.Warning(Lang.T("settings: 設定の保存先を開けない: ", "settings: could not open the settings folder: ") + ex.Message); }
        };
        var openRow = new SettingRow(Lang.T("設定の保存先", "Settings folder"), Lang.T("クリックするとこのフォルダを開きます", "Click to open this folder"), openBtn);
        host.Children.Add(MakeGroupCard(saveShotsRow, shotsRow, openRow));
    }

    private void CommitShotsDir()
    {
        string v = _shotsBox.Text.Trim();
        if (S(_cfg.Settings.ReadNode("shots_dir")) == v) return;
        _cfg.Settings.ShotsDir = v;
        SaveSoon();
    }
}

