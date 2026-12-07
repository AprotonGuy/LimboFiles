using System.IO;
using System.Windows;
using Microsoft.Win32;

namespace LimboFiles.App.Services;

public interface IDialogs
{
    string[]? PickFiles(string title);
    string[]? PickFolders(string title);
    string? PickFolder(string title, string? initialDirectory);
    LimboFiles.Core.Services.RemovalPlan? ShowEmpty(EmptyRequest request);
    void ShowCompare(CompareSource left, CompareSource right);
    string? PickProgram(string title);
    /// <summary>Clearly labelled choices; returns the chosen index or null when cancelled.</summary>
    int? Choose(string title, string message, IReadOnlyList<Choice> choices);
    bool Confirm(string title, string message, bool destructive = false);
    /// <summary>Asks for one short text; <paramref name="problem"/> explains what's wrong with it (null = fine). Null when cancelled.</summary>
    string? Ask(string title, string message, string initial, Func<string, string?> problem);
    void ShowInfo(string title, string message);
    void ShowWarning(string title, string message);
    void ShowError(string title, string message);
    void ShowViewer(IReadOnlyList<ViewerSource> sources, int index, ViewerOptions options);
    void ShowModelViewer(IReadOnlyList<ModelItem> models, int index, ModelViewerOptions options);
    void ShowModelCompare(ModelItem left, ModelItem right, ModelViewerOptions options);
    OpenWithChoice? ShowOpenWith(OpenWithRequest request);
}

internal sealed class WpfDialogs : IDialogs
{
    private static Window? Owner => Application.Current?.MainWindow;

    public string[]? PickFiles(string title)
    {
        var dialog = new OpenFileDialog
        {
            Title = title,
            Multiselect = true,
            CheckFileExists = true,
            Filter = "All files (*.*)|*.*",
        };
        return dialog.ShowDialog(Owner) == true ? dialog.FileNames : null;
    }

    public string[]? PickFolders(string title)
    {
        var dialog = new OpenFolderDialog { Title = title, Multiselect = true };
        return dialog.ShowDialog(Owner) == true ? dialog.FolderNames : null;
    }

    public string? PickFolder(string title, string? initialDirectory)
    {
        var dialog = new OpenFolderDialog { Title = title, Multiselect = false };
        if (initialDirectory is not null && Directory.Exists(initialDirectory)) dialog.InitialDirectory = initialDirectory;
        return dialog.ShowDialog(Owner) == true ? dialog.FolderName : null;
    }

    public LimboFiles.Core.Services.RemovalPlan? ShowEmpty(EmptyRequest request)
    {
        var window = new EmptyWindow(request) { Owner = Owner };
        return window.ShowDialog() == true ? window.Chosen : null;
    }

    public int? Choose(string title, string message, IReadOnlyList<Choice> choices)
    {
        var window = new ChoiceWindow(title, message, choices) { Owner = Owner };
        return window.ShowDialog() == true ? window.Selected : null;
    }

    public string? PickProgram(string title)
    {
        var dialog = new OpenFileDialog
        {
            Title = title,
            Filter = "Programs (*.exe)|*.exe",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        };
        return dialog.ShowDialog(Owner) == true ? dialog.FileName : null;
    }

    public void ShowCompare(CompareSource left, CompareSource right)
    {
        var window = new CompareWindow(left, right) { Owner = Owner };
        window.Show();
        window.Activate();
    }

    public bool Confirm(string title, string message, bool destructive = false) =>
        Show(message, title, MessageBoxButton.YesNo,
            destructive ? MessageBoxImage.Warning : MessageBoxImage.Question,
            MessageBoxResult.No) == MessageBoxResult.Yes;

    public string? Ask(string title, string message, string initial, Func<string, string?> problem)
    {
        var window = new InputWindow(title, message, initial, problem) { Owner = Owner };
        return window.ShowDialog() == true ? window.Value : null;
    }

    public void ShowInfo(string title, string message) =>
        Show(message, title, MessageBoxButton.OK, MessageBoxImage.Information, MessageBoxResult.OK);

    public void ShowWarning(string title, string message) =>
        Show(message, title, MessageBoxButton.OK, MessageBoxImage.Warning, MessageBoxResult.OK);

    public void ShowError(string title, string message) =>
        Show(message, title, MessageBoxButton.OK, MessageBoxImage.Error, MessageBoxResult.OK);

    private static ViewerWindow? _viewer;

    public OpenWithChoice? ShowOpenWith(OpenWithRequest request)
    {
        var window = new OpenWithWindow(request) { Owner = Owner };
        return window.ShowDialog() == true ? window.Choice : null;
    }
    private static ModelViewerWindow? _modelViewer;

    /// <summary>Opens the built-in 3D viewer (one at a time).</summary>
    public void ShowModelViewer(IReadOnlyList<ModelItem> models, int index, ModelViewerOptions options)
    {
        _modelViewer?.Close();
        _modelViewer = new ModelViewerWindow(models, index, options) { Owner = Owner };
        _modelViewer.Closed += (_, _) => _modelViewer = null;
        _modelViewer.Show();
        _modelViewer.Activate();
    }

    /// <summary>Two 3D models side by side with one shared camera (several compare windows may be open).</summary>
    public void ShowModelCompare(ModelItem left, ModelItem right, ModelViewerOptions options)
    {
        var window = new ModelCompareWindow(left, right, options) { Owner = Owner };
        window.Show();
        window.Activate();
    }

    /// <summary>Opens the built-in viewer (one at a time — a new preview replaces the open one).</summary>
    public void ShowViewer(IReadOnlyList<ViewerSource> sources, int index, ViewerOptions options)
    {
        _viewer?.Close();
        _viewer = new ViewerWindow(sources, index, options) { Owner = Owner };
        _viewer.Closed += (_, _) => _viewer = null;
        _viewer.Show();
        _viewer.Activate();
    }

    private static MessageBoxResult Show(string message, string title, MessageBoxButton buttons, MessageBoxImage image, MessageBoxResult defaultResult) =>
        Owner is { } owner
            ? MessageBox.Show(owner, message, title, buttons, image, defaultResult)
            : MessageBox.Show(message, title, buttons, image, defaultResult);
}
