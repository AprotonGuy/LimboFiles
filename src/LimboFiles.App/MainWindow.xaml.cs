using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using LimboFiles.App.Services;
using LimboFiles.App.ViewModels;
using LimboFiles.Core.Model;

namespace LimboFiles.App;

public partial class MainWindow : Window
{
    private GlobalHotkey? _globalHotkey;

    public MainWindow()
    {
        InitializeComponent();
        Controls.LogoTitleBar.Apply(this, "LIMBOFILES");
        // Coming back to LIMBOFILES picks up what changed in shown folders (e.g. a new download).
        Activated += (_, _) => ViewModel?.OnWindowActivated();
        SourceInitialized += (_, _) =>
        {
            _globalHotkey = new GlobalHotkey(this, OnGlobalHotkeyPressed);
            ApplyGlobalHotkey();
        };
        Closed += (_, _) => _globalHotkey?.Dispose();
        Closing += OnClosing;
        DataContextChanged += (_, args) =>
        {
            if (args.OldValue is MainViewModel old)
            {
                old.RevealRequested -= OnRevealRequested;
                old.PropertyChanged -= OnViewModelPropertyChanged;
                old.SettingsChanged -= OnSettingsChanged;
            }
            if (args.NewValue is MainViewModel vm)
            {
                vm.RevealRequested += OnRevealRequested;
                vm.PropertyChanged += OnViewModelPropertyChanged;
                vm.SettingsChanged += OnSettingsChanged;
                ApplyGlobalHotkey();
            }
        };
    }

    private MainViewModel? ViewModel => DataContext as MainViewModel;

    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (ViewModel is not { } vm) return;
        if (e.PropertyName == nameof(MainViewModel.Contents))
        {
            // Entering the contents browser puts the keyboard on its list; leaving returns to the item list.
            Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
            {
                if (vm.IsBrowsing) EntryList.Focus();
                else ItemList.Focus();
            });
            return;
        }
        if (e.PropertyName != nameof(MainViewModel.IsQuickMenuOpen)) return;
        // Focus the quick search box when the menu opens; give focus back to the list when it closes.
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (vm.IsQuickMenuOpen) QuickSearchBox.Focus();
            else if (!SearchBox.IsKeyboardFocused) ItemList.Focus();
        });
    }

    private void OnRevealRequested(object? sender, ItemViewModel item) =>
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () => ItemList.ScrollIntoView(item));

    private void OnQuickSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (QuickList.SelectedItem is { } selected) QuickList.ScrollIntoView(selected);
    }

    private void OnItemSelectionChanged(object sender, SelectionChangedEventArgs e) =>
        ViewModel?.SetSelectedItems(ItemList.SelectedItems.Cast<ItemViewModel>().ToList());

    private void OnEntrySelectionChanged(object sender, SelectionChangedEventArgs e) =>
        ViewModel?.Contents?.SetSelection(EntryList.SelectedItems.Cast<EntryViewModel>().ToList());

    /// <summary>A click on the category that is already selected (e.g. while a folder is open) also goes back to the library.</summary>
    private void OnCategoryClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source && ItemsControl.ContainerFromElement((ItemsControl)sender, source) is ListBoxItem)
            ViewModel?.ShowLibrary();
    }

    private void OnQuickBackdropClick(object sender, MouseButtonEventArgs e) => ViewModel?.CloseQuickMenuCommand.Execute(null);

    /// <summary>
    /// Keyboard shortcuts. Delete/Space/Enter/Q are handled here (not as window key bindings) so they
    /// never fire while the user is typing in a search box.
    /// </summary>
    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (ViewModel is not { } vm) return;
        var typing = Keyboard.FocusedElement is TextBox;
        var mods = Keyboard.Modifiers;

        // The rename box in the details panel: Enter keeps the new name, Esc cancels, every other key is typing.
        if (Keyboard.FocusedElement is TextBox { Tag: "rename-item" or "rename-entry" } renameBox)
        {
            if (e.Key is Key.Enter or Key.Escape)
            {
                FinishRename(vm, renameBox, keep: e.Key == Key.Enter);
                e.Handled = true;
            }
            return;
        }

        if (vm.IsQuickMenuOpen)
        {
            HandleQuickMenuKey(vm, e, mods);
            return;
        }

        if (vm.IsSessionsOpen)
        {
            if (e.Key == Key.Escape) { vm.CloseSessionsCommand.Execute(null); e.Handled = true; }
            return;
        }

        if (vm.IsSettingsOpen)
        {
            // Inside Settings only Esc is ours (capture boxes handle their own keys).
            if (e.Key == Key.Escape && !ReferenceEquals(Keyboard.FocusedElement, QuickKeyCapture) && !ReferenceEquals(Keyboard.FocusedElement, GlobalKeyCapture))
            {
                vm.CloseSettings();
                e.Handled = true;
            }
            return;
        }

        // Ctrl+1…9: open the current file in favourite app 1…9.
        if (mods == ModifierKeys.Control && !typing && (e.Key is >= Key.D1 and <= Key.D9 || e.Key is >= Key.NumPad1 and <= Key.NumPad9))
        {
            vm.OpenInFavouriteNumber(e.Key >= Key.NumPad1 ? e.Key - Key.NumPad1 + 1 : e.Key - Key.D1 + 1);
            e.Handled = true;
            return;
        }

        if (vm.Contents is { } contents && HandleContentsKey(vm, contents, e, mods, typing))
        {
            e.Handled = true;
            return;
        }

        if (!typing && vm.QuickMenuGesture.Matches(e) && Keyboard.FocusedElement is not (ComboBox or ComboBoxItem))
        {
            vm.OpenQuickMenuCommand.Execute(null);
            e.Handled = true; // the "q" must not end up in the quick search box
        }
        else if (e.Key == Key.P && mods == ModifierKeys.Control && !typing)
        {
            if (vm.TogglePinSelectedCommand.CanExecute(null)) vm.TogglePinSelectedCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.D && mods == ModifierKeys.Control && !typing)
        {
            if (vm.ToggleFavoriteSelectedCommand.CanExecute(null)) vm.ToggleFavoriteSelectedCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.F && mods == ModifierKeys.Control)
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && typing)
        {
            if (vm.IsSearching) vm.SearchText = "";
            else ItemList.Focus();
            e.Handled = true;
        }
        else if (typing || Keyboard.FocusedElement is ComboBox or ComboBoxItem)
        {
            // let the control handle its own keys
        }
        else if (e.Key == Key.Delete && Keyboard.Modifiers == ModifierKeys.None)
        {
            if (vm.DeleteSelectedCommand.CanExecute(null)) vm.DeleteSelectedCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.F2 && Keyboard.Modifiers == ModifierKeys.None)
        {
            if (vm.RenameSelectedCommand.CanExecute(null)) vm.RenameSelectedCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None && vm.SelectedItem is not null)
        {
            vm.ActivateSelectedCommand.Execute(null); // browse archives/folders, preview images
            e.Handled = true;
        }
        else if (e.Key == Key.Space && Keyboard.Modifiers == ModifierKeys.None && vm.PreviewSelectedCommand.CanExecute(null))
        {
            vm.PreviewSelectedCommand.Execute(null);
            e.Handled = true;
        }
    }

    // ===================== Rename box =====================

    private void OnItemNameClick(object sender, MouseButtonEventArgs e)
    {
        if (ViewModel is { } vm && vm.RenameSelectedCommand.CanExecute(null)) vm.RenameSelectedCommand.Execute(null);
    }

    private void OnEntryNameClick(object sender, MouseButtonEventArgs e)
    {
        if (ViewModel?.Contents is { } contents && contents.CanRenameEntry()) contents.RenameEntryCommand.Execute(null);
    }

    /// <summary>When the box appears: focus it and select the name without its extension, like Explorer.</summary>
    private void OnRenameBoxVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is not TextBox box || !box.IsVisible) return;
        var isFolder = box.Tag as string == "rename-entry"
            ? ViewModel?.Contents?.SelectedEntry?.IsDirectory == true
            : ViewModel?.SelectedItem?.IsFolder == true;
        Dispatcher.BeginInvoke(() =>
        {
            box.Focus();
            Keyboard.Focus(box);
            var dot = box.Text.LastIndexOf('.');
            box.Select(0, !isFolder && dot > 0 ? dot : box.Text.Length);
        }, System.Windows.Threading.DispatcherPriority.ContextIdle); // after a right-click menu has closed and handed focus back
    }

    /// <summary>Clicking somewhere else keeps the new name (like Explorer).</summary>
    private void OnRenameBoxLostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is TextBox { IsVisible: true } box && ViewModel is { } vm) FinishRename(vm, box, keep: true, refocus: false);
    }

    private void FinishRename(MainViewModel vm, TextBox box, bool keep, bool refocus = true)
    {
        var entry = box.Tag as string == "rename-entry";
        if (entry && vm.Contents is { } contents)
        {
            if (keep) _ = contents.CommitEntryRenameAsync();
            else contents.CancelEntryRename();
            if (refocus) EntryList.Focus();
        }
        else if (!entry)
        {
            if (keep) _ = vm.CommitRenameAsync();
            else vm.CancelRename();
            if (refocus) ItemList.Focus();
        }
    }

    /// <summary>Keys while browsing an archive/folder. Returns true when the key was used.</summary>
    private bool HandleContentsKey(MainViewModel vm, ContentsViewModel contents, KeyEventArgs e, ModifierKeys mods, bool typing)
    {
        if (e.Key == Key.F && mods == ModifierKeys.Control)
        {
            ContentsFilterBox.Focus();
            ContentsFilterBox.SelectAll();
            return true;
        }
        if (!typing && vm.QuickMenuGesture.Matches(e))
        {
            vm.OpenQuickMenuCommand.Execute(null);
            return true;
        }
        if (typing)
        {
            if (e.Key != Key.Escape) return false;
            if (contents.IsFiltering) contents.Filter = "";
            else EntryList.Focus();
            return true;
        }
        if (mods != ModifierKeys.None && !(e.Key == Key.Up && mods == ModifierKeys.Alt)) return false;

        switch (e.Key)
        {
            case Key.Escape:
                if (contents.IsFiltering) contents.Filter = "";
                else contents.CloseCommand.Execute(null);
                return true;
            case Key.Back:
            case Key.Up when mods == ModifierKeys.Alt:
                if (contents.GoUpCommand.CanExecute(null)) contents.GoUpCommand.Execute(null);
                return true;
            case Key.Enter:
                contents.OpenEntryCommand.Execute(null);
                return true;
            case Key.Space:
                if (contents.PreviewEntryCommand.CanExecute(null)) contents.PreviewEntryCommand.Execute(null);
                return true;
            case Key.F2:
                contents.RenameEntryCommand.Execute(null); // explains in the status bar when it isn't possible (zip, stored folder)
                return true;
            case Key.Delete when mods == ModifierKeys.None && !typing:
                // In a linked folder (e.g. Downloads) Delete sends the selected files to the Recycle Bin (asks first);
                // inside a stored archive/folder it never deletes anything.
                if (contents.IsLinked && contents.DeleteSelectedCommand.CanExecute(null)) contents.DeleteSelectedCommand.Execute(null);
                return true;
            default:
                return false;
        }
    }

    private static void HandleQuickMenuKey(MainViewModel vm, KeyEventArgs e, ModifierKeys mods)
    {
        switch (e.Key)
        {
            case Key.Escape:
                vm.CloseQuickMenuCommand.Execute(null);
                break;
            case Key.Down:
                vm.MoveQuickSelection(1);
                break;
            case Key.Up:
                vm.MoveQuickSelection(-1);
                break;
            case Key.PageDown:
                vm.MoveQuickSelection(8);
                break;
            case Key.PageUp:
                vm.MoveQuickSelection(-8);
                break;
            case Key.Enter when mods == ModifierKeys.Control:
                vm.QuickOpenCommand.Execute(null);
                break;
            case Key.Enter when mods == ModifierKeys.Shift:
                vm.QuickRevealCommand.Execute(null);
                break;
            case Key.Enter:
                vm.QuickActivateCommand.Execute(null);
                break;
            case Key.P when mods == ModifierKeys.Control:
                vm.QuickTogglePinCommand.Execute(null);
                break;
            default:
                return; // typing goes to the quick search box
        }
        e.Handled = true;
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        if (_dragOutActive)
        {
            // Our own drag-out passing over the window: never import it back.
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }
        if (ViewModel is { } vm && e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            // Always report Copy to the drag source, even when the user holds Shift.
            // Reporting Move would let Explorer delete the originals itself as soon as the drop
            // returns — before LIMBOFILES has verified its copy. LIMBOFILES does its own verified move instead.
            e.Effects = DragDropEffects.Copy;
            var shift = (e.KeyStates & DragDropKeyStates.ShiftKey) != 0;
            vm.DragIsMove = shift ^ (vm.Settings.DefaultDropMode == ImportMode.Move);
            vm.IsDragOver = true;
        }
        else
        {
            e.Effects = DragDropEffects.None;
        }
        e.Handled = true;
    }

    private void OnDragLeave(object sender, DragEventArgs e)
    {
        if (ViewModel is { } vm) vm.IsDragOver = false;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (ViewModel is not { } vm) return;
        vm.IsDragOver = false;
        if (_dragOutActive) return;

        if (e.Data.GetData(DataFormats.FileDrop) is not string[] { Length: > 0 } files)
        {
            e.Effects = DragDropEffects.None;
            return;
        }

        var shift = (e.KeyStates & DragDropKeyStates.ShiftKey) != 0;
        var mode = shift ^ (vm.Settings.DefaultDropMode == ImportMode.Move) ? ImportMode.Move : ImportMode.Copy;
        e.Effects = DragDropEffects.Copy;
        e.Handled = true;

        // Let Explorer finish the drag before LIMBOFILES shows any dialog or starts copying.
        Dispatcher.BeginInvoke(DispatcherPriority.Background, async () => await vm.ImportPathsAsync(files, mode));
    }

    // ===================== Shortcuts =====================

    private void OnSettingsChanged(object? sender, LimboFiles.Core.Settings.LimboSettings settings)
    {
        if (_globalHotkey?.Current?.ToString() != (HotkeySpec.Parse(settings.GlobalHotkey)?.ToString())) ApplyGlobalHotkey();
    }

    /// <summary>(Re-)registers the system-wide shortcut from settings and reports the result on the Settings page.</summary>
    private void ApplyGlobalHotkey()
    {
        if (_globalHotkey is null || ViewModel is not { } vm) return;
        var spec = HotkeySpec.Parse(vm.Settings.GlobalHotkey);
        var error = _globalHotkey.Register(spec);
        vm.GlobalHotkeyFailed = error is not null;
        vm.GlobalHotkeyMessage = error ?? (spec is { } s ? $"Active — press {s} anywhere in Windows." : null);
    }

    /// <summary>System-wide shortcut: the floating quick menu opens over whatever program is in front (press again to close).</summary>
    private void OnGlobalHotkeyPressed() => App.Current.ToggleQuickMenu();

    private bool _trayTipShown;

    /// <summary>With "keep running in the tray" on, closing only hides the window (the shortcut keeps working).</summary>
    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (App.IsExiting || ViewModel is not { Settings.KeepRunningInTray: true } vm) return;
        e.Cancel = true;
        Hide();
        if (_trayTipShown) return;
        _trayTipShown = true;
        var shortcut = HotkeySpec.Parse(vm.Settings.GlobalHotkey) is { } s ? $" Press {s} or" : "";
        App.Current.ShowTrayTip("LIMBOFILES is still running", $"{shortcut} click the tray icon for the quick menu. Right-click it to open LIMBOFILES or exit.".Trim());
    }

    /// <summary>Key-capture boxes on the Settings page: the pressed combination becomes the new shortcut.</summary>
    private void OnCaptureQuickKey(object sender, KeyEventArgs e) => Capture(e, (settings, spec) => settings.SetQuickMenuKey(spec));

    private void OnCaptureGlobalKey(object sender, KeyEventArgs e) => Capture(e, (settings, spec) => settings.SetGlobalHotkey(spec));

    private void Capture(KeyEventArgs e, Action<SettingsViewModel, HotkeySpec> apply)
    {
        if (ViewModel?.SettingsPage is not { } settings) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.Tab) return; // keep keyboard navigation working
        e.Handled = true;
        if (key == Key.Escape)
        {
            Keyboard.ClearFocus();
            return;
        }
        if (HotkeySpec.IsModifierKey(key)) return; // wait for the real key
        apply(settings, new HotkeySpec(Keyboard.Modifiers, key));
    }

    // ===================== "Open in" menu (▾ next to Open) =====================

    /// <summary>Favourites, "Other app…", the LIMBOFILES default for this file type and favourite management.</summary>
    private void OnOpenMenuClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm || sender is not FrameworkElement button) return;
        var ext = vm.CurrentOpenExtension;
        var defaultPath = vm.CurrentDefaultAppPath;
        // Anchor under the whole split button (Open + arrow) so the menu opens leftwards into the panel, not off the window.
        var anchor = System.Windows.Media.VisualTreeHelper.GetParent(button) as UIElement ?? button;
        var menu = new ContextMenu { PlacementTarget = anchor, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };

        static object? IconOf(FavouriteAppViewModel app) =>
            app.Icon is null ? null : new System.Windows.Controls.Image { Source = app.Icon, Width = 16, Height = 16 };

        foreach (var app in vm.FavouriteApps)
        {
            menu.Items.Add(new MenuItem
            {
                Header = app.IsDefaultForCurrent && ext is not null ? $"{app.Name}   (default for .{ext})" : app.Name,
                Icon = IconOf(app),
                InputGestureText = app.ShortcutText,
                Command = vm.OpenInFavouriteCommand,
                CommandParameter = app,
            });
        }
        if (vm.FavouriteApps.Count > 0) menu.Items.Add(new Separator());

        static object? SuggestedIcon(SuggestedAppViewModel app) =>
            app.Icon is null ? null : new System.Windows.Controls.Image { Source = app.Icon, Width = 16, Height = 16 };

        if (vm.SuggestedApps.Count > 0 && ext is not null)
        {
            menu.Items.Add(new MenuItem { Header = $"Suggested for .{ext}", IsEnabled = false });
            foreach (var app in vm.SuggestedApps)
                menu.Items.Add(new MenuItem { Header = app.Name, Icon = SuggestedIcon(app), ToolTip = app.Reason, Command = vm.OpenInSuggestedCommand, CommandParameter = app });
            menu.Items.Add(new Separator());
        }

        menu.Items.Add(new MenuItem { Header = ext is null ? "Other app…" : $"Other app for .{ext}…", Command = vm.OpenCurrentWithCommand });

        if (ext is not null)
        {
            var defaults = new MenuItem { Header = $"Default app for .{ext} in LIMBOFILES" };
            foreach (var app in vm.FavouriteApps)
            {
                defaults.Items.Add(new MenuItem
                {
                    Header = app.Name,
                    Icon = IconOf(app),
                    IsChecked = string.Equals(app.AppPath, defaultPath, StringComparison.OrdinalIgnoreCase),
                    Command = vm.MakeDefaultForCurrentCommand,
                    CommandParameter = app,
                });
            }
            if (vm.FavouriteApps.Count > 0) defaults.Items.Add(new Separator());
            foreach (var app in vm.SuggestedApps)
            {
                defaults.Items.Add(new MenuItem
                {
                    Header = app.Name,
                    Icon = SuggestedIcon(app),
                    IsChecked = string.Equals(app.ExePath, defaultPath, StringComparison.OrdinalIgnoreCase),
                    Command = vm.MakeSuggestedDefaultCommand,
                    CommandParameter = app,
                });
            }
            if (vm.SuggestedApps.Count > 0) defaults.Items.Add(new Separator());
            defaults.Items.Add(new MenuItem
            {
                Header = $"Windows' default ({vm.WindowsDefaultAppName ?? "Windows decides"})",
                IsChecked = defaultPath is null,
                Command = vm.MakeDefaultForCurrentCommand,
                CommandParameter = null,
            });
            menu.Items.Add(defaults);
        }

        menu.Items.Add(new Separator());
        menu.Items.Add(new MenuItem { Header = "Add a favourite app…", Command = vm.AddFavouriteAppCommand });
        menu.Items.Add(new MenuItem { Header = "Manage favourite apps…", Command = vm.OpenSettingsCommand });
        menu.IsOpen = true;
    }

    /// <summary>Settings → favourite apps: Enter saves the "Default for" types straight away.</summary>
    private void OnDefaultTypesKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || sender is not TextBox box) return;
        box.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        e.Handled = true;
    }

    // ===================== Storage location switcher (sidebar) =====================

    private void OnLocationMenuClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm || sender is not FrameworkElement button) return;
        if (vm.Locations.Count == 0) vm.RefreshLocations(); // otherwise keep the counts that are already loaded
        var menu = new ContextMenu { PlacementTarget = button, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom, MinWidth = button.ActualWidth };
        foreach (var location in vm.Locations)
        {
            menu.Items.Add(new MenuItem
            {
                Header = $"{location.Name}   ({location.ShortDetail})",
                IsChecked = location.IsActive,
                IsEnabled = location.IsActive || location.IsAvailable,
                Command = location.IsActive ? null : vm.ActivateLocationCommand,
                CommandParameter = location,
                ToolTip = location.Path,
            });
        }
        menu.Items.Add(new Separator());
        menu.Items.Add(new MenuItem { Header = "New location…", Command = vm.NewLocationCommand });
        menu.Items.Add(new MenuItem { Header = "Add existing…", Command = vm.AddExistingLocationCommand });
        // Taking a location off the list (its folder and files stay on disk); the open one can't be removed.
        var removable = vm.Locations.Where(l => !l.IsActive).ToList();
        if (removable.Count > 0)
        {
            var remove = new MenuItem { Header = "Remove from the list" };
            foreach (var location in removable)
                remove.Items.Add(new MenuItem { Header = location.Name, ToolTip = location.Path, Command = vm.RemoveLocationCommand, CommandParameter = location });
            menu.Items.Add(remove);
        }
        menu.Items.Add(new MenuItem { Header = "Manage storage locations…", Command = vm.OpenSettingsCommand });
        menu.IsOpen = true;
    }

    // ===================== Favorites groups (right-click menus) =====================

    /// <summary>Right-click on a tile or row: fills its "Favorite group" submenu for the selected item(s).</summary>
    private void OnItemMenuOpened(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm || sender is not ContextMenu menu) return;
        var host = menu.Items.OfType<MenuItem>().FirstOrDefault(m => Equals(m.Tag, "favorite-group"));
        if (host is null) return;
        IReadOnlyList<ItemViewModel> items = vm.SelectedItems.Count > 1 ? vm.SelectedItems : vm.SelectedItem is { } one ? [one] : [];
        host.Visibility = items.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (items.Count > 0) FillFavoriteGroupMenu(host, vm, items);
    }

    /// <summary>Right-click on a favourite in the sidebar (on a marked one: all marked favourites).</summary>
    private void OnFavoriteEntryMenuOpened(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm || sender is not ContextMenu { PlacementTarget: FrameworkElement { DataContext: ItemViewModel item } } menu) return;
        var marked = vm.MarkedFavorites;
        IReadOnlyList<ItemViewModel> items = item.IsFavoriteMarked && marked.Count > 1 ? marked : [item];
        if (menu.Items.OfType<MenuItem>().FirstOrDefault(m => Equals(m.Tag, "favorite-group")) is { } host) FillFavoriteGroupMenu(host, vm, items);
    }

    /// <summary>"Favorite group ▸": every group (✓ on the current one), No group, New group…</summary>
    private static void FillFavoriteGroupMenu(MenuItem host, MainViewModel vm, IReadOnlyList<ItemViewModel> items)
    {
        host.Items.Clear();
        var allStarred = items.All(i => i.IsFavorite);
        var groupsNow = items.Select(i => i.IsFavorite ? vm.FavoriteGroupOf(i) : null).Distinct().ToList();
        string? current = groupsNow.Count == 1 && allStarred ? groupsNow[0] : null;
        var several = items.Count > 1;
        host.Header = (allStarred, several) switch
        {
            (true, false) => "Move to group",
            (true, true) => $"Move {items.Count} to group",
            (false, false) => "Add to Favorites group",
            (false, true) => $"Add {items.Count} to Favorites group",
        };
        foreach (var name in vm.FavoriteGroupNames)
        {
            var target = name;
            var entry = new MenuItem { Header = name, IsChecked = allStarred && groupsNow.Count == 1 && current == name };
            entry.Click += (_, _) => vm.MoveToFavoriteGroup(items, target);
            host.Items.Add(entry);
        }
        if (items.Any(i => i.IsFavorite))
        {
            var none = new MenuItem { Header = "No group", IsChecked = allStarred && groupsNow.Count == 1 && current is null };
            none.Click += (_, _) => vm.MoveToFavoriteGroup(items.Where(i => i.IsFavorite).ToList(), null);
            host.Items.Add(none);
        }
        if (host.Items.Count > 0) host.Items.Add(new Separator());
        host.Items.Add(new MenuItem { Header = several ? $"New group with these {items.Count}…" : "New group…", Command = vm.NewFavoriteGroupCommand, CommandParameter = items });
    }

    // ===================== Favorites: Ctrl/Shift-click and drag onto a group =====================

    private const string FavoritesDragFormat = "LimboFiles.Favorites";
    private Point? _favoriteDragOrigin;
    private ItemViewModel? _favoriteDragItem;
    private IReadOnlyList<ItemViewModel>? _draggedFavorites;

    private void OnFavoriteEntryMouseDown(object sender, MouseButtonEventArgs e)
    {
        _favoriteDragOrigin = null;
        if (ViewModel is not { } vm || sender is not FrameworkElement { DataContext: ItemViewModel item }) return;
        var modifiers = Keyboard.Modifiers;
        if ((modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) != 0)
        {
            vm.MarkFavorite(item, extend: (modifiers & ModifierKeys.Shift) != 0);
            e.Handled = true; // marks it instead of showing it
            return;
        }
        _favoriteDragOrigin = e.GetPosition(this);
        _favoriteDragItem = item;
    }

    /// <summary>Dragging a favourite (or the marked ones, when it's one of them) inside the sidebar.</summary>
    private void OnFavoriteEntryMouseMove(object sender, MouseEventArgs e)
    {
        if (_favoriteDragOrigin is not { } origin || _favoriteDragItem is not { } item || ViewModel is not { } vm) return;
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            _favoriteDragOrigin = null;
            return;
        }
        var moved = e.GetPosition(this) - origin;
        if (Math.Abs(moved.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(moved.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _favoriteDragOrigin = null;

        var marked = vm.MarkedFavorites;
        _draggedFavorites = item.IsFavoriteMarked && marked.Count > 0 ? marked : [item];
        ((UIElement)sender).ReleaseMouseCapture(); // the button mustn't stay pressed or "click" after the drop
        vm.IsDraggingFavorites = true;
        try
        {
            DragDrop.DoDragDrop((DependencyObject)sender, new DataObject(FavoritesDragFormat, FavoritesDragFormat), DragDropEffects.Move);
        }
        finally
        {
            vm.IsDraggingFavorites = false;
            _draggedFavorites = null;
        }
    }

    /// <summary>The favourites being dragged right now, or null when it's something else (e.g. files from Explorer).</summary>
    private IReadOnlyList<ItemViewModel>? DraggedFavorites(DragEventArgs e) =>
        _draggedFavorites is { Count: > 0 } items && e.Data.GetDataPresent(FavoritesDragFormat) ? items : null;

    private void OnFavoriteGroupDragOver(object sender, DragEventArgs e)
    {
        if (DraggedFavorites(e) is null) return; // files from Explorer: the window imports them as usual
        e.Effects = DragDropEffects.Move;
        e.Handled = true;
        if (sender is Panel { Children.Count: > 0 } panel && panel.Children[0] is Panel header) header.Background = (Brush)FindResource("Limbo.AccentTint");
    }

    private void OnFavoriteGroupDragLeave(object sender, DragEventArgs e)
    {
        if (sender is Panel { Children.Count: > 0 } panel && panel.Children[0] is Panel header) header.Background = null;
    }

    private void OnFavoriteGroupDrop(object sender, DragEventArgs e)
    {
        OnFavoriteGroupDragLeave(sender, e);
        if (DraggedFavorites(e) is not { } items || ViewModel is not { } vm || sender is not FrameworkElement { Tag: string group }) return;
        e.Effects = DragDropEffects.Move;
        e.Handled = true;
        // After the drag has finished: moving rebuilds the sidebar list this drop came from.
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () => vm.MoveToFavoriteGroup(items, group));
    }

    /// <summary>The two spots shown while dragging: "new group" and "take out of the group".</summary>
    private void OnFavoriteZoneDragOver(object sender, DragEventArgs e)
    {
        if (DraggedFavorites(e) is null) return;
        e.Effects = DragDropEffects.Move;
        e.Handled = true;
        if (sender is Border zone) zone.Background = (Brush)FindResource("Limbo.AccentTint");
    }

    private void OnFavoriteZoneDragLeave(object sender, DragEventArgs e)
    {
        if (sender is Border zone) zone.Background = Brushes.Transparent;
    }

    private void OnFavoriteZoneDrop(object sender, DragEventArgs e)
    {
        OnFavoriteZoneDragLeave(sender, e);
        if (DraggedFavorites(e) is not { } items || ViewModel is not { } vm || sender is not FrameworkElement { Tag: string zone }) return;
        e.Effects = DragDropEffects.Move;
        e.Handled = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (zone == "new-group") vm.NewFavoriteGroupCommand.Execute(items);
            else vm.MoveToFavoriteGroup(items, null);
        });
    }
    // ===================== "+" in the sidebar: everything that brings files in =====================

    private void OnAddMenuClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm || sender is not FrameworkElement button) return;
        var menu = new ContextMenu { PlacementTarget = button, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        menu.Items.Add(new MenuItem { Header = "Import files…", InputGestureText = "Ctrl+O", Command = vm.ImportFilesCommand,
            ToolTip = "Copy files into LIMBOFILES. The originals stay where they are." });
        menu.Items.Add(new MenuItem { Header = "Import a folder…", Command = vm.ImportFoldersCommand,
            ToolTip = "Copy whole folders into LIMBOFILES, structure preserved" });
        menu.Items.Add(new MenuItem { Header = "Move files in…", Command = vm.MoveFilesCommand,
            ToolTip = "Copy files into LIMBOFILES, verify them, then send the originals to the Recycle Bin" });
        menu.Items.Add(new Separator());
        foreach (var folder in vm.LinkedFolders)
            menu.Items.Add(new MenuItem { Header = $"Show {folder.Name}", ToolTip = folder.ToolTip, IsEnabled = folder.Exists,
                Command = vm.OpenLinkedFolderCommand, CommandParameter = folder });
        menu.Items.Add(new MenuItem { Header = "Show another folder (nothing copied)…", Command = vm.AddLinkedFolderCommand });
        menu.IsOpen = true;
    }

    // ===================== Colour strip: click a colour to copy its code =====================

    private void OnSwatchClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string hex }) return;
        try
        {
            Clipboard.SetText(hex);
            if (ViewModel is { } vm) vm.StatusMessage = $"Copied {hex}";
        }
        catch
        {
            // the clipboard can be busy for a moment; nothing to do
        }
    }

    // ===================== Drag-out =====================

    private Point? _dragOrigin;
    private object? _dragData;
    private bool _dragOutActive;

    private void OnDragSourceMouseDown(object sender, MouseButtonEventArgs e)
    {
        _dragOrigin = e.GetPosition(this);
        _dragData = (e.OriginalSource as FrameworkElement)?.DataContext;
    }

    /// <summary>
    /// Dragging an item (or a file inside a folder/archive) out of LIMBOFILES hands the other app a working copy —
    /// never the vault original. An unchanged earlier copy is reused.
    /// </summary>
    private async void OnDragSourceMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragOrigin is not { } origin || e.LeftButton != MouseButtonState.Pressed || _dragOutActive || ViewModel is not { } vm) return;
        var moved = e.GetPosition(this) - origin;
        if (Math.Abs(moved.X) < SystemParameters.MinimumHorizontalDragDistance * 2 && Math.Abs(moved.Y) < SystemParameters.MinimumVerticalDragDistance * 2) return;
        var data = _dragData;
        _dragOrigin = null;

        (LimboFiles.Core.Model.VaultItem Item, string? Entry)? target = data switch
        {
            ItemViewModel { IsAvailable: true } item => (item.Item, null),
            EntryViewModel { IsDirectory: false, IsBlocked: false } entry when vm.Contents is { } contents => (contents.Owner.Item, entry.Path),
            _ => null,
        };
        if (target is not { } t) return;

        _dragOutActive = true;
        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            var path = await vm.PrepareDragOutAsync(t.Item, t.Entry);
            Mouse.OverrideCursor = null;
            if (path is not null && Mouse.LeftButton == MouseButtonState.Pressed)
            {
                // Explorer-style drag (shell data object) so apps open the file as if it came from the hard drive.
                Mouse.Capture(null);
                var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
                var result = ShellDragDrop.DoDragDrop(hwnd, path);
                vm.LogDragOut($"Drag-out of '{path}' via the Windows shell: started={result.Started}, hr=0x{result.HResult:X8}, " +
                              $"offered=copy+link, target chose {result.EffectName}{(result.Error is null ? "" : $", error: {result.Error}")}.");
                if (!result.Started)
                {
                    var effect = DragDrop.DoDragDrop((DependencyObject)sender, new DataObject(DataFormats.FileDrop, new[] { path }),
                        DragDropEffects.Copy | DragDropEffects.Link);
                    vm.LogDragOut($"Drag-out of '{path}' via WPF fallback: target chose {effect}.");
                }
            }
        }
        finally
        {
            Mouse.OverrideCursor = null;
            _dragOutActive = false;
        }
    }
}