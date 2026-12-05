using System.Windows;
using LimboFiles.Core.Services;
using LimboFiles.Core.Util;

namespace LimboFiles.App;

/// <summary>The two possible plans (keeping pinned items or not), worked out before the dialog opens.</summary>
public sealed record EmptyRequest(RemovalPlan KeepPinned, RemovalPlan RemovePinned);

/// <summary>
/// Confirmation for "Empty LIMBOFILES": shows totals, what is kept and why, and only enables the button
/// after the user ticks the "can't be undone" box.
/// </summary>
public partial class EmptyWindow : Window
{
    private readonly EmptyRequest _request;

    public EmptyWindow(EmptyRequest request)
    {
        _request = request;
        InitializeComponent();
        Controls.LogoTitleBar.Apply(this);
        var pinned = request.KeepPinned.KeptItems.Count;
        KeepPinnedCheck.Content = pinned == 0 ? "Keep pinned items (none pinned)" : $"Keep pinned items ({pinned})";
        KeepPinnedCheck.IsEnabled = pinned > 0;
        Refresh();
    }

    /// <summary>The plan the user confirmed.</summary>
    public RemovalPlan? Chosen { get; private set; }

    private RemovalPlan Current => KeepPinnedCheck.IsChecked == true ? _request.KeepPinned : _request.RemovePinned;

    private void OnOptionChanged(object sender, RoutedEventArgs e)
    {
        if (IsInitialized) Refresh();
    }

    private void Refresh()
    {
        if (RemoveText is null || ConfirmCheck is null) return;
        var plan = Current;
        var removedSessions = plan.RemovedSessions;
        var extracted = plan.Items.Sum(i => i.ExtractedBytes);
        var lines = new List<string>
        {
            plan.Items.Count == 0 ? "• No items" : $"• {Count(plan.Items.Count, "item")} ({SizeFormatter.Format(plan.ItemBytes)}" +
                                                    (extracted > 0 ? $", incl. {SizeFormatter.Format(extracted)} extracted from archives)" : ")"),
        };
        if (removedSessions.Count > 0)
            lines.Add($"• {Count(removedSessions.Count, "working copy", "working copies")} without changes ({SizeFormatter.Format(plan.SessionBytes)})");
        RemoveText.Text = string.Join("\n", lines);
        TotalText.Text = $"Frees about {SizeFormatter.Format(plan.TotalBytes)}";

        var kept = new List<string>();
        if (plan.KeptItems.Count > 0)
            kept.Add($"• {Count(plan.KeptItems.Count, "pinned item")} ({SizeFormatter.Format(plan.KeptItems.Sum(i => i.TotalStoredBytes))})");
        var unsaved = plan.KeptSessions.Where(s => s.KeepReason == SessionKeepReason.UnimportedChanges).ToList();
        var running = plan.KeptSessions.Where(s => s.KeepReason == SessionKeepReason.AppRunning).ToList();
        var ofKept = plan.KeptSessions.Where(s => s.KeepReason == SessionKeepReason.ItemKept).ToList();
        if (unsaved.Count > 0)
            kept.Add($"• {Count(unsaved.Count, "working copy", "working copies")} with edits that were never imported or saved: " +
                     string.Join(", ", unsaved.Take(4).Select(s => $"“{s.Session.DisplayName}”")) + (unsaved.Count > 4 ? ", …" : "") +
                     " — resolve them under Sessions (import, save or close)");
        if (running.Count > 0)
            kept.Add($"• {Count(running.Count, "working copy", "working copies")} still open in an app: " +
                     string.Join(", ", running.Take(4).Select(s => $"“{s.Session.DisplayName}” ({s.Session.AppName})")) + (running.Count > 4 ? ", …" : ""));
        if (ofKept.Count > 0)
            kept.Add($"• {Count(ofKept.Count, "working copy", "working copies")} of pinned items");
        KeptText.Text = string.Join("\n", kept);
        KeptPanel.Visibility = kept.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        EmptyButton.IsEnabled = ConfirmCheck.IsChecked == true && !plan.IsEmpty;
        EmptyButton.Content = plan.IsEmpty ? "Nothing to delete" : "Empty LIMBOFILES";
    }

    private static string Count(int n, string one, string? many = null) => $"{n:N0} {(n == 1 ? one : many ?? one + "s")}";

    private void OnEmpty(object sender, RoutedEventArgs e)
    {
        if (ConfirmCheck.IsChecked != true) return;
        Chosen = Current;
        DialogResult = true;
    }
}
