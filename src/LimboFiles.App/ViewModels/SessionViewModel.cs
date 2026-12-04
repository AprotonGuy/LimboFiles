using CommunityToolkit.Mvvm.ComponentModel;
using LimboFiles.Core.Workspace;

namespace LimboFiles.App.ViewModels;

public sealed record ChangedFileRow(string Path, string Status, bool IsMissing);

/// <summary>One working copy in the workspace (opened in an app, or dragged out).</summary>
public sealed partial class SessionViewModel(WorkspaceSession session, string itemName) : ObservableObject
{
    [ObservableProperty]
    private WorkspaceSession _session = session;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ChangesText), nameof(HasChanges), nameof(HasImportable))]
    private SessionScan _scan = new(0, 0, 0, 0);

    [ObservableProperty] private IReadOnlyList<ChangedFileRow> _changedFiles = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AppText))]
    private bool _isRunning;

    partial void OnSessionChanged(WorkspaceSession value) => OnPropertyChanged(string.Empty);

    public string Id => Session.Id;
    public string ItemId => Session.ItemId;
    public string Title => Session.DisplayName;
    public string ItemName { get; } = itemName;

    public string Subtitle =>
        $"{(Session.Kind == SessionKind.DragOut ? "Dragged out" : "Opened")} {Session.StartedUtc.ToLocalTime():d MMM, HH:mm} · " +
        $"{(Session.Scope == WorkspaceScope.WholeItem ? $"whole “{ItemName}”" : Session.EntryPath is null ? "copy of the item" : $"from “{ItemName}”")}";

    public string AppText => Session.AppName switch
    {
        null => Session.Kind == SessionKind.DragOut ? "Copy handed to another app by drag-and-drop" : "Not opened in an app",
        var app when IsRunning => $"{app} is running",
        var app when Session.ProcessId is null => $"Opened with {app} (LIMBOFILES can't tell when it closes)",
        var app => $"{app} was closed",
    };

    public bool HasChanges => Scan.HasChanges;
    public bool HasImportable => Scan.Changed > 0;

    public string ChangesText
    {
        get
        {
            if (!Scan.HasChanges) return "No changes";
            var parts = new List<string>();
            if (Scan.Modified > 0) parts.Add($"{Scan.Modified} changed");
            if (Scan.New > 0) parts.Add($"{Scan.New} new");
            if (Scan.Missing > 0) parts.Add($"{Scan.Missing} removed");
            return string.Join(" · ", parts);
        }
    }

    internal void Update(SessionScan scan, IReadOnlyList<SessionFile> files)
    {
        Scan = scan;
        ChangedFiles = files
            .Where(f => f.Status is SessionFileStatus.Modified or SessionFileStatus.New or SessionFileStatus.Missing)
            .Take(12)
            .Select(f => new ChangedFileRow(f.RelativePath, f.Status switch
            {
                SessionFileStatus.Modified => "changed",
                SessionFileStatus.New => "new",
                _ => "removed",
            }, f.Status == SessionFileStatus.Missing))
            .ToList();
    }
}
