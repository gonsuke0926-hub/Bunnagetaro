using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Bunnagetaro5.Services;

namespace Bunnagetaro5.Views;

/// <summary>表を直す窓。表の形（行・列・結合）のまま、セルごとに文字の欄を並べる。見出しのセルは太字。
/// 行・列は足せない・消せない。打つのが止まって少したつと解答欄の表へそのまま反映する（式を直す窓と同じ）。
/// OK（Ctrl+Enter）で各セルの文字を返し、やめる（Esc）で null（解答欄は呼び出し側が元へ戻す）</summary>
internal sealed class EditTableWindow : Window
{
    private readonly List<TextBox> _boxes = new();
    private readonly Action<IReadOnlyList<string>>? _live;
    private readonly DispatcherTimer _timer;

    /// <summary>OK で閉じた時の、Cells と同じ並びの新しい文字。やめた時は null</summary>
    internal IReadOnlyList<string>? ResultTexts { get; private set; }

    /// <param name="avoid">重ねたくない四角（直している表。画面の DIP）</param>
    /// <param name="live">打つのが止まった時に、解答欄へ反映する</param>
    internal EditTableWindow(Window? owner, TableGrid g, Rect? avoid = null, Action<IReadOnlyList<string>>? live = null)
    {
        _live = live;
        Title = Lang.T("表を直す", "Edit table");
        Owner = owner;
        WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Width = Math.Clamp(120.0 * g.Cols + 60, 380, 900);
        Height = Math.Clamp(40.0 * g.Rows + 150, 240, 700);
        MinWidth = 320;
        MinHeight = 220;
        EditPlacement.Place(this, avoid);

        var grid = new Grid();
        for (int c = 0; c < g.Cols; c++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 90 });
        for (int r = 0; r < g.Rows; r++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto, MinHeight = 28 });
        foreach (var cell in g.Cells)
        {
            var tb = new TextBox
            {
                Text = cell.Text,
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                MinHeight = 26,
                Margin = new Thickness(1),
                VerticalContentAlignment = VerticalAlignment.Center,
                FontWeight = cell.IsHeader ? FontWeights.Bold : FontWeights.Normal,
            };
            EditBoxMenu.Attach(tb);   // 再変換の候補を出さない
            tb.TextChanged += (_, _) => { _timer!.Stop(); _timer.Start(); };
            Grid.SetRow(tb, cell.Row);
            Grid.SetColumn(tb, cell.Col);
            Grid.SetRowSpan(tb, Math.Max(1, cell.RowSpan));
            Grid.SetColumnSpan(tb, Math.Max(1, cell.ColSpan));
            _boxes.Add(tb);
            grid.Children.Add(tb);
        }
        var sv = new ScrollViewer
        {
            Content = grid, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        var hint = new TextBlock
        {
            Text = Lang.T("打った文字は解答欄の表にそのまま反映されます", "Changes appear in the answer's table as you type"),
            Foreground = Brushes.Gray, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0),
        };

        var ok = new Button { Content = "OK", Width = 84, Margin = new Thickness(0, 0, 8, 0) };
        var cancel = new Button { Content = Lang.T("やめる", "Cancel"), Width = 84 };   // Esc は下の PreviewKeyDown で受ける（IsCancel はモードレスでは使わない）
        ok.Click += (_, _) => Accept();
        cancel.Click += (_, _) => { ResultTexts = null; Close(); };
        var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
        btns.Children.Add(ok);
        btns.Children.Add(cancel);
        var dock = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(btns, Dock.Bottom);
        DockPanel.SetDock(hint, Dock.Bottom);
        dock.Children.Add(btns);
        dock.Children.Add(hint);
        dock.Children.Add(sv);
        Content = dock;

        _timer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher) { Interval = TimeSpan.FromMilliseconds(EditMathWindow.LiveDelayMs) };
        _timer.Tick += (_, _) => { _timer.Stop(); Tick(); };

        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { ResultTexts = null; e.Handled = true; Close(); }
            else if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Control) != 0) { e.Handled = true; Accept(); }
        };
        Loaded += (_, _) => { if (_boxes.Count > 0) { _boxes[0].Focus(); _boxes[0].SelectAll(); } };
        Closed += (_, _) => _timer.Stop();
    }

    /// <summary>テスト用: セルの欄</summary>
    internal IReadOnlyList<TextBox> Boxes => _boxes;

    /// <summary>今のセルの文字（Cells と同じ並び）</summary>
    internal IReadOnlyList<string> Texts => _boxes.Select(b => b.Text).ToList();

    /// <summary>打つのが止まった: 解答欄へ反映する</summary>
    internal void Tick() => _live?.Invoke(Texts);

    internal void Accept()
    {
        _timer.Stop();
        ResultTexts = Texts;
        Close();
    }
}
