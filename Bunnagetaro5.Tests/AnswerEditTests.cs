using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using Bunnagetaro5.Services;
using Bunnagetaro5.Session;
using Bunnagetaro5.Views;
using Xunit;

namespace Bunnagetaro5.Tests;

/// <summary>読み間違えた式・表を直す（右クリックの「直す…」・表を直す窓の書き戻し・ログの書き換え・位置の反映の区画）</summary>
public sealed class AnswerEditTests : IDisposable
{
    private readonly string _temp;
    private readonly Paths _paths;

    public AnswerEditTests()
    {
        _temp = Path.Combine(Path.GetTempPath(), "b5_edit_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_temp);
        _paths = new Paths(Path.Combine(_temp, "Bunnagetaro5"));
        AppLog.Init(_paths);
    }

    public void Dispose() { try { Directory.Delete(_temp, true); } catch { } }

    private static void OnSta(Action body) => TestUtil.OnSta(body, 90);

    private sealed class Host : IAnswerHost
    {
        public readonly List<string> Edited = new();
        public string Status = "";
        public bool FollowupSend(string question, bool withImage) => false;
        public void TouchPanelGen() { }
        public void SetStatus(string msg) => Status = msg;
        public Native.RECT? BarRectNow() => null;
        public void PlacePanel(Native.RECT? target = null) { }
        public void PlaceStrip(Native.RECT? barRect) { }
        public bool DeferPanelWhileDragging(Action again) => false;
        public void ResetPanelRun() { }
        public bool RequestPanelShow() => false;
        public bool IsPanelFadingOut() => false;
        public void HidePanelForCapture() { }
        public void HidePanelFade(int ms = WindowMotion.PanelFadeMs, Action? onHidden = null) { }
        public void RequestStripShow() { }
        public void HideStripNow() { }
        public void HideStripFade(int ms = WindowMotion.PanelFadeMs, Action? onHidden = null) { }
        public void AnswerEdited(string newText) => Edited.Add(newText);
    }

    private static AnswerView NewView(Host host, double width = 400, double height = 300)
    {
        TestUtil.EnsureAppResources();
        var v = new AnswerView(host, 6, 90);
        Layout(v, width, height);
        return v;
    }

    private static void Layout(AnswerView v, double width, double height)
    {
        v.Width = width;
        v.Height = height;
        v.Measure(new Size(width, height));
        v.Arrange(new Rect(0, 0, width, height));
        v.UpdateLayout();
        v.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        v.UpdateLayout();
    }

    /// <summary>文書の中の式の部品（右クリックメニューと原文字の Tag を持つもの）を、文書の順に</summary>
    private static List<FrameworkElement> MathEls(AnswerView v) => MathEls(v.Body);

    private static List<FrameworkElement> MathEls(RichTextBox body)
    {
        var res = new List<FrameworkElement>();
        void Walk(object o)
        {
            if (o is FrameworkElement fe && fe.ContextMenu is not null && fe.Tag is string) res.Add(fe);
            if (o is DependencyObject d)
                foreach (var ch in LogicalTreeHelper.GetChildren(d)) Walk(ch);
        }
        Walk(body.Document);
        return res;
    }

    private static MenuItem EditItem(FrameworkElement el)
    {
        el.ContextMenu!.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent));
        return el.ContextMenu.Items.OfType<MenuItem>().First(m => m.Header is string h && (h == "直す…" || h == "Edit…"));
    }

    private static void ClickEdit(FrameworkElement el) => EditItem(el).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

    private static T WithMath<T>(Func<Window?, string, string, string?> f, Func<T> body)
    {
        AnswerView.EditMathOverride = f;
        try { return body(); }
        finally { AnswerView.EditMathOverride = null; }
    }

    private static void AssertGrid(TableGrid a, TableGrid b)
    {
        Assert.Equal(a.Rows, b.Rows);
        Assert.Equal(a.Cols, b.Cols);
        Assert.Equal(a.Cells, b.Cells);
    }

    private static TableGrid OneGrid(string text, bool md = false)
    {
        var parts = TableText.Parse(text, null, parseOtsl: true, parseHtml: true, parseMarkdown: md);
        return Assert.Single(parts.OfType<TablePart>()).Grid;
    }

    private const string Paddle = TableTextTests.PaddleT2;
    private const string Glm = TableTextTests.GlmT4;
    private const string Md = "| A | B |\n| --- | --- |\n| 1 | $a|b$ |\n| x\\|y | 2 |";

    // ---------------- 設定（プリセットごと）

    [Fact]
    public void 設定_既定はON_プリセットごとに持つ_OFFにしたプリセットだけ効く()
    {
        var cfg = new ConfigStore(_paths);
        cfg.Load();
        Assert.True(cfg.Settings.AllowEditAnswer);
        Assert.Contains("allow_edit_answer", ConfigStore.PresetKeys);
        Assert.True(PanelStyle.From(cfg).AllowEditAnswer);
        var ocr = ((JsonArray)cfg.Root["prompts"]!).OfType<JsonObject>().First(p => (string?)p["name"] == "OCR");
        ((JsonObject)ocr["settings"]!)["allow_edit_answer"] = false;
        cfg.Settings.PromptActive = "OCR";
        Assert.False(PanelStyle.From(cfg).AllowEditAnswer);
        cfg.Settings.PromptActive = "翻訳";
        Assert.True(PanelStyle.From(cfg).AllowEditAnswer);   // キーの無いプリセットは ON
    }

    [Fact]
    public void 設定_キーの無い古い設定はONとして読む()
    {
        var old = ConfigStore.DefaultConfig();
        old.Remove("allow_edit_answer");
        foreach (var p in ((JsonArray)old["prompts"]!).OfType<JsonObject>()) (p["settings"] as JsonObject)?.Remove("allow_edit_answer");
        Directory.CreateDirectory(_paths.Root);
        File.WriteAllText(_paths.ConfigJson, old.ToJsonString());
        var cfg = new ConfigStore(_paths);
        cfg.Load();
        foreach (var name in new[] { "OCR", "翻訳", "数式" })
        {
            cfg.Settings.PromptActive = name;
            Assert.True(PanelStyle.From(cfg).AllowEditAnswer);
        }
    }

    [Fact]
    public void 設定ページのスイッチは選んでいるプリセットへ書く()
    {
        OnSta(() =>
        {
            if (Application.Current is null) new App().InitializeComponent();
            var cfg = new ConfigStore(_paths);
            cfg.Load();
            cfg.Settings.ExpertMode = true;
            var page = new Bunnagetaro5.Pages.SettingsPage(cfg, () => { }, _ => { });
            try
            {
                CheckBox? Find(DependencyObject root)
                {
                    if (root is CheckBox c && c.Name == "EditAnswerChk") return c;
                    foreach (var ch in LogicalTreeHelper.GetChildren(root))
                        if (ch is DependencyObject d && Find(d) is { } hit) return hit;
                    return null;
                }
                var chk = Find(page)!;
                Assert.NotNull(chk);
                Assert.True(chk.IsChecked);
                chk.IsChecked = false;
                Assert.False(cfg.EffectiveBool("allow_edit_answer", true));
                chk.IsChecked = true;
                Assert.True(cfg.EffectiveBool("allow_edit_answer", false));
            }
            finally { page.Detach(); }
        });
    }

    [Fact]
    public void 設定がOFFなら右クリックに直すを出さない_プリセットごと()
    {
        OnSta(() =>
        {
            var v = NewView(new Host());
            v.ShowFinal("a $x^2$ b $y$");
            var els = MathEls(v);
            Assert.Equal(2, els.Count);
            Assert.Equal(Visibility.Visible, EditItem(els[0]).Visibility);
            v.ApplyStyle(new PanelStyle("#ffffff", "#202020", 0.65, "", 12, AllowEditAnswer: false), 166, 83);
            els = MathEls(v);
            Assert.All(els, e => Assert.Equal(Visibility.Collapsed, EditItem(e).Visibility));
            v.ApplyStyle(new PanelStyle("#ffffff", "#202020", 0.65, "", 12, AllowEditAnswer: true), 166, 83);
            els = MathEls(v);
            Assert.All(els, e => Assert.Equal(Visibility.Visible, EditItem(e).Visibility));
        });
    }

    [Fact]
    public void OFFのまま直す操作をしても何も変わらない()
    {
        OnSta(() =>
        {
            var host = new Host();
            var v = NewView(host);
            v.ApplyStyle(new PanelStyle("#ffffff", "#202020", 0.65, "", 12, AllowEditAnswer: false), 166, 83);
            v.ShowFinal("a $x$ b");
            WithMath<int>((_, _, _) => "z", () => { ClickEdit(MathEls(v)[0]); return 0; });
            Assert.Equal("a $x$ b", v.ModelText);
            Assert.Empty(host.Edited);
        });
    }

    // ---------------- 式の書き戻し（純粋な関数）

    [Fact]
    public void Splitの区切れ目をつなぐと元の文になる()
    {
        foreach (string s in new[]
        {
            "a $x$ b $x$ c", "$$x$$ \\[y\\] $z$", "値段 $5 と \\$ と $a b$ $$", "前\n$$a\nb$$\n後 \\[ \\] $ $",
            "$x$\n<table><tr><td>$x$</td></tr></table>",
        })
            Assert.Equal(s, string.Concat(MathText.Split(s).Select(g => g.Raw)));
    }

    [Fact]
    public void 同じ式が2回出ても_何番目かの方だけ置き換える()
    {
        string s = "a $x$ b $x$ c $x$";
        Assert.Equal(3, AnswerEdit.CountFormulas(s, null, "$x$"));
        Assert.Equal("a $x$ b $y$ c $x$", AnswerEdit.ReplaceFormula(s, null, "$x$", 1, "$y$"));
        Assert.Equal("a $y$ b $x$ c $x$", AnswerEdit.ReplaceFormula(s, null, "$x$", 0, "$y$"));
        Assert.Null(AnswerEdit.ReplaceFormula(s, null, "$x$", 3, "$y$"));
    }

    [Fact]
    public void 囲みの種類は元のまま戻す_壊れる中身は式と認めない()
    {
        Assert.Equal("$$b$$", AnswerEdit.Rewrap("$$a$$", "b"));
        Assert.Equal("\\[b\\]", AnswerEdit.Rewrap("\\[a\\]", "b"));
        Assert.Equal("$b c$", AnswerEdit.Rewrap("$a$", "b\nc", oneLine: true));
        Assert.True(AnswerEdit.IsSingleFormula("$b$"));
        Assert.False(AnswerEdit.IsSingleFormula("$b$c$"));
        Assert.False(AnswerEdit.IsSingleFormula("$b\nc$"));
        Assert.False(AnswerEdit.IsSingleFormula("$$"));
    }

    // ---------------- 式を直す（解答欄を通して）

    [Fact]
    public void 式を直す_2番目の同じ式だけ変わり_ホストへ直した文が届く()
    {
        OnSta(() =>
        {
            var host = new Host();
            var v = NewView(host);
            v.ShowFinal("a $x$ b $x$ c");
            var els = MathEls(v);
            Assert.Equal(2, els.Count);
            string? seenTex = null;
            WithMath<int>((_, tex, _) => { seenTex = tex; return "y^2"; }, () => { ClickEdit(els[1]); return 0; });
            Assert.Equal("x", seenTex);   // 窓には囲みを外した中身を渡す
            Assert.Equal("a $x$ b $y^2$ c", v.ModelText);
            Assert.Equal("a $x$ b $y^2$ c", Assert.Single(host.Edited));
            Assert.Equal(2, MathEls(v).Count);   // 描き直された
            // 1番目を直す
            WithMath<int>((_, _, _) => "w", () => { ClickEdit(MathEls(v)[0]); return 0; });
            Assert.Equal("a $w$ b $y^2$ c", v.ModelText);
            Assert.Equal(2, host.Edited.Count);
        });
    }

    [Fact]
    public void 式を直す_やめたら何も変わらず_Markdownの変換が効いていても直せる()
    {
        OnSta(() =>
        {
            var host = new Host();
            var v = NewView(host);
            v.ApplyStyle(new PanelStyle("#ffffff", "#202020", 0.65, "", 12, ConvertMarkdown: true), 166, 83);
            v.ShowFinal("**太字** $x$ と $x$\n\n$$x$$");
            var els = MathEls(v);
            Assert.Equal(3, els.Count);
            WithMath<int>((_, _, _) => null, () => { ClickEdit(els[0]); return 0; });
            Assert.Empty(host.Edited);
            WithMath<int>((_, _, _) => "q", () => { ClickEdit(els[1]); return 0; });
            Assert.Equal("**太字** $x$ と $q$\n\n$$x$$", v.ModelText);
            WithMath<int>((_, _, raw) => { Assert.Equal("$$x$$", raw); return "r"; }, () => { ClickEdit(MathEls(v)[2]); return 0; });
            Assert.Equal("**太字** $x$ と $q$\n\n$$r$$", v.ModelText);
        });
    }

    [Fact]
    public void 式を直す_独立行の囲みを保ち_囲みを壊す中身は直さない()
    {
        OnSta(() =>
        {
            var host = new Host();
            var v = NewView(host);
            v.ShowFinal("前\n\\[a\\]\n後 $s$");
            var els = MathEls(v);
            WithMath<int>((_, _, _) => "b", () => { ClickEdit(els[0]); return 0; });
            Assert.Equal("前\n\\[b\\]\n後 $s$", v.ModelText);
            // 文中の式に $ を入れると1つの式でなくなるので、直さない
            WithMath<int>((_, _, _) => "a$b", () => { ClickEdit(MathEls(v)[1]); return 0; });
            Assert.Equal("前\n\\[b\\]\n後 $s$", v.ModelText);
            Assert.Single(host.Edited);
        });
    }

    [Fact]
    public void 表の前後の式と表の中の式_同じ式でも直した所だけ変わる()
    {
        OnSta(() =>
        {
            var host = new Host();
            var v = NewView(host);
            string html = "<table><tr><td>$x$</td><td>2</td></tr></table>";
            v.ShowFinal("$x$\n" + html + "\n$x$");
            var els = MathEls(v);
            Assert.Equal(3, els.Count);   // 前の文・表のセル・後ろの文
            WithMath<int>((_, _, _) => "z", () => { ClickEdit(els[2]); return 0; });
            Assert.Equal("$x$\n" + html + "\n$z$", v.ModelText);
            WithMath<int>((_, _, _) => "c", () => { ClickEdit(MathEls(v)[1]); return 0; });
            var m = v.ModelText;
            Assert.StartsWith("$x$\n", m);
            Assert.EndsWith("\n$z$", m);
            Assert.Contains("<td>$c$</td>", m);
            Assert.Contains("<td>2</td>", m);
            Assert.Equal(2, host.Edited.Count);
        });
    }

    // ---------------- 表の文⇔表

    [Fact]
    public void 表を文に戻して読み直すと同じ表_OTSL_HTML_Markdown()
    {
        foreach (var (text, md) in new[] { (Paddle, false), (Glm, false), (Md, true) })
        {
            var g = OneGrid(text, md);
            var fmt = AnswerEdit.FormatOf(Assert.Single(TableText.Parse(text, null, true, true, md).OfType<TablePart>()).Raw);
            string back = AnswerEdit.GridToText(g, fmt);
            AssertGrid(g, OneGrid(back, md));
            string one = AnswerEdit.GridToText(g, fmt, oneLine: true);
            if (fmt != TableFormat.Markdown)
            {
                Assert.DoesNotContain('\n', one);
                AssertGrid(g, OneGrid(one, md));
            }
        }
    }

    [Fact]
    public void 結合のある表_OTSLの結合の印は元どおりに書く()
    {
        // 行結合と列結合が重なる 2x2 の結合
        string otsl = "<fcel>A<lcel><fcel>B<nl><ucel><xcel><fcel>C<nl><fcel>D<fcel>E<fcel>F<nl>";
        var g = OneGrid(otsl);
        var big = g.Cells.First(c => c.Text == "A");
        Assert.Equal((2, 2), (big.RowSpan, big.ColSpan));
        Assert.Equal(otsl, AnswerEdit.GridToOtsl(g, oneLine: true));
        AssertGrid(g, OneGrid(AnswerEdit.GridToOtsl(g)));
        var edited = AnswerEdit.WithCellTexts(g, g.Cells.Select(c => c.Text == "A" ? "あ\nい" : c.Text).ToList());
        var g2 = OneGrid(AnswerEdit.GridToOtsl(edited));
        Assert.Equal("あ\nい", g2.Cells.First(c => c.RowSpan == 2).Text);
        Assert.Equal(g.Cells.Count, g2.Cells.Count);
        // 空のセルは ecel
        var empty = AnswerEdit.WithCellTexts(g, g.Cells.Select(c => c.Text == "E" ? "" : c.Text).ToList());
        Assert.Contains("<ecel>", AnswerEdit.GridToOtsl(empty));
        AssertGrid(empty, OneGrid(AnswerEdit.GridToOtsl(empty)));
    }

    [Fact]
    public void HTMLの表_結合と見出しが残り_セルの記号は壊れない()
    {
        string html = "<table><tr><th colspan=\"2\">見出し</th></tr><tr><td rowspan=\"2\">a &amp; b</td><td>1 &lt; 2</td></tr><tr><td>x<br>y</td></tr></table>";
        var g = OneGrid(html);
        string back = AnswerEdit.GridToHtml(g);
        AssertGrid(g, OneGrid(back));
        Assert.Contains("colspan=\"2\"", back);
        Assert.Contains("rowspan=\"2\"", back);
        Assert.Contains("<th", back);
    }

    [Fact]
    public void Markdownの表_縦棒と式の中の縦棒を守る()
    {
        var g = OneGrid(Md, md: true);
        Assert.Contains(g.Cells, c => c.Text == "x|y");
        Assert.Contains(g.Cells, c => c.Text == "$a|b$");
        var g2 = AnswerEdit.WithCellTexts(g, g.Cells.Select(c => c.Text == "2" ? "p|q\nr" : c.Text).ToList());
        string back = AnswerEdit.GridToMarkdown(g2);
        Assert.Contains("p\\|q<br>r", back);
        Assert.Contains("$a|b$", back);
        AssertGrid(g2, OneGrid(back, md: true));
    }

    // ---------------- 表を直す（解答欄を通して）

    private static string FullWith(string table) => "前の文です\n" + table + "\n後ろの文です $x$";

    [Theory]
    [InlineData("otsl")]
    [InlineData("html")]
    [InlineData("md")]
    public void 表のセルを直す_答えの文とほかの文が更新される(string kind)
    {
        OnSta(() =>
        {
            string table = kind switch { "otsl" => Paddle, "html" => Glm, _ => Md };
            var host = new Host();
            var v = NewView(host);
            if (kind == "md") v.ApplyStyle(new PanelStyle("#ffffff", "#202020", 0.65, "", 12, ConvertMarkdown: true), 166, 83);
            string full = FullWith(table);
            v.ShowFinal(full);
            Assert.Single(v.Body.Document.Blocks.OfType<Table>());
            var parts0 = TableText.Parse(full, null, true, true, kind == "md");
            var grid0 = parts0.OfType<TablePart>().Single().Grid;
            string target = kind switch { "otsl" => "Sales", "html" => "経費", _ => "x|y" };
            AnswerView.EditTableOverride = (_, g) => g.Cells.Select(c => c.Text == target ? "直した" : c.Text).ToList();
            try { Assert.True(v.EditTableByIndex(0)); }
            finally { AnswerView.EditTableOverride = null; }
            string m = v.ModelText;
            Assert.StartsWith("前の文です\n", m);
            Assert.EndsWith("\n後ろの文です $x$", m);
            Assert.Equal(m, Assert.Single(host.Edited));
            var parts1 = TableText.Parse(m, null, true, true, kind == "md");
            var grid1 = parts1.OfType<TablePart>().Single().Grid;
            Assert.Equal(grid0.Cells.Count, grid1.Cells.Count);
            Assert.Equal(grid0.Cells.Select(c => c.Text == target ? "直した" : c.Text), grid1.Cells.Select(c => c.Text));
            Assert.Equal(grid0.Cells.Select(c => (c.Row, c.Col, c.RowSpan, c.ColSpan, c.IsHeader)), grid1.Cells.Select(c => (c.Row, c.Col, c.RowSpan, c.ColSpan, c.IsHeader)));
            Assert.Single(v.Body.Document.Blocks.OfType<Table>());   // 表のまま描き直された
            Assert.Contains("直した", new TextRange(v.Body.Document.ContentStart, v.Body.Document.ContentEnd).Text);
        });
    }

    [Fact]
    public void 表を直す_やめたら何も変わらない_設定OFFでは開けない()
    {
        OnSta(() =>
        {
            var host = new Host();
            var v = NewView(host);
            v.ShowFinal(FullWith(Paddle));
            AnswerView.EditTableOverride = (_, _) => null;
            try { Assert.False(v.EditTableByIndex(0)); }
            finally { AnswerView.EditTableOverride = null; }
            Assert.Empty(host.Edited);
            v.ApplyStyle(new PanelStyle("#ffffff", "#202020", 0.65, "", 12, AllowEditAnswer: false), 166, 83);
            AnswerView.EditTableOverride = (_, g) => g.Cells.Select(c => "Z").ToList();
            try { Assert.False(v.EditTableByIndex(0)); }
            finally { AnswerView.EditTableOverride = null; }
            Assert.Equal(FullWith(Paddle), v.ModelText);
        });
    }

    [Fact]
    public void 表が2つある時_指した方の表だけ変わる()
    {
        OnSta(() =>
        {
            var host = new Host();
            var v = NewView(host);
            string t = "<table><tr><td>a</td></tr></table>";
            v.ShowFinal(t + "\n中\n" + t);
            Assert.Equal(2, v.Body.Document.Blocks.OfType<Table>().Count());
            AnswerView.EditTableOverride = (_, g) => new[] { "b" };
            try { Assert.True(v.EditTableByIndex(1)); }
            finally { AnswerView.EditTableOverride = null; }
            Assert.Contains("<td>a</td>", v.ModelText.Split("中")[0]);
            Assert.Contains("<td>b</td>", v.ModelText.Split("中")[1]);
        });
    }

    // ---------------- ログ

    [Fact]
    public void ログの条目を直した文へ書き換える_editedが付き_読み直しても残る()
    {
        var store = new LogStore(_paths);
        var e = new JsonObject { ["id"] = "e1", ["ts"] = "2026-11-30 10:00:00", ["text"] = "元 $x$", ["status"] = "ok", ["model"] = "m", ["source"] = "manual" };
        store.InsertAndDump(e);
        Assert.True(store.SetEditedText(e, "直した $y$"));
        Assert.Equal("直した $y$", LogStore.GetStr(e, "text"));
        Assert.True((bool)e["edited"]!);
        var again = new LogStore(_paths);
        again.Load();
        var loaded = again.Entries.First(x => LogStore.GetStr(x, "id") == "e1");
        Assert.Equal("直した $y$", LogStore.GetStr(loaded, "text"));
        Assert.True((bool)loaded["edited"]!);
        // 確定前（pending）の条目は書き換えない
        var p = new JsonObject { ["id"] = "e2", ["pending"] = true, ["text"] = "", ["status"] = "pending" };
        Assert.False(store.SetEditedText(p, "x"));
        Assert.Equal("", LogStore.GetStr(p, "text"));
    }

    // ---------------- 位置の反映の区画

    private static readonly OcrBlock[] Two =
    {
        new("a", 0.10, 0.10, 0.30, 0.10),
        new("b", 0.50, 0.60, 0.40, 0.12),
    };

    [Fact]
    public void 位置の反映_区画の式を直すと親のその行だけ変わり_行数は変わらない()
    {
        OnSta(() =>
        {
            var host = new Host();
            var v = NewView(host);
            v.SetLayout(Two);
            string full = "a $x$ b\nc $x$ d";
            v.ApplyBody(full);
            v.ShowFinal(full);
            Layout(v, 400, 300);
            Assert.True(v.LayoutShown);
            var child = v.LayoutBlocks[1];
            var els = MathEls(child.Body);
            Assert.Single(els);
            WithMath<int>((_, _, _) => "y\nz", () => { ClickEdit(els[0]); return 0; });
            Assert.Equal("a $x$ b\nc $y z$ d", v.ModelText);   // 改行は空白に
            Assert.Equal(2, v.ModelText.Split('\n').Length);
            Assert.Equal("a $x$ b\nc $y z$ d", Assert.Single(host.Edited));
            Assert.Equal("c $y z$ d", v.LayoutTexts[1]);
            Assert.Equal("a $x$ b", v.LayoutTexts[0]);
            Assert.Equal("c $y z$ d", child.ModelText);
        });
    }

    [Fact]
    public void 位置の反映_区画の表を直すと1行のまま親へ戻る()
    {
        OnSta(() =>
        {
            var host = new Host();
            var v = NewView(host);
            v.SetLayout(Two);
            string tbl = "<fcel>A<fcel>B<nl><fcel>1<fcel>2<nl>";
            string full = "前の行\n" + tbl;
            v.ApplyBody(full);
            v.ShowFinal(full);
            Layout(v, 400, 300);
            var child = v.LayoutBlocks[1];
            Assert.Single(child.Body.Document.Blocks.OfType<Table>());
            AnswerView.EditTableOverride = (_, g) => g.Cells.Select(c => c.Text == "2" ? "二\n行" : c.Text).ToList();
            try { Assert.True(child.EditTableByIndex(0)); }
            finally { AnswerView.EditTableOverride = null; }
            var lines = v.ModelText.Split('\n');
            Assert.Equal(2, lines.Length);
            Assert.Equal("前の行", lines[0]);
            Assert.Contains("<fcel>二\\n行", lines[1]);
            Assert.Equal(v.ModelText, Assert.Single(host.Edited));
            Assert.Single(child.Body.Document.Blocks.OfType<Table>());
        });
    }

    // ---------------- 英語

    [Fact]
    public void 英語の表示_メニューと窓の題名()
    {
        OnSta(() =>
        {
            Lang.Set(Lang.En);
            try
            {
                var v = NewView(new Host());
                v.ShowFinal("a $x$\n" + Glm);
                var el = MathEls(v).First();
                Assert.Equal("Edit…", EditItem(el).Header);
                var tblItem = v.Body.ContextMenu!.Items.OfType<MenuItem>().Select(m => m.Header as string).ToList();
                Assert.Contains("Edit table…", tblItem);
                Assert.Equal("Edit formula", new EditMathWindow(null, "x", "$x$").Title);
                Assert.Equal("Edit table", new EditTableWindow(null, OneGrid(Glm)).Title);
            }
            finally { Lang.Set(Lang.Ja); }
        });
    }

    [Fact]
    public void 日本語の表示_メニューと窓の題名_式の窓のOKは囲みが壊れる中身で無効()
    {
        OnSta(() =>
        {
            Lang.Set(Lang.Ja);
            var v = NewView(new Host());
            v.ShowFinal("a $x$\n" + Glm);
            Assert.Equal("直す…", EditItem(MathEls(v).First()).Header);
            Assert.Contains("表を直す…", v.Body.ContextMenu!.Items.OfType<MenuItem>().Select(m => m.Header as string));
            var w = new EditMathWindow(null, "x", "$x$");
            Assert.Equal("式を直す", w.Title);
            Assert.True(w.Wrappable);
            Assert.Equal("表を直す", new EditTableWindow(null, OneGrid(Glm)).Title);
            var bad = new EditMathWindow(null, "a$b", "$x$");
            Assert.False(bad.Wrappable);
        });
    }

    // ---------------- 直している間は解答欄へそのまま反映（見本の欄は無い）

    [Fact]
    public void 式_打っている間は解答欄へ反映しログへは知らせず_やめたら元へ戻る()
    {
        OnSta(() =>
        {
            var host = new Host();
            var v = NewView(host);
            v.ShowFinal("a $x$ b $x$ c");
            var els = MathEls(v);
            string? during1 = null, during2 = null;
            AnswerView.EditMathLiveOverride = live =>
            {
                live("y");
                during1 = v.ModelText;
                live("z");
                during2 = v.ModelText;
                return null;   // やめる
            };
            try { ClickEdit(els[1]); }
            finally { AnswerView.EditMathLiveOverride = null; }
            Assert.Equal("a $x$ b $y$ c", during1);   // 押した方（2番目）だけが変わって見える
            Assert.Equal("a $x$ b $z$ c", during2);
            Assert.Equal("a $x$ b $x$ c", v.ModelText);   // やめたら元へ
            Assert.Empty(host.Edited);                    // ログへは知らせない
        });
    }

    [Fact]
    public void 式_打っている間に反映して_OKで確定しログへ1回だけ知らせる()
    {
        OnSta(() =>
        {
            var host = new Host();
            var v = NewView(host);
            v.ShowFinal("a $x$ b");
            AnswerView.EditMathLiveOverride = live => { live("y"); live("w"); return @"\mathbf{u}"; };
            try { ClickEdit(MathEls(v)[0]); }
            finally { AnswerView.EditMathLiveOverride = null; }
            Assert.Equal(@"a $\mathbf{u}$ b", v.ModelText);
            Assert.Equal(@"a $\mathbf{u}$ b", Assert.Single(host.Edited));
        });
    }

    [Fact]
    public void 表_打っている間は解答欄の表へ反映し_やめたら元へ戻り_OKで確定する()
    {
        OnSta(() =>
        {
            var host = new Host();
            var v = NewView(host);
            string full = FullWith(Glm);
            v.ShowFinal(full);
            string? during = null;
            AnswerView.EditTableLiveOverride = live =>
            {
                var g = TableText.Parse(full, null, true, true, false).OfType<TablePart>().Single().Grid;
                live(g.Cells.Select(c => c.Text == "経費" ? "途中" : c.Text).ToList());
                during = v.ModelText;
                return null;
            };
            try { Assert.False(v.EditTableByIndex(0)); }
            finally { AnswerView.EditTableLiveOverride = null; }
            Assert.Contains("途中", during);
            Assert.Single(v.Body.Document.Blocks.OfType<Table>());
            Assert.Equal(full, v.ModelText);
            Assert.Empty(host.Edited);

            AnswerView.EditTableLiveOverride = live =>
            {
                var g = TableText.Parse(full, null, true, true, false).OfType<TablePart>().Single().Grid;
                var t = g.Cells.Select(c => c.Text == "経費" ? "直した" : c.Text).ToList();
                live(t);
                return t;
            };
            try { Assert.True(v.EditTableByIndex(0)); }
            finally { AnswerView.EditTableLiveOverride = null; }
            Assert.Contains("直した", v.ModelText);
            Assert.Equal(v.ModelText, Assert.Single(host.Edited));
        });
    }

    [Theory]
    [InlineData(100, 100, 200, 40, 108 + 40)]     // 下に入る → 式のすぐ下
    [InlineData(100, 900, 200, 40, 900 - 8 - 240)] // 下に入らない → 上
    public void 窓は直している物に重ならない所へ置く(double x, double y, double w, double h, double wantTop)
    {
        var screen = new Rect(0, 0, 1920, 1040);
        var (left, top) = EditPlacement.Compute(new Rect(x, y, w, h), 520, 240, screen);
        Assert.Equal(x, left);
        Assert.Equal(wantTop, top);
        var r = new Rect(x, y, w, h);
        Assert.False(new Rect(left, top, 520, 240).IntersectsWith(r));
    }

    [Fact]
    public void 窓は上にも下にも入らない時は画面の下の端に寄せ_右の端からはみ出さない()
    {
        var screen = new Rect(0, 0, 1920, 1040);
        var (left, top) = EditPlacement.Compute(new Rect(1800, 100, 100, 900), 520, 240, screen);
        Assert.Equal(1920 - 520, left);
        Assert.Equal(1040 - 240, top);
    }

    // ---------------- J160 描けない理由

    [Fact]
    public void J160_KaTeXの理由の文を_見せる理由と場所に分ける()
    {
        var (r, st, len) = MathRenderer.ParseKatexError("KaTeX parse error: Undefined control sequence: \\foo at position 5: a + \\̲f̲o̲o̲{x}");
        Assert.Equal("Undefined control sequence: \\foo at position 5", r);
        Assert.Equal(4, st);
        Assert.Equal(4, len);
        var (r2, st2, _) = MathRenderer.ParseKatexError("KaTeX parse error: Expected '}', got 'EOF' at end of input: \frac{a");
        Assert.StartsWith("Expected '}'", r2);
        Assert.Null(st2);   // 場所が無ければ何も選ばない
    }

    [Fact]
    public void J160_WpfMathの時は_WpfMathの理由を出す()
    {
        OnSta(() =>
        {
            var v = NewView(new Host());
            Assert.False(MathRenderer.Active);
            var bad = v.CanRenderAsync(@"\foo{x}", false).GetAwaiter().GetResult();
            Assert.False(bad.Ok);
            Assert.False(string.IsNullOrWhiteSpace(bad.Reason));
            Assert.Null(bad.SelStart);   // WpfMath は場所を言わない
            Assert.True(v.CanRenderAsync(@"\frac{a}{b}", false).GetAwaiter().GetResult().Ok);
        });
    }

    // ---------------- J161 描けなかった式も直せる（赤い波線・右クリック「直す…」）

    /// <summary>文書の中の、描けずに文字のまま出ている式の Run（波線と右クリックメニューを持つもの）を、文書の順に</summary>
    private static List<Run> BrokenRuns(RichTextBox body)
    {
        var res = new List<Run>();
        void Walk(object o)
        {
            if (o is Run r && r.ContextMenu is not null && r.TextDecorations.Count > 0) res.Add(r);
            if (o is DependencyObject d)
                foreach (var ch in LogicalTreeHelper.GetChildren(d)) Walk(ch);
        }
        Walk(body.Document);
        return res;
    }

    private static MenuItem RunEditItem(Run r)
    {
        r.ContextMenu!.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent));
        return r.ContextMenu.Items.OfType<MenuItem>().First(m => m.Header is string h && (h == "直す…" || h == "Edit…"));
    }

    [Fact]
    public void J161_描けない式は赤い波線と直すが付き_同じ式が2つあっても押した2つ目だけ直る()
    {
        OnSta(() =>
        {
            var host = new Host();
            var v = NewView(host);
            v.ShowFinal(@"a $\foo{x}$ b $\foo{x}$ c $y$");
            var broken = BrokenRuns(v.Body);
            Assert.Equal(2, broken.Count);   // 描ける $y$ には付かない
            Assert.All(broken, r => Assert.Same(AnswerView.RedWavyUnderline, r.TextDecorations));
            Assert.All(broken, r => Assert.Equal(@"$\foo{x}$", r.Text));   // コピーの中身は原文字のまま
            Assert.Equal(Visibility.Visible, RunEditItem(broken[1]).Visibility);
            WithMath<int>((_, tex, raw) =>
            {
                Assert.Equal(@"\foo{x}", tex);
                Assert.Equal(@"$\foo{x}$", raw);
                return @"\frac{x}{2}";
            }, () => { RunEditItem(broken[1]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); return 0; });
            Assert.Equal(@"a $\foo{x}$ b $\frac{x}{2}$ c $y$", v.ModelText);   // 2つ目だけ
            Assert.Equal(v.ModelText, Assert.Single(host.Edited));
            Assert.Single(BrokenRuns(v.Body));   // 1つ目は描けないまま
        });
    }

    [Fact]
    public void J161_設定がOFFなら描けない式にも直すを出さない()
    {
        OnSta(() =>
        {
            var host = new Host();
            var v = NewView(host);
            v.ShowFinal(@"a $\foo{x}$ b");
            var r = Assert.Single(BrokenRuns(v.Body));
            Assert.Equal(Visibility.Visible, RunEditItem(r).Visibility);
            v.ApplyStyle(new PanelStyle("#ffffff", "#202020", 0.65, "", 12, AllowEditAnswer: false), 166, 83);
            r = Assert.Single(BrokenRuns(v.Body));
            Assert.Equal(Visibility.Collapsed, RunEditItem(r).Visibility);
            WithMath<int>((_, _, _) => "z", () => { r.ContextMenu!.Items.OfType<MenuItem>().Last().RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); return 0; });
            Assert.Equal(@"a $\foo{x}$ b", v.ModelText);
            Assert.Empty(host.Edited);
        });
    }

    [Fact]
    public void J161_表のセルの中の描けない式も直せる()
    {
        OnSta(() =>
        {
            var host = new Host();
            var v = NewView(host);
            v.ShowFinal(@"<table><tr><td>$x$</td><td>$\foo{x}$ と $\foo{x}$</td></tr></table>");
            var broken = BrokenRuns(v.Body);
            Assert.Equal(2, broken.Count);
            WithMath<int>((_, _, _) => "b", () => { RunEditItem(broken[1]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); return 0; });
            Assert.Contains(@"$\foo{x}$ と $b$", v.ModelText);
            Assert.Equal(v.ModelText, Assert.Single(host.Edited));
        });
    }

    [Fact]
    public void J161_波線は本当に赤い線が文字の下に描かれる()
    {
        OnSta(() =>
        {
            var tb = new TextBlock { Text = "WWWWWWWW", FontSize = 20, Foreground = System.Windows.Media.Brushes.White };
            tb.TextDecorations = AnswerView.RedWavyUnderline;
            tb.Measure(new Size(300, 60));
            tb.Arrange(new Rect(0, 0, 300, 60));
            var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(300, 60, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            rtb.Render(tb);
            var px = new byte[300 * 60 * 4];
            rtb.CopyPixels(px, 300 * 4, 0);
            int red = 0;
            for (int i = 0; i < px.Length; i += 4)
                if (px[i + 2] > 150 && px[i + 1] < 120 && px[i] < 120 && px[i + 3] > 100) red++;
            Assert.True(red > 20, "赤い画素が描かれていない: " + red);
        });
    }

    // ---------------- J165 直す窓の欄では、まちがいの所を選ばずに赤い波線で示す

    [Fact]
    public void J165_まちがいの所は選ばずに欄の中へ赤い波線_打つと消えて確かめ直すとまた引く()
    {
        OnSta(() =>
        {
            // "\foo" が入っていれば、その4文字が悪いと言う（KaTeX を使わない差し込み）
            static Task<RenderCheck> Check(string t)
            {
                int i = t.IndexOf(@"\foo", StringComparison.Ordinal);
                return Task.FromResult(i < 0 ? new RenderCheck(true) : new RenderCheck(false, "Undefined control sequence", i, 4));
            }
            var w = new EditMathWindow(null, @"\foo{x} + y", @"$\foo{x} + y$", null, null, Check);
            w.Show();
            try
            {
                w.CheckRenderForTest().GetAwaiter().GetResult();
                Assert.Equal((0, 4), w.ErrorMark);
                // 打っている途中に止まっても選ばない（続けて打った字でまちがいの所が消えない）
                w.Box.Focus();
                w.Box.CaretIndex = w.Box.Text.Length;
                Assert.Equal(0, w.Box.SelectionLength);
                Assert.Equal(w.Box.Text.Length, w.Box.CaretIndex);

                // 波線が本当に欄の文字の下に赤く描かれる
                w.UpdateLayout();
                Assert.True(RedPixels(w) > 10);

                // 打つと消え、確かめ直すとずれた所に引き直す
                w.Box.Text = @"a + \foo{x} + y";
                Assert.Null(w.ErrorMark);
                w.Box.CaretIndex = w.Box.Text.Length;
                w.CheckRenderForTest().GetAwaiter().GetResult();
                Assert.Equal((4, 4), w.ErrorMark);
                Assert.Equal(0, w.Box.SelectionLength);

                // 描けるようになったら消える
                w.Box.Text = "a + y";
                w.CheckRenderForTest().GetAwaiter().GetResult();
                Assert.Null(w.ErrorMark);
                w.UpdateLayout();
                Assert.Equal(0, RedPixels(w));
            }
            finally { w.Close(); }
        });
    }

    [Fact]
    public void J166_直す窓の欄の右クリックは切り取りコピー貼り付けだけ_再変換の候補を出さない()
    {
        OnSta(() =>
        {
            var m = new EditMathWindow(null, @"\frac{a}{b}", @"$\frac{a}{b}$");
            var t = new EditTableTextWindow(null, "<table>", "x", null, null, _ => (false, "x"));
            var grid = TableText.Parse(FixedHtml).OfType<TablePart>().Single().Grid;
            var c = new EditTableWindow(null, grid);   // J167: 表のセルの窓も同じ
            foreach (var box in new[] { m.Box, t.Box }.Concat(c.Boxes))
            {
                var items = box.ContextMenu!.Items.OfType<MenuItem>().ToList();
                Assert.Equal(new[] { ApplicationCommands.Cut, ApplicationCommands.Copy, ApplicationCommands.Paste },
                    items.Select(i => (RoutedUICommand)i.Command));
                Assert.All(items, i => Assert.Same(box, i.CommandTarget));
                box.Select(0, 2);
                Assert.True(ApplicationCommands.Copy.CanExecute(null, box));   // 選んだ字に効く
            }
            m.Close();
            t.Close();
            c.Close();
        });
    }

    /// <summary>窓を絵にして、赤い（波線の色 #E53935 に近い）画素を数える。「描けません」の文字の色（Firebrick）は数えない</summary>
    private static int RedPixels(EditMathWindow w)
    {
        var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(Math.Max(1, (int)w.ActualWidth), Math.Max(1, (int)w.ActualHeight), 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        rtb.Render(w);
        var px = new byte[rtb.PixelWidth * rtb.PixelHeight * 4];
        rtb.CopyPixels(px, rtb.PixelWidth * 4, 0);
        int red = 0;
        for (int i = 0; i < px.Length; i += 4)
            if (px[i + 2] > 200 && px[i + 1] < 120 && px[i] < 120) red++;
        return red;
    }

    // ---------------- J162 直している間も窓を動かせる（モードレス・付いて動く・やめる扱いで閉じる）

    /// <summary>index 番目の式の「直す…」を押して、本物の直す窓（モードレス）を開く</summary>
    private static EditMathWindow OpenMathWindow(AnswerView v, int index = 0)
    {
        ClickEdit(MathEls(v)[index]);
        Assert.NotNull(EditSessions.Active);
        return (EditMathWindow)EditSessions.Active!.Win;
    }

    private static void TypeAndTick(EditMathWindow w, string tex)
    {
        w.Box.Text = tex;
        w.Tick().GetAwaiter().GetResult();   // 打つのが止まった時の処理（反映と描けるかの確かめ）
    }

    [Fact]
    public void J162_直す窓はモードレス_開いたままメソッドが戻り_2つ目を開こうとすると前の窓を前に出す()
    {
        OnSta(() =>
        {
            EditSessions.ResetForTests();
            var host = new Host();
            var v = NewView(host);
            v.ShowFinal("a $x$ b $y$");
            try
            {
                var w = OpenMathWindow(v);   // ShowDialog ならここで閉じるまで戻らない
                Assert.True(w.IsVisible);
                Assert.True(v.EditWindowOpen);
                Assert.Empty(host.Edited);
                TypeAndTick(w, @"\frac{a}{b}");
                Assert.Equal(@"a $\frac{a}{b}$ b $y$", v.ModelText);   // 開いたまま解答欄へ反映
                // 開いている間に、もう1つの式の「直す…」を押しても窓は増えない（前の窓が残る）
                var first = EditSessions.Active;
                ClickEdit(MathEls(v)[1]);
                Assert.Same(first, EditSessions.Active);
                // OK で確定: ログへ1回だけ知らせ、窓の管理は空になる
                w.Accept();
                Assert.Null(EditSessions.Active);
                Assert.False(v.EditWindowOpen);
                Assert.Equal(@"a $\frac{a}{b}$ b $y$", Assert.Single(host.Edited));
            }
            finally { EditSessions.ResetForTests(); }
        });
    }

    [Fact]
    public void J162_窓のやめるで解答欄は元に戻りホストへは知らせない()
    {
        OnSta(() =>
        {
            EditSessions.ResetForTests();
            var host = new Host();
            var v = NewView(host);
            v.ShowFinal("a $x$ b");
            try
            {
                var w = OpenMathWindow(v);
                TypeAndTick(w, "zz");
                Assert.Equal("a $zz$ b", v.ModelText);
                w.Close();   // 閉じるボタン・Esc と同じ（ResultTex は null のまま）
                Assert.Equal("a $x$ b", v.ModelText);
                Assert.Empty(host.Edited);
                Assert.Null(EditSessions.Active);
            }
            finally { EditSessions.ResetForTests(); }
        });
    }

    [Fact]
    public void J162_新しい答えに入れ替わったら_やめる扱いで窓を閉じ_新しい答えをそのまま見せる()
    {
        OnSta(() =>
        {
            EditSessions.ResetForTests();
            var host = new Host();
            var v = NewView(host);
            v.ShowFinal("a $x$ b");
            try
            {
                var w = OpenMathWindow(v);
                TypeAndTick(w, "zz");
                bool closed = false;
                w.Closed += (_, _) => closed = true;
                v.ShowFinal("別の答え $q$");   // 新しい答えに入れ替わる
                Assert.True(closed);
                Assert.Null(EditSessions.Active);
                Assert.False(v.EditWindowOpen);
                Assert.Equal("別の答え $q$", v.ModelText);   // 古い直しで上書きされない
                Assert.Empty(host.Edited);                    // ログは更新しない
            }
            finally { EditSessions.ResetForTests(); }
        });
    }

    [Fact]
    public void J162_新しいぶん投げの開始_ResetRun_でも窓を閉じる()
    {
        OnSta(() =>
        {
            EditSessions.ResetForTests();
            var host = new Host();
            var v = NewView(host);
            v.ShowFinal("a $x$ b");
            try
            {
                var w = OpenMathWindow(v);
                TypeAndTick(w, "zz");
                v.ResetRun();
                Assert.Null(EditSessions.Active);
                Assert.Equal("", v.ModelText);
                Assert.Empty(host.Edited);
            }
            finally { EditSessions.ResetForTests(); }
        });
    }

    [Fact]
    public void J162_解答欄が隠れたら窓を閉じて元の答えへ戻す_ただしキャプチャ窓を引いている間の隠れは閉じない()
    {
        OnSta(() =>
        {
            EditSessions.ResetForTests();
            var host = new Host();
            var v = NewView(host);
            var hostWin = new Window { Width = 420, Height = 320, Left = -9000, Top = 100, ShowInTaskbar = false, Content = v };
            hostWin.Show();
            try
            {
                v.ShowFinal("a $x$ b");
                var w = OpenMathWindow(v);
                Assert.Same(hostWin, w.Owner);
                TypeAndTick(w, "zz");
                Assert.Equal("a $zz$ b", v.ModelText);

                // 引いている間の一時的な隠れ: 閉じない
                EditSessions.PanelHiddenByDrag = true;
                hostWin.Hide();
                Assert.True(v.EditWindowOpen);
                Assert.Equal("a $zz$ b", v.ModelText);
                EditSessions.PanelHiddenByDrag = false;
                hostWin.Show();

                // ふつうに隠れた: やめる扱い（元の答えへ戻す。ログへは知らせない）
                hostWin.Hide();
                Assert.False(v.EditWindowOpen);
                Assert.Null(EditSessions.Active);
                Assert.Equal("a $x$ b", v.ModelText);
                Assert.Empty(host.Edited);
            }
            finally { EditSessions.ResetForTests(); hostWin.Close(); }
        });
    }

    [Fact]
    public void J162_キャプチャ窓を動かすと直す窓も同じだけ動く_動き量の計算()
    {
        // 物理pxを窓の倍率（1 DIP あたりの画素数）で DIP に直す
        Assert.Equal((40.0, -30.0), EditSessions.OffsetDip(40, -30, 1.0));
        Assert.Equal((32.0, -24.0), EditSessions.OffsetDip(40, -30, 1.25));
        OnSta(() =>
        {
            EditSessions.ResetForTests();
            var host = new Host();
            var v = NewView(host);
            v.ShowFinal("a $x$ b");
            try
            {
                var w = OpenMathWindow(v);
                double scale = System.Windows.Media.VisualTreeHelper.GetDpi(w).DpiScaleX;
                double l0 = w.Left, t0 = w.Top;
                // 動かした: 左上の動き量だけ付いていく
                EditSessions.ResetCaptureRect(new Native.RECT { Left = 100, Top = 200, Right = 500, Bottom = 500 });
                EditSessions.OnCaptureRect(new Native.RECT { Left = 140, Top = 170, Right = 540, Bottom = 470 });
                Assert.Equal(l0 + 40 / scale, w.Left, 3);
                Assert.Equal(t0 - 30 / scale, w.Top, 3);
                // 右・下の縁を引いて大きさだけ変えた（左上は動かない）: 動かない
                EditSessions.OnCaptureRect(new Native.RECT { Left = 140, Top = 170, Right = 700, Bottom = 800 });
                Assert.Equal(l0 + 40 / scale, w.Left, 3);
                // 左の縁を引いた（左上が動く）: その分だけ付いていく
                EditSessions.OnCaptureRect(new Native.RECT { Left = 120, Top = 170, Right = 700, Bottom = 800 });
                Assert.Equal(l0 + 20 / scale, w.Left, 3);
                // 最小化された窓（-32000）には付いていかない。戻った時も元の位置なので動かない
                EditSessions.OnCaptureRect(new Native.RECT { Left = -32000, Top = -32000, Right = -31600, Bottom = -31700 });
                Assert.Equal(l0 + 20 / scale, w.Left, 3);
                EditSessions.OnCaptureRect(new Native.RECT { Left = 120, Top = 170, Right = 700, Bottom = 800 });
                Assert.Equal(l0 + 20 / scale, w.Left, 3);
                Assert.Equal(t0 - 30 / scale, w.Top, 3);
            }
            finally { EditSessions.ResetForTests(); }
        });
    }

    [Fact]
    public void J162_WindowPlacerにつなぐと_キャプチャ窓のMovingで直す窓が付いて動き_外すと動かない()
    {
        OnSta(() =>
        {
            EditSessions.ResetForTests();
            TestUtil.EnsureAppResources();
            var cfg = new ConfigStore(_paths);
            cfg.Load();
            cfg.Settings.CaptureX = -10000;
            cfg.Settings.CaptureY = 100;
            cfg.Settings.CaptureWidth = 400;
            cfg.Settings.CaptureHeight = 300;
            var cap = new CaptureWindow(cfg, _ => { });
            cap.Show();
            var host = new Host();
            var v = NewView(host);
            v.ShowFinal("a $x$ b");
            using var placer = new WindowPlacer(cfg);
            try
            {
                placer.Attach(cap, null, null, null);
                var w = OpenMathWindow(v);
                double scale = System.Windows.Media.VisualTreeHelper.GetDpi(w).DpiScaleX;
                var hwnd = new System.Windows.Interop.WindowInteropHelper(cap).Handle;
                Native.GetWindowRect(hwnd, out var rc);
                double l0 = w.Left, t0 = w.Top;
                var moved = new Native.RECT { Left = rc.Left + 60, Top = rc.Top + 25, Right = rc.Right + 60, Bottom = rc.Bottom + 25 };
                cap.Moving!(moved);   // 窓が動く直前にこれから行く矩形を渡す（ダミー枠で引いている間もこれが来る）
                Assert.Equal(l0 + 60 / scale, w.Left, 3);
                Assert.Equal(t0 + 25 / scale, w.Top, 3);
                placer.Detach();      // つなぎを外したら付いて動かない
                var moved2 = new Native.RECT { Left = moved.Left + 100, Top = moved.Top, Right = moved.Right + 100, Bottom = moved.Bottom };
                cap.Moving?.Invoke(moved2);
                Assert.Equal(l0 + 60 / scale, w.Left, 3);
            }
            finally { EditSessions.ResetForTests(); cap.Close(); }
        });
    }

    // ---------------- J163 表として読めなかった表も直せる（赤い波線・右クリック「表を直す…」・元の文字を直す窓）

    private const string BrokenHtml = "前の文\n<table><tr><td>a</td><td>b</td>";   // </table> が無い
    private const string FixedHtml = "<table><tr><td>a</td><td>b</td></tr></table>";
    private const string BrokenOtsl = "<fcel>名前<fcel>値<nl><fcel>あ<nl>";   // 行ごとのセル数がそろわない

    /// <summary>文書の中の、読めなかった表の元の文字の Run（波線と「表を直す…」を持つもの）を、文書の順に</summary>
    private static List<Run> BrokenTableRuns(RichTextBox body)
    {
        var res = new List<Run>();
        void Walk(object o)
        {
            if (o is Run r && r.TextDecorations.Count > 0 && r.ContextMenu is { } m
                && m.Items.OfType<MenuItem>().Any(i => i.Header is string h && (h == "表を直す…" || h == "Edit table…")))
                res.Add(r);
            if (o is DependencyObject d)
                foreach (var ch in LogicalTreeHelper.GetChildren(d)) Walk(ch);
        }
        Walk(body.Document);
        return res;
    }

    private static MenuItem TableTextItem(Run r)
    {
        r.ContextMenu!.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent));
        return r.ContextMenu.Items.OfType<MenuItem>().First(m => m.Header is string h && (h == "表を直す…" || h == "Edit table…"));
    }

    private static void ClickTableText(Run r) => TableTextItem(r).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

    [Fact]
    public void J163_読めなかった表の解析_元の文字の範囲と理由が出る_markBrokenを付けない時は今まで通り()
    {
        // HTML: 閉じていない
        var p = TableText.Parse(BrokenHtml, null, true, true, false, markBroken: true);
        Assert.Equal(2, p.Count);
        Assert.Equal("前の文", Assert.IsType<TextPart>(p[0]).Text);
        var b = Assert.IsType<TextPart>(p[1]);
        Assert.Equal("<table><tr><td>a</td><td>b</td>", b.Text);
        Assert.False(string.IsNullOrEmpty(b.BrokenError));
        Assert.True(TableText.HasBroken(p));
        // 付けない時は文字のまま 1つ（印は付かない）
        var q = TableText.Parse(BrokenHtml, null, true, true, false);
        Assert.False(TableText.HasBroken(q));
        Assert.All(q, x => Assert.Null(Assert.IsType<TextPart>(x).BrokenError));
        // OTSL: 行ごとのセル数がそろわない（理由は OtslToGrid の文）
        var o = TableText.Parse(BrokenOtsl, null, true, true, false, markBroken: true);
        var ob = Assert.IsType<TextPart>(Assert.Single(o));
        Assert.Equal(BrokenOtsl, ob.Text);
        Assert.Contains(Lang.T("行ごとのセル数", "row cell counts"), ob.BrokenError);
        // Markdown: 見出しと区切りの列の数が違う
        const string md = "| A | B |\n| --- |\n| 1 | 2 |";
        Assert.False(TableText.HasBroken(TableText.Parse(md, null, true, true, true)));
        Assert.True(TableText.HasBroken(TableText.Parse(md, null, true, true, true, markBroken: true)));
        // 読める表は印を付けない
        Assert.False(TableText.HasBroken(TableText.Parse(FixedHtml, null, true, true, false, markBroken: true)));
        // 読めるかの確かめ
        Assert.True(TableText.CheckTable(FixedHtml, true, true, false).Ok);
        var bad = TableText.CheckTable(BrokenHtml, true, true, false);
        Assert.False(bad.Ok);
        Assert.False(string.IsNullOrEmpty(bad.Error));
        var plain = TableText.CheckTable("ただの文字", true, true, false);
        Assert.False(plain.Ok);
        Assert.False(string.IsNullOrEmpty(plain.Error));
    }

    [Fact]
    public void J164_読めなかった表のまちがいの印は種類ごとにその所だけ_場所が無い時は印なし()
    {
        string Mark(TextPart p) => p.Text.Substring(p.MarkStart, p.MarkLength);
        // HTML が閉じていない: 始まりの <table ...>
        var h = TableText.Parse("前\n<table border=\"1\"><tr><td>a</td>", null, true, true, false, markBroken: true)
            .OfType<TextPart>().Single(x => x.BrokenError is not null);
        Assert.Equal("<table border=\"1\">", Mark(h));
        // Markdown の列の数が合わない: 区切りの行
        var m = TableText.Parse("| A | B |\n| --- |\n| 1 | 2 |", null, true, true, true, markBroken: true)
            .OfType<TextPart>().Single(x => x.BrokenError is not null);
        Assert.Equal("| --- |", Mark(m));
        // OTSL の最後の行が閉じていない: 最後の <nl> の後ろ
        var o = TableText.Parse("<fcel>a<fcel>b<nl> <fcel>c<fcel>d", null, true, true, false, markBroken: true)
            .OfType<TextPart>().Single(x => x.BrokenError is not null);
        Assert.Equal("<fcel>c<fcel>d", Mark(o));
        // 行ごとのセル数がそろわない: どこが悪いかは言えないので印なし（全体に波線）
        var n = Assert.IsType<TextPart>(Assert.Single(TableText.Parse(BrokenOtsl, null, true, true, false, markBroken: true)));
        Assert.Equal(0, n.MarkLength);
        OnSta(() =>
        {
            var v = NewView(new Host());
            v.ShowFinal(BrokenOtsl);
            Assert.Equal(BrokenOtsl, string.Concat(BrokenTableRuns(v.Body).Select(r => r.Text)));
        });
    }

    [Fact]
    public void J163_読めなかった表は赤い波線と表を直すが付き_読めた表には付かない()
    {
        OnSta(() =>
        {
            var host = new Host();
            var v = NewView(host);
            v.ShowFinal(BrokenHtml);
            var runs = BrokenTableRuns(v.Body);
            Assert.Single(runs);
            Assert.Same(AnswerView.RedWavyUnderline, runs[0].TextDecorations);
            Assert.Equal("<table>", runs[0].Text);   // 波線は閉じていない表の始まりだけ（J164）
            // 元の文字は全部そのまま出ていて、波線の無い所を右クリックしても「表を直す…」が出る
            var para = v.Body.Document.Blocks.OfType<Paragraph>().Single(p => p.Inlines.Contains(runs[0]));
            var plain = para.Inlines.OfType<Run>().Where(r => r.TextDecorations.Count == 0).ToList();
            Assert.Equal("<table><tr><td>a</td><td>b</td>", string.Concat(para.Inlines.OfType<Run>().Select(r => r.Text)));
            Assert.Equal("<tr><td>a</td><td>b</td>", Assert.Single(plain).Text);
            Assert.Equal(Visibility.Visible, TableTextItem(plain[0]).Visibility);
            Assert.Equal(Visibility.Visible, TableTextItem(runs[0]).Visibility);
            Assert.Equal("前の文\n<table><tr><td>a</td><td>b</td>", v.ModelText);

            var v2 = NewView(new Host());
            v2.ShowFinal(FullWith(Glm));   // 読める表: セルの窓で直す今まで通り
            Assert.Empty(BrokenTableRuns(v2.Body));
            Assert.Single(v2.Body.Document.Blocks.OfType<Table>());

            // 設定 OFF: 「表を直す…」を出さない
            v.ApplyStyle(new PanelStyle("#ffffff", "#202020", 0.65, "", 12, AllowEditAnswer: false), 166, 83);
            runs = BrokenTableRuns(v.Body);
            Assert.Single(runs);
            Assert.Equal(Visibility.Collapsed, TableTextItem(runs[0]).Visibility);
        });
    }

    [Fact]
    public void J163_元の文字を直して読めるようになると表になる_書き戻しはその所だけ_ログへ1回()
    {
        OnSta(() =>
        {
            var host = new Host();
            var v = NewView(host);
            v.ShowFinal("前の文 $x$\n" + BrokenHtml);
            var r = BrokenTableRuns(v.Body).Single();
            string? seenText = null, seenErr = null;
            AnswerView.EditTableTextOverride = (_, text, err) => { seenText = text; seenErr = err; return FixedHtml; };
            try { ClickTableText(r); }
            finally { AnswerView.EditTableTextOverride = null; }
            Assert.Equal("<table><tr><td>a</td><td>b</td>", seenText);
            Assert.False(string.IsNullOrEmpty(seenErr));                  // 読めなかった理由が窓へ渡る
            Assert.Equal("前の文 $x$\n前の文\n" + FixedHtml, v.ModelText);   // 表の元の文字の所だけが置き換わる
            Assert.Single(v.Body.Document.Blocks.OfType<Table>());           // 解答欄は本物の表になる
            Assert.Empty(BrokenTableRuns(v.Body));
            Assert.Equal(v.ModelText, Assert.Single(host.Edited));
        });
    }

    [Fact]
    public void J163_直している間は解答欄へ反映して読めたらその場で表になり_やめたら元の文字へ戻る()
    {
        OnSta(() =>
        {
            var host = new Host();
            var v = NewView(host);
            v.ShowFinal(BrokenHtml);
            string orig = v.ModelText;
            int tablesDuring = -1, brokenDuring = -1;
            AnswerView.EditTableTextLiveOverride = live =>
            {
                live(FixedHtml);
                tablesDuring = v.Body.Document.Blocks.OfType<Table>().Count();
                live("<table><tr><td>a</td>");   // また読めない形へ
                brokenDuring = BrokenTableRuns(v.Body).Count;
                return null;   // やめる
            };
            try { ClickTableText(BrokenTableRuns(v.Body).Single()); }
            finally { AnswerView.EditTableTextLiveOverride = null; }
            Assert.Equal(1, tablesDuring);
            Assert.Equal(1, brokenDuring);
            Assert.Equal(orig, v.ModelText);                       // 元の文字へ
            Assert.Single(BrokenTableRuns(v.Body));                // 波線も戻る
            Assert.Empty(v.Body.Document.Blocks.OfType<Table>());
            Assert.Empty(host.Edited);                             // ログへは知らせない
        });
    }

    [Fact]
    public void J163_OTSLの読めなかった表も直せる_理由を窓へ渡す()
    {
        OnSta(() =>
        {
            var host = new Host();
            var v = NewView(host);
            v.ShowFinal("本文\n" + BrokenOtsl);
            var r = BrokenTableRuns(v.Body).Single();
            string? err = null;
            AnswerView.EditTableTextOverride = (_, _, e) => { err = e; return "<fcel>名前<fcel>値<nl><fcel>あ<fcel>い<nl>"; };
            try { ClickTableText(r); }
            finally { AnswerView.EditTableTextOverride = null; }
            Assert.Contains(Lang.T("行ごとのセル数", "row cell counts"), err);
            var t = Assert.Single(v.Body.Document.Blocks.OfType<Table>());
            Assert.Equal(2, ((TableGrid)t.Tag!).Rows);
            Assert.Equal("本文\n<fcel>名前<fcel>値<nl><fcel>あ<fcel>い<nl>", v.ModelText);
        });
    }

    [Fact]
    public void J163_本物の窓はモードレス_理由を出し_打つと反映し_読めたら理由が消えOKで確定する()
    {
        OnSta(() =>
        {
            EditSessions.ResetForTests();
            var host = new Host();
            var v = NewView(host);
            v.ShowFinal(BrokenHtml);
            try
            {
                ClickTableText(BrokenTableRuns(v.Body).Single());   // 窓を出さない差し込み口は使わない
                Assert.True(v.EditWindowOpen);                      // すぐ戻る（モードレス）
                var w = Assert.IsType<EditTableTextWindow>(EditSessions.Active!.Win);
                Assert.Equal("<table><tr><td>a</td><td>b</td>", w.Box.Text);   // 元の文字そのまま
                Assert.True(w.CannotReadShown);
                Assert.StartsWith(Lang.T("この表は読めません", "Can't read this table"), w.NoteText);
                Assert.Contains("\n", w.NoteText);                  // 2行目に理由
                // 読める形にすると、その場で解答欄が表になり、理由が消える
                w.Box.Text = FixedHtml;
                w.Tick();
                Assert.Single(v.Body.Document.Blocks.OfType<Table>());
                Assert.False(w.CannotReadShown);
                // また壊すと、理由が出て解答欄は文字へ戻る
                w.Box.Text = "<table><tr><td>a</td>";
                w.Tick();
                Assert.True(w.CannotReadShown);
                Assert.Empty(v.Body.Document.Blocks.OfType<Table>());
                // 読める形に直して OK
                w.Box.Text = FixedHtml;
                w.Tick();
                w.Accept();
                Assert.Null(EditSessions.Active);
                Assert.Equal("前の文\n" + FixedHtml, v.ModelText);
                Assert.Equal(v.ModelText, Assert.Single(host.Edited));
                Assert.Single(v.Body.Document.Blocks.OfType<Table>());
            }
            finally { EditSessions.ResetForTests(); }
        });
    }

    [Fact]
    public void J163_本物の窓のやめるで元の文字と波線へ戻る()
    {
        OnSta(() =>
        {
            EditSessions.ResetForTests();
            var host = new Host();
            var v = NewView(host);
            v.ShowFinal(BrokenHtml);
            try
            {
                ClickTableText(BrokenTableRuns(v.Body).Single());
                var w = (EditTableTextWindow)EditSessions.Active!.Win;
                w.Box.Text = FixedHtml;
                w.Tick();
                Assert.Single(v.Body.Document.Blocks.OfType<Table>());
                w.Close();   // やめる
                Assert.Equal(BrokenHtml, v.ModelText);
                Assert.Single(BrokenTableRuns(v.Body));
                Assert.Empty(host.Edited);
            }
            finally { EditSessions.ResetForTests(); }
        });
    }

    [Fact]
    public void J163_英語の表示_メニューと窓の題名()
    {
        OnSta(() =>
        {
            Lang.Set(Lang.En);
            try
            {
                var v = NewView(new Host());
                v.ShowFinal(BrokenHtml);
                var r = Assert.Single(BrokenTableRuns(v.Body));
                Assert.Equal("Edit table…", TableTextItem(r).Header);
                var w = new EditTableTextWindow(null, "x", "bad");
                Assert.Equal("Edit table (source text)", w.Title);
                Assert.StartsWith("Can't read this table", w.NoteText);
            }
            finally { Lang.Set(Lang.Ja); }
        });
    }
}
