using System;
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

/// <summary>
/// 設定ページ。見出し行は「← 設定」（ログへ戻る）＋右端に「上級者モード」トグルスイッチ。
/// 左サイドメニューでカテゴリ（AI接続・プリセット・表示・枠・操作・ホットキー・記録・起動 ／ 最下部に使い方）を切り替える。
/// 値は変えたらその場で settings へ書き、保存は 300ms 間引く。
/// </summary>
public partial class SettingsPage : UserControl, Bunnagetaro5.Input.IBindFields, Bunnagetaro5.Session.IModelListView, Bunnagetaro5.Session.IBarSettingsView
{
    public const string CatAi = "ai";
    public const string CatPresets = "presets";
    public const string CatDisplay = "display";
    public const string CatInput = "input";
    public const string CatSystem = "system";
    public const string CatHelp = "help";

    private readonly Action _showLog;
    private readonly ConfigStore _cfg;
    private readonly Action<string> _setStatus;
    private readonly bool _hasIconFont;

    // ---- 左メニューとカテゴリ別パネル ----
    private readonly Dictionary<string, StackPanel> _catPanels = new();
    private readonly Dictionary<string, NavEntry> _navEntries = new();
    public string CurrentCategory { get; private set; } = CatAi;

    private sealed record NavEntry(Border Root, Rectangle Mark, TextBlock? Icon, TextBlock Label);

    // ---- AI接続 ----
    private SettingRow _connRow = null!;
    private ComboBox _urlBox = null!;
    private Button _testBtn = null!;
    private Button _fetchBtn = null!;
    private bool _fillingUrl;
    private System.Threading.CancellationTokenSource? _connCts;

    // ---- キャプチャ窓の枠 ----
    private TextBox _borderColorBox = null!;
    private Border _borderColorSwatch = null!;
    private SettingRow _borderColorRow = null!;
    private Slider _borderAlphaSlider = null!;
    private TextBlock _borderAlphaLbl = null!;
    private NumCtl _borderPxNum = null!;

    // ---- 答えの表示 ----
    private RadioButton _placeInside = null!, _placeOutside = null!;
    private TextBox _bgBox = null!, _fgBox = null!;
    private Border _bgSwatch = null!, _fgSwatch = null!;
    private SettingRow _bgRow = null!, _fgRow = null!;
    private Slider _alphaSlider = null!;
    private TextBlock _alphaLbl = null!;
    private ComboBox _fontCb = null!;
    private SettingRow _fontRow = null!;
    private TextBox _sizeBox = null!;
    private SettingRow _sizeRow = null!;
    private Border _previewBg = null!;
    private TextBlock _previewText = null!;
    // 外窓（枠の外に出す解答欄）の色・不透明度・見本
    private TextBox _stripBgBox = null!, _stripFgBox = null!;
    private Border _stripBgSwatch = null!, _stripFgSwatch = null!;
    private SettingRow _stripBgRow = null!, _stripFgRow = null!;
    private Slider _stripAlphaSlider = null!;
    private TextBlock _stripAlphaLbl = null!;
    private Border _previewStripBg = null!;
    private TextBlock _previewStripText = null!;
    private Slider _paraSpacingSlider = null!;
    private TextBlock _paraSpacingLbl = null!;
    private Slider _lineSpacingSlider = null!;
    private TextBlock _lineSpacingLbl = null!;
    private Button _lineSpacingResetBtn = null!;
    private bool _suppressLineSpacing;

    // ---- プリセット・生成 ----
    private List<JsonObject> _pitems = new();   // prompts の作業コピー
    private int _pcur;                          // 選んでいる位置＝使っているプリセット
    private bool _filling;                      // 欄をプログラム側で書き換えている（commit を止める）
    private bool _presetRejected;               // 欄を直すところがあり切り替えを取り消した
    private string _lastNote = "";              // Note() が最後に出した文言（バーからの拒否理由取り出し用）
    private int _selfWriteDepth;                // 設定ページ自身の書き込み中は PropertyChanged での再読込を止める
    private bool _suppressBarRefresh;           // バー側で拒否された時は RefreshFromBar を止める

    /// <summary>設定を保存した後（300ms間引き・窓を閉じる/ページを離れる時）に呼ぶ。
    /// モデル・URL・載せ方が変わっていれば載せ直す</summary>
    public Action? AfterSave;

    private ComboBox _presetCb = null!;
    private Button _addBtn = null!, _delBtn = null!, _resetBtn = null!;
    private TextBox _instrBox = null!;

    private SettingRow _rowPreset = null!;
    private StackPanel _genBox = null!;
    private ComboBox _modelCb = null!, _thinkCb = null!;
    private ComboBox _builtinSizeCb = null!;
    private ComboBox _ocrVlmModelCb = null!;
    private TextBox _ocrVlmPromptBox = null!;
    private DispatcherTimer? _ocrVlmPromptTimer;
    private CheckBox _clipChk = null!;
    private readonly List<NumCtl> _genNums = new();

    /// <summary>「けす」の確認。テストではモーダルを避けるため差し替える（本番は MessageBox）。</summary>
    public Func<string, bool>? ConfirmOverride;

    // ---- 自動トリガ / クイック / ホットキー / 記録 ----
    private CheckBox _modeChk = null!, _quickOnChk = null!, _saveShotsChk = null!;
    private ComboBox _quickBtnCb = null!;
    private TextBox _quickKeyBox = null!, _hotkeyBox = null!, _snipKeyBox = null!, _shotsBox = null!;
    private TextBlock _quickKeyNotice = null!, _hotkeyNotice = null!, _snipKeyNotice = null!;
    private readonly List<NumCtl> _trigNums = new(), _quickNums = new();

    // ---- 保存の間引き（300ms） ----
    private DispatcherTimer? _saveTimer;
    private bool _savePending;

    public SettingsPage(ConfigStore cfg, Action showLog, Action<string> setStatus)
    {
        _cfg = cfg;
        _showLog = showLog;
        _setStatus = setStatus;
        InitializeComponent();
        PageTitle.Text = Lang.T("設定", "Settings");
        ExpertModeChk.Content = Lang.T("上級者モード", "Expert mode");
        _hasIconFont = HasIconFont();
        if (!_hasIconFont)
            BackButton.Content = "←";
        BuildNavAndPanes();
        BuildBody();
        SelectCategory(CatAi);
        ApplyPreview();
        InitExpertToggle();
        _cfg.Settings.PropertyChanged += OnSettingsPropertyChanged;
        // 空白部分や別ウィンドウへ移った時も、編集中のテキストボックスからフォーカスを外して即確定する
        PreviewMouseDown += (_, e) =>
        {
            if (Keyboard.FocusedElement is System.Windows.Controls.Primitives.TextBoxBase focusedTb
                && e.OriginalSource is DependencyObject src)
            {
                DependencyObject scopeRoot = focusedTb.TemplatedParent is ComboBox cb ? cb : focusedTb;
                if (!IsDescendantOf(src, scopeRoot))
                    Keyboard.ClearFocus();
            }
        };
    }

    /// <summary>AppSettings.PropertyChanged の購読を外す</summary>
    public void Detach()
    {
        _cfg.Settings.PropertyChanged -= OnSettingsPropertyChanged;
        CancelModelOps();
        _connCts?.Cancel();
        _connCts?.Dispose();
        _connCts = null;
    }

    private static void BindCommitOnFocusLoss(UIElement el, Action commit)
    {
        el.LostFocus += (_, _) => commit();
        el.LostKeyboardFocus += (_, _) => commit();
    }

    private static bool IsDescendantOf(DependencyObject node, DependencyObject ancestor)
    {
        for (DependencyObject? cur = node; cur is not null;)
        {
            if (ReferenceEquals(cur, ancestor)) return true;
            cur = cur is Visual || cur is System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(cur) ?? LogicalTreeHelper.GetParent(cur)
                : LogicalTreeHelper.GetParent(cur);
        }
        return false;
    }

    private void WriteSelf(Action body)
    {
        _selfWriteDepth++;
        try { body(); }
        finally { _selfWriteDepth--; }
    }

    public void SetBarRefreshSuppressed(bool on) => _suppressBarRefresh = on;

    private void OnSettingsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_selfWriteDepth > 0) return;
        switch (e.PropertyName)
        {
            case "":
                RefreshFromBar();
                ApplyExpertMode(false);
                break;
            case nameof(AppSettings.ExpertMode):
                ApplyExpertMode(IsLoaded);
                break;
            case nameof(AppSettings.Mode):
                SyncModeFromBar(_cfg.Settings.Mode == "auto");
                break;
            case nameof(AppSettings.PromptActive):
            case nameof(AppSettings.Prompts):
            case nameof(AppSettings.OcrSplitMode):
                if (!_suppressBarRefresh) RefreshFromBar();
                break;
        }
    }

    private void Back_Click(object sender, RoutedEventArgs e) => _showLog();

    // ================= 組み立て =================

    private void BuildBody()
    {
        BuildAiSection();
        BuildPresetSection();
        BuildAnswerSection();
        BuildCaptureBorderSection();
        BuildQuickSection();
        BuildHotkeySection();
        BuildTrigSection();
        BuildRecordSection();
        BuildStartupSection();
        BuildBarHelpSection();
    }

    // ================= 入力まわりの即反映 =================
    private void NotifyInputChanged() => SetBindNotice("", "");

    // ================= 保存の間引き =================

    /// <summary>settingsは変えたが書き込めていない、の状態。300msおきにまとめて書く。</summary>
    private void SaveSoon()
    {
        _savePending = true;
        if (_saveTimer is null)
        {
            _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
            _saveTimer.Tick += (_, _) =>
            {
                _saveTimer!.Stop();
                _savePending = false;
                _cfg.Save();
                AfterSave?.Invoke();
            };
        }
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    /// <summary>ページを離れる時・窓を閉じる時に、間引き待ちの保存を今すぐやる。</summary>
    public void FlushPendingSave()
    {
        _saveTimer?.Stop();
        if (_savePending)
        {
            _savePending = false;
            _cfg.Save();
            AfterSave?.Invoke();
        }
    }
}
