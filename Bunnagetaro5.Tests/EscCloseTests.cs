using System;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Bunnagetaro5;
using Bunnagetaro5.Services;
using Xunit;

namespace Bunnagetaro5.Tests;

/// <summary>キャプチャ窓・バー・解答欄が前に出ている時の Esc で、× と同じくまとめて閉じる（設定で OFF にできる）。
/// 窓を動かしている途中・中の部品が先に Esc を使った時は閉じない</summary>
public class EscCloseTests : IDisposable
{
    private readonly string _temp;
    private readonly Paths _paths;
    private const BindingFlags F = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance;

    public EscCloseTests()
    {
        _temp = Path.Combine(Path.GetTempPath(), "b5_esc_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_temp);
        _paths = new Paths(Path.Combine(_temp, "Bunnagetaro5"));
        AppLog.Init(_paths);
    }

    public void Dispose()
    {
        try { Directory.Delete(_temp, true); } catch { }
    }

    private static T Get<T>(object o, string name) => (T)o.GetType().GetField(name, F)!.GetValue(o)!;

    private static KeyEventArgs Esc(System.Windows.Media.Visual target) =>
        new(Keyboard.PrimaryDevice, PresentationSource.FromVisual(target)!, 0, Key.Escape) { RoutedEvent = Keyboard.KeyDownEvent };

    /// <summary>本物のキーと同じ順に流す（先に PreviewKeyDown を下へ、使われなければ KeyDown を上へ）</summary>
    private static void PressEsc(UIElement el, System.Windows.Media.Visual src)
    {
        var p = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(src)!, 0, Key.Escape) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        el.RaiseEvent(p);
        if (p.Handled) return;
        el.RaiseEvent(Esc(src));
    }

    /// <summary>キャプチャ窓を開いて body を流す（cfg を先にいじれる）</summary>
    private void WithCapture(Action<ConfigStore> setup, Action<MainWindow, CaptureWindow> body)
    {
        TestUtil.OnSta(() =>
        {
            TestUtil.EnsureAppResources();
            var cfg = new ConfigStore(_paths);
            cfg.Load();
            cfg.SetBool("quick_enabled", false);
            setup(cfg);
            var w = new MainWindow(_paths, cfg);
            try
            {
                w.Show();
                w.Session.OpenCapture(animate: false);
                TestUtil.Pump(300);
                var cap = Get<CaptureWindow>(w.Session, "_capture");
                Assert.True(cap.IsVisible);
                body(w, cap);
            }
            finally { w.Close(); }
        }, 60);
    }

    private static bool Closed(MainWindow w) =>
        TestUtil.WaitUntil(() => Get<CaptureWindow?>(w.Session, "_capture") is null, 3000);

    [Fact]
    public void J174_バーでEscを押すとまとめて閉じる_既定はON()
    {
        WithCapture(_ => { }, (w, cap) =>
        {
            var bar = Get<ChromeBar>(w.Session, "_bar");
            var e = Esc(bar);
            bar.RaiseEvent(e);
            Assert.True(e.Handled);
            Assert.True(Closed(w));
        });
    }

    [Fact]
    public void J174_キャプチャ窓でEscを押してもまとめて閉じる()
    {
        WithCapture(_ => { }, (w, cap) =>
        {
            cap.RaiseEvent(Esc(cap));
            Assert.True(Closed(w));
        });
    }

    [Fact]
    public void J174_設定がOFFなら閉じない()
    {
        WithCapture(cfg => cfg.Settings.EscCloseCapture = false, (w, cap) =>
        {
            var bar = Get<ChromeBar>(w.Session, "_bar");
            var e = Esc(bar);
            bar.RaiseEvent(e);
            Assert.False(e.Handled);
            TestUtil.Pump(300);
            Assert.Same(cap, Get<CaptureWindow?>(w.Session, "_capture"));
        });
    }

    [Fact]
    public void J174_窓を動かしている途中と_先に使われたEscでは閉じない()
    {
        WithCapture(_ => { }, (w, cap) =>
        {
            // 窓を動かす途中（ダミー枠の準備ができた所）
            typeof(CaptureWindow).GetField("_moveArmed", F)!.SetValue(cap, true);
            Assert.True(cap.Dragging);
            var e = Esc(cap);
            w.Session.OnCaptureKeyDown(cap, e);
            Assert.False(e.Handled);
            typeof(CaptureWindow).GetField("_moveArmed", F)!.SetValue(cap, false);
            // 中の部品（選び欄など）が先に使った Esc
            var e2 = Esc(cap);
            e2.Handled = true;
            w.Session.OnCaptureKeyDown(cap, e2);
            TestUtil.Pump(300);
            Assert.Same(cap, Get<CaptureWindow?>(w.Session, "_capture"));
        });
    }

    [Fact]
    public void J174_続けて聞くの欄に文字がある時は1回目で文字を消し_2回目で閉じる()
    {
        WithCapture(_ => { }, (w, cap) =>
        {
            var panel = Get<AnswerPanel>(w.Session, "_panel");
            panel.Show();
            TestUtil.Pump(200);
            var ent = Get<TextBox>(panel.View, "_followEnt");
            ent.Text = "もう少し詳しく";
            PressEsc(ent, panel);
            Assert.Equal("", ent.Text);
            TestUtil.Pump(300);
            Assert.Same(cap, Get<CaptureWindow?>(w.Session, "_capture"));
            PressEsc(ent, panel);
            Assert.True(Closed(w));
        });
    }
}
