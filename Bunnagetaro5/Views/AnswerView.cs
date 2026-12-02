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

/// <summary>
/// 解答欄の中身。解答欄(中)の AnswerPanel と帯(外)の AnswerStrip が
/// 同じ部品を載せる。本文（式込み）・思考欄・追加の問いの欄・ストリーミングの反映・コピー・見た目の適用。
/// 窓としての仕事（位置合わせ・リサイズ・透過・影・出し入れ）は持たない。
/// 本文は読み取り専用の RichTextBox: 選択・Ctrl+C・右クリック「選択部分をコピー」「全文をコピー」。
/// 本文には LaTeX 式を混ぜられる: $...$ は文中、$$..$$・\[..\] は独立行で中央。
/// ストリーミング中は文字で出し、閉じ記号で式に差し替え。表示できない式は元の文字のまま。
/// 思考欄は本文の下。思考が無い間は畳み、有る間だけ出る。
/// </summary>
public partial class AnswerView : UserControl
{
    private readonly IAnswerHost _host;

    private readonly Border _root = new();
    private readonly Border _thinkSep = new();
    private readonly ScrollViewer _thinkSv = new();
    private readonly TextBlock _think = new();
    private readonly RichTextBox _body = new();

    // 追加の問いの1行欄。枠の子なので窓の出し入れ・透明度・色へついてくる
    private readonly TextBlock _followLbl = new() { Text = Lang.T("たずねる", "Ask") };
    private readonly CheckBox _followChk = new() { Content = Lang.T("画像も", "With image"), IsChecked = false };
    private readonly TextBox _followEnt = new();
    private readonly DockPanel _followRow = new();

    /// <summary>今表示している本文の全文（差分追加の判定に使う）</summary>
    private string _model = "";

    /// <summary>答えの文（コピー・追加の問いの対手）。画面の _model は、吸い込み中の
    /// 書き起こし文の残りを付けた分だけ長いことがある</summary>
    private string _target = "";
    private readonly List<SuckText.Ghost> _ghosts = new();
    private readonly SuckText.RateMeter _rate = new();
    private bool _tablesAfterSuck;

    /// <summary>今の文書に載っている式込みの区切れ目（末尾だけの伸びなら
    /// 組み直さずAppendTextで速くする）と、式が1つでも載っているかの印</summary>
    private List<MathSeg> _segs = new();
    private bool _docMath;

    // 段落間・行間とストリーミング追記時の末尾改行状態
    private const string DisplayMathTag = "dp";
    private double _paraSpacingPx = PanelStyle.DefaultSize * PanelStyle.DefaultParaSpacing;
    private double _displayMathMarginPx = PanelStyle.DefaultSize * PanelStyle.DisplayMathParaSpacing;
    private bool _needNewPara;
    private bool _tailSingleNewline;

    /// <summary>出し終わった答えの表を WPF の表に組み替えた文書か（流している間・組み直しの後は false）</summary>
    private bool _tablesShown;
    private List<AnswerPart>? _tableParts;

    /// <summary>思考欄の自動追従。上へスクロールで止まる</summary>
    private bool _thinkFollow = true;

    /// <summary>解答欄に触れた最後の時刻（巡回が「自分の表示」と見なす材料）</summary>
    public DateTime LastInteractUtc { get; private set; } = DateTime.MinValue;

    /// <summary>「たずねる」欄の右の余白。窓内パネルの右端には細バーが重なるので広め（18）、帯は6</summary>
    public double FollowRightMargin { get; }

    /// <summary>本文（窓側が余白ドラッグなどの入力を足すため）</summary>
    internal RichTextBox Body => _body;

    /// <summary>テスト用: 「たずねる」欄の書きかけ（隠しても消えないことの確認）</summary>
    internal string AskDraftForTest() => _followEnt.Text;
    internal void SetAskDraftForTest(string t) => _followEnt.Text = t;

    /// <summary>思考欄の高さの上限（窓の高さに合わせて窓側が変える）</summary>
    public double ThinkMaxHeight
    {
        get => _thinkSv.MaxHeight;
        set => _thinkSv.MaxHeight = value;
    }

    internal AnswerView(IAnswerHost host, double followRightMargin, double thinkMaxHeight)
    {
        _host = host;
        FollowRightMargin = followRightMargin;
        BuildLayout();
        _thinkSv.MaxHeight = thinkMaxHeight;
        // 解答欄が隠れた・閉じた時は、直している窓をやめて元の答えへ戻す（ただしキャプチャ窓を引いている間の一時的な隠れは除く）
        IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is false && _editSession is not null && !EditSessions.PanelHiddenByDrag) AbortEdit(true);
        };
    }

    /// <summary>細スクロールバー。Track地は背景と同化、棒は文字色から作る。
    /// 既定の17px幅のバーの代わりにこのテンプレを解答欄の中のバー全部へ適用する</summary>
    internal const string SlimSbXaml =
        "<Style TargetType='ScrollBar' " +
        "xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' " +
        "xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' " +
        "xmlns:l='clr-namespace:Bunnagetaro5;assembly=Bunnagetaro'>" +
        "<Setter Property='Background' Value='{DynamicResource PanelSbBg}'/>" +
        // 既定テーマの ScrollBar は MinWidth/MinHeight=17 を持つので、8 にするには 0 へ戻す必要がある
        "<Setter Property='MinWidth' Value='0'/>" +
        "<Setter Property='MinHeight' Value='0'/>" +
        // 縦は幅だけ・横は高さだけ8（両方固定すると縦バーが8px四方になって右端の中央に潰れて出る）
        "<Setter Property='Template'>" +
        "<Setter.Value>" +
        "<ControlTemplate TargetType='ScrollBar'>" +
        "<Grid Background='{TemplateBinding Background}'>" +
        "<Track x:Name='PART_Track' IsDirectionReversed='True' Orientation='{TemplateBinding Orientation}'>" +
        // Track は棒の最小長を約8px（システム値）に固定し Thumb.MinHeight を見ない。長い答えで棒が点になるので、
        // 棒が最小長(24px)に満たない分だけ ViewportSize を水増しして棒を伸ばす（位置の対応は Track が同じ値で計算するので崩れない）
        "<Track.ViewportSize>" +
        "<MultiBinding Converter='{x:Static l:ThumbMin.Instance}'>" +
        "<Binding Path='ViewportSize' RelativeSource='{RelativeSource TemplatedParent}'/>" +
        "<Binding Path='Minimum' RelativeSource='{RelativeSource TemplatedParent}'/>" +
        "<Binding Path='Maximum' RelativeSource='{RelativeSource TemplatedParent}'/>" +
        "<Binding Path='Orientation' RelativeSource='{RelativeSource TemplatedParent}'/>" +
        "<Binding Path='ActualHeight' RelativeSource='{RelativeSource Self}'/>" +
        "<Binding Path='ActualWidth' RelativeSource='{RelativeSource Self}'/>" +
        "</MultiBinding>" +
        "</Track.ViewportSize>" +
        "<Track.DecreaseRepeatButton>" +
        "<RepeatButton Command='{x:Static ScrollBar.PageUpCommand}' Opacity='0' Focusable='False'/>" +
        "</Track.DecreaseRepeatButton>" +
        "<Track.Thumb>" +
        "<Thumb>" +
        "<Thumb.Template>" +
        "<ControlTemplate TargetType='Thumb'>" +
        "<Border x:Name='Tb' Background='{DynamicResource PanelSbThumb}' CornerRadius='3'/>" +
        "</ControlTemplate>" +
        "</Thumb.Template>" +
        "</Thumb>" +
        "</Track.Thumb>" +
        "<Track.IncreaseRepeatButton>" +
        "<RepeatButton Command='{x:Static ScrollBar.PageDownCommand}' Opacity='0' Focusable='False'/>" +
        "</Track.IncreaseRepeatButton>" +
        "</Track>" +
        "</Grid>" +
        "</ControlTemplate>" +
        "</Setter.Value>" +
        "</Setter>" +
        "<Style.Triggers>" +
        "<Trigger Property='Orientation' Value='Vertical'>" +
        "<Setter Property='Width' Value='8'/>" +
        "</Trigger>" +
        "<Trigger Property='Orientation' Value='Horizontal'>" +
        "<Setter Property='Height' Value='8'/>" +
        "</Trigger>" +
        "</Style.Triggers>" +
        "</Style>";

    private void BuildLayout()
    {
        // 細バーのテンプレ（解答欄の中の ScrollBar 全部に効く暗黙スタイル）
        Resources[typeof(ScrollBar)] = XamlReader.Parse(SlimSbXaml);

        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // 本文: 読み取り専用でも選択・コピーは効く（文字の上＝xterm/IBeam、
        // 何もない場所＝SizeAllで窓ドラッグ）。折り返しは char 相当（Wrap）
        _body.IsReadOnly = true;
        _body.IsDocumentEnabled = false;
        // 式の組み直しでBlocks.Clear()する度、Undo履歴が式の中身をXAMLへ
        // シリアライズしに行くが、WpfMathのFormulaControlを持つと壊れた
        // エラーテンプレート（AdornedElementPlaceholder）を無理に作って例外に
        // なる（v2.1.0の作りの問題）。読み取り専用でUndoは一切使わないので0で切る
        _body.UndoLimit = 0;
        _body.BorderThickness = new Thickness(0);
        _body.Background = Brushes.Transparent;
        _body.Padding = new Thickness(8, 6, 8, 6);
        _body.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        _body.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        _body.IsTabStop = false;
        _body.PreviewMouseLeftButtonDown += (_, _) => LastInteractUtc = DateTime.UtcNow;   // 触れた印（余白ドラッグは窓側が足す）
        // Ctrl+ホイールで富文が拡大縮小する既定は止める（ホイールはスクロールに使う）
        _body.PreviewMouseWheel += (_, e) =>
        {
            if (Keyboard.Modifiers == ModifierKeys.Control) e.Handled = true;
        };
        // 式が載っているときネイティブのCtrl+Cは選択範囲をXAML/RTFでも書こうと
        // して式の部分で同じシリアライズの地雷を踏む。素の文字としてコピーする
        _body.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control && (_docMath || _tablesShown))
            {
                e.Handled = true;
                CopyAnswer(SelectedCopy());
            }
        };
        // 欄の ActualWidth は縦スクロールバーが出ても変わらず、SizeChanged の時点では見える幅がまだ古い。
        // ScrollViewer の見える幅の変化で付け直す
        _body.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(OnBodyScrollChanged));
        BuildCopyMenu();
        Grid.SetRow(_body, 0);
        grid.Children.Add(_body);
        BuildLayoutCanvas(grid);   // 位置の反映の描き板（本文の上に重ねる）

        // 思考欄: 本文の下。無い間は畳む。それ自身の内でスクロールし、
        // 上へスクロールすると自動追従が止まる
        _thinkSep.Height = 1;
        _thinkSep.Margin = new Thickness(8, 0, 8, 0);
        _thinkSep.Visibility = Visibility.Collapsed;
        Grid.SetRow(_thinkSep, 1);
        grid.Children.Add(_thinkSep);

        _think.TextWrapping = TextWrapping.Wrap;
        _think.Padding = new Thickness(8, 2, 8, 6);
        _thinkSv.Content = _think;
        _thinkSv.VerticalScrollBarVisibility = ScrollBarVisibility.Hidden;
        _thinkSv.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        _thinkSv.MaxHeight = 90;   // 窓側が高さに合わせて変える（ThinkMaxHeight）
        _thinkSv.Visibility = Visibility.Collapsed;
        _thinkSv.PreviewMouseWheel += (_, e) => { if (e.Delta > 0) _thinkFollow = false; };
        _thinkSv.ScrollChanged += (_, e) =>
        {
            // 一番下まで来たら追従やり直し（ExtentHeightが伸びただけでは止めない）
            if (e.ExtentHeight <= e.ViewportHeight + 2 ||
                e.ExtentHeight - (e.VerticalOffset + e.ViewportHeight) <= 2.0)
                _thinkFollow = true;
        };
        Grid.SetRow(_thinkSv, 2);
        grid.Children.Add(_thinkSv);

        // 追加の問い: 枠の中の一番下。Enterで送り、Escで欄を空にする。
        // 窓内パネルの右端には細バーが重なるので右の余白は広めに取る
        BuildFollowRow();
        Grid.SetRow(_followRow, 3);
        grid.Children.Add(_followRow);

        _root.Child = grid;
        Content = _root;
    }

    /// <summary>追加の問いの1行欄を組み立てる。
    /// 左に「たずねる」、右に □「画像も」（既定OFF＝前の答えの文字だけでたずねる）、
    /// 真ん中の欄に書いた文をそのままAIへ送る。決まり文句は付かない。</summary>
    private void BuildFollowRow()
    {
        if (Application.Current?.TryFindResource("QuietCheckBox") is Style quiet) _followChk.Style = quiet;
        _followRow.Margin = new Thickness(6, 1, FollowRightMargin, 3);
        DockPanel.SetDock(_followChk, Dock.Right);
        _followChk.Margin = new Thickness(6, 0, 0, 0);
        DockPanel.SetDock(_followLbl, Dock.Left);
        _followLbl.Margin = new Thickness(0, 0, 4, 0);
        _followLbl.VerticalAlignment = VerticalAlignment.Center;
        _followEnt.BorderThickness = new Thickness(1);
        _followEnt.Padding = new Thickness(2, 1, 2, 1);
        _followRow.Children.Add(_followChk);
        _followRow.Children.Add(_followLbl);
        _followRow.Children.Add(_followEnt);

        // 欄の操作は解答欄に触れたこととして数える（自動トリガの自己発火防止の手がかり）
        _followEnt.PreviewKeyDown += Follow_Ent_KeyDown;
        // 日本語入力の未確定文字は WPF の TextBox が標準で欄の中へ出す
        // （色と字の大きさは ApplyStyle で揃える）
    }

    private void Follow_Ent_KeyDown(object sender, KeyEventArgs e)
    {
        LastInteractUtc = DateTime.UtcNow;
        if (e.Key == Key.Return || e.Key == Key.Enter)
        {
            // Enter（テンキーのEnterも同じ。IME確定直後のEnterはここへ来ない）
            if (_host.FollowupSend(_followEnt.Text, _followChk.IsChecked == true))
                _followEnt.Clear();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && _followEnt.Text.Length > 0)
        {
            // 文字がある時は消すだけ。空の時は Esc を窓へ渡す（設定が ON ならキャプチャ窓をまとめて閉じる）
            _followEnt.Clear();
            e.Handled = true;
        }
    }

    /// <summary>右クリックメニュー。選択無しは上だけ出ない</summary>
    private void BuildCopyMenu()
    {
        var miSel = new MenuItem { Header = Lang.T("選択部分をコピー (Ctrl+C)", "Copy selection (Ctrl+C)") };
        miSel.Click += (_, _) => CopyAnswer(SelectedCopy());
        var miAll = new MenuItem { Header = Lang.T("全文をコピー", "Copy full answer") };
        miAll.Click += (_, _) => CopyAnswer(FullCopy());
        var menu = new ContextMenu();
        menu.Items.Add(miSel);
        menu.Items.Add(miAll);
        menu.Opened += (_, _) => miSel.IsEnabled = SelectedText().Length > 0;
        AddTableEditItem(menu);
        _body.ContextMenu = menu;
    }

}
