using System.Windows.Media;
using LimboFiles.App.Services;

namespace LimboFiles.App.ViewModels;

/// <summary>A "Suggested for .ext" button: an app on this PC that can open (or import) the selected file.</summary>
public sealed class SuggestedAppViewModel(SuggestedApp app)
{
    public string Name => app.Name;
    public string ExePath => app.ExePath;
    public ImageSource? Icon => app.Icon;
    public string Reason => app.Reason;
    public string Initials => Name.Length >= 2 ? Name[..2] : Name;
    public string ToolTip => $"Open in {Name}\n{Reason}\n{ExePath}";
}
