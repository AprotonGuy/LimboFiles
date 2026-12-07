using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using LimboFiles.Core.Model;
using Microsoft.Win32;

namespace LimboFiles.App;

/// <summary>
/// The "Compare with…" menu of the 2D and 3D viewers: the other files in the viewer's list that can be put next to
/// the current one, plus "A file on this PC…" (opened read-only, never copied into the vault).
/// </summary>
internal static class CompareMenu
{
    private const int MaxListed = 40;

    public sealed record Choice(string Name, Action Pick);

    /// <param name="target">Element the menu opens above (with <paramref name="area"/>: that part of it).</param>
    /// <param name="canPair">Whether a file with this extension (no dot) can be compared with the current one.</param>
    public static void Show(FrameworkElement target, Rect? area, string currentName, IReadOnlyList<Choice> others,
        Func<string, bool> canPair, Action<string> pickFile)
    {
        var menu = new ContextMenu
        {
            PlacementTarget = target,
            Placement = PlacementMode.Top,
        };
        if (area is { } rect) menu.PlacementRectangle = rect;

        menu.Items.Add(new MenuItem { Header = $"Compare “{currentName}” with", IsEnabled = false });
        if (others.Count == 0)
            menu.Items.Add(new MenuItem { Header = "(no other file of this kind in this list)", IsEnabled = false });
        foreach (var other in others.Take(MaxListed))
        {
            var item = new MenuItem { Header = other.Name.Replace("_", "__") };
            item.Click += (_, _) => other.Pick();
            menu.Items.Add(item);
        }
        if (others.Count > MaxListed)
            menu.Items.Add(new MenuItem { Header = $"… and {others.Count - MaxListed} more (use A file on this PC…)", IsEnabled = false });

        menu.Items.Add(new Separator());
        var browse = new MenuItem { Header = "A file on this PC…" };
        browse.Click += (_, _) =>
        {
            var dialog = new OpenFileDialog { Title = $"Compare “{currentName}” with…", CheckFileExists = true, Filter = "All files (*.*)|*.*" };
            if (dialog.ShowDialog(Window.GetWindow(target)) != true) return;
            var extension = FileCategorizer.NormalizeExtension(dialog.FileName);
            if (!canPair(extension))
            {
                MessageBox.Show(Window.GetWindow(target),
                    $"“{Path.GetFileName(dialog.FileName)}” can't be put next to “{currentName}”. Pictures and PDFs compare with each other, text/code files with text/code files, and 3D models with 3D models.",
                    "Compare", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            pickFile(dialog.FileName);
        };
        menu.Items.Add(browse);
        menu.IsOpen = true;
    }
}
