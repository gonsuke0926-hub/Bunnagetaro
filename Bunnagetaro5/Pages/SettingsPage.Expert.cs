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

/// <summary>バーの使い方の節と、グループカード・上級者モード（SettingsPage を分けたもの）</summary>
public partial class SettingsPage
{
    // ---------------- バーの使い方 ----------------

    private TextBlock _barHelpHeading = null!;
    private Image _barHelpImage = null!;

    private void BuildBarHelpSection()
    {
        var host = Pane(CatHelp);
        _barHelpHeading = Section(Lang.T("バーの使い方", "Using the bar"), first: true);
        _barHelpHeading.Name = "BarHelpHeading";
        host.Children.Add(_barHelpHeading);
        var col = new StackPanel { Margin = new Thickness(16, 14, 16, 14) };
        try
        {
            var bmp = new System.Windows.Media.Imaging.BitmapImage();
            bmp.BeginInit();
            bmp.UriSource = new Uri("pack://application:,,,/Bunnagetaro;component/Assets/" + Lang.T("bar_help.png", "bar_help_en.png"));
            bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
            bmp.EndInit();
            bmp.Freeze();
            _barHelpImage = new Image
            {
                Source = bmp,
                Stretch = Stretch.Uniform,
                StretchDirection = StretchDirection.DownOnly,
                MaxWidth = 680,
                HorizontalAlignment = HorizontalAlignment.Left,
                Name = "BarHelpImage",
            };
            RenderOptions.SetBitmapScalingMode(_barHelpImage, BitmapScalingMode.HighQuality);
            col.Children.Add(_barHelpImage);
        }
        catch (Exception ex)
        {
            AppLog.Error(Lang.T("bar_help 読み込み失敗", "Failed to load bar_help"), ex);
            _barHelpImage = new Image { Name = "BarHelpImage" };
            col.Children.Add(new TextBlock { Text = Lang.T("注釈図（bar_help.png）を読み込めませんでした", "Could not load the help image (bar_help.png)") });
        }
        host.Children.Add(MakeGroupCard(col));
    }

    /// <summary>☰メニューの「使い方」: 左メニューの「使い方」カテゴリを直接開いて先頭を表示する</summary>
    internal void ScrollToBarHelp()
    {
        SelectCategory(CatHelp);
        BodyScroll.UpdateLayout();
        BodyScroll.ScrollToVerticalOffset(0);
    }

    // ================= グループカード・上級者モード =================

    private readonly List<Border> _expertWraps = new();
    private bool _syncingExpert;

    private void InitExpertToggle()
    {
        _syncingExpert = true;
        try { ExpertModeChk.IsChecked = _cfg.Settings.ExpertMode; }
        finally { _syncingExpert = false; }
        ExpertModeChk.Checked += (_, _) => OnExpertToggle(true);
        ExpertModeChk.Unchecked += (_, _) => OnExpertToggle(false);
        ApplyExpertMode(false);
    }

    private void OnExpertToggle(bool on)
    {
        if (_syncingExpert) return;
        WriteSelf(() => _cfg.Settings.ExpertMode = on);
        SaveSoon();
        ApplyExpertMode(IsLoaded);
    }

    private void ApplyExpertMode(bool animate)
    {
        bool on = _cfg.Settings.ExpertMode;
        if (ExpertModeChk.IsChecked != on)
        {
            _syncingExpert = true;
            try { ExpertModeChk.IsChecked = on; }
            finally { _syncingExpert = false; }
        }
        foreach (var wrap in _expertWraps)
            SetExpertWrapState(wrap, on, animate);
    }

    private static void SetExpertWrapState(Border wrap, bool on, bool animate)
    {
        if (wrap.LayoutTransform is not ScaleTransform st)
        {
            st = new ScaleTransform(1, on ? 1 : 0);
            wrap.LayoutTransform = st;
        }
        if (!animate)
        {
            st.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            wrap.BeginAnimation(OpacityProperty, null);
            st.ScaleY = on ? 1.0 : 0.0;
            wrap.Opacity = on ? 1.0 : 0.0;
            wrap.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            return;
        }
        if (on)
        {
            wrap.Visibility = Visibility.Visible;
            var ease = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut };
            var scaleAnim = new System.Windows.Media.Animation.DoubleAnimation(1.0, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease };
            var opAnim = new System.Windows.Media.Animation.DoubleAnimation(1.0, TimeSpan.FromMilliseconds(200));
            st.BeginAnimation(ScaleTransform.ScaleYProperty, scaleAnim);
            wrap.BeginAnimation(OpacityProperty, opAnim);
        }
        else
        {
            var ease = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseIn };
            var scaleAnim = new System.Windows.Media.Animation.DoubleAnimation(0.0, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease };
            var opAnim = new System.Windows.Media.Animation.DoubleAnimation(0.0, TimeSpan.FromMilliseconds(160));
            scaleAnim.Completed += (_, _) =>
            {
                if (st.ScaleY <= 0.01) wrap.Visibility = Visibility.Collapsed;
            };
            st.BeginAnimation(ScaleTransform.ScaleYProperty, scaleAnim);
            wrap.BeginAnimation(OpacityProperty, opAnim);
        }
    }

    private Border MakeExpertWrap(FrameworkElement content, bool withTopDivider = false)
    {
        FrameworkElement inner = content;
        if (withTopDivider)
        {
            var sp = new StackPanel();
            sp.Children.Add(MakeDivider());
            sp.Children.Add(content);
            inner = sp;
        }
        bool on = _cfg.Settings.ExpertMode;
        var wrap = new Border
        {
            ClipToBounds = true,
            Child = inner,
            LayoutTransform = new ScaleTransform(1, on ? 1.0 : 0.0),
            Opacity = on ? 1.0 : 0.0,
            Visibility = on ? Visibility.Visible : Visibility.Collapsed,
        };
        _expertWraps.Add(wrap);
        return wrap;
    }
}
