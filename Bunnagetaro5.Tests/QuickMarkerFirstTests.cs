using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using Bunnagetaro5;
using Bunnagetaro5.Input;
using Bunnagetaro5.Services;
using Xunit;

namespace Bunnagetaro5.Tests;

/// <summary>クイックの四角（ダミー枠）は、キャプチャ窓の用意（閉じていれば窓を作る）より先に描き始める。
/// 窓を作るのが遅い時（しばらく放っておいた後の1発目）も、ドラッグの間ずっと四角が見えないことが無いように</summary>
public class QuickMarkerFirstTests : IDisposable
{
    private readonly string _temp;
    private readonly Paths _paths;

    public QuickMarkerFirstTests()
    {
        _temp = Path.Combine(Path.GetTempPath(), "b5_qmfirst_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_temp);
        _paths = new Paths(Path.Combine(_temp, "Bunnagetaro5"));
        AppLog.Init(_paths);
    }

    public void Dispose()
    {
        try { Directory.Delete(_temp, true); } catch { }
    }

    /// <summary>キャプチャ窓の用意を頼まれた時に、もう四角が描き始められていたかを覚える作り物</summary>
    private sealed class RecordingOps : IQuickOps
    {
        public Func<bool>? MarkerStarted;
        public bool? MarkerStartedWhenPrepared;
        public int HidePanelsCalls;
        public (CaptureWindow Window, IntPtr Hwnd)? EnsureCaptureForQuick()
        {
            MarkerStartedWhenPrepared = MarkerStarted?.Invoke();
            return null;   // 窓を用意できなかった（失敗の道）
        }
        public bool CaptureAlive() => false;
        public void QuickHidePanels(int px, int py) => HidePanelsCalls++;
        public void QuickHideWindow(int px, int py) { }
        public bool QuickHidden => false;
        public void ForgetQuickHidden() { }
        public bool DiscardQuickOpened() => false;
        public void QuickShowWindow(bool fade = false) { }
        public void QuickPlace(int l, int t, int w, int h, bool fade = false) { }
        public void PositionChrome() { }
        public void AfterQuickShown(Action a) => a();
        public bool ThrowBusy => false;
        public void ThrowManual() { }
    }

    [Fact]
    public void J183_四角はキャプチャ窓の用意より先に描き始め_用意に失敗したら止める()
    {
        TestUtil.OnSta(() =>
        {
            var cfg = new ConfigStore(_paths);
            cfg.Load();
            var ops = new RecordingOps();
            var quick = new QuickThrowController(cfg, ops, _ => { });
            ops.MarkerStarted = () => quick.Marker is { Failed: false } m && TestUtil.WaitUntil(() => m.Active, 2000);
            try
            {
                quick.BeginAt(400, 300);
                Assert.True(ops.MarkerStartedWhenPrepared, "窓の用意を頼んだ時に、四角がもう描き始められている");
                Assert.Equal(1, ops.HidePanelsCalls);
                // 用意に失敗したので四角は止まる
                Assert.True(TestUtil.WaitUntil(() => quick.Marker is { Active: false }, 2000));
            }
            finally { quick.Marker?.Dispose(); }
        });
    }

    /// <summary>窓を用意でき、AfterQuickShown の知らせを溜めておく作り物（本物が出るのが遅れた時の順番を作る）</summary>
    private sealed class DeferOps : IQuickOps
    {
        public CaptureWindow? Cap;
        public readonly List<Action> After = new();
        public (CaptureWindow Window, IntPtr Hwnd)? EnsureCaptureForQuick() => Cap is null ? null : (Cap, IntPtr.Zero);
        public bool CaptureAlive() => Cap is not null;
        public void QuickHidePanels(int px, int py) { }
        public void QuickHideWindow(int px, int py) { }
        public bool QuickHidden => false;
        public void ForgetQuickHidden() { }
        public bool DiscardQuickOpened() => false;
        public void QuickShowWindow(bool fade = false) { }
        public void QuickPlace(int l, int t, int w, int h, bool fade = false) { }
        public void PositionChrome() { }
        public void AfterQuickShown(Action a) => After.Add(a);
        public bool ThrowBusy => true;   // ぶん投げは動かさない
        public void ThrowManual() { }
    }

    private static void Release(QuickThrowController q, int x0, int y0, int x1, int y1) =>
        typeof(QuickThrowController).GetMethod("Release", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .Invoke(q, new object[] { new QuickInputWatcher.RectResult(x0, y0, x1, y1) });

    [Fact]
    public void J184_遅れて届いた前の回の四角を消すは_次の回の四角を消さない()
    {
        TestUtil.OnSta(() =>
        {
            var cfg = new ConfigStore(_paths);
            cfg.Load();
            var ops = new DeferOps();
            ops.Cap = new CaptureWindow(cfg, _ => { });
            var quick = new QuickThrowController(cfg, ops, _ => { });
            try
            {
                // 1回目: 描いて離す。本物が出た知らせ（四角を消す）はまだ届かない
                quick.BeginAt(100, 100);
                Assert.True(TestUtil.WaitUntil(() => quick.Marker is { Active: true }, 2000));
                Release(quick, 100, 100, 500, 400);
                var late = Assert.Single(ops.After);
                // 2回目を描き始めた後で、1回目の知らせが届く
                quick.BeginAt(200, 200);
                Assert.True(TestUtil.WaitUntil(() => quick.Marker is { Active: true }, 2000));
                late();
                TestUtil.Pump(100);
                Assert.True(quick.Marker!.Active, "2回目の四角は消されない");
                // 2回目を離して、その知らせが間に合えば今まで通り消す
                Release(quick, 200, 200, 600, 500);
                ops.After[^1]();
                Assert.True(TestUtil.WaitUntil(() => quick.Marker is { Active: false }, 2000));
            }
            finally { quick.Marker?.Dispose(); ops.Cap.Close(); }
        });
    }
}
