using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using LimboFiles.App.Services;
using LimboFiles.App.ViewModels;
using Forms = System.Windows.Forms;

namespace LimboFiles.App;

/// <summary>
/// The floating quick menu: opens over whatever program is in front (system-wide shortcut or tray click),
/// without showing the main LIMBOFILES window. Enter / click opens the item inside LIMBOFILES,
/// dragging hands a working copy straight to another app. Esc or clicking elsewhere hides it.
/// </summary>
public partial class QuickMenuWindow : Window
{
    /// <summary>How far down the screen the menu sits (share of the work area's height).</summary>
    private const double TopFraction = 0.16;

    private readonly MainViewModel _vm;

    public QuickMenuWindow(MainViewModel vm)
    {
        _vm = vm;
        DataContext = vm;
        InitializeComponent();
        AddHandler(PreviewMouseLeftButtonUpEvent, new MouseButtonEventHandler(OnResultMouseUp), handledEventsToo: true);
        Deactivated += (_, _) =>
        {
            // Our own drag-out keeps the menu open until the drop is done.
            if (!_dragOutActive) HideMenu();
        };
    }

    /// <summary>Shows the menu (fresh list, empty search) centred near the top of the screen the mouse is on.</summary>
    public void ShowMenu()
    {
        _vm.ResetQuickResults();
        new WindowInteropHelper(this).EnsureHandle();
        PlaceOnMouseScreen();
        Show();
        Activate();
        Topmost = false; // re-assert topmost so it lands above other always-on-top windows too
        Topmost = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            SearchBox.Focus();
            Keyboard.Focus(SearchBox);
        });
    }

    public void HideMenu()
    {
        if (IsVisible) Hide();
    }

    /// <summary>Toggle for the shortcut: pressing it again while the menu is open closes it.</summary>
    public void Toggle()
    {
        if (IsVisible && IsActive) HideMenu();
        else ShowMenu();
    }

    private void PlaceOnMouseScreen()
    {
        var area = Forms.Screen.FromPoint(Forms.Cursor.Position).WorkingArea;
        var toDip = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
        var topLeft = toDip.Transform(new Point(area.Left, area.Top));
        var bottomRight = toDip.Transform(new Point(area.Right, area.Bottom));
        var width = bottomRight.X - topLeft.X;
        var height = bottomRight.Y - topLeft.Y;
        Left = topLeft.X + Math.Max(0, (width - Width) / 2);
        Top = topLeft.Y + height * TopFraction;
    }

    // ===================== Keyboard =====================

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        var mods = Keyboard.Modifiers;
        switch (e.Key)
        {
            case Key.Escape:
                HideMenu();
                break;
            case Key.Down:
                _vm.MoveQuickSelection(1);
                break;
            case Key.Up:
                _vm.MoveQuickSelection(-1);
                break;
            case Key.PageDown:
                _vm.MoveQuickSelection(8);
                break;
            case Key.PageUp:
                _vm.MoveQuickSelection(-8);
                break;
            case Key.Enter when mods == ModifierKeys.Control:
                Run(MainViewModel.QuickAction.Open);
                break;
            case Key.Enter when mods == ModifierKeys.Shift:
                Run(MainViewModel.QuickAction.Reveal);
                break;
            case Key.Enter:
                Run(MainViewModel.QuickAction.Activate);
                break;
            case Key.P when mods == ModifierKeys.Control:
                _vm.QuickTogglePinCommand.Execute(null);
                break;
            default:
                // Typing always goes to the search box, even after clicking in the list.
                if (!SearchBox.IsKeyboardFocused && e.Key is not (Key.Tab or Key.LeftShift or Key.RightShift or Key.LeftCtrl or Key.RightCtrl))
                    SearchBox.Focus();
                return;
        }
        e.Handled = true;
    }

    /// <summary>
    /// Hides the menu, then acts on the chosen item. Opening in the default app (Ctrl+Enter) leaves the main window
    /// where it is; everything else brings LIMBOFILES forward on that item.
    /// </summary>
    private async void Run(MainViewModel.QuickAction action, ItemViewModel? item = null)
    {
        item ??= _vm.QuickSelected;
        if (item is null) return;
        HideMenu();
        if (action != MainViewModel.QuickAction.Open) App.Current.ShowMainWindow();
        await _vm.RunQuickActionAsync(action, item);
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ResultList.SelectedItem is { } selected) ResultList.ScrollIntoView(selected);
    }

    // ===================== Mouse: click opens, drag hands the file to another app =====================

    // Screen position of the press (from Windows itself): WPF's own mouse position can be stale for the very
    // first click on this window while another program was in front, which would look like a drag.
    private System.Drawing.Point? _dragOrigin;
    private object? _dragData;
    private bool _dragOutActive;

    private void OnDragSourceMouseDown(object sender, MouseButtonEventArgs e)
    {
        _dragOrigin = Forms.Cursor.Position;
        _dragData = (e.OriginalSource as FrameworkElement)?.DataContext;
    }

    /// <summary>
    /// A click (press and release on the same item without dragging) opens it right away. Listened to on the whole
    /// window, also when already handled: on the first click into the menu the release doesn't reach the list itself.
    /// </summary>
    private void OnResultMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_dragOrigin is null || _dragOutActive) return;
        _dragOrigin = null;
        if (_dragData is ItemViewModel item && ItemUnderMouse() == item)
        {
            e.Handled = true;
            Run(MainViewModel.QuickAction.Activate, item);
        }
    }

    private ItemViewModel? ItemUnderMouse()
    {
        if (ResultList.InputHitTest(Mouse.GetPosition(ResultList)) is not DependencyObject hit) return null;
        return ItemsControl.ContainerFromElement(ResultList, hit) is ListBoxItem { DataContext: ItemViewModel item } ? item : null;
    }

    /// <summary>Same as dragging from the main window: the other app gets a working copy, never the vault original.</summary>
    private async void OnDragSourceMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragOrigin is not { } origin || e.LeftButton != MouseButtonState.Pressed || _dragOutActive) return;
        var now = Forms.Cursor.Position;
        var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        if (Math.Abs(now.X - origin.X) < SystemParameters.MinimumHorizontalDragDistance * 2 * scale &&
            Math.Abs(now.Y - origin.Y) < SystemParameters.MinimumVerticalDragDistance * 2 * scale) return;
        var data = _dragData;
        _dragOrigin = null;
        if (data is not ItemViewModel { IsAvailable: true } item) return;

        _dragOutActive = true;
        Mouse.OverrideCursor = Cursors.Wait;
        var dropped = false;
        try
        {
            var path = await _vm.PrepareDragOutAsync(item.Item, null);
            Mouse.OverrideCursor = null;
            if (path is not null && Mouse.LeftButton == MouseButtonState.Pressed)
            {
                Mouse.Capture(null);
                var hwnd = new WindowInteropHelper(this).Handle;
                var result = ShellDragDrop.DoDragDrop(hwnd, path);
                _vm.LogDragOut($"Drag-out of '{path}' from the floating quick menu via the Windows shell: started={result.Started}, " +
                               $"hr=0x{result.HResult:X8}, target chose {result.EffectName}{(result.Error is null ? "" : $", error: {result.Error}")}.");
                dropped = result.Started && result.Effect != 0;
                if (!result.Started)
                {
                    var effect = DragDrop.DoDragDrop((DependencyObject)sender, new DataObject(DataFormats.FileDrop, new[] { path }),
                        DragDropEffects.Copy | DragDropEffects.Link);
                    _vm.LogDragOut($"Drag-out of '{path}' from the floating quick menu via WPF fallback: target chose {effect}.");
                    dropped = effect != DragDropEffects.None;
                }
            }
        }
        finally
        {
            Mouse.OverrideCursor = null;
            _dragOutActive = false;
        }
        // Dropped into another app: the menu has done its job. Cancelled: stay open.
        if (dropped || !IsActive) HideMenu();
    }
}
