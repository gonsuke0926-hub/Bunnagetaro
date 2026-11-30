using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Bunnagetaro5.Services;

namespace Bunnagetaro5.Pages;

/// <summary>設定ページの「モデル」カード（既定モデルの一覧・ほかのモデル）。SettingsPage の partial class。</summary>
public partial class SettingsPage
{
    /// <summary>既定モデル欄の1件。SizeJa/SizeEn は入れる前に出す目安（空なら入っているときだけ実際の大きさを出す）。</summary>
    private sealed record RecModel(string Key, string TitleJa, string TitleEn, string Model, string SizeJa, string SizeEn);

    private static readonly RecModel[] RecModels =
    {
        new("0", "翻訳（PLaMo 3 Translate 0.8B）", "Translate (PLaMo 3 Translate 0.8B)", "hf.co/pfnet/plamo-3-translate-0.8b-GGUF:Q4_K_M", "約 0.6 GB", "~0.6 GB"),
        new("1", "翻訳（PLaMo 3 Translate 2B・精度重視）", "Translate (PLaMo 3 Translate 2B, high accuracy)", "hf.co/pfnet/plamo-3-translate-2b-GGUF:Q4_K_M", "約 1.8 GB", "~1.8 GB"),
        new("2", "OCR・数式", "OCR / Formula", "glm-ocr", "", ""),
        new("3", "表", "Table", "hf.co/PaddlePaddle/PaddleOCR-VL-1.6-GGUF", "", ""),
    };

    /// <summary>既定モデルの1行ぶんの部品。</summary>
    private sealed class RecRowUi
    {
        public RecModel Rec = null!;
        public SettingRow Row = null!;
        public Button InstallBtn = null!, RemoveBtn = null!, CancelBtn = null!;
        public Border InstalledBadge = null!;
        public TextBlock StatusText = null!;
        public ProgressBar Bar = null!;
        public StackPanel Panel = null!;
        /// <summary>入っている時の Ollama 上の名前（":latest" 付きなど。消す時に使う）。</summary>
        public string InstalledName = "";
    }

    private readonly List<RecRowUi> _recRows = new();

    // ---- ほかのモデル：入れる ----
    private TextBox _pullNameBox = null!;
    private Button _pullBtn = null!, _pullCancelBtn = null!;
    private ProgressBar _pullBar = null!;
    private TextBlock _pullText = null!;
    private StackPanel _pullProgressPanel = null!;
    private CancellationTokenSource? _pullCts;
    private bool _closeHooked;
    /// <summary>いま入れている行（おすすめの行）。「ほかのモデル」で入れている時や、動いていない時は null。</summary>
    private RecRowUi? _pullingRec;

    // ---- ほかのモデル：消す ----
    private ComboBox _rmModelCb = null!;
    private Button _rmModelBtn = null!;
    private CancellationTokenSource? _rmCts;
    /// <summary>最後に取った導入済みモデルの大きさ（消す前の確かめの窓・一覧の大きさに出す）。</summary>
    private Dictionary<string, long> _modelSizes = new();

    // ---- 結果の文・案内 ----
    private TextBlock _modelNote = null!;
    private Border _modelNoteBox = null!;

    /// <summary>入れる・消すは同時に1つだけ。動いている間は true。</summary>
    internal bool ModelOpBusy { get; private set; }

    /// <summary>進み具合を、呼んだスレッドのまま受ける（Progress&lt;T&gt; のように後回しにしない）。</summary>
    private sealed class DirectProgress : IProgress<OllamaClient.PullProgress>
    {
        private readonly Action<OllamaClient.PullProgress> _on;
        public DirectProgress(Action<OllamaClient.PullProgress> on) => _on = on;
        public void Report(OllamaClient.PullProgress value) => _on(value);
    }

    private static Brush ThemeBrush(string key, Color fallback)
    {
        if (Application.Current?.TryFindResource(key) is Brush b) return b;
        var nb = new SolidColorBrush(fallback);
        nb.Freeze();
        return nb;
    }

    private static Brush AccentBrush() => ThemeBrush("Accent", Color.FromRgb(0x00, 0x67, 0xC0));

    /// <summary>細くて角が丸い進み具合の帯。色はボタンと同じアプリの青（Accent）、下の線は薄い灰色。
    /// 大きさが分かるまでは空のまま（つないでいる間は文だけで知らせる）。</summary>
    private static ProgressBar MakeThinBar(string name)
    {
        var tpl = new ControlTemplate(typeof(ProgressBar));
        var track = new FrameworkElementFactory(typeof(Border)) { Name = "PART_Track" };
        track.SetValue(Border.BackgroundProperty, SettingRow.DividerBrush());
        track.SetValue(Border.CornerRadiusProperty, new CornerRadius(3));
        var ind = new FrameworkElementFactory(typeof(Border)) { Name = "PART_Indicator" };
        ind.SetValue(Border.BackgroundProperty, AccentBrush());
        ind.SetValue(Border.CornerRadiusProperty, new CornerRadius(3));
        ind.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Left);
        track.AppendChild(ind);
        tpl.VisualTree = track;
        return new ProgressBar
        {
            Height = 5, Minimum = 0, Maximum = 100, Value = 0, IsIndeterminate = false, Name = name,
            VerticalAlignment = VerticalAlignment.Center, Template = tpl, BorderThickness = new Thickness(0),
        };
    }

    /// <summary>帯・文・やめるの組（既定モデルの行の下にも、「ほかのモデル」の行の下にも置く）。</summary>
    private (StackPanel Panel, ProgressBar Bar, TextBlock Text, Button Cancel) MakeProgressParts(string barName, string textName, string cancelName)
    {
        var bar = MakeThinBar(barName);
        var text = new TextBlock { FontSize = 12, Foreground = SettingRow.SubtleBrush(), Name = textName, Margin = new Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap };
        var cancel = new Button { Content = Lang.T("やめる", "Cancel"), Name = cancelName, FontSize = 12, Margin = new Thickness(10, 0, 0, 0), Padding = new Thickness(10, 3, 10, 3) };
        cancel.Click += (_, _) => { try { _pullCts?.Cancel(); } catch (ObjectDisposedException) { } };
        var line = new Grid();
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(bar, 0);
        Grid.SetColumn(cancel, 1);
        line.Children.Add(bar);
        line.Children.Add(cancel);
        var panel = new StackPanel { Visibility = Visibility.Collapsed };
        panel.Children.Add(line);
        panel.Children.Add(text);
        return (panel, bar, text, cancel);
    }

    /// <summary>「モデル」のカード全体（既定モデルの一覧＋上級者モードの「ほかのモデル」）。</summary>
    private Border BuildModelCard()
    {
        var items = new List<UIElement> { GroupHeading(Lang.T("既定モデル", "Default models")) };
        _recRows.Clear();
        for (int i = 0; i < RecModels.Length; i++)
        {
            var ui = BuildRecRow(RecModels[i]);
            _recRows.Add(ui);
            items.Add(ui.Row);
        }

        // 入れた・消した・失敗した、の通知バナー（最後の既定モデル行と同じ塊にして、非表示時に余計な区切り線が出ないようにする）
        _modelNote = new TextBlock { FontSize = 12, Foreground = ThemeBrush("Text", Color.FromRgb(0x1B, 0x1B, 0x1B)), TextWrapping = TextWrapping.Wrap, Name = "ModelNote" };
        _modelNoteBox = new Border
        {
            Background = SettingRow.SubtleSurfaceBrush(),
            BorderBrush = SettingRow.CardBorderBrush(),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(12, 7, 12, 7),
            Margin = new Thickness(14, 4, 14, 10),
            Visibility = Visibility.Collapsed,
            Child = _modelNote,
        };
        if (items[^1] is SettingRow lastRec)
        {
            lastRec.AsGrouped();
            var tail = new StackPanel();
            tail.Children.Add(lastRec);
            tail.Children.Add(_modelNoteBox);
            items[^1] = tail;
        }

        // 「ほかのモデル」（入れる・消す・注意書き）は上級者モードの中へ
        var otherBox = new StackPanel();
        otherBox.Children.Add(GroupHeading(Lang.T("ほかのモデル", "Other models")));
        otherBox.Children.Add(BuildPullRow().AsGrouped());
        otherBox.Children.Add(MakeDivider());
        otherBox.Children.Add(BuildRemoveRow().AsGrouped());
        otherBox.Children.Add(MakeDivider());
        otherBox.Children.Add(new Border
        {
            Background = SettingRow.SubtleSurfaceBrush(),
            CornerRadius = new CornerRadius(0, 0, 7, 7),
            Padding = new Thickness(14, 9, 14, 10),
            Child = new TextBlock
            {
                Text = Lang.T("※ 別のモデルを使う場合は、「プリセット」のモデル欄と指示（プロンプト）を合わせて変更してください。",
                              "* To use other models, change both the model and the instructions (prompt) in Presets."),
                FontSize = 12, Foreground = SettingRow.SubtleBrush(), TextWrapping = TextWrapping.Wrap,
            },
        });
        var otherWrap = MakeExpertWrap(otherBox, withTopDivider: true);
        otherWrap.Name = "OtherModelsExpertWrap";
        items.Add(otherWrap);

        var card = MakeGroupCard(items.ToArray());

        // 設定のあるウィンドウが閉じられたら、入れている途中の物はやめる
        Loaded += (_, _) =>
        {
            if (_closeHooked || Window.GetWindow(this) is not Window w) return;
            _closeHooked = true;
            w.Closed += (_, _) => CancelModelOps();
        };
        UpdateRecRows();
        return card;
    }

    private RecRowUi BuildRecRow(RecModel rec)
    {
        var ui = new RecRowUi { Rec = rec };
        string k = rec.Key;
        ui.InstallBtn = new Button { Content = Lang.T("入れる", "Install"), Name = "RecInstall" + k, MinWidth = 72 };
        if (Application.Current?.TryFindResource("PrimaryButton") is Style pst) ui.InstallBtn.Style = pst;
        ui.InstallBtn.Click += (_, _) => _ = PullAsync(rec.Model);
        ui.InstalledBadge = new Border
        {
            Name = "RecInstalled" + k,
            Background = ThemeBrush("AccentSoft", Color.FromRgb(0xD6, 0xE8, 0xF8)),
            BorderBrush = ThemeBrush("AccentSoftBorder", Color.FromRgb(0xA8, 0xCB, 0xEE)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(11),
            Padding = new Thickness(9, 2, 9, 2),
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = Lang.T("✓ 入っています", "✓ Installed"),
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = ThemeBrush("AccentSoftText", Color.FromRgb(0x00, 0x46, 0x7F)),
                TextWrapping = TextWrapping.NoWrap,
            },
        };
        ui.RemoveBtn = new Button { Content = Lang.T("消す", "Delete"), Name = "RecRemove" + k, MinWidth = 72 };
        ui.RemoveBtn.Click += (_, _) => { if (ui.InstalledName.Length > 0) _ = RemoveAsync(ui.InstalledName); };

        var ctl = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        ctl.Children.Add(ui.InstalledBadge);
        ctl.Children.Add(ui.RemoveBtn);
        ctl.Children.Add(ui.InstallBtn);

        ui.Row = new SettingRow(Lang.T(rec.TitleJa, rec.TitleEn), "", ctl);
        var (panel, bar, text, cancel) = MakeProgressParts("RecBar" + k, "RecStatus" + k, "RecCancel" + k);
        ui.Panel = panel; ui.Bar = bar; ui.StatusText = text; ui.CancelBtn = cancel;
        ui.Row.SetBottom(panel);
        return ui;
    }

    /// <summary>既定モデルの各行の見た目（入れる／✓ 入っています＋消す）を、いまの状態で決め直す。
    /// 入っているかは、控えてある導入済み一覧（model_list）で見る。</summary>
    private void UpdateRecRows()
    {
        if (_recRows.Count == 0) return;
        var names = ModelChoices();
        foreach (var ui in _recRows)
        {
            var rec = ui.Rec;
            ui.InstalledName = names.FirstOrDefault(n => OllamaClient.ModelInstalled(rec.Model, new[] { n })) ?? "";
            bool installed = ui.InstalledName.Length > 0;
            bool pulling = ReferenceEquals(_pullingRec, ui);
            ui.InstallBtn.Visibility = !installed && !pulling ? Visibility.Visible : Visibility.Collapsed;
            ui.InstallBtn.IsEnabled = !ModelOpBusy;
            ui.InstalledBadge.Visibility = installed && !pulling ? Visibility.Visible : Visibility.Collapsed;
            ui.RemoveBtn.Visibility = installed && !pulling ? Visibility.Visible : Visibility.Collapsed;
            ui.RemoveBtn.IsEnabled = !ModelOpBusy;
            // 説明: モデル名と大きさ。大きさの目安が無いものは、入っている時だけ実際の大きさ（/api/tags）
            string size = Lang.T(rec.SizeJa, rec.SizeEn);
            if (size.Length == 0 && installed && _modelSizes.TryGetValue(ui.InstalledName, out var b)) size = OllamaClient.FmtGb(b);
            else if (size.Length == 0 && installed) size = "";
            ui.Row.SetDesc(rec.Model + (size.Length > 0 ? "  ·  " + size : ""));
        }
    }

    private void ShowModelNote(string note)
    {
        _modelNote.Text = note;
        bool isErr = note.StartsWith("❌", StringComparison.Ordinal);
        _modelNoteBox.Background = isErr
            ? ThemeBrush("DangerSoft", Color.FromRgb(0xFD, 0xE7, 0xE9))
            : SettingRow.SubtleSurfaceBrush();
        _modelNoteBox.BorderBrush = isErr
            ? ThemeBrush("DangerSoftBorder", Color.FromRgb(0xF1, 0xB8, 0xBE))
            : SettingRow.CardBorderBrush();
        _modelNote.Foreground = isErr
            ? SettingRow.DangerBrush()
            : ThemeBrush("Text", Color.FromRgb(0x1B, 0x1B, 0x1B));
        _modelNoteBox.Visibility = string.IsNullOrEmpty(note) ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>「ほかのモデル」の「モデルを入れる」の行（名前の欄・入れるボタン・進み具合の帯・やめる）。</summary>
    private SettingRow BuildPullRow()
    {
        _pullNameBox = new TextBox { Width = 220, Name = "PullNameBox", VerticalContentAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        _pullNameBox.ToolTip = Lang.T("例: qwen3-vl:8b", "e.g. qwen3-vl:8b");
        _pullBtn = new Button { Content = Lang.T("入れる", "Install"), Name = "PullModelButton", MinWidth = 72, IsEnabled = false };
        if (Application.Current?.TryFindResource("PrimaryButton") is Style pst)
            _pullBtn.Style = pst;
        _pullNameBox.TextChanged += (_, _) => UpdateModelOpButtons();
        _pullNameBox.KeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Enter && _pullBtn.IsEnabled) { e.Handled = true; _ = PullAsync(_pullNameBox.Text); }
        };
        _pullBtn.Click += (_, _) => _ = PullAsync(_pullNameBox.Text);
        var ctl = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        ctl.Children.Add(_pullNameBox);
        ctl.Children.Add(_pullBtn);

        var row = new SettingRow(Lang.T("モデルを入れる", "Install a model"),
            Lang.T("Ollama のモデル名を入れると、ここからダウンロードします（ollama pull と同じ）", "Enter an Ollama model name to download it here (same as ollama pull)"), ctl);
        var (panel, bar, text, cancel) = MakeProgressParts("PullProgressBar", "PullStatusText", "PullCancelButton");
        _pullProgressPanel = panel; _pullBar = bar; _pullText = text; _pullCancelBtn = cancel;
        row.SetBottom(panel);
        return row;
    }

    /// <summary>入れる・消すのボタンの押せる・押せないを、いまの状態（動作中か・名前があるか）で決め直す。</summary>
    private void UpdateModelOpButtons()
    {
        _pullBtn.IsEnabled = !ModelOpBusy && _pullNameBox.Text.Trim().Length > 0;
        _pullNameBox.IsEnabled = !ModelOpBusy;
        UpdateRemoveButtons();
        UpdateRecRows();
    }

    /// <summary>入れている途中の物をやめる（窓を閉じる時・設定の後始末で呼ぶ）。</summary>
    private void CancelModelOps()
    {
        try { _pullCts?.Cancel(); } catch (ObjectDisposedException) { }
        try { _rmCts?.Cancel(); } catch (ObjectDisposedException) { }
    }

    /// <summary>モデルを入れる。同時に動かすのは1つだけ。進み具合は、おすすめの行にある物ならその行に、無ければ「ほかのモデル」の行に出す。
    /// 終わったら（成功した時）モデル一覧を取り直す。</summary>
    internal async Task PullAsync(string name)
    {
        name = (name ?? "").Trim();
        if (name.Length == 0 || ModelOpBusy) return;
        string url = _urlBox.Text.Trim();
        var rec = _recRows.FirstOrDefault(r => string.Equals(r.Rec.Model, name, StringComparison.OrdinalIgnoreCase));
        var panel = rec?.Panel ?? _pullProgressPanel;
        var bar = rec?.Bar ?? _pullBar;
        var statusText = rec?.StatusText ?? _pullText;
        if (rec is null) _pullNameBox.Text = name;
        ModelOpBusy = true;
        _pullingRec = rec;
        UpdateModelOpButtons();
        var cts = new CancellationTokenSource();
        _pullCts = cts;
        bar.Value = 0;
        statusText.Text = Lang.T("つないでいます…", "Connecting…");
        panel.Visibility = Visibility.Visible;
        ShowModelNote("");
        AppLog.Info(Lang.T("モデルを入れ始めます: ", "Starting model pull: ") + name);
        bool ok = false;
        try
        {
            await OllamaClient.PullModelAsync(url, name, new DirectProgress(p =>
            {
                if (cts.IsCancellationRequested) return;
                statusText.Text = OllamaClient.FormatPull(p);
                if (p.Fraction is double f) bar.Value = Math.Clamp(f * 100.0, 0, 100);
            }), cts.Token);
            ok = true;
            AppLog.Info(Lang.T("モデルを入れ終わりました: ", "Model pull finished: ") + name);
            _setStatus(Lang.T("モデルを入れました: " + name, "Model installed: " + name));
            ShowModelNote(Lang.T("「" + name + "」を入れました", "Installed \"" + name + "\""));
        }
        catch (OllamaCancelledException)
        {
            AppLog.Info(Lang.T("モデルを入れるのをやめました: ", "Model pull cancelled: ") + name);
            ShowModelNote(Lang.T("「" + name + "」を入れるのをやめました（途中まで落とした分は、次に入れる時に続きから使われます）",
                "Cancelled installing \"" + name + "\" (what was downloaded is reused next time)"));
        }
        catch (Exception ex)
        {
            AppLog.Warning(Lang.T("モデルを入れられませんでした: ", "Model pull failed: ") + name + " / " + ex.Message);
            ShowModelNote(Lang.T("❌ 入れられませんでした（" + name + "）: ", "❌ Could not install (" + name + "): ") + ex.Message);
        }
        finally
        {
            if (ReferenceEquals(_pullCts, cts)) _pullCts = null;
            cts.Dispose();
            panel.Visibility = Visibility.Collapsed;
            ModelOpBusy = false;
            _pullingRec = null;
            UpdateModelOpButtons();
        }
        if (ok) await RefreshModelsAsync(url);
    }

    /// <summary>「ほかのモデル」の「モデルを消す」の行（導入済みで既定モデルに無いモデルの選び欄・消すボタン）。</summary>
    private SettingRow BuildRemoveRow()
    {
        _rmModelCb = new ComboBox { Width = 220, Name = "RemoveModelCombo", Margin = new Thickness(0, 0, 8, 0) };
        _rmModelBtn = new Button { Content = Lang.T("消す", "Delete"), Name = "RemoveModelButton", MinWidth = 72, IsEnabled = false };
        _rmModelCb.SelectionChanged += (_, _) => UpdateRemoveButtons();
        _rmModelBtn.Click += (_, _) =>
        {
            if (_rmModelCb.SelectedItem is string m) _ = RemoveAsync(m);
        };
        var ctl = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        ctl.Children.Add(_rmModelCb);
        ctl.Children.Add(_rmModelBtn);
        ReloadRemoveList();
        return new SettingRow(Lang.T("モデルを消す", "Delete a model"),
            Lang.T("入れてあるモデルを選んで消します（ollama rm と同じ）。消すと、もう一度使うには入れ直しが要ります。既定モデルは上の一覧から消します",
                   "Pick an installed model to delete it (same as ollama rm). To use it again you must install it again. Default models are deleted from the list above"), ctl);
    }

    /// <summary>消すボタンの押せる・押せないを決め直す（動作中でなく、モデルを選んでいる時だけ押せる）。</summary>
    private void UpdateRemoveButtons()
    {
        if (_rmModelBtn is null || _rmModelCb is null) return;
        _rmModelBtn.IsEnabled = !ModelOpBusy && _rmModelCb.SelectedItem is string s && s.Length > 0;
        _rmModelCb.IsEnabled = !ModelOpBusy;
    }

    /// <summary>消す選び欄を、いま控えてある導入済み一覧（おすすめの物を除く）で入れ直す。選んでいた物が残っていれば選んだまま。
    /// おすすめの行の見た目も、同じ一覧で決め直す。</summary>
    private void ReloadRemoveList()
    {
        if (_rmModelCb is null) return;
        string? keep = _rmModelCb.SelectedItem as string;
        var list = ModelChoices()
            .Where(n => !RecModels.Any(r => OllamaClient.ModelInstalled(r.Model, new[] { n })))
            .ToList();
        _rmModelCb.ItemsSource = list;
        if (keep is not null && list.Contains(keep)) _rmModelCb.SelectedItem = keep;
        UpdateRemoveButtons();
        UpdateRecRows();
    }

    /// <summary>モデルを消す。確かめの窓（名前・大きさ・入れ直しが要る）で「消す」を選んだ時だけ消す。
    /// 消せたら（成功した時）モデル一覧を取り直す。同時に動かすのは1つだけ。</summary>
    internal async Task RemoveAsync(string name)
    {
        name = (name ?? "").Trim();
        if (name.Length == 0 || ModelOpBusy) return;
        string size = _modelSizes.TryGetValue(name, out var b) ? OllamaClient.FmtGb(b) : "";
        string sizeJa = size.Length > 0 ? "（" + size + "）" : "";
        string sizeEn = size.Length > 0 ? " (" + size + ")" : "";
        // 窓が無い時（テスト以外では起きない）は、消さない側へ倒す
        if (!Confirm(Lang.T("「" + name + "」" + sizeJa + " を消しますか？\n消すと、もう一度使うには入れ直しが要ります。",
                            "Delete \"" + name + "\"" + sizeEn + "?\nTo use it again, you will need to install it again."),
                     Lang.T("モデルを消す", "Delete model"), whenNoWindow: false))
            return;
        string url = _urlBox.Text.Trim();
        ModelOpBusy = true;
        UpdateModelOpButtons();
        var cts = new CancellationTokenSource();
        _rmCts = cts;
        ShowModelNote(Lang.T("「" + name + "」を消しています…", "Deleting \"" + name + "\"…"));
        AppLog.Info(Lang.T("モデルを消します: ", "Deleting model: ") + name);
        bool ok = false;
        try
        {
            await OllamaClient.DeleteModelAsync(url, name, cts.Token);
            ok = true;
            AppLog.Info(Lang.T("モデルを消しました: ", "Model deleted: ") + name);
            _setStatus(Lang.T("モデルを消しました: " + name, "Model deleted: " + name));
            ShowModelNote(Lang.T("「" + name + "」を消しました", "Deleted \"" + name + "\""));
        }
        catch (OllamaCancelledException)
        {
            AppLog.Info(Lang.T("モデルを消すのをやめました: ", "Model delete cancelled: ") + name);
            ShowModelNote(Lang.T("「" + name + "」を消すのをやめました", "Cancelled deleting \"" + name + "\""));
        }
        catch (Exception ex)
        {
            AppLog.Warning(Lang.T("モデルを消せませんでした: ", "Model delete failed: ") + name + " / " + ex.Message);
            ShowModelNote(Lang.T("❌ 消せませんでした（" + name + "）: ", "❌ Could not delete (" + name + "): ") + ex.Message);
        }
        finally
        {
            if (ReferenceEquals(_rmCts, cts)) _rmCts = null;
            cts.Dispose();
            ModelOpBusy = false;
            UpdateModelOpButtons();
        }
        if (ok) await RefreshModelsAsync(url);
    }
}
