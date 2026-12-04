using System.IO;

namespace LimboFiles.App.ViewModels;

/// <summary>A folder on the PC shown in the sidebar under FOLDERS (e.g. Downloads). LIMBOFILES reads it live; nothing is copied.</summary>
public sealed class LinkedFolderViewModel(string path)
{
    public string Path { get; } = path;
    public string Name => System.IO.Path.GetFileName(Path) is { Length: > 0 } name ? name : Path;
    public bool Exists => Directory.Exists(Path);
    public string ToolTip => Exists ? $"{Path}\nShown directly — nothing is copied" : $"{Path}\nNot available — is the drive connected?";
}
