using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Bunnagetaro5.Services;
using Bunnagetaro5.Session;
using WpfMath.Controls;

namespace Bunnagetaro5.Views;

/// <summary>ぶん投げの開始・ストリーミングの反映・吸い込み表示・思考欄・最終表示（AnswerView を分けたもの）</summary>
public partial class AnswerView
{
    /// <summary>新しいぶん投げの開始。本文・思考を空にして上から</summary>
    public void ResetRun()
    {
        AbortEdit(false);   // 新しいぶん投げ: 直している窓はやめる（解答欄はこの後空になる）
        StopSuck();
        _target = "";
        _rate.Reset();
        _model = "";
        ReplaceDoc("");
        SetLayout(null);   // 新しいぶん投げは位置の反映なしから
        _think.Text = "";
        _thinkSv.Visibility = Visibility.Collapsed;
        _thinkSep.Visibility = Visibility.Collapsed;
        _thinkFollow = true;
        if (IsVisible) _body.ScrollToVerticalOffset(0);
    }

    /// <summary>本文のdelta（これまでの全文）。前回の続きなら末尾だけ足す、
    /// 食い違ったら見ている位置を保ったまま全文置き換</summary>
    public void ApplyBody(string partial)
    {
        if (partial.Length == 0 || partial == _target) return;
        SetTarget(partial);
        _host.TouchPanelGen();
    }

    /// <summary>答えの文を今の文にする。行の後ろの英文が外れた所は、画面では吸い込ませながら消す</summary>
    private void SetTarget(string next)
    {
        AbortEdit(false);   // 答えが入れ替わる: 直している窓はやめる（新しい答えをそのまま見せる）
        long now = WindowMotion.Clock();
        if (!_logMode && !_layoutItemMode && IsVisible)
        {
            _rate.Observe(_target, next, now);
            // 前の文の続き（末尾に足しただけ）なら外れた行は無いので、全文を行に分けて比べない
            var removed = StreamText.IsContinuation(_target, next)
                ? new List<(int Line, string Base, string Suffix)>() : SuckText.Removed(_target, next);
            foreach (var (line, bas, suffix) in removed)
            {
                // 吸い込み中の行がまた外れたら、残っていた分も続けて食う
                var shownLine = SuckText.Compose(_target, _ghosts, now).Split('\n');
                string tail = line < shownLine.Length && shownLine[line].StartsWith(bas, StringComparison.Ordinal)
                    ? shownLine[line][bas.Length..] : suffix;
                _ghosts.RemoveAll(g => g.Line == line);
                if (tail.Length == 0) continue;
                var (stepMs, stepChars) = SuckText.EffectiveStep(_rate.Step, tail.Length);
                _ghosts.Add(new SuckText.Ghost
                {
                    Line = line, Base = bas, Suffix = tail, StartMs = now,
                    StepMs = stepMs, StepChars = stepChars,
                });
            }
        }
        else _ghosts.Clear();
        _target = next;
        RenderShown(now);
        if (_ghosts.Count > 0)
        {
            long end = 0;
            foreach (var g in _ghosts) end = Math.Max(end, g.EndMs);
            WindowMotion.Run(_ghosts, (int)Math.Max(1, end - now), t => t, _ => RenderShown(WindowMotion.Clock()), OnSuckDone);
        }
        else WindowMotion.Cancel(_ghosts);
    }

    /// <summary>位置の反映表示中に、見えない _body（RichTextBox）の更新を省いた印。
    /// 位置の反映を外す時に _model から同期する</summary>
    private bool _bodyDirty;

    /// <summary>今の文＋吸い込み中の残りを画面に出す（見えている文字 _model だけが変わる）</summary>
    private void RenderShown(long now)
    {
        string shown = SuckText.Compose(_target, _ghosts, now);
        if (shown == _model) return;
        // 位置の反映で表示できる間は、見えない _body の全文組み直し（ReplaceDoc）を省く
        if (CanShowLayoutFor(shown))
        {
            _model = shown;
            _bodyDirty = true;
            RefreshLayout();
            return;
        }
        bool wasBottom = AtBottom();
        if (!_bodyDirty && StreamText.IsContinuation(_model, shown))
        {
            string add = StreamText.Tail(_model, shown);
            _model = shown;
            AppendBody(add);
        }
        else
        {
            double keep = _body.VerticalOffset;
            _bodyDirty = false;
            ReplaceDoc(shown);
            _model = shown;
            _body.ScrollToVerticalOffset(keep);   // 途中→同じ行
        }
        if (wasBottom) _body.ScrollToEnd();        // 一番下→一番下追従
        RefreshLayout();
    }

    private void OnSuckDone()
    {
        _ghosts.Clear();
        RenderShown(WindowMotion.Clock());
        if (_tablesAfterSuck)
        {
            _tablesAfterSuck = false;
            if (LayoutShown) ShowFinalLayoutItems();   // 吸い込み完了後に各区画の表変換等を適用
            else ApplyTables();
        }
        _host.TouchPanelGen();
    }

    /// <summary>吸い込みを打ち切って、今の文だけにする</summary>
    private void StopSuck()
    {
        WindowMotion.Cancel(_ghosts);
        _tablesAfterSuck = false;
        if (_ghosts.Count == 0) return;
        _ghosts.Clear();
        RenderShown(WindowMotion.Clock());
    }

    /// <summary>吸い込み中の行がある（テスト用）</summary>
    internal bool Sucking => _ghosts.Count > 0;
    /// <summary>画面に見えている本文（吸い込み中の残りを含む。テスト用）</summary>
    internal string ShownText => _model;

    /// <summary>思考のdelta（最後の4000字だけ出す）。空なら欄を畳む。
    /// 表示そのものは本文deltaが出すので、ここは窓を出さない</summary>
    public void ApplyThink(string think)
    {
        string tail = StreamText.ThinkTail(think);
        if (_think.Text != tail)
        {
            _think.Text = tail;
            if (_thinkFollow) _thinkSv.ScrollToEnd();
        }
        var vis = tail.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_thinkSv.Visibility != vis)
        {
            _thinkSv.Visibility = vis;
            _thinkSep.Visibility = vis;
        }
        _host.TouchPanelGen();
    }

    /// <summary>完成の仕上げ（done ok・keep_view=True）。ストリーの続きなら末尾だけ、
    /// 違う文なら見ていた位置を保って置き換。思考欄は畳む。
    /// 書き起こし文の残りが外れる時は吸い込ませ、表の組み替えは吸い込みの後</summary>
    public void ShowFinal(string text)
    {
        if (text.Length > 0 && text != _target) SetTarget(text);
        if (_ghosts.Count > 0) _tablesAfterSuck = true;
        else if (LayoutShown) ShowFinalLayoutItems();   // 吸い込み中なら完了後、終わっていればすぐ各区画へ適用
        else ApplyTables();    // 出し終わった今だけ、答えの中の表を表に組み替える
        ApplyThink("");   // doneには思考が無いので欄を畳む
        _host.TouchPanelGen();
    }

    /// <summary>ぶん投げ完了後の本文（テスト・診断用）。吸い込み中でも答えの文</summary>
    public string ModelText => _target;

    /// <summary>思考欄の今の文字（空なら畳まれている）</summary>
    public string ThinkText => _think.Text;

    /// <summary>別の解答欄（窓に重ねる⇔外の解答欄の切替前の側）に出ていた答えをそのまま写す。
    /// 本文・思考・追加の問いの入力</summary>
    internal void AdoptFrom(AnswerView o)
    {
        SetLayout(o._layout);   // 位置の反映も写す
        if (o.ModelText.Length > 0 && o.ModelText != _target) ApplyBody(o.ModelText);
        if (o._tablesShown || o._otslHtmlShown) ApplyTables();   // 出し終わっていた答えは表（か HTML の文字）のまま写す
        ApplyThink(o.ThinkText);
        _followEnt.Text = o._followEnt.Text;
        _followChk.IsChecked = o._followChk.IsChecked;
    }

    /// <summary>本文だけを空にする（案内を下ろす時。思考欄などは触らない）</summary>
    public void ClearBody()
    {
        AbortEdit(false);
        WindowMotion.Cancel(_ghosts);
        _ghosts.Clear();
        _tablesAfterSuck = false;
        _target = "";
        _model = "";
        _bodyDirty = false;
        ReplaceDoc("");
        SetLayout(null);
    }
}
