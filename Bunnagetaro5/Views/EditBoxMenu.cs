using System.Windows.Controls;
using System.Windows.Input;
using Bunnagetaro5.Services;

namespace Bunnagetaro5.Views;

/// <summary>直す窓（式・表のセル・表の元の文字）の欄の右クリックメニュー。WPF の文字の欄の既定のメニューは、日本語入力が
/// 有効な時に選んだ字の再変換の候補（\ なら全角の＼や￥など）を上に並べ、押すと式が壊れるので、
/// 切り取り・コピー・貼り付けだけのメニューに差し替える（変換キーでの再変換はそのまま使える）</summary>
internal static class EditBoxMenu
{
    internal static void Attach(TextBox box)
    {
        var menu = new ContextMenu();
        void Add(ICommand cmd, string ja, string en) =>
            menu.Items.Add(new MenuItem { Header = Lang.T(ja, en), Command = cmd, CommandTarget = box });
        Add(ApplicationCommands.Cut, "切り取り", "Cut");
        Add(ApplicationCommands.Copy, "コピー", "Copy");
        Add(ApplicationCommands.Paste, "貼り付け", "Paste");
        box.ContextMenu = menu;
    }
}
