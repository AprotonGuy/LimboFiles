using System.Windows.Input;
using LimboFiles.App.Services;

namespace LimboFiles.Tests;

public class HotkeyTests
{
    [Theory]
    [InlineData("Q", ModifierKeys.None, Key.Q)]
    [InlineData("Ctrl+Shift+Space", ModifierKeys.Control | ModifierKeys.Shift, Key.Space)]
    [InlineData("alt + f2", ModifierKeys.Alt, Key.F2)]
    [InlineData("Win+L", ModifierKeys.Windows, Key.L)]
    [InlineData("Ctrl+7", ModifierKeys.Control, Key.D7)]
    public void Shortcuts_parse_and_round_trip(string text, ModifierKeys modifiers, Key key)
    {
        var spec = HotkeySpec.Parse(text);

        Assert.Equal(new HotkeySpec(modifiers, key), spec);
        Assert.Equal(spec, HotkeySpec.Parse(spec!.Value.ToString()));
    }

    [Theory]
    [InlineData("")]
    [InlineData("Ctrl+")]
    [InlineData("Ctrl+NotAKey")]
    public void Invalid_shortcuts_are_rejected(string text) => Assert.Null(HotkeySpec.Parse(text));

    [Theory]
    [InlineData("Q", true)]
    [InlineData("Ctrl+Q", true)]
    [InlineData("F2", true)]
    [InlineData("Delete", false)]
    [InlineData("Space", false)]
    [InlineData("Escape", false)]
    [InlineData("Ctrl+F", false)]
    [InlineData("Ctrl+P", false)]
    public void In_app_quick_key_cannot_steal_LIMBOFILES_keys(string text, bool allowed) =>
        Assert.Equal(allowed, HotkeySpec.Parse(text)!.Value.InAppProblem() is null);

    [Theory]
    [InlineData("Ctrl+Shift+Space", true)]
    [InlineData("Alt+Q", true)]
    [InlineData("Win+Q", true)]
    [InlineData("Q", false)]
    [InlineData("Shift+Q", false)]
    public void Global_shortcut_needs_ctrl_alt_or_win(string text, bool allowed) =>
        Assert.Equal(allowed, HotkeySpec.Parse(text)!.Value.GlobalProblem() is null);
}
