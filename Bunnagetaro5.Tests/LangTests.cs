using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Controls;
using Bunnagetaro5.Pages;
using Bunnagetaro5.Services;
using Xunit;

namespace Bunnagetaro5.Tests;

public sealed class LangTests : IDisposable
{
    private readonly string _temp;
    private readonly Paths _paths;

    public LangTests()
    {
        _temp = Path.Combine(Path.GetTempPath(), "b5_lang_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_temp);
        _paths = new Paths(Path.Combine(_temp, "Bunnagetaro5"));
        AppLog.Init(_paths);
    }

    public void Dispose()
    {
        Lang.Set(Lang.Ja);   // ほかのテストは日本語で動く
        try { Directory.Delete(_temp, true); } catch { }
    }

    [Theory]
    [InlineData("ja", "en-US", "ja")]
    [InlineData("en", "ja-JP", "en")]
    [InlineData("auto", "ja-JP", "ja")]
    [InlineData("auto", "en-US", "en")]
    [InlineData("auto", "fr-FR", "en")]
    [InlineData("", "ja-JP", "ja")]
    [InlineData("xx", "de-DE", "en")]
    public void J147_設定の値とWindowsの言語から言語を決める_自動は日本語以外ならEnglish(string setting, string culture, string want)
    {
        Assert.Equal(want, Lang.Resolve(setting, new CultureInfo(culture)));
    }

    [Fact]
    public void J147_Tは今の言語の方を返す()
    {
        Lang.Set(Lang.En);
        Assert.True(Lang.IsEn);
        Assert.Equal("Save", Lang.T("保存", "Save"));
        Lang.Set(Lang.Ja);
        Assert.False(Lang.IsEn);
        Assert.Equal("保存", Lang.T("保存", "Save"));
    }

    [Fact]
    public void J147_読み込む前に設定ファイルのui_languageだけ覗いて決める()
    {
        Directory.CreateDirectory(_paths.Root);
        File.WriteAllText(_paths.ConfigJson, "{\"ui_language\":\"en\"}");
        Lang.InitFromConfigFile(_paths.ConfigJson);
        Assert.True(Lang.IsEn);
        File.WriteAllText(_paths.ConfigJson, "{\"ui_language\":\"ja\"}");
        Lang.InitFromConfigFile(_paths.ConfigJson);
        Assert.False(Lang.IsEn);
        File.WriteAllText(_paths.ConfigJson, "{ broken");
        Lang.InitFromConfigFile(_paths.ConfigJson);   // 壊れていても落ちない（auto）
    }

    [Fact]
    public void J147_設定の言語の欄はui_languageへ書き_既定は自動()
    {
        TestUtil.OnSta(() =>
        {
            TestUtil.EnsureAppResources();
            var cfg = new ConfigStore(_paths);
            cfg.Load();
            Assert.Equal(Lang.Auto, cfg.Settings.UiLanguage);
            var page = new SettingsPage(cfg, () => { }, _ => { });
            try
            {
                var cb = page.LanguageCombo;
                Assert.Equal(0, cb.SelectedIndex);
                Assert.Equal(3, cb.Items.Count);
                cb.SelectedIndex = 2;
                Assert.Equal(Lang.En, cfg.Settings.UiLanguage);
                Assert.False(Lang.IsEn);   // 再起動するまでは今の言語のまま
                cb.SelectedIndex = 1;
                Assert.Equal(Lang.Ja, cfg.Settings.UiLanguage);
            }
            finally { page.Detach(); }
        }, 60);
    }

    [Fact]
    public void J148_英語の時は設定ページの見出し_欄の名前_ボタンが英語になる()
    {
        TestUtil.OnSta(() =>
        {
            TestUtil.EnsureAppResources();
            Lang.Set(Lang.En);
            try
            {
                var cfg = new ConfigStore(_paths);
                cfg.Load();
                var page = new SettingsPage(cfg, () => { }, _ => { });
                try
                {
                    var texts = new System.Collections.Generic.List<string>();
                    void Walk(System.Windows.DependencyObject d)
                    {
                        if (d is TextBlock tb && !string.IsNullOrEmpty(tb.Text)) texts.Add(tb.Text);
                        if (d is ContentControl cc && cc.Content is string s) texts.Add(s);
                        foreach (var ch in System.Windows.LogicalTreeHelper.GetChildren(d))
                            if (ch is System.Windows.DependencyObject c) Walk(c);
                    }
                    Walk(page);
                    foreach (var want in new[] { "Settings", "Expert mode", "LLM connection", "Presets", "Test connection",
                                                 "Active preset", "Layout detection", "Pre-processing", "LLM processing",
                                                 "Display position", "Inside the frame", "Outside the frame",
                                                 "Display", "Answer display", "Quick throw", "Quick-throw key",
                                                 "Hotkeys", "Throw hotkey", "Auto trigger",
                                                 "Files & startup", "Saved files", "Startup and exit", "Display language" })
                        Assert.Contains(want, texts);
                    // 名前の欄・説明に日本語が残っていない（プリセット名・フォント名など、データの値は除く）
                    var jp = texts.Where(t => t.Any(c => c >= 0x3040 && c <= 0x30FF)).ToList();
                    Assert.True(jp.All(t => t.Contains("日本語") || t.Contains("/ 再起動")), string.Join(" | ", jp));
                }
                finally { page.Detach(); }
            }
            finally { Lang.Set(Lang.Ja); }
        }, 60);
    }

    [Fact]
    public void J149_英語の時はバー_状態欄_案内_キー表示_XAMLの文字が英語になる()
    {
        Lang.Set(Lang.En);
        try
        {
            Assert.Equal("Idle", new Bunnagetaro5.Status.StatusModel().Tick());
            Assert.Equal("Throw screenshots at local LLMs!", AboutWindow.AppTitle);
            Assert.StartsWith("Place the window over the area to capture", Bunnagetaro5.Session.CaptureSession.HintText);
            Assert.Contains("middle mouse button (wheel)", Bunnagetaro5.Session.CaptureSession.HintTextFor(true, "wheel"));
            Assert.Equal("(not set)", Binding.Label(""));
            Assert.Equal("Mouse Back", Binding.Label("xbutton1"));
            Assert.Equal("Open capture window", UiText.OpenCapture);
            Assert.Equal("Copy full answer", UiText.CopyAnswer);
            Assert.Equal("  ✗ Failed", UiText.ThrowFailed);
            Assert.Equal("  Throwing…", UiText.Throwing);
            Assert.Equal("No log yet", UiText.NoLogYet);
        }
        finally { Lang.Set(Lang.Ja); }
        Assert.Equal("待機中", new Bunnagetaro5.Status.StatusModel().Tick());
        Assert.Equal("（未設定）", Binding.Label(""));
        Assert.Equal("キャプチャ窓を開く", UiText.OpenCapture);
    }

    [Fact]
    public void J149_英語の時はクイックぶん投げのボタン名が英語になる()
    {
        Lang.Set(Lang.En);
        try
        {
            Assert.Equal("Wheel click (middle)", Bunnagetaro5.Input.QuickThrowController.QuickButtonLabel("wheel"));
            Assert.Equal("Both Back and Forward", Bunnagetaro5.Input.QuickThrowController.QuickButtonLabel("both"));
        }
        finally { Lang.Set(Lang.Ja); }
    }

    [Fact]
    public void J150_英語の時は処理中の状態_エラー_設定ファイルの警告が英語になる()
    {
        Lang.Set(Lang.En);
        try
        {
            Assert.Equal("Cancelled", new Bunnagetaro5.Services.OllamaCancelledException().Message);
            var st = new Bunnagetaro5.Status.StatusModel { Busy = true };
            Assert.StartsWith("Throwing", st.Tick());
            st.Thinking = true;
            Assert.StartsWith("Thinking", st.Tick());
            st.Busy = false; st.Thinking = false; st.EnvProblem = "x";
            // 設定ファイルが壊れていた時の警告
            Directory.CreateDirectory(_paths.Root);
            File.WriteAllText(_paths.ConfigJson, "{ broken json");
            var cfg = new ConfigStore(_paths);
            cfg.Load();
            Assert.StartsWith("The settings file could not be read", cfg.LoadWarning);
        }
        finally { Lang.Set(Lang.Ja); }
    }

    [Fact]
    public void J151_英語の時の既定プリセットは英語の名前とtarget_lang_enになり日本語は今まで通り()
    {
        static string N(System.Text.Json.Nodes.JsonNode? n, string k) => n![k]!.GetValue<string>();
        Lang.Set(Lang.En);
        try
        {
            var presets = ConfigStore.DefaultPresets();
            Assert.Equal(new[] { "Translate", "OCR", "Formula", "Table" }, presets.Select(p => N(p, "name")).ToArray());
            Assert.Contains("target_lang=en", N(presets[0], "text"));
            Assert.DoesNotContain("target_lang=ja", N(presets[0], "text"));
            // 日本語の名前の既存プリセットからでも、既定に戻す先は今の言語の既定
            Assert.Equal("Translate", N(ConfigStore.DefaultPresetFor("翻訳"), "name"));
            Assert.Equal("Table", N(ConfigStore.DefaultPresetFor("Table"), "name"));
            Assert.Null(ConfigStore.DefaultPresetFor("自作"));
            // 設定ファイルが無い初回
            if (File.Exists(_paths.ConfigJson)) File.Delete(_paths.ConfigJson);
            var cfg = new ConfigStore(_paths);
            cfg.Load();
            Assert.Equal("Translate", N(cfg.Root, "prompt_active"));
            Assert.Contains("target_lang=en", N(cfg.Root["prompts"]![0], "text"));
        }
        finally { Lang.Set(Lang.Ja); }
        var ja = ConfigStore.DefaultPresets();
        Assert.Equal(new[] { "翻訳", "OCR", "数式", "表" }, ja.Select(p => N(p, "name")).ToArray());
        Assert.Equal(ConfigStore.DefaultPrompt, N(ja[0], "text"));
        Assert.Contains("target_lang=ja", ConfigStore.DefaultPrompt);
    }

    [Fact]
    public void J151_日本語のconfigを英語で読んでもプリセットは増えず_引っ越しの文とログは英語になる()
    {
        Directory.CreateDirectory(_paths.Root);
        if (File.Exists(_paths.ConfigJson)) File.Delete(_paths.ConfigJson);
        var jaCfg = new ConfigStore(_paths);
        jaCfg.Load();
        jaCfg.Save();
        Lang.Set(Lang.En);
        try
        {
            var en = new ConfigStore(_paths);
            en.Load();
            var names = ((System.Text.Json.Nodes.JsonArray)en.Root["prompts"]!).Select(p => p!["name"]!.GetValue<string>()).ToArray();
            Assert.Equal(new[] { "翻訳", "OCR", "数式", "表" }, names);
            Assert.Empty(en.Migrations);

            // 古い既定の起動ボタンを持つ config: お知らせとログが英語
            File.WriteAllText(_paths.ConfigJson, "{\"quick_button\":\"back\"}");
            var old = new ConfigStore(_paths);
            old.Load();
            Assert.Contains("Updated the quick-throw trigger button to wheel click (default)", old.Migrations);
            Assert.Contains("updated from the old default", File.ReadAllText(_paths.AppLogFile));
        }
        finally { Lang.Set(Lang.Ja); }
    }

    [Fact]
    public void J152_英語の使い方の注釈図が入っていて_元の絵と同じ大きさ()
    {
        TestUtil.OnSta(() =>
        {
            TestUtil.EnsureAppResources();
            System.Windows.Media.Imaging.BitmapImage Load(string name)
            {
                var bmp = new System.Windows.Media.Imaging.BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                bmp.UriSource = new Uri("pack://application:,,,/Bunnagetaro;component/Assets/" + name);
                bmp.EndInit();
                return bmp;
            }
            var ja = Load("bar_help.png");
            var en = Load("bar_help_en.png");
            Assert.Equal(ja.PixelWidth, en.PixelWidth);
            Assert.Equal(ja.PixelHeight, en.PixelHeight);
        }, 60);
    }

    [Fact]
    public void J154_英語の表解析理由_状態区切り_左メニューと入力欄の幅が見切れない()
    {
        Lang.Set(Lang.En);
        try
        {
            Assert.Null(TableText.OtslToGrid("<fcel>a", out var otslErr));
            Assert.Equal("last row is not closed", otslErr);
            Assert.Null(TableText.HtmlToGrid("<table><td>x</td></table>", out var htmlErr));
            Assert.Equal("cell outside row (tr)", htmlErr);

            var st = new Bunnagetaro5.Status.StatusModel();
            st.SetNote("note");
            Assert.Equal("Idle  note", st.Tick());
        }
        finally { Lang.Set(Lang.Ja); }
        Assert.Null(TableText.OtslToGrid("<fcel>a", out var jaOtslErr));
        Assert.Equal("最後の行が閉じていない", jaOtslErr);

        TestUtil.OnSta(() =>
        {
            TestUtil.EnsureAppResources();
            Lang.Set(Lang.En);
            try
            {
                var cfg = new ConfigStore(_paths);
                cfg.Load();
                cfg.Settings.ExpertMode = true;
                var page = new SettingsPage(cfg, () => { }, _ => { });
                try
                {
                    page.Measure(new System.Windows.Size(900, 700));
                    page.Arrange(new System.Windows.Rect(0, 0, 900, 700));
                    page.UpdateLayout();

                    // 左サイドメニュー（幅154px）のすべての見出しが太字（選択状態）でも切れない
                    var navBorders = new System.Collections.Generic.List<Border>();
                    void FindNavs(System.Windows.DependencyObject d)
                    {
                        if (d is Border b && b.Name != null && b.Name.StartsWith("Nav_", StringComparison.Ordinal))
                            navBorders.Add(b);
                        foreach (var ch in System.Windows.LogicalTreeHelper.GetChildren(d))
                            if (ch is System.Windows.DependencyObject c) FindNavs(c);
                    }
                    FindNavs(page);
                    Assert.Equal(6, navBorders.Count);
                    foreach (var b in navBorders)
                    {
                        var grid = (Grid)b.Child;
                        var label = grid.Children.OfType<TextBlock>().Last();
                        label.FontWeight = System.Windows.FontWeights.SemiBold;
                        page.UpdateLayout();
                        var ft = new System.Windows.Media.FormattedText(
                            label.Text, CultureInfo.InvariantCulture, System.Windows.FlowDirection.LeftToRight,
                            new System.Windows.Media.Typeface(label.FontFamily, label.FontStyle, label.FontWeight, label.FontStretch),
                            label.FontSize, System.Windows.Media.Brushes.Black, 1.0);
                        Assert.True(ft.Width <= label.ActualWidth + 0.5,
                            $"{b.Name} ('{label.Text}'): text {ft.Width:F1}px > slot {label.ActualWidth:F1}px");
                    }

                    // ホットキー欄の待ち文言（"Press key or button…"）も枠幅（165px）に収まる
                    var ftPrompt = new System.Windows.Media.FormattedText(
                        "Press key or button…", CultureInfo.InvariantCulture, System.Windows.FlowDirection.LeftToRight,
                        new System.Windows.Media.Typeface(new System.Windows.Media.FontFamily("Yu Gothic UI"),
                            System.Windows.FontStyles.Normal, System.Windows.FontWeights.Normal, System.Windows.FontStretches.Normal),
                        14, System.Windows.Media.Brushes.Black, 1.0);
                    Assert.True(ftPrompt.Width <= 165 - 14, $"Bind prompt width {ftPrompt.Width:F1}px > inner box width 151px");
                }
                finally { page.Detach(); }
            }
            finally { Lang.Set(Lang.Ja); }
        }, 60);
    }
}
