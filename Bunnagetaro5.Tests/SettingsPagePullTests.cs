using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Bunnagetaro5.Pages;
using Bunnagetaro5.Services;
using Xunit;

namespace Bunnagetaro5.Tests;

/// <summary>設定の「モデル」カード（既定モデルの一覧・ほかのモデルの入れる／消す）。
/// 作り物の HTTP で /api/pull と /api/tags を返す。</summary>
public class SettingsPagePullTests : IDisposable
{
    private readonly string _temp;
    private readonly Paths _paths;
    private readonly List<HttpClient> _clients = new();

    public SettingsPagePullTests()
    {
        _temp = Path.Combine(Path.GetTempPath(), "b5_pullpg_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_temp);
        _paths = new Paths(Path.Combine(_temp, "Bunnagetaro5"));
        AppLog.Init(_paths);
    }

    public void Dispose()
    {
        foreach (var c in _clients) c.Dispose();
        try { Directory.Delete(_temp, true); } catch { }
    }

    /// <summary>途中まで返して止まり、Release すると続きを返して終わる応答（入れている最中の画面を見るため）。</summary>
    private sealed class GatedStream : Stream
    {
        private readonly byte[] _head, _tail;
        private int _pos;
        private bool _released;
        private readonly TaskCompletionSource _gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public GatedStream(string head, string tail)
        {
            _head = Encoding.UTF8.GetBytes(head);
            _tail = Encoding.UTF8.GetBytes(tail);
        }
        public void Release() => _gate.TrySetResult();
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            if (!_released && _pos < _head.Length) return Take(_head, buffer);
            if (!_released)
            {
                await _gate.Task.WaitAsync(ct);   // やめると OperationCanceledException
                _released = true;
                _pos = 0;
            }
            return _pos < _tail.Length ? Take(_tail, buffer) : 0;
        }
        private int Take(byte[] src, Memory<byte> buffer)
        {
            int n = Math.Min(buffer.Length, src.Length - _pos);
            src.AsMemory(_pos, n).CopyTo(buffer);
            _pos += n;
            return n;
        }
        public override void Flush() { }
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class RouteHandler : HttpMessageHandler
    {
        public readonly List<(string Method, string Path, string Body)> Requests = new();
        public Func<HttpResponseMessage> Pull = () => new HttpResponseMessage(HttpStatusCode.OK);
        public Func<HttpResponseMessage> Tags = () => Json("""{"models":[]}""");
        public Func<HttpResponseMessage> Delete = () => new HttpResponseMessage(HttpStatusCode.OK);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
            string path = request.RequestUri!.AbsolutePath;
            lock (Requests) Requests.Add((request.Method.Method, path, body));
            return path switch
            {
                "/api/pull" => Pull(),
                "/api/tags" => Tags(),
                "/api/delete" => Delete(),
                _ => new HttpResponseMessage(HttpStatusCode.NotFound),
            };
        }
        public int Count(string path) { lock (Requests) return Requests.Count(r => r.Path == path); }
    }

    private static HttpResponseMessage Json(string s) =>
        new(HttpStatusCode.OK) { Content = new StringContent(s, Encoding.UTF8, "application/json") };

    private static HttpResponseMessage Ndjson(params string[] lines) =>
        new(HttpStatusCode.OK) { Content = new StringContent(string.Join("\n", lines) + "\n", Encoding.UTF8, "application/x-ndjson") };

    private RouteHandler UseHttp()
    {
        var h = new RouteHandler();
        _clients.Add(new HttpClient(h));
        OllamaClient.SetHttp(_clients[^1]);
        return h;
    }

    private static T Find<T>(DependencyObject root, string name) where T : FrameworkElement
    {
        T? Walk(DependencyObject r)
        {
            foreach (var ch in LogicalTreeHelper.GetChildren(r))
            {
                if (ch is T t && t.Name == name) return t;
                if (ch is DependencyObject d && Walk(d) is { } deeper) return deeper;
            }
            return null;
        }
        return Walk(root) ?? throw new InvalidOperationException("部品が見つからない: " + name);
    }

    /// <summary>ボタンを押す。画面の仕事の中で呼ぶ（外から呼ぶと await の続きが画面のスレッドへ戻らない）。</summary>
    private static void Click(Button b)
    {
        b.Dispatcher.InvokeAsync(() => b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)));
        TestUtil.Pump(20);
    }

    /// <summary>ページを窓に出して body を流し、終わったら窓を閉じる。</summary>
    private void WithPage(Action<SettingsPage, ConfigStore, Window> body)
    {
        TestUtil.OnSta(() =>
        {
            TestUtil.EnsureAppResources();
            var cfg = new ConfigStore(_paths);
            cfg.Load();
            var page = new SettingsPage(cfg, () => { }, _ => { });
            var win = new Window { Content = page, Width = 760, Height = 820, ShowActivated = false };
            win.Show();
            TestUtil.Pump(100);
            try { body(page, cfg, win); }
            finally { page.Detach(); win.Close(); }
        });
    }


    private static string ConnNote(SettingsPage page) => RowOf(Find<Button>(page, "ConnTestButton")).DescBox.Text;

    private static string ModelNote(SettingsPage page) => Find<TextBlock>(page, "ModelNote").Text;

    private static SettingRow RowOf(DependencyObject start)
    {
        DependencyObject? cur = start;
        while (cur is not null && cur is not SettingRow) cur = LogicalTreeHelper.GetParent(cur) ?? System.Windows.Media.VisualTreeHelper.GetParent(cur);
        return (SettingRow)cur!;
    }

    private static bool Exists(DependencyObject root, string name)
    {
        try { Find<FrameworkElement>(root, name); return true; }
        catch (InvalidOperationException) { return false; }
    }

    private const string Plamo08 = "hf.co/pfnet/plamo-3-translate-0.8b-GGUF:Q4_K_M";
    private const string Plamo2B = "hf.co/pfnet/plamo-3-translate-2b-GGUF:Q4_K_M";

    private const string Manifest = """{"status":"pulling manifest"}""";
    private const string Layer1 = """{"status":"pulling aaa","digest":"sha256:aaa","total":5000000000,"completed":1250000000}""";
    private const string Tail = """{"status":"verifying sha256 digest"}""" + "\n" + """{"status":"writing manifest"}""" + "\n" + """{"status":"success"}""" + "\n";

    private static string Tags(params (string Name, long Size)[] models) =>
        "{\"models\":[" + string.Join(",", models.Select(m => "{\"name\":\"" + m.Name + "\",\"size\":" + m.Size + "}")) + "]}";

    /// <summary>「モデル一覧を取得」を押して、取り終わる（接続の行に「導入済み」と出る）まで待つ。</summary>
    private static void Fetch(SettingsPage page)
    {
        Click(Find<Button>(page, "FetchModelsButton"));
        Assert.True(TestUtil.WaitUntil(() => ConnNote(page).Contains("導入済み"), 5000), ConnNote(page));
    }

    private static bool Shown(SettingsPage page, string name) => Find<FrameworkElement>(page, name).Visibility == Visibility.Visible;

    /// <summary>進み具合の帯を入れている部分（帯・文・やめるのまとまり）が見えているか。</summary>
    private static bool PanelShown(SettingsPage page, string barName)
    {
        var bar = Find<ProgressBar>(page, barName);
        return ((StackPanel)((Grid)bar.Parent).Parent).Visibility == Visibility.Visible;
    }

    // ---- 入れる（ほかのモデル） ----

    [Fact]
    public void 名前が空の間は入れるを押せず_書くと押せる()
    {
        UseHttp();
        WithPage((page, c, w) =>
        {
            var name = Find<TextBox>(page, "PullNameBox");
            var btn = Find<Button>(page, "PullModelButton");
            Assert.False(btn.IsEnabled);
            name.Text = "   ";
            Assert.False(btn.IsEnabled);
            name.Text = "qwen3-vl:8b";
            Assert.True(btn.IsEnabled);
        });
    }

    [Fact]
    public void ほかのモデルを入れている間は進み具合を出し_終わったら一覧を取り直す()
    {
        var h = UseHttp();
        var gated = new GatedStream(Manifest + "\n" + Layer1 + "\n", Tail);
        h.Pull = () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(gated) };
        h.Tags = () => Json(Tags(("qwen3-vl:8b", 5000000000)));
        WithPage((page, cfg, w) =>
        {
            Find<CheckBox>(page, "ExpertModeChk").IsChecked = true;
            TestUtil.Pump(50);
            var name = Find<TextBox>(page, "PullNameBox");
            var btn = Find<Button>(page, "PullModelButton");
            var bar = Find<ProgressBar>(page, "PullProgressBar");
            var text = Find<TextBlock>(page, "PullStatusText");
            name.Text = "qwen3-vl:8b";
            Click(btn);

            // 進み具合が出る（1250000000 / 5000000000 = 25%、1.2 / 4.7 GB）
            Assert.True(TestUtil.WaitUntil(() => text.Text.Contains("ダウンロード中") && text.Text.Contains("25%"), 5000), text.Text);
            Assert.Contains("1.2 / 4.7 GB", text.Text);
            Assert.Equal(25.0, bar.Value, 1);
            Assert.Equal(5.0, bar.Height);   // 細い帯
            // 帯の中身（青い部分）が、全体の25%の幅で描かれている
            var ind = (FrameworkElement)bar.Template.FindName("PART_Indicator", bar);
            var trk = (FrameworkElement)bar.Template.FindName("PART_Track", bar);
            Assert.True(TestUtil.WaitUntil(() => ind.ActualWidth > 0 && trk.ActualWidth > 0, 3000), "indicator=" + ind.ActualWidth);
            Assert.Equal(0.25, ind.ActualWidth / trk.ActualWidth, 2);
            // 動いている間は、入れるを押せない・名前を変えられない・やめるは押せる。おすすめの行の入れるも押せない
            Assert.True(page.ModelOpBusy);
            Assert.False(btn.IsEnabled);
            Assert.False(name.IsEnabled);
            Assert.True(Find<Button>(page, "PullCancelButton").IsEnabled);
            Assert.False(Find<Button>(page, "RecInstall0").IsEnabled);
            Assert.False(PanelShown(page, "RecBar0"));   // おすすめの行の帯は出ない
            // もう一度入れようとしても、2つ目は始まらない
            page.Dispatcher.InvokeAsync(() => page.PullAsync("other:1b"));
            TestUtil.Pump(100);
            Assert.Equal(1, h.Count("/api/pull"));

            gated.Release();
            Assert.True(TestUtil.WaitUntil(() => !page.ModelOpBusy && h.Count("/api/tags") >= 1, 5000), "busy=" + page.ModelOpBusy + " tags=" + h.Count("/api/tags") + " note=" + ModelNote(page));
            Assert.True(TestUtil.WaitUntil(() => ConnNote(page).Contains("導入済み 1件"), 5000), ConnNote(page));
            Assert.True(btn.IsEnabled);
            Assert.True(name.IsEnabled);
            Assert.True(Find<Button>(page, "RecInstall0").IsEnabled);
            Assert.Contains("qwen3-vl:8b", cfg.Settings.ModelList!.ToJsonString());
        });
    }

    [Fact]
    public void やめるで止まり_一覧は取り直さない()
    {
        var h = UseHttp();
        var gated = new GatedStream(Manifest + "\n" + Layer1 + "\n", Tail);   // Release しない
        h.Pull = () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(gated) };
        WithPage((page, c, w) =>
        {
            Find<TextBox>(page, "PullNameBox").Text = "m:1b";
            Click(Find<Button>(page, "PullModelButton"));
            var text = Find<TextBlock>(page, "PullStatusText");
            Assert.True(TestUtil.WaitUntil(() => text.Text.Contains("ダウンロード中"), 5000));

            Click(Find<Button>(page, "PullCancelButton"));
            Assert.True(TestUtil.WaitUntil(() => !page.ModelOpBusy, 5000), "busy after close");
            Assert.Contains("やめ", ModelNote(page));
            Assert.Equal(0, h.Count("/api/tags"));
            Assert.True(Find<Button>(page, "PullModelButton").IsEnabled);
        });
    }

    [Fact]
    public void 失敗したら理由を出し_一覧は取り直さない()
    {
        var h = UseHttp();
        h.Pull = () => Ndjson(Manifest, """{"error":"pull model manifest: file does not exist"}""");
        WithPage((page, c, w) =>
        {
            Find<TextBox>(page, "PullNameBox").Text = "nope";
            Click(Find<Button>(page, "PullModelButton"));
            Assert.True(TestUtil.WaitUntil(() => !page.ModelOpBusy && ModelNote(page).Contains("file does not exist"), 5000), ModelNote(page));
            Assert.Contains("入れられませんでした", ModelNote(page));
            Assert.Equal(0, h.Count("/api/tags"));
        });
    }

    [Fact]
    public void 設定を片付けると入れている途中の物はやめる()
    {
        var h = UseHttp();
        var gated = new GatedStream(Manifest + "\n", Tail);
        h.Pull = () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(gated) };
        TestUtil.OnSta(() =>
        {
            TestUtil.EnsureAppResources();
            var cfg = new ConfigStore(_paths);
            cfg.Load();
            var page = new SettingsPage(cfg, () => { }, _ => { });
            var win = new Window { Content = page, Width = 760, Height = 820, ShowActivated = false };
            win.Show();
            TestUtil.Pump(100);
            Find<TextBox>(page, "PullNameBox").Text = "m:1b";
            Click(Find<Button>(page, "PullModelButton"));
            Assert.True(TestUtil.WaitUntil(() => page.ModelOpBusy && h.Count("/api/pull") == 1, 5000));
            Assert.True(page.IsLoaded, "page loaded");
            win.Close();   // 窓を閉じる
            Assert.True(TestUtil.WaitUntil(() => !page.ModelOpBusy, 5000), "busy after close");
            page.Detach();
        });
    }

    // ---- おすすめの一覧（J171） ----

    [Fact]
    public void おすすめの行は入っていなければ入れる_入っていれば入っていますと消す_一覧を取っていなくても入れるは押せる()
    {
        var h = UseHttp();
        h.Tags = () => Json(Tags(("glm-ocr:latest", 2200000000), (Plamo08, 600000000), ("a:1b", 1000000000)));
        WithPage((page, cfg, w) =>
        {
            // 一覧を取る前: 4行とも入れるが押せる
            for (int i = 0; i < 4; i++)
            {
                Assert.True(Shown(page, "RecInstall" + i));
                Assert.True(Find<Button>(page, "RecInstall" + i).IsEnabled);
                Assert.False(Shown(page, "RecInstalled" + i));
                Assert.False(Shown(page, "RecRemove" + i));
            }
            // 行の順・名前・大きさの目安（「翻訳で使う」ボタンは置かない）
            Assert.Contains("0.8B", RowOf(Find<Button>(page, "RecInstall0")).NameBox.Text);
            Assert.Contains("精度重視", RowOf(Find<Button>(page, "RecInstall1")).NameBox.Text);
            Assert.False(Exists(page, "RecUse0"));
            Assert.False(Exists(page, "RecUse1"));
            Assert.Contains(Plamo08, RowOf(Find<Button>(page, "RecInstall0")).DescBox.Text);
            Assert.Contains("約 0.6 GB", RowOf(Find<Button>(page, "RecInstall0")).DescBox.Text);
            Assert.Contains("約 1.8 GB", RowOf(Find<Button>(page, "RecInstall1")).DescBox.Text);
            Assert.DoesNotContain("GB", RowOf(Find<Button>(page, "RecInstall2")).DescBox.Text);   // glm-ocr は入れるまで大きさを出さない
            Assert.DoesNotContain("GB", RowOf(Find<Button>(page, "RecInstall3")).DescBox.Text);

            Fetch(page);
            // 0.8B と glm-ocr（:latest 付き）が入っている
            Assert.False(Shown(page, "RecInstall0"));
            Assert.True(Shown(page, "RecInstalled0"));
            Assert.True(Shown(page, "RecRemove0"));
            Assert.True(Shown(page, "RecInstall1"));
            Assert.False(Shown(page, "RecInstalled1"));
            Assert.True(Shown(page, "RecInstalled2"));
            Assert.True(Shown(page, "RecRemove2"));
            Assert.True(Shown(page, "RecInstall3"));
            // 入ってからは glm-ocr の本当の大きさ（2200000000 B = 2.0GB）が出る
            Assert.Contains("2.0GB", RowOf(Find<Button>(page, "RecRemove2")).DescBox.Text);
            Assert.DoesNotContain("GB", RowOf(Find<Button>(page, "RecInstall3")).DescBox.Text);
        });
    }

    [Fact]
    public void おすすめの1行を入れている間は_その行に進み具合とやめるが出て_ほかの行のボタンは押せない_終わると入っていますになる()
    {
        var h = UseHttp();
        var gated = new GatedStream(Manifest + "\n" + Layer1 + "\n", Tail);
        h.Pull = () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(gated) };
        bool done = false;
        h.Tags = () => Json(done ? Tags((Plamo2B, 1900000000), ("glm-ocr", 2200000000)) : Tags(("glm-ocr", 2200000000)));
        WithPage((page, cfg, w) =>
        {
            Fetch(page);   // glm-ocr が入っている状態から始める
            Click(Find<Button>(page, "RecInstall1"));
            var text = Find<TextBlock>(page, "RecStatus1");
            Assert.True(TestUtil.WaitUntil(() => text.Text.Contains("25%"), 5000), text.Text);
            Assert.Equal(25.0, Find<ProgressBar>(page, "RecBar1").Value, 1);
            // 帯はこの行にだけ出る
            Assert.True(PanelShown(page, "RecBar1"));
            Assert.False(PanelShown(page, "RecBar0"));
            Assert.False(PanelShown(page, "PullProgressBar"));
            Assert.False(Shown(page, "RecInstall1"));   // 入れているので、この行の入れるは引っ込む
            // ほかの行・ほかのモデルのボタンは押せない
            Assert.False(Find<Button>(page, "RecInstall0").IsEnabled);
            Assert.False(Find<Button>(page, "RecInstall3").IsEnabled);
            Assert.False(Find<Button>(page, "RecRemove2").IsEnabled);
            Assert.False(Find<Button>(page, "PullModelButton").IsEnabled);
            Assert.True(Find<Button>(page, "RecCancel1").IsEnabled);

            done = true;
            gated.Release();
            Assert.True(TestUtil.WaitUntil(() => !page.ModelOpBusy && Shown(page, "RecInstalled1"), 5000), ModelNote(page));
            Assert.True(Shown(page, "RecRemove1"));
            Assert.True(Find<Button>(page, "RecInstall0").IsEnabled);
            Assert.True(Find<Button>(page, "RecRemove2").IsEnabled);
            Assert.Contains(Plamo2B, h.Requests.First(r => r.Path == "/api/pull").Body);
        });
    }

    [Fact]
    public void おすすめの行でやめるを押すと止まり_その行は入れるに戻る()
    {
        var h = UseHttp();
        var gated = new GatedStream(Manifest + "\n" + Layer1 + "\n", Tail);   // Release しない
        h.Pull = () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(gated) };
        WithPage((page, cfg, w) =>
        {
            Click(Find<Button>(page, "RecInstall2"));
            var text = Find<TextBlock>(page, "RecStatus2");
            Assert.True(TestUtil.WaitUntil(() => text.Text.Contains("ダウンロード中"), 5000), text.Text);
            Click(Find<Button>(page, "RecCancel2"));
            Assert.True(TestUtil.WaitUntil(() => !page.ModelOpBusy, 5000));
            Assert.Contains("やめ", ModelNote(page));
            Assert.True(Shown(page, "RecInstall2"));
            Assert.True(Find<Button>(page, "RecInstall2").IsEnabled);
            Assert.Equal(0, h.Count("/api/tags"));
        });
    }

    [Fact]
    public void おすすめの行の消すは確かめを出し_消すを選ぶと消して入れるに戻る()
    {
        var h = UseHttp();
        bool gone = false;
        h.Tags = () => Json(gone ? Tags(("a:1b", 1)) : Tags(("glm-ocr:latest", 2200000000), ("a:1b", 1)));
        h.Delete = () => { gone = true; return new HttpResponseMessage(HttpStatusCode.OK); };
        WithPage((page, cfg, w) =>
        {
            Fetch(page);
            var asked = new List<string>();
            page.ConfirmOverride = m => { asked.Add(m); return false; };
            Click(Find<Button>(page, "RecRemove2"));
            Assert.Single(asked);
            Assert.Contains("glm-ocr:latest", asked[0]);
            Assert.Contains("入れ直し", asked[0]);
            Assert.Equal(0, h.Count("/api/delete"));
            Assert.True(Shown(page, "RecInstalled2"));

            page.ConfirmOverride = _ => true;
            Click(Find<Button>(page, "RecRemove2"));
            Assert.True(TestUtil.WaitUntil(() => !page.ModelOpBusy && Shown(page, "RecInstall2"), 5000), ModelNote(page));
            Assert.Contains("glm-ocr:latest", h.Requests.Single(r => r.Path == "/api/delete").Body);
            Assert.False(Shown(page, "RecInstalled2"));
        });
    }

    // ---- ほかのモデル・消す・接続の注意 ----

    [Fact]
    public void J173_ほかのモデルは上級者モードOFFで隠れ_ONで表示される()
    {
        UseHttp();
        WithPage((page, cfg, w) =>
        {
            var wrap = Find<Border>(page, "OtherModelsExpertWrap");
            var chk = Find<CheckBox>(page, "ExpertModeChk");
            Assert.False(cfg.Settings.ExpertMode);
            Assert.Equal(Visibility.Collapsed, wrap.Visibility);

            chk.IsChecked = true;
            Assert.True(TestUtil.WaitUntil(() => wrap.Visibility == Visibility.Visible, 3000));

            chk.IsChecked = false;
            Assert.True(TestUtil.WaitUntil(() => wrap.Visibility == Visibility.Collapsed, 3000));
        });
    }

    private const string TwoModels = """{"models":[{"name":"a:1b","size":5000000000},{"name":"b:2b","size":1000000000}]}""";

    /// <summary>「モデル一覧を取得」を押して、選び欄に一覧が入るまで待つ。</summary>
    private static ComboBox FetchList(SettingsPage page, int count)
    {
        var cb = Find<ComboBox>(page, "RemoveModelCombo");
        Click(Find<Button>(page, "FetchModelsButton"));
        Assert.True(TestUtil.WaitUntil(() => cb.Items.Count == count, 5000), "items=" + cb.Items.Count);
        return cb;
    }

    [Fact]
    public void ほかのモデルの消す欄は_おすすめに入っている物を含まない()
    {
        var h = UseHttp();
        h.Tags = () => Json(Tags(("glm-ocr:latest", 1), (Plamo08, 1), (Plamo2B, 1), ("hf.co/PaddlePaddle/PaddleOCR-VL-1.6-GGUF:latest", 1), ("a:1b", 1), ("b:2b", 1)));
        WithPage((page, cfg, w) =>
        {
            var cb = FetchList(page, 2);
            Assert.Equal(new[] { "a:1b", "b:2b" }, cb.Items.Cast<string>().OrderBy(x => x).ToArray());
            Assert.True(Shown(page, "RecInstalled3"));   // 表の行は入っている
        });
    }

    [Fact]
    public void 接続テストの注意には入れるボタンが無く_下のモデルのカードを案内する()
    {
        var h = UseHttp();
        h.Tags = () => Json(Tags(("other:1b", 1)));
        WithPage((page, cfg, w) =>
        {
            Assert.False(Exists(page, "InstallPresetButton"));
            Click(Find<Button>(page, "ConnTestButton"));
            Assert.True(TestUtil.WaitUntil(() => ConnNote(page).Contains("導入済みモデルにありません"), 5000), ConnNote(page));
            Assert.Contains("「モデル」", ConnNote(page));
            Assert.DoesNotContain("入れ方", ConnNote(page));
            Assert.False(Exists(page, "InstallPresetButton"));
        });
    }

    [Fact]
    public void 消す_選ぶまでは押せず_選ぶと押せる()
    {
        var h = UseHttp();
        h.Tags = () => Json(TwoModels);
        WithPage((page, cfg, w) =>
        {
            var btn = Find<Button>(page, "RemoveModelButton");
            Assert.False(btn.IsEnabled);
            var cb = FetchList(page, 2);
            Assert.False(btn.IsEnabled);          // 取り直しただけでは選ばない
            cb.SelectedItem = "a:1b";
            Assert.True(btn.IsEnabled);
        });
    }

    [Fact]
    public void 消す_確かめで消さないを選ぶと何も送らない_確かめの文に名前と大きさと入れ直し()
    {
        var h = UseHttp();
        h.Tags = () => Json(TwoModels);
        WithPage((page, cfg, w) =>
        {
            var cb = FetchList(page, 2);
            var asked = new List<string>();
            page.ConfirmOverride = m => { asked.Add(m); return false; };
            cb.SelectedItem = "a:1b";
            Click(Find<Button>(page, "RemoveModelButton"));
            Assert.Single(asked);
            Assert.Contains("a:1b", asked[0]);
            Assert.Contains("4.7GB", asked[0]);
            Assert.Contains("入れ直し", asked[0]);
            Assert.Equal(0, h.Count("/api/delete"));
            Assert.False(page.ModelOpBusy);
            Assert.Equal(2, cb.Items.Count);
        });
    }

    [Fact]
    public void 消す_確かめで消すを選ぶと消して一覧を取り直す()
    {
        var h = UseHttp();
        bool gone = false;
        h.Tags = () => Json(gone ? """{"models":[{"name":"b:2b","size":1000000000}]}""" : TwoModels);
        h.Delete = () => { gone = true; return new HttpResponseMessage(HttpStatusCode.OK); };
        WithPage((page, cfg, w) =>
        {
            var cb = FetchList(page, 2);
            page.ConfirmOverride = _ => true;
            cb.SelectedItem = "a:1b";
            Click(Find<Button>(page, "RemoveModelButton"));
            Assert.True(TestUtil.WaitUntil(() => cb.Items.Count == 1 && !page.ModelOpBusy, 5000), "items=" + cb.Items.Count);
            var del = h.Requests.Single(r => r.Path == "/api/delete");
            Assert.Equal("DELETE", del.Method);
            Assert.Contains("a:1b", del.Body);
            Assert.Equal("b:2b", cb.Items[0]);
            Assert.False(Find<Button>(page, "RemoveModelButton").IsEnabled);   // 消した物を選んでいたので、選びなおすまで押せない
            Assert.DoesNotContain("a:1b", cfg.Settings.ModelList!.ToJsonString());
        });
    }

    [Fact]
    public void 消す_失敗したら理由を出し一覧は取り直さない()
    {
        var h = UseHttp();
        h.Tags = () => Json(TwoModels);
        h.Delete = () => new HttpResponseMessage(HttpStatusCode.NotFound);
        WithPage((page, cfg, w) =>
        {
            var cb = FetchList(page, 2);
            int tagsBefore = h.Count("/api/tags");
            page.ConfirmOverride = _ => true;
            cb.SelectedItem = "a:1b";
            Click(Find<Button>(page, "RemoveModelButton"));
            Assert.True(TestUtil.WaitUntil(() => !page.ModelOpBusy && ModelNote(page).Contains("そのモデルはありません"), 5000), ModelNote(page));
            Assert.Contains("消せませんでした", ModelNote(page));
            Assert.Equal(tagsBefore, h.Count("/api/tags"));
            Assert.Equal(2, cb.Items.Count);
        });
    }

    [Fact]
    public void 入れている間は消せない_消す呼び出しも何もしない()
    {
        var h = UseHttp();
        h.Tags = () => Json(TwoModels);
        var gated = new GatedStream(Manifest + "\n", Tail);
        h.Pull = () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(gated) };
        WithPage((page, cfg, w) =>
        {
            var cb = FetchList(page, 2);
            cb.SelectedItem = "a:1b";
            var rm = Find<Button>(page, "RemoveModelButton");
            Assert.True(rm.IsEnabled);
            Find<TextBox>(page, "PullNameBox").Text = "m:1b";
            Click(Find<Button>(page, "PullModelButton"));
            Assert.True(TestUtil.WaitUntil(() => page.ModelOpBusy, 5000));
            Assert.False(rm.IsEnabled);           // 入れている間は消せない
            // 入れている間に RemoveAsync を呼んでも、確かめも出さず何も送らない
            bool asked = false;
            page.ConfirmOverride = _ => { asked = true; return true; };
            page.Dispatcher.InvokeAsync(() => page.RemoveAsync("a:1b"));
            TestUtil.Pump(100);
            Assert.False(asked);
            Assert.Equal(0, h.Count("/api/delete"));
            gated.Release();
            Assert.True(TestUtil.WaitUntil(() => !page.ModelOpBusy, 5000));
            Assert.True(rm.IsEnabled);
        });
    }
}
