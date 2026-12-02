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

/// <summary>設定（色・透明度・フォント）の反映（AnswerView を分けたもの）</summary>
public partial class AnswerView
{
    /// <summary>設定（色・透明度・フォント）を反映。
    /// alpha は枠と「たずねる」欄の地色の不透明度、sbAlpha は細バーの走（Track）の地色。
    /// 解答欄(中)は透けた地色（alpha=overlay_alpha、sbAlpha=その半分）、帯(外)は不透明（どちらも255）。
    /// 適用も自分の表示変化（genを足す）</summary>
    public void ApplyStyle(PanelStyle st, byte alpha, byte sbAlpha)
    {
        _lastStyle = st;
        _copyForm = MathText.ParseCopyForm(st.LatexCopy);
        bool convChanged = _convertOtslTable != st.ConvertOtslTable
            || _convertHtmlTable != st.ConvertHtmlTable
            || _convertLatexMath != st.ConvertLatexMath
            || _convertMarkdown != st.ConvertMarkdown;
        _convertOtslTable = st.ConvertOtslTable;
        _convertHtmlTable = st.ConvertHtmlTable;
        _convertLatexMath = st.ConvertLatexMath;
        _convertMarkdown = st.ConvertMarkdown;
        _allowEdit = st.AllowEditAnswer;
        if (!_logMode && !_layoutItemMode)
            _followRow.Visibility = st.ShowFollowRow ? Visibility.Visible : Visibility.Collapsed;
        Color bgc = ColorOf(st.Bg, 0x20, 0x20, 0x20);
        Color fgc = ColorOf(st.Fg, 0xF5, 0xF5, 0xF5);
        Color thc = ColorOf(st.ThinkHex, 0x8A, 0x8A, 0x8A);

        _rootBg = _layoutItemMode ? Brushes.Transparent : Frozen(Color.FromArgb(alpha, bgc.R, bgc.G, bgc.B));
        _layoutTextBg = st.LayoutTextBg;
        ApplyRootBg();   // 位置の反映で「文字の所だけ地」の時は全体の地を透明に
        _body.Foreground = Frozen(fgc);
        _think.Foreground = Frozen(thc);
        // 枠の区切り: 文字色を薄めた1pxの線（TkのRIDGE枠の代わり）
        _thinkSep.Background = Frozen(Color.FromArgb(90, fgc.R, fgc.G, fgc.B));
        // 細バー: 走（Track）は地色と同化、棒は文字色から作った半透明
        Resources["PanelSbBg"] = Frozen(Color.FromArgb(sbAlpha, bgc.R, bgc.G, bgc.B));
        Resources["PanelSbThumb"] = Frozen(Color.FromArgb(170, thc.R, thc.G, thc.B));

        FontFamily ff = st.FontFamily.Length > 0
            ? new FontFamily(st.FontFamily)
            : Application.Current?.TryFindResource("UiFont") as FontFamily
              ?? new FontFamily("Yu Gothic UI");
        _body.FontFamily = ff;
        _think.FontFamily = ff;
        _body.FontSize = st.FontSize;
        _think.FontSize = st.FontSize;
        _paraSpacingPx = st.ParaMarginPx;
        _displayMathMarginPx = st.DisplayMathMarginPx;
        double lh = st.EffectiveLineHeight;
        _body.Document.LineStackingStrategy = LineStackingStrategy.MaxHeight;
        _body.Document.LineHeight = lh;
        _think.LineStackingStrategy = LineStackingStrategy.MaxHeight;
        _think.LineHeight = lh;
        ApplyParagraphMargins();
        ApplyLayoutItemsStyle();   // 区画ごとの RichTextBox へも色・字体・変換設定を反映
        PlaceLayout();   // 字体・大きさ・色が変わったら位置の反映も置き直す
        // 追加の問い: 本文よりひとまわり小さく、
        // ラベルと□は思考欄と同じ薄色、打つ文字は本文と同じ色・地色は枠と同じ
        double small = Math.Max(8, st.FontSize - 2);
        _followLbl.FontFamily = ff;
        _followChk.FontFamily = ff;
        _followEnt.FontFamily = ff;
        _followLbl.FontSize = small;
        _followChk.FontSize = small;
        _followEnt.FontSize = small;
        _followLbl.Foreground = Frozen(thc);
        // 「画像も」: 「たずねる」と同じ薄色。枠・チェックは QuietCheckBox が Foreground で描く
        _followChk.Foreground = Frozen(thc);
        _followEnt.Background = Frozen(Color.FromArgb(alpha, bgc.R, bgc.G, bgc.B));
        _followEnt.Foreground = Frozen(fgc);
        _followEnt.CaretBrush = Frozen(fgc);
        _followEnt.BorderBrush = Frozen(thc);
        // 文字色・大きさ・変換設定が変わったら式/表を再構築。
        // 見た目に効く値が前と同じなら組み直さない。プリセットの切り替えなどで、何も変わらないのに
        // 解答欄・外の解答欄とも何度も呼ばれ、式の多い答えを毎回組み直して画面のスレッドが10秒ほど塞がっていた
        string key = string.Join("|", ff.Source, st.FontSize.ToString(System.Globalization.CultureInfo.InvariantCulture),
            fgc.ToString(), bgc.ToString(), alpha.ToString(System.Globalization.CultureInfo.InvariantCulture),
            lh.ToString(System.Globalization.CultureInfo.InvariantCulture),
            _paraSpacingPx.ToString(System.Globalization.CultureInfo.InvariantCulture),
            _displayMathMarginPx.ToString(System.Globalization.CultureInfo.InvariantCulture), _copyForm.ToString());
        bool lookChanged = key != _lastStyleKey;
        _lastStyleKey = key;
        if (convChanged && _model.Length > 0)
        {
            ReplaceDoc(_model);
            ApplyTables();
        }
        else if (lookChanged && (_docMath || _tablesShown || (_convertMarkdown && _model.Length > 0)))
        {
            RebuildCurrent();
            StyleRebuilds++;
        }
        _host.TouchPanelGen();
    }

    /// <summary>前に式・表を組み直した時の見た目の値（同じなら組み直さない）</summary>
    private string? _lastStyleKey;

    /// <summary>テスト用: ApplyStyle で式・表を組み直した回数</summary>
    internal int StyleRebuilds { get; private set; }

    internal static Color ColorOf(string hex, byte r, byte g, byte b) =>
        ColorUtil.ToBrush(hex) is { } br ? br.Color : Color.FromRgb(r, g, b);

    internal static SolidColorBrush Frozen(Color c)
    {
        var br = new SolidColorBrush(c);
        br.Freeze();
        return br;
    }
}
