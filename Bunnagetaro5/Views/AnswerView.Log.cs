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

/// <summary>解答欄のログのカード用の入口・見た目・本文の差し替え（AnswerView を分けたもの）</summary>
public partial class AnswerView
{
    // ---------------- ログ用 ----------------

    /// <summary>ログのカードの本文に使う時の入口（XAML から作る）。思考欄・たずねる欄は無く、
    /// 色はログの画面に合わせ、高さは中身に伸びる（スクロールバーは出さない）</summary>
    public AnswerView() : this(LogHost.Instance, 0, 0) { }

    /// <summary>ログのカードの本文の見た目（文字の大きさ・段落の間・行間・LaTeX のコピーの形は解答欄の設定と同じ）。
    /// LogPage が差し替える。差し替えたら使い回しの時に付け直す</summary>
    internal static PanelStyle? LogStyle { get; set; }

    /// <summary>ログのカードのコピーの結果を状態欄へ出す先（LogPage が設定）</summary>
    internal static Action<string>? LogStatus { get; set; }

    private sealed class LogHost : IAnswerHost
    {
        public static readonly LogHost Instance = new();
        public bool FollowupSend(string question, bool withImage) => false;
        public void TouchPanelGen() { }
        public void SetStatus(string msg) => LogStatus?.Invoke(msg);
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
        public void AnswerEdited(string newText) { }
    }

    private bool _logMode;
    private bool _layoutItemMode;
    private PanelStyle? _lastStyle;
    private PanelStyle? _logStyleApplied;
    private bool _logCopyEnabled = true;

    public static readonly DependencyProperty LogTextProperty = DependencyProperty.Register(
        nameof(LogText), typeof(string), typeof(AnswerView),
        new PropertyMetadata("", (d, e) => ((AnswerView)d).OnLogText((string?)e.NewValue ?? "")));

    /// <summary>ログのカードの本文（カードの使い回しで DataContext が変わると、ここが変わって本文が組み直される）</summary>
    public string LogText { get => (string)GetValue(LogTextProperty); set => SetValue(LogTextProperty, value); }

    public static readonly DependencyProperty LogCopyEnabledProperty = DependencyProperty.Register(
        nameof(LogCopyEnabled), typeof(bool), typeof(AnswerView),
        new PropertyMetadata(true, (d, e) => ((AnswerView)d)._logCopyEnabled = (bool)e.NewValue));

    /// <summary>失敗・ぶん投げ中のカードは「答えをすべてコピー」を無効にする</summary>
    public bool LogCopyEnabled { get => (bool)GetValue(LogCopyEnabledProperty); set => SetValue(LogCopyEnabledProperty, value); }

    /// <summary>ログ用にする（XAML で最初に付ける）</summary>
    public bool LogMode
    {
        get => _logMode;
        set
        {
            if (_logMode == value || !value) return;
            _logMode = true;
            _thinkSep.Visibility = Visibility.Collapsed;
            _thinkSv.Visibility = Visibility.Collapsed;
            _followRow.Visibility = Visibility.Collapsed;
            _body.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
            _body.Padding = new Thickness(0);
            _body.FontFamily = Application.Current?.TryFindResource("UiFont") as FontFamily ?? new FontFamily("Yu Gothic UI");
            _body.Foreground = Application.Current?.TryFindResource("Text") as Brush ?? Brushes.Black;
            BuildLogCopyMenu();
            if (LogText.Length > 0) OnLogText(LogText);   // 先に本文が入っていた時
        }
    }

    /// <summary>ログ用の本文の右クリック。選んだ所があれば「コピー」（選んだ所だけ）と「答えをすべてコピー」。
    /// 式の上は式の画像に付けた「LaTeXでコピー」「画像でコピー」が出る</summary>
    private void BuildLogCopyMenu()
    {
        var miSel = new MenuItem { Header = Lang.T("コピー", "Copy") };
        miSel.Click += (_, _) => CopyAnswer(SelectedCopy());
        var miAll = new MenuItem { Header = Lang.T("答えをすべてコピー", "Copy full answer") };
        miAll.Click += (_, _) => CopyAnswer(FullCopy());
        var menu = new ContextMenu();
        menu.Items.Add(miSel);
        menu.Items.Add(miAll);
        menu.Opened += (_, _) =>
        {
            miSel.Visibility = SelectedText().Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            miAll.IsEnabled = _logCopyEnabled;
        };
        _body.ContextMenu = menu;
    }

    private void ApplyLogStyle(PanelStyle st)
    {
        _logStyleApplied = st;
        _copyForm = MathText.ParseCopyForm(st.LatexCopy);
        _convertOtslTable = st.ConvertOtslTable;
        _convertHtmlTable = st.ConvertHtmlTable;
        _convertLatexMath = st.ConvertLatexMath;
        _convertMarkdown = st.ConvertMarkdown;
        _allowEdit = st.AllowEditAnswer;
        _body.FontSize = st.FontSize;
        _paraSpacingPx = st.ParaMarginPx;
        _displayMathMarginPx = st.DisplayMathMarginPx;
        _body.Document.LineStackingStrategy = LineStackingStrategy.MaxHeight;
        _body.Document.LineHeight = st.EffectiveLineHeight;
    }

    private void OnLogText(string text)
    {
        if (!_logMode) return;
        if (LogStyle is { } st && !ReferenceEquals(st, _logStyleApplied)) ApplyLogStyle(st);
        AbortEdit(false);
        _model = text;
        _target = text;
        ReplaceDoc(text);   // 前のカードの式・順番待ちはここで外れる（NewDocGen）
        ApplyTables();      // ログは最初から出来上がった答えなので最初から表で出す
    }
}
