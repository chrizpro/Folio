using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Folio.Controls;
using Folio.Documents;
using Folio.ViewModels;

namespace Folio.Views;

public partial class MainWindow : Window
{
    private MainWindowViewModel? _viewModel;
    private DocumentViewModel? _document;
    private bool _syncingThumbs;
    private bool _closeConfirmed;
    private PageView? _placingOn;
    private Point _placeStart;

    public MainWindow()
    {
        InitializeComponent();

        PageScroller.ScrollChanged += OnScrollChanged;
        PageScroller.PropertyChanged += (_, e) =>
        {
            if (e.Property == ScrollViewer.ViewportProperty) PushViewport();
        };
        // Tunnel so Ctrl+wheel zooms before the ScrollViewer scrolls.
        PageScroller.AddHandler(PointerWheelChangedEvent, OnViewerWheel, RoutingStrategies.Tunnel);

        // Drawing a signature box on a page (Sign tab → Place signature).
        PageList.AddHandler(PointerPressedEvent, OnPagePointerPressed, RoutingStrategies.Tunnel);
        PageList.AddHandler(PointerMovedEvent, OnPagePointerMoved, RoutingStrategies.Tunnel);
        PageList.AddHandler(PointerReleasedEvent, OnPagePointerReleased, RoutingStrategies.Tunnel);
        PageList.AddHandler(PointerCaptureLostEvent, (_, _) => EndPlacementDrag(), RoutingStrategies.Bubble);

        // The zoom box applies on Enter (key binding) or when focus leaves it, and selects all on entry.
        ZoomBox.GotFocus += (_, _) => ZoomBox.SelectAll();
        ZoomBox.LostFocus += (_, _) =>
        {
            if (DataContext is MainWindowViewModel vm && vm.ApplyZoomEntryCommand.CanExecute(null)) vm.ApplyZoomEntryCommand.Execute(null);
        };

        // Status bar zoom menu: the typed box applies on Enter and closes the menu.
        ZoomMenuBox.GotFocus += (_, _) => ZoomMenuBox.SelectAll();
        ZoomMenuBox.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Enter || DataContext is not MainWindowViewModel vm) return;
            e.Handled = true;
            if (vm.ApplyZoomEntryCommand.CanExecute(null)) vm.ApplyZoomEntryCommand.Execute(null);
            ZoomMenuButton.Flyout?.Hide();
        }, RoutingStrategies.Tunnel);
        if (ZoomMenuButton.Flyout is { } zoomMenu) zoomMenu.Opened += (_, _) => Dispatcher.UIThread.Post(() => ZoomMenuBox.Focus());

        // Chat box: Enter sends, Shift+Enter starts a new line.
        ChatBox.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Enter || e.KeyModifiers.HasFlag(KeyModifiers.Shift) || DataContext is not MainWindowViewModel vm) return;
            e.Handled = true;
            if (vm.AskAssistantCommand.CanExecute(null)) vm.AskAssistantCommand.Execute(null);
        }, RoutingStrategies.Tunnel);

        TitleBar.PointerPressed += OnTitleBarPressed;
        PageList.Cursor = new Cursor(StandardCursorType.Ibeam);
        // Ctrl+C copies selected page text unless a text box has the focus (it copies its own text).
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.C && e.KeyModifiers == KeyModifiers.Control && FocusManager?.GetFocusedElement() is not TextBox
                && _viewModel?.SelectedTextForCopy() is { Length: > 0 })
            {
                CopySelection();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape && _viewModel is { IsReading: true })
            {
                _viewModel.StopReadingCommand.Execute(null);
                e.Handled = true;
            }
            else if (_document is { ReadingMode: Viewing.ReadingMode.Page } && e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift
                     && IsViewerFocus())
            {
                e.Handled = PageModeKey(e.Key, e.KeyModifiers.HasFlag(KeyModifiers.Shift));
            }
        }, RoutingStrategies.Tunnel);

        ThumbList.SelectionChanged += OnThumbSelectionChanged;
        OutlineTree.SelectionChanged += OnOutlineSelectionChanged;

        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);
    }

    private void ScrollChatToEnd() =>
        Dispatcher.UIThread.Post(() => ChatScroller.ScrollToEnd(), DispatcherPriority.Background);

    private void FocusChat() =>
        Dispatcher.UIThread.Post(() => ChatBox.Focus(), DispatcherPriority.Background);

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _viewModel.SearchFocusRequested -= FocusSearch;
            _viewModel.ChatChanged -= ScrollChatToEnd;
            _viewModel.ChatFocusRequested -= FocusChat;
            _viewModel.NoteFocusRequested -= FocusNote;
            _viewModel.CopyRequested -= CopyText;
        }
        _viewModel = DataContext as MainWindowViewModel;
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
            _viewModel.SearchFocusRequested += FocusSearch;
            _viewModel.ChatChanged += ScrollChatToEnd;
            _viewModel.ChatFocusRequested += FocusChat;
            _viewModel.NoteFocusRequested += FocusNote;
            _viewModel.CopyRequested += CopyText;
        }
        AttachDocument(_viewModel?.ActiveDocument);
    }

    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainWindowViewModel.ActiveDocument)) AttachDocument(_viewModel?.ActiveDocument);
        if (e.PropertyName == nameof(MainWindowViewModel.IsPlacingSignature))
            PageList.Cursor = _viewModel?.IsPlacingSignature == true ? new Cursor(StandardCursorType.Cross) : new Cursor(StandardCursorType.Ibeam);
    }

    // ---- Signature placement -------------------------------------------------------------------------------

    private static PageView? PageViewAt(object? source) =>
        (source as Visual)?.GetSelfAndVisualAncestors().OfType<PageView>().FirstOrDefault(v => !v.IsThumbnail && v.Page is not null);

    /// <summary>Converts a point on a page view to page points (display orientation).</summary>
    private static (double X, double Y) ToPoints(PageView view, Point p)
    {
        var size = view.Page!.DisplaySizePoints;
        return (p.X * size.Width / Math.Max(1, view.Bounds.Width), p.Y * size.Height / Math.Max(1, view.Bounds.Height));
    }

    private void OnPagePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_viewModel is null) return;
        if (e.GetCurrentPoint(this).Properties.IsRightButtonPressed)
        {
            // Remember where the page menu opened, for "Add note here".
            _menuPoint = PageViewAt(e.Source) is { Page: { } p } v && _document is not null
                ? (_document.Pages.IndexOf(p), ToPoints(v, e.GetPosition(v)))
                : null;
            return;
        }
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (!_viewModel.IsPlacingSignature)
        {
            BeginSelecting(e);
            return;
        }
        if (PageViewAt(e.Source) is not { } view) return;
        _placingOn = view;
        _placeStart = e.GetPosition(view);
        e.Pointer.Capture(PageList);
        UpdatePlacement(e.GetPosition(view));
        e.Handled = true;
    }

    private void OnPagePointerMoved(object? sender, PointerEventArgs e)
    {
        if (_selecting)
        {
            ContinueSelecting(e);
            return;
        }
        if (_placingOn is null) return;
        UpdatePlacement(e.GetPosition(_placingOn));
        e.Handled = true;
    }

    private async void OnPagePointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_selecting)
        {
            _selecting = false;
            e.Pointer.Capture(null);
            return;
        }
        if (_placingOn is not { Page: { } page } view || _viewModel is null) return;
        var box = PlacementBox(view, e.GetPosition(view));
        _placingOn = null;
        e.Pointer.Capture(null);
        e.Handled = true;
        page.PlacementRect = box;
        await _viewModel.SignAtAsync(page, box);
    }

    private void EndPlacementDrag()
    {
        if (_placingOn?.Page is { } page && _viewModel is { IsBusy: false }) page.PlacementRect = null;
        _placingOn = null;
    }

    private void UpdatePlacement(Point current)
    {
        if (_placingOn?.Page is not { } page) return;
        var (x0, y0) = ToPoints(_placingOn, _placeStart);
        var (x1, y1) = ToPoints(_placingOn, current);
        page.PlacementRect = new PageRect(Math.Min(x0, x1), Math.Min(y0, y1), Math.Abs(x1 - x0), Math.Abs(y1 - y0));
    }

    private PageRect PlacementBox(PageView view, Point end)
    {
        var (x0, y0) = ToPoints(view, _placeStart);
        var (x1, y1) = ToPoints(view, end);
        return MainWindowViewModel.PlacementBox(view.Page!.DisplaySizePoints, x0, y0, x1, y1);
    }

    // ---- Text selection ----------------------------------------------------------------------------------------

    private bool _selecting;

    /// <summary>
    /// Click and drag selects text; Ctrl adds another passage (from any page); Shift extends the latest one;
    /// double-click selects a word and triple-click a paragraph.
    /// </summary>
    private void BeginSelecting(PointerPressedEventArgs e)
    {
        if (_document is null || PageViewAt(e.Source) is not { Page: { } page } view) return;
        var position = _document.Pages.IndexOf(page);
        if (position < 0) return;
        var (x, y) = ToPoints(view, e.GetPosition(view));
        var add = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        var extend = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        // A click on a note shows it; comment icons take the click, highlights still let you select text.
        if (!add && !extend && e.ClickCount == 1 && _document.NoteAt(position, x, y) is { } note)
        {
            if (note.IsComment || note.Text.Length > 0) _viewModel?.ShowNote(note);
            else _document.ActiveNote = note;
            if (note.IsComment)
            {
                e.Handled = true;
                return;
            }
        }
        if (!add && !extend && e.ClickCount == 1 && _document.SignatureFieldAt(position, x, y) is { } field && _viewModel is { } vm)
        {
            vm.IsSignaturesPanel = true;
            vm.StatusMessage = $"Signature field \"{field.Title}\": press Sign in the Signatures panel to sign it";
            e.Handled = true;
            return;
        }
        if (e.ClickCount >= 2)
        {
            _document.SelectUnitAt(position, x, y, paragraph: e.ClickCount >= 3, add);
            e.Handled = true;
            return;
        }
        _selecting = _document.BeginTextSelection(position, x, y, add, extend);
        if (_selecting)
        {
            e.Pointer.Capture(PageList);
            e.Handled = true;
        }
    }

    private void ContinueSelecting(PointerEventArgs e)
    {
        if (_document is null) return;
        // The page under the pointer (the capture means e.Source is the list, so hit-test).
        var point = e.GetPosition(PageList);
        var view = PageList.GetVisualDescendants().OfType<PageView>()
            .FirstOrDefault(v => !v.IsThumbnail && v.Page is not null &&
                                 new Rect(v.TranslatePoint(new Point(0, 0), PageList) ?? default, v.Bounds.Size).Contains(point));
        view ??= PageList.GetVisualDescendants().OfType<PageView>()
            .Where(v => !v.IsThumbnail && v.Page is not null)
            .MinBy(v => Math.Abs((v.TranslatePoint(new Point(0, v.Bounds.Height / 2), PageList)?.Y ?? 0) - point.Y));
        if (view?.Page is null) return;
        var position = _document.Pages.IndexOf(view.Page);
        var (x, y) = ToPoints(view, e.GetPosition(view));
        _document.ExtendTextSelection(position, x, y);
        e.Handled = true;
    }

    private async void CopySelection()
    {
        if (_viewModel?.SelectedTextForCopy() is not { Length: > 0 } text || Clipboard is null) return;
        await Clipboard.SetTextAsync(text);
        _viewModel.StatusMessage = $"Copied {text.Length:N0} characters";
    }

    private void OnCopyClick(object? sender, RoutedEventArgs e) => CopySelection();

    // ---- Notes -------------------------------------------------------------------------------------------------

    private (int Position, (double X, double Y) Point)? _menuPoint;

    private void OnAddNoteHereClick(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is null) return;
        if (_menuPoint is { Position: >= 0 } at) _viewModel.AddNoteAt(at.Position, at.Point.X, at.Point.Y);
        else if (_viewModel.AddNoteCommand.CanExecute(null)) _viewModel.AddNoteCommand.Execute(null);
    }

    private void OnNoteCardTapped(object? sender, TappedEventArgs e)
    {
        // Typing in the comment box or pressing a card button shouldn't jump the view.
        if ((e.Source as Visual)?.GetSelfAndVisualAncestors().Any(v => v is TextBox or Button) == true) return;
        if ((sender as Control)?.DataContext is NoteViewModel note) note.GoCommand.Execute(null);
    }

    /// <summary>Scrolls the Notes panel to <paramref name="note"/> and puts the caret in its comment box.</summary>
    private void FocusNote(NoteViewModel note) => Dispatcher.UIThread.Post(() =>
    {
        var box = NoteList.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(t => ReferenceEquals(t.DataContext, note));
        if (box is null) return;
        box.BringIntoView();
        box.Focus();
        box.CaretIndex = box.Text?.Length ?? 0;
    }, DispatcherPriority.Background);

    private async void CopyText(string text)
    {
        if (Clipboard is not null) await Clipboard.SetTextAsync(text);
    }

    // ---- Title bar -----------------------------------------------------------------------------------------------

    private void OnTitleBarPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        // Only the empty part of the bar moves the window; menus and buttons work as usual.
        if ((e.Source as Visual)?.GetSelfAndVisualAncestors().Any(v => v is Button or MenuItem or Menu or TextBox) == true) return;
        if (e.ClickCount == 2) ToggleMaximize();
        else BeginMoveDrag(e);
        e.Handled = true;
    }

    private void ToggleMaximize() => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void OnMinimizeClick(object? sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void OnMaximizeClick(object? sender, RoutedEventArgs e) => ToggleMaximize();
    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();

    private void OnOpenSettingsClick(object? sender, RoutedEventArgs e) => SettingsButton.Flyout?.ShowAt(SettingsButton);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == WindowStateProperty && MaximizeIcon is not null)
        {
            var maximized = WindowState == WindowState.Maximized;
            MaximizeIcon.Data = (Avalonia.Media.Geometry)this.FindResource(maximized ? "Icon.WinRestore" : "Icon.WinMaximize")!;
            ToolTip.SetTip(MaximizeButton, maximized ? "Restore" : "Maximize");
        }
    }

    /// <summary>Follows the active document: its scroll requests, current page and remembered scroll position.</summary>
    private void AttachDocument(DocumentViewModel? document)
    {
        if (ReferenceEquals(document, _document)) return;
        if (_document is not null)
        {
            _document.ScrollRequested -= OnScrollRequested;
            _document.PropertyChanged -= OnDocumentPropertyChanged;
            _document.ScrollOffsetX = PageScroller.Offset.X;
        }
        _document = document;
        if (document is null) return;

        document.ScrollRequested += OnScrollRequested;
        document.PropertyChanged += OnDocumentPropertyChanged;
        var restore = new Vector(document.ScrollOffsetX, document.ScrollOffsetY);
        Dispatcher.UIThread.Post(() =>
        {
            if (!ReferenceEquals(_document, document)) return;
            PushViewport(force: true);
            PageScroller.Offset = restore;
            document.UpdateScroll(restore.Y);
            SyncThumbnailSelection();
        }, DispatcherPriority.Background);
    }

    private void OnDocumentPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DocumentViewModel.CurrentPageIndex)) SyncThumbnailSelection();
    }

    private void PushViewport(bool force = false)
    {
        if (_document is null) return;
        var viewport = PageScroller.Viewport;
        if (viewport.Width <= 0 && !force) return;
        _document.SetViewport(viewport.Width, viewport.Height);
    }

    private void OnScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        _document?.UpdateScroll(PageScroller.Offset.Y);
        if (e.ViewportDelta != default) PushViewport();
    }

    private DispatcherTimer? _glide;

    private void OnScrollRequested(double offsetY, bool animate)
    {
        _glide?.Stop();
        _glide = null;
        // Wait for layout so the extent already reflects new page sizes (after a zoom or rotation).
        Dispatcher.UIThread.Post(() =>
        {
            var from = PageScroller.Offset.Y;
            if (!animate || Math.Abs(offsetY - from) < 1)
            {
                PageScroller.Offset = new Vector(PageScroller.Offset.X, offsetY);
                return;
            }
            // A short ease-out glide, so a moved page is seen travelling to its new place.
            var started = DateTime.UtcNow;
            const double duration = 280;
            var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(15), DispatcherPriority.Render, (_, _) => { });
            timer.Tick += (_, _) =>
            {
                var t = Math.Min(1, (DateTime.UtcNow - started).TotalMilliseconds / duration);
                var eased = 1 - Math.Pow(1 - t, 3);
                PageScroller.Offset = new Vector(PageScroller.Offset.X, from + (offsetY - from) * eased);
                if (t >= 1)
                {
                    timer.Stop();
                    if (ReferenceEquals(_glide, timer)) _glide = null;
                }
            };
            _glide = timer;
            timer.Start();
        }, DispatcherPriority.Background);
    }

    /// <summary>True when keys should drive the page viewer (focus is on it, or on nothing that takes keys).</summary>
    private bool IsViewerFocus() => FocusManager?.GetFocusedElement() switch
    {
        null => true,
        Visual v => v == PageScroller || v.GetVisualAncestors().Contains(PageScroller) || v == this,
        _ => false,
    };

    /// <summary>Page mode keys: Page Down / Space / → turn forward, Page Up / Shift+Space / ← back, ↓ ↑ scroll within.</summary>
    private bool PageModeKey(Key key, bool shift)
    {
        if (_document is null) return false;
        switch (key)
        {
            case Key.PageDown or Key.Right:
            case Key.Space when !shift:
                _document.NextPage();
                return true;
            case Key.PageUp or Key.Left:
            case Key.Space when shift:
                _document.PreviousPage();
                return true;
            case Key.Down:
                return _document.WheelInPageMode(0.75);
            case Key.Up:
                return _document.WheelInPageMode(-0.75);
            case Key.Home:
                _document.FirstPage();
                return true;
            case Key.End:
                _document.LastPage();
                return true;
            default:
                return false;
        }
    }

    private void OnViewerWheel(object? sender, PointerWheelEventArgs e)
    {
        if (_document is null) return;
        // Page mode: the wheel scrolls within the page, then turns it.
        if (!e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            if (e.Delta.Y != 0 && _document.WheelInPageMode(-e.Delta.Y)) e.Handled = true;
            return;
        }
        if (e.Delta.Y > 0) _document.ZoomIn();
        else if (e.Delta.Y < 0) _document.ZoomOut();
        e.Handled = true;
    }

    // ---- Thumbnails, outline -------------------------------------------------------------------------------

    private void OnThumbSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_syncingThumbs || _document is null) return;
        var selected = ThumbList.SelectedItems?.OfType<PageViewModel>().ToList() ?? [];
        _document.SetSelection(selected);
        // A plain click on one thumbnail navigates; Ctrl/Shift multi-select only selects.
        if (selected.Count == 1 && e.AddedItems.Count == 1 && e.AddedItems[0] is PageViewModel page)
        {
            var position = _document.Pages.IndexOf(page);
            if (position >= 0 && position != _document.CurrentPageIndex) _document.GoToPage(position);
        }
    }

    /// <summary>Keeps the strip's highlight on the page being read, unless several pages are selected.</summary>
    private void SyncThumbnailSelection()
    {
        if (_document?.CurrentPage is not { } page || (ThumbList.SelectedItems?.Count ?? 0) > 1) return;
        if (ReferenceEquals(ThumbList.SelectedItem, page)) return;
        _syncingThumbs = true;
        try
        {
            ThumbList.SelectedItem = page;
            ThumbList.ScrollIntoView(page);
            _document.SetSelection([]);
        }
        finally
        {
            _syncingThumbs = false;
        }
    }

    private void OnOutlineSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        _document?.SetOutlinePicks(OutlineTree.SelectedItems.OfType<OutlineNodeViewModel>());
        // Go to the entry just clicked (with Ctrl/Shift several stay picked for Read aloud).
        if (e.AddedItems.OfType<OutlineNodeViewModel>().LastOrDefault() is { SourcePageIndex: >= 0 } node)
            _document?.GoToSourcePage(node.SourcePageIndex);
    }

    private void FocusSearch() => Dispatcher.UIThread.Post(() =>
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    }, DispatcherPriority.Background);

    private void OnExitClick(object? sender, RoutedEventArgs e) => Close();

    private void OnZoomMenuClick(object? sender, RoutedEventArgs e) => ZoomMenuButton.Flyout?.Hide();

    // ---- Drag and drop, closing ----------------------------------------------------------------------------

    private static List<string> DroppedPdfs(DragEventArgs e) =>
        e.DataTransfer.TryGetFiles()?
            .Select(f => f.TryGetLocalPath())
            .OfType<string>()
            .Where(p => p.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
            .ToList() ?? [];

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = DroppedPdfs(e).Count > 0 ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        var files = DroppedPdfs(e);
        e.Handled = true;
        if (files.Count > 0 && _viewModel is not null) await _viewModel.OpenFilesAsync(files);
    }

    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (_closeConfirmed || _viewModel is not { HasUnsavedChanges: true }) return;
        e.Cancel = true;
        var names = string.Join(", ", _viewModel.Documents.Where(d => d.IsModified).Select(d => d.FileName));
        if (await new Services.DialogService(() => this).ConfirmAsync("Quit without saving?",
                $"These files have unsaved page changes: {names}.", "Quit"))
        {
            _closeConfirmed = true;
            Close();
        }
    }
}
