using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Bunnagetaro5.Services;

namespace Bunnagetaro5.Views;

/// <summary>表として読めなかった表（OTSL・HTML・Markdown の元の文字）を直す窓。セルごとの欄ではなく、表の元の文字そのものを直す欄
/// （式を直す窓と同じ形）。読めなかった理由（TableText の理由の文）を欄の下に出し、打つのが止まって少したつと解答欄へ反映する
/// （読めた時は解答欄がその場で表になる）。モードレス。OK（Ctrl+Enter）で ResultText に中身を入れて閉じ、やめる（Esc・×）は null のまま閉じる</summary>
internal sealed class EditTableTextWindow : Window
{
    private readonly TextBox _box = new();
    private readonly TextBlock _note = new() { Visibility = Visibility.Collapsed, Foreground = Brushes.Firebrick, TextWrapping = TextWrapping.Wrap };
    private readonly Button _ok = new() { Content = "OK", Width = 84, Margin = new Thickness(0, 0, 8, 0) };
    private readonly Action<string>? _live;
    private readonly Func<string, (bool Ok, string? Error)>? _check;
    private readonly DispatcherTimer _timer;

    /// <summary>OK で閉じた時の直した元の文字。やめた時は null</summary>
    internal string? ResultText { get; private set; }

    /// <summary>「読めません」を出しているか（テスト用）</summary>
    internal bool CannotReadShown => _note.Visibility == Visibility.Visible;

    internal TextBox Box => _box;
    internal string NoteText => _note.Text;

    /// <param name="text">今の表の元の文字</param>
    /// <param name="error">読めなかった理由（最初に出す）</param>
    /// <param name="avoid">重ねたくない四角（直している所。画面の DIP）</param>
    /// <param name="live">打つのが止まった時に、解答欄へ反映する</param>
    /// <param name="check">その文字が表として読めるか（読めなければ理由）</param>
    internal EditTableTextWindow(Window? owner, string text, string? error, Rect? avoid = null,
                                 Action<string>? live = null, Func<string, (bool Ok, string? Error)>? check = null)
    {
        _live = live;
        _check = check;
        Title = Lang.T("表を直す（元の文字）", "Edit table (source text)");
        Owner = owner;
        WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Width = 560;
        Height = 300;
        MinWidth = 360;
        MinHeight = 200;
        EditPlacement.Place(this, avoid);

        var grid = new Grid { Margin = new Thickness(12) };
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 60 });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        EditBoxMenu.Attach(_box);   // 再変換の候補を出さない
        _box.AcceptsReturn = true;
        _box.AcceptsTab = false;
        _box.TextWrapping = TextWrapping.Wrap;
        _box.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        _box.FontFamily = new FontFamily("Consolas, BIZ UDGothic, MS Gothic");
        _box.FontSize = 14;
        _box.Text = text;
        _box.TextChanged += (_, _) => { Refresh(); _timer!.Stop(); _timer.Start(); };
        Grid.SetRow(_box, 0);
        grid.Children.Add(_box);

        var info = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        info.Children.Add(_note);
        info.Children.Add(new TextBlock
        {
            Text = Lang.T("打った文字は解答欄にそのまま反映されます（表として読めると、その場で表になります）",
                "Changes appear in the answer as you type (it becomes a table as soon as it can be read)"),
            Foreground = Brushes.Gray, FontSize = 12, TextWrapping = TextWrapping.Wrap,
        });
        Grid.SetRow(info, 1);
        grid.Children.Add(info);

        var cancel = new Button { Content = Lang.T("やめる", "Cancel"), Width = 84 };
        _ok.Click += (_, _) => Accept();
        cancel.Click += (_, _) => { ResultText = null; Close(); };
        var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
        btns.Children.Add(_ok);
        btns.Children.Add(cancel);
        Grid.SetRow(btns, 2);
        grid.Children.Add(btns);
        Content = grid;

        _timer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher) { Interval = TimeSpan.FromMilliseconds(EditMathWindow.LiveDelayMs) };
        _timer.Tick += (_, _) => { _timer.Stop(); Tick(); };

        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { ResultText = null; e.Handled = true; Close(); }
            else if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Control) != 0) { e.Handled = true; Accept(); }
        };
        Loaded += (_, _) => { _box.Focus(); _box.CaretIndex = 0; };
        Closed += (_, _) => _timer.Stop();
        ShowReason(false, error);
        Refresh();
    }

    /// <summary>OK を押せるか（空は不可）</summary>
    internal void Refresh() => _ok.IsEnabled = _box.Text.Trim().Length > 0;

    /// <summary>打つのが止まった: 解答欄へ反映し、読めるかを確かめる</summary>
    internal void Tick()
    {
        string t = _box.Text;
        if (_ok.IsEnabled) _live?.Invoke(t);
        if (_check is not null)
        {
            var (ok, err) = _check(t);
            ShowReason(ok, err);
        }
    }

    private void ShowReason(bool ok, string? err)
    {
        string head = Lang.T("この表は読めません", "Can't read this table");
        _note.Text = err is { Length: > 0 } ? head + "\n" + err : head;
        _note.Visibility = ok ? Visibility.Collapsed : Visibility.Visible;
    }

    internal void Accept()
    {
        if (!_ok.IsEnabled) return;
        _timer.Stop();
        ResultText = _box.Text;
        Close();
    }
}
