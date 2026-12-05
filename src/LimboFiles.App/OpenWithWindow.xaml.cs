using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;
using LimboFiles.App.Services;
using LimboFiles.Core.Workspace;
using Microsoft.Win32;

namespace LimboFiles.App;

/// <summary>What the user picked in the Open With dialog.</summary>
public sealed record OpenWithChoice(InstalledApp? App, bool UseWindowsDialog, WorkspaceScope Scope, bool Remember, bool AddToFavourites = false);

public sealed record OpenWithRequest(
    string FileName,
    string Extension,
    string? ContainerName,
    WorkspaceScope DefaultScope,
    string? PreferredAppPath);

public partial class OpenWithWindow : Window
{
    private readonly OpenWithRequest _request;
    private readonly ObservableCollection<InstalledApp> _apps;

    public OpenWithWindow(OpenWithRequest request)
    {
        InitializeComponent();
        Controls.LogoTitleBar.Apply(this);
        _request = request;
        HeaderText.Text = $"Open “{request.FileName}” with…";
        RememberCheck.Content = request.Extension.Length > 0 ? $"Always use this app for .{request.Extension} files" : "Remember this app";

        if (request.ContainerName is null)
        {
            ScopePanel.Visibility = Visibility.Collapsed;
        }
        else
        {
            ScopeWholeText.Text = $"The whole of “{request.ContainerName}” — keeps textures, libraries and other linked files next to it (recommended for 3D and project files)";
            ScopeWhole.IsChecked = request.DefaultScope == WorkspaceScope.WholeItem;
            ScopeFile.IsChecked = request.DefaultScope == WorkspaceScope.SingleFile;
        }

        _apps = new ObservableCollection<InstalledApp>(AppAssociations.ForExtension(request.Extension));
        AppList.ItemsSource = _apps;
        AppList.SelectedItem = _apps.FirstOrDefault(a => string.Equals(a.ExePath, request.PreferredAppPath, StringComparison.OrdinalIgnoreCase))
                               ?? _apps.FirstOrDefault();
        RememberCheck.IsChecked = request.PreferredAppPath is not null;
        NoAppsText.Visibility = _apps.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Loaded += (_, _) => AppList.Focus();
    }

    public OpenWithChoice? Choice { get; private set; }

    private WorkspaceScope Scope => ScopeWhole.IsChecked == true ? WorkspaceScope.WholeItem : WorkspaceScope.SingleFile;

    private void OnOpen(object sender, RoutedEventArgs e)
    {
        if (AppList.SelectedItem is not InstalledApp app)
        {
            MessageBox.Show(this, "Pick an app from the list, or use “Browse for a program…”.", "Open with", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        Choice = new OpenWithChoice(app, false, Scope, RememberCheck.IsChecked == true, FavouriteCheck.IsChecked == true);
        DialogResult = true;
    }

    private void OnListDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (AppList.SelectedItem is not null) OnOpen(sender, e);
    }

    private void OnBrowse(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Choose the program to open this file with",
            Filter = "Programs (*.exe)|*.exe",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        };
        if (dialog.ShowDialog(this) != true) return;
        var app = _apps.FirstOrDefault(a => string.Equals(a.ExePath, dialog.FileName, StringComparison.OrdinalIgnoreCase))
                  ?? AppAssociations.FromExe(dialog.FileName);
        if (!_apps.Contains(app)) _apps.Add(app);
        AppList.SelectedItem = app;
        NoAppsText.Visibility = Visibility.Collapsed;
    }

    private void OnWindowsDialog(object sender, RoutedEventArgs e)
    {
        Choice = new OpenWithChoice(null, true, Scope, false);
        DialogResult = true;
    }
}
