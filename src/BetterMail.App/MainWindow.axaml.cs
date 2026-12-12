using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using BetterMail.Core;
using System.Windows.Input;

namespace BetterMail.App;

public sealed partial class MainWindow : Window
{
    internal Func<Task>? CheckForUpdatesAsync { get; set; }

    private MainWindowViewModel? _viewModel;
    private ResponsiveLayoutMode _layoutMode;
    private bool _layoutInitialized;
    private bool _showFolders;
    private bool _showPhoneMessage;
    private PointerPressedEventArgs? _mailDragStart;
    private Point _mailDragOrigin;
    private IReadOnlyList<MailMessage> _draggedMessages = [];
    private WindowSessionStore? _windowSessions;
    private readonly Dictionary<PreviewWindowSession, Window> _previewWindows = [];
    private readonly Dictionary<ComposeWindowSession, Window> _composeWindows = [];
    private readonly Dictionary<CalendarEventWindowSession, CalendarEventWindow> _calendarEventWindows = [];
    private CalendarWorkspaceViewModel? _subscribedCalendarWorkspace;
    private bool _isClosing;
    private bool _preservingMessageSelection;
    private bool _updatingMessageSelection;

    private void ContactDetailsMailClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs args)
    {
        if (_viewModel?.EditingContact is { } person) _viewModel.ComposeTo(person);
    }
    private void ContactDetailsHistoryClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs args)
    {
        if (_viewModel?.EditingContact is { } person) _viewModel.ViewMailFor(person);
    }

    private void EditPersonClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm && sender is Control { DataContext: PersonEntry person })
            vm.EditContactCommand.Execute(person);
    }
    private void DeletePersonClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm && sender is Control { DataContext: PersonEntry person })
            vm.RequestDeleteContactCommand.Execute(person);
    }

    private void SyncStatusClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm && !vm.IsSyncing && vm.SyncCommand.CanExecute(null))
            vm.SyncCommand.Execute(null);
    }

    public MainWindow()
    {
        InitializeComponent();
        _agendaClock.Tick += (_, _) => _viewModel?.UpdateAgendaClock();
        AgendaButton.Flyout!.Opened += (_, _) => _agendaClock.Start();
        AgendaButton.Flyout.Closed += (_, _) => _agendaClock.Stop();
        Closed += (_, _) => _agendaClock.Stop();
        MessageList.AddHandler(PointerWheelChangedEvent, (_, _) => _messageListInputVersion++, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        MessageList.AddHandler(PointerPressedEvent, (_, _) => _messageListInputVersion++, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        MessageList.AddHandler(KeyDownEvent, (_, _) => _messageListInputVersion++, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        DataContextChanged += (_, _) => BindViewModel(DataContext as MainWindowViewModel);
        SizeChanged += (_, args) => { ApplyResponsiveLayout(args.NewSize.Width); _viewModel?.SetPeopleViewportWidth(args.NewSize.Width - 110); };
        KeyDown += MainWindowKeyDown;
        FolderPane.AddHandler(KeyDownEvent, FolderPaneKeyDown, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        MessageList.AddHandler(ScrollViewer.ScrollChangedEvent, MessageListScrollChanged);
        Closing += (_, _) =>
        {
            _isClosing = true;
            SaveWindowSessions();
        };
        ApplyResponsiveLayout(Width);
    }

    internal static ResponsiveLayoutMode LayoutModeFor(double width) => width switch
    {
        < 720 => ResponsiveLayoutMode.Phone,
        < 1200 => ResponsiveLayoutMode.Compact,
        _ => ResponsiveLayoutMode.Wide
    };

    internal static bool UsesInlineMailActions(double width) => width >= 1000;

    internal static ShellKeyAction ShellActionFor(
        Key key,
        bool isMailModule,
        bool isSettingsOpen,
        bool hasMailBackStage,
        bool isTextInput)
    {
        if (key == Key.Escape && isSettingsOpen)
        {
            return ShellKeyAction.CloseSettings;
        }
        if (!isMailModule || isSettingsOpen)
        {
            return ShellKeyAction.None;
        }
        if (key == Key.Escape && hasMailBackStage)
        {
            return ShellKeyAction.BackToMessageList;
        }
        if (isTextInput)
        {
            return ShellKeyAction.None;
        }
        return key switch
        {
            Key.Back => ShellKeyAction.Archive,
            Key.Delete => ShellKeyAction.Delete,
            _ => ShellKeyAction.None
        };
    }

    private void ApplyResponsiveLayout(double width)
    {
        var nextMode = LayoutModeFor(width);
        InlineMailActions.IsVisible = UsesInlineMailActions(width);
        GlobalSearchResultsPanel.Width = Math.Max(width - (nextMode == ResponsiveLayoutMode.Phone ? 24 : 360), 300);
        if (_layoutInitialized && _layoutMode == nextMode)
        {
            return;
        }

        _layoutInitialized = true;
        _layoutMode = nextMode;
        var phone = _layoutMode == ResponsiveLayoutMode.Phone;
        var wide = _layoutMode == ResponsiveLayoutMode.Wide;

        SetRows(ShellGrid, 56, 46, 1, phone ? 48 : 0);
        SetColumns(ShellGrid,
            phone ? 0 : 72,
            wide ? 248 : 0,
            phone ? 1 : wide ? 380 : 320,
            phone ? 0 : 1);

        Grid.SetRow(AppRail, phone ? 3 : 1);
        Grid.SetRowSpan(AppRail, phone ? 1 : 2);
        Grid.SetColumn(AppRail, 0);
        Grid.SetColumnSpan(AppRail, phone ? 4 : 1);
        AppRail.BorderThickness = phone ? new Thickness(0, 1, 0, 0) : new Thickness(0, 0, 1, 0);
        AppRailLayout.RowDefinitions.Clear();
        AppRailLayout.ColumnDefinitions.Clear();
        if (phone)
        {
            AppRailLayout.RowDefinitions.Add(new RowDefinition(GridLength.Star));
            SetColumns(AppRailLayout, 1, GridLength.Auto);
            RailModules.Orientation = Orientation.Horizontal;
            Grid.SetRow(RailModules, 0);
            Grid.SetColumn(RailModules, 0);
            Grid.SetRow(RailSettings, 0);
            Grid.SetColumn(RailSettings, 1);
        }
        else
        {
            SetRows(AppRailLayout, GridLength.Auto, 1, GridLength.Auto);
            AppRailLayout.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
            RailModules.Orientation = Orientation.Vertical;
            Grid.SetRow(RailModules, 0);
            Grid.SetColumn(RailModules, 0);
            Grid.SetRow(RailSettings, 2);
            Grid.SetColumn(RailSettings, 0);
        }

        AppRail.Classes.Set("phoneRail", phone);
        HeaderBrand.IsVisible = wide;
        SetColumns(HeaderLayout, 1, GridLength.Auto);
        Grid.SetColumn(HeaderSearch, 0);
        if (wide)
        {
            SetColumns(HeaderLayout, 230, 1, GridLength.Auto);
            Grid.SetColumn(HeaderSearch, 1);
        }

        Grid.SetColumn(FolderPane, wide ? 1 : 2);
        Grid.SetColumn(MessageListPane, 2);
        Grid.SetColumn(ReadingPane, phone ? 2 : 3);
        Grid.SetColumn(ErrorToast, phone ? 2 : 3);
        FolderToggle.IsVisible = !wide;
        PhoneBack.IsVisible = phone;
        var showMail = _viewModel?.ShowMailSurface ?? true;
        FolderSplitter.IsVisible = showMail && wide;
        ReadingSplitter.IsVisible = showMail && !phone;

        SetColumns(ModuleHeader, phone ? 1 : 1, GridLength.Auto);


        UpdateMailPanes();
    }

    private void UpdateMailPanes()
    {
        var wide = _layoutMode == ResponsiveLayoutMode.Wide;
        var phone = _layoutMode == ResponsiveLayoutMode.Phone;
        var showMail = _viewModel?.ShowMailSurface ?? true;
        FolderPane.IsVisible = showMail && (wide || _showFolders);
        MessageListPane.IsVisible = showMail && (wide || (!_showFolders && (!phone || !_showPhoneMessage)));
        ReadingPane.IsVisible = showMail && (wide || (!phone && _layoutMode == ResponsiveLayoutMode.Compact) || (!_showFolders && _showPhoneMessage));
        FolderSplitter.IsVisible = showMail && wide;
        ReadingSplitter.IsVisible = showMail && !phone;
    }

    private static void SetColumns(Grid grid, params object[] lengths)
    {
        grid.ColumnDefinitions.Clear();
        foreach (var length in lengths)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition(ToGridLength(length)));
        }
    }

    private static void SetRows(Grid grid, params object[] lengths)
    {
        grid.RowDefinitions.Clear();
        foreach (var length in lengths)
        {
            grid.RowDefinitions.Add(new RowDefinition(ToGridLength(length)));
        }
    }

    private static GridLength ToGridLength(object length) => length switch
    {
        GridLength gridLength => gridLength,
        int value when value == 1 => GridLength.Star,
        int value => new GridLength(value),
        _ => throw new ArgumentOutOfRangeException(nameof(length))
    };

    private void FolderSearchChanging(object? sender, TextChangingEventArgs args) => RefreshFolderMatches();

    private void RefreshFolderMatches(FolderMatch? previous = null)
    {
        var query = FolderSearch.Text?.Trim() ?? "";
        var matches = _viewModel?.FindFolders(query) ?? [];
        FolderBrowser.IsVisible = query.Length == 0;
        ClearFolderSearch.IsVisible = query.Length > 0;
        NoFolderMatches.IsVisible = query.Length > 0 && matches.Count == 0;
        FolderMatches.IsVisible = matches.Count > 0;
        FolderMatches.ItemsSource = matches;
        var retained = previous is null ? null : matches.FirstOrDefault(match =>
            match.Item.MailboxId == previous.Item.MailboxId && match.Item.ProviderId == previous.Item.ProviderId);
        FolderMatches.SelectedItem = retained ?? matches.FirstOrDefault();
        if (FolderMatches.SelectedIndex >= 0) FolderMatches.ScrollIntoView(FolderMatches.SelectedIndex);
    }

    private void ClearFolderSearchClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs args)
    {
        FolderSearch.Clear();
        FolderSearch.Focus();
    }

    private void FolderPaneKeyDown(object? sender, KeyEventArgs args)
    {
        if (args.KeyModifiers != KeyModifiers.None || FolderBrowser.IsVisible) return;
        if (args.Key == Key.Escape)
        {
            FolderSearch.Clear();
            FolderSearch.Focus();
        }
        else if (FolderSearch.IsFocused && args.Key is Key.Up or Key.Down && FolderMatches.ItemCount > 0)
        {
            var next = FolderMatches.SelectedIndex + (args.Key == Key.Down ? 1 : -1);
            FolderMatches.SelectedIndex = Math.Clamp(next, 0, FolderMatches.ItemCount - 1);
            FolderMatches.ScrollIntoView(FolderMatches.SelectedIndex);
        }
        else if (FolderSearch.IsFocused && args.Key == Key.Enter)
        {
            if (FolderMatches.SelectedItem is FolderMatch match) OpenFolderMatch(match);
        }
        else return;
        args.Handled = true;
    }

    private void FolderMatchClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs args)
    {
        if (sender is Button { DataContext: FolderMatch match }) OpenFolderMatch(match);
    }

    private void OpenFolderMatch(FolderMatch match)
    {
        // Sync can replace or remove the selected item while the user is typing.
        if (_viewModel?.FindFolder(match.Item.MailboxId, match.Item.ProviderId) is not { } folder)
        {
            RefreshFolderMatches();
            return;
        }
        FolderSearch.Clear();
        ShowMessageList();
        _viewModel.SelectFolderCommand.Execute(folder);
        (_viewModel.IsDraftsView ? DraftList : MessageList).Focus();
    }

    private void FolderToggleClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs args)
    {
        _showFolders = !_showFolders;
        _showPhoneMessage = false;
        UpdateMailPanes();
    }

    private void FolderSelectedClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs args) => ShowMessageList();

    private void ShowMessageList()
    {
        foreach (var tree in FolderPane.GetVisualDescendants().OfType<TreeView>())
        {
            tree.SelectedItem = null;
        }
        _showFolders = false;
        _showPhoneMessage = false;
        UpdateMailPanes();
    }

    private void MailModuleClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs args)
    {
        _showFolders = false;
        _showPhoneMessage = false;
        UpdateMailPanes();
    }

    private void MessageListPointerReleased(object? sender, PointerReleasedEventArgs args)
    {
        if (!IsButtonSource(args.Source) && !PreservesMultiSelection(args.KeyModifiers) && MessageFrom(args.Source) is { } message)
        {
            SelectMessage(message);
        }
        if (MessageList.SelectedItems?.Count == 0 && _viewModel is not null)
            _viewModel.SelectedMessage = null;
        if (MessageList.SelectedItems?.Count == 1) ShowPhoneMessage();
    }

    private void MessageSelectionChanged(object? sender, SelectionChangedEventArgs args)
    {
        if (_preservingMessageSelection || _viewModel?.IsReconcilingMessages == true)
        {
            return;
        }
        // A sync/read-state refresh replaces immutable message records. Keep the
        // selected identities even when ListBox reports the old record removed.
        if (_viewModel is not null && MessageList.SelectedItems is { } selection)
        {
            _preservingMessageSelection = true;
            try
            {
                foreach (var old in args.RemovedItems.OfType<MailMessage>())
                {
                    var replacement = _viewModel.Messages.FirstOrDefault(message =>
                        message.MailboxId == old.MailboxId && message.ProviderId == old.ProviderId && !ReferenceEquals(message, old));
                    if (replacement is not null && !selection.Contains(replacement)) selection.Add(replacement);
                }
            }
            finally { _preservingMessageSelection = false; }
        }
        _updatingMessageSelection = true;
        try
        {
            _viewModel?.SetSelectedMessages(
                MessageList.SelectedItems?.OfType<MailMessage>() ?? [],
                args.AddedItems.OfType<MailMessage>().LastOrDefault());
        }
        finally { _updatingMessageSelection = false; }
    }

    private (Vector Offset, MailMessage? Anchor, int AnchorIndex, double RowHeight, int InputVersion, int ContextVersion)? _messageListScroll;
    private int _messageListInputVersion;
    private int _messageListReconcileVersion;
    private void CaptureMessageListScroll()
    {
        _messageListReconcileVersion++;
        if (_viewModel is not { IsLoadingMessages: false, IsMailModule: true, IsMessageListView: true } viewModel ||
            MessageList.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault() is not { } scroll)
        {
            _messageListScroll = null;
            return;
        }

        var rowHeight = viewModel.MessageRowHeight;
        var contextVersion = viewModel.MessageListContextVersion;
        // Several updates may arrive before layout runs. Keep the original visible row across them.
        if (_messageListScroll is { } pending && pending.InputVersion == _messageListInputVersion &&
            pending.ContextVersion == contextVersion && pending.RowHeight == rowHeight) return;

        var offset = scroll.Offset;
        var index = (int)(offset.Y / rowHeight);
        _messageListScroll = (offset, viewModel.Messages.ElementAtOrDefault(index), index, rowHeight,
            _messageListInputVersion, contextVersion);
    }

    private void RestoreMessageListSelection()
    {
        if (_viewModel is null || MessageList.SelectedItems is not { } selection) return;
        _preservingMessageSelection = true;
        try
        {
            var desired = _viewModel.SelectedMessages.ToList();
            if (_viewModel.SelectedMessage is { } primary && !desired.Contains(primary)) desired.Add(primary);
            var keys = desired.Select(message => (message.MailboxId, message.ProviderId)).ToHashSet();
            var current = _viewModel.Messages.Where(message => keys.Contains((message.MailboxId, message.ProviderId))).ToArray();
            foreach (var old in selection.OfType<MailMessage>().Where(message => !current.Contains(message)).ToArray()) selection.Remove(old);
            foreach (var message in current) if (!selection.Contains(message)) selection.Add(message);
        }
        finally { _preservingMessageSelection = false; }
        if (_messageListScroll is { } snapshot)
        {
            var reconcileVersion = _messageListReconcileVersion;
            var viewModel = _viewModel;
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (_messageListReconcileVersion != reconcileVersion || !ReferenceEquals(_viewModel, viewModel)) return;
                _messageListScroll = null;
                if (_messageListInputVersion == snapshot.InputVersion && viewModel.MessageListContextVersion == snapshot.ContextVersion &&
                    viewModel.IsMailModule && viewModel.IsMessageListView && !viewModel.IsLoadingMessages &&
                    MessageList.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault() is { } scroll)
                {
                    var (offset, anchor, anchorIndex, rowHeight, _, _) = snapshot;
                    if (anchor is not null && offset.Y > 0 && rowHeight == viewModel.MessageRowHeight)
                    {
                        var currentAnchor = viewModel.Messages.FirstOrDefault(message =>
                            message.MailboxId == anchor.MailboxId && message.ProviderId == anchor.ProviderId);
                        if (currentAnchor is not null)
                            offset = new Vector(offset.X, offset.Y + (viewModel.Messages.IndexOf(currentAnchor) - anchorIndex) * rowHeight);
                    }
                    scroll.Offset = offset;
                }
            }, Avalonia.Threading.DispatcherPriority.Loaded);
        }
    }

    private void MessagesCollectionChanged(object? sender, NotifyCollectionChangedEventArgs args)
    {
        if (_viewModel is null || _viewModel.IsReconcilingMessages || args.Action != NotifyCollectionChangedAction.Replace ||
            args.OldItems is null || args.NewItems is null || MessageList.SelectedItems is not { } selectedItems)
        {
            return;
        }
        for (var index = 0; index < Math.Min(args.OldItems.Count, args.NewItems.Count); index++)
        {
            if (args.OldItems[index] is not MailMessage oldMessage ||
                args.NewItems[index] is not MailMessage newMessage ||
                (_viewModel.SelectedMessage is null ||
                 _viewModel.SelectedMessage.MailboxId != oldMessage.MailboxId ||
                 _viewModel.SelectedMessage.ProviderId != oldMessage.ProviderId) &&
                !_viewModel.SelectedMessages.Any(message =>
                    message.MailboxId == oldMessage.MailboxId && message.ProviderId == oldMessage.ProviderId))
            {
                continue;
            }
            _preservingMessageSelection = true;
            try
            {
                if (!selectedItems.Contains(newMessage))
                {
                    selectedItems.Add(newMessage);
                }
                selectedItems.Remove(oldMessage);
            }
            finally
            {
                _preservingMessageSelection = false;
            }
        }
    }

    private void MessageListScrollChanged(object? sender, ScrollChangedEventArgs args) =>
        UpdateLoadOlderVisibility();

    private void UpdateLoadOlderVisibility()
    {
        var scroll = MessageList.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
        LoadOlderButton.IsVisible = _viewModel?.HasMoreMessages == true &&
            scroll is not null &&
            scroll.Offset.Y >= Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height - 2);
    }



    private void MessageDragPointerPressed(object? sender, PointerPressedEventArgs args)
    {
        if (IsButtonSource(args.Source))
        {
            return;
        }
        if (sender is not Border { DataContext: MailMessage message })
        {
            return;
        }
        var properties = args.GetCurrentPoint(this).Properties;
        var selectedItems = MessageList.SelectedItems;
        if (selectedItems is null)
        {
            return;
        }
        if (properties.IsRightButtonPressed)
        {
            SelectMessage(message, selectedItems.Contains(message));
            return;
        }
        if (!properties.IsLeftButtonPressed)
        {
            return;
        }
        if (!PreservesMultiSelection(args.KeyModifiers) && !selectedItems.Contains(message))
        {
            selectedItems.Clear();
            selectedItems.Add(message);
        }
        MessageList.Focus();
        _mailDragStart = args;
        _mailDragOrigin = args.GetPosition(this);
    }

    private async void MessageRowDoubleTapped(object? sender, TappedEventArgs args)
    {
        if (IsButtonSource(args.Source) || sender is not Border { DataContext: MailMessage message })
        {
            return;
        }
        args.Handled = true;
        _mailDragStart = null;
        SelectMessage(message);
        await OpenMessagePreviewAsync(message);
    }

    private async void MessageDragPointerMoved(object? sender, PointerEventArgs args)
    {
        if (_mailDragStart is null || !args.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }
        var position = args.GetPosition(this);
        if (Math.Abs(position.X - _mailDragOrigin.X) < 6 && Math.Abs(position.Y - _mailDragOrigin.Y) < 6)
        {
            return;
        }

        var pressed = _mailDragStart;
        _mailDragStart = null;
        _draggedMessages = MessageList.SelectedItems?.OfType<MailMessage>().ToArray() ?? [];
        var data = new DataTransfer();
        data.Add(DataTransferItem.CreateText("bettermail-mail"));
        await DragDrop.DoDragDropAsync(pressed, data, DragDropEffects.Move);
        _draggedMessages = [];
    }

    private void FolderDragOver(object? sender, DragEventArgs args)
    {
        args.DragEffects = sender is Button { DataContext: MailFolderNode node } &&
            _draggedMessages.Count > 0 &&
            _viewModel?.CanMoveSelectionToFolder(node.Item) == true
                ? DragDropEffects.Move
                : DragDropEffects.None;
    }

    private async void FolderDrop(object? sender, DragEventArgs args)
    {
        if (sender is Button { DataContext: MailFolderNode node } &&
            _viewModel?.CanMoveSelectionToFolder(node.Item) == true)
        {
            args.DragEffects = DragDropEffects.Move;
            await _viewModel.MoveSelectionToFolderAsync(node.Item);
        }
        else
        {
            args.DragEffects = DragDropEffects.None;
        }
    }

    private void MessageListKeyDown(object? sender, KeyEventArgs args)
    {
        if (args.Key == Key.A && (args.KeyModifiers.HasFlag(KeyModifiers.Control) || args.KeyModifiers.HasFlag(KeyModifiers.Meta)))
        {
            MessageList.SelectAll();
            args.Handled = true;
        }
        else if (args.Key == Key.Enter)
        {
            ShowPhoneMessage();
        }
    }

    private void MainWindowKeyDown(object? sender, KeyEventArgs args)
    {
        if (args.Handled || _viewModel is null)
        {
            return;
        }

        if (args.Key == Key.Escape && _viewModel.IsGlobalSearchOpen)
        {
            Execute(_viewModel.CloseGlobalSearchCommand);
            args.Handled = true;
            return;
        }

        var hasMailBackStage = _layoutMode != ResponsiveLayoutMode.Wide &&
                               (_showFolders || (_layoutMode == ResponsiveLayoutMode.Phone && _showPhoneMessage));
        var focusedElement = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
        if (args.Key == Key.Y && args.KeyModifiers == KeyModifiers.Control && _viewModel.ShowMailSurface &&
            !_viewModel.IsGlobalSearchOpen && focusedElement is not TextBox && args.Source is not TextBox)
        {
            _showFolders = _layoutMode != ResponsiveLayoutMode.Wide;
            UpdateMailPanes();
            FolderSearch.Focus();
            FolderSearch.SelectAll();
            args.Handled = true;
            return;
        }
        if (FolderPane.IsKeyboardFocusWithin && args.Key is Key.Delete or Key.Back) return;
        var action = ShellActionFor(
            args.Key,
            _viewModel.IsMailModule,
            _viewModel.IsSettingsOpen,
            hasMailBackStage,
            args.Source is TextBox || focusedElement is TextBox);
        switch (action)
        {
            case ShellKeyAction.CloseSettings:
                Execute(_viewModel.CloseSettingsCommand);
                break;
            case ShellKeyAction.BackToMessageList:
                _showFolders = false;
                _showPhoneMessage = false;
                UpdateMailPanes();
                break;
            case ShellKeyAction.Archive:
                if (_viewModel.ArchiveCommand.CanExecute(null))
                {
                    _viewModel.ArchiveCommand.Execute(null);
                }
                else
                {
                    return;
                }
                break;
            case ShellKeyAction.Delete:
                if (_viewModel.DeleteCommand.CanExecute(null))
                {
                    _viewModel.DeleteCommand.Execute(null);
                }
                else
                {
                    return;
                }
                break;
            default:
                return;
        }
        args.Handled = true;
    }

    internal void FocusGlobalSearch()
    {
        if (_viewModel is not null) _viewModel.IsSearchEditing = true;
        Avalonia.Threading.Dispatcher.UIThread.Post(() => { MailSearch.Focus(); MailSearch.SelectAll(); });
    }

    private readonly Avalonia.Threading.DispatcherTimer _agendaClock = new() { Interval = TimeSpan.FromMinutes(1) };
    private async void DayAgendaClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs args)
    {
        if (_viewModel is null || sender is not Button button) return;
        _viewModel.UpdateAgendaClock();
        if (button.Flyout is Flyout { Content: Control content }) content.Width = Math.Min(360, Math.Max(240, Bounds.Width - 48));
        button.Flyout!.ShowAt(button);
        await _viewModel.RefreshDayAgendaAsync();
    }
    private void AgendaEventClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs args)
    {
        if (sender is Button { DataContext: DayAgendaItem item })
        {
            AgendaButton.Flyout?.Hide();
            _viewModel?.OpenAgendaEvent(item);
        }
    }

    private void GlobalSearchFocused(object? sender, Avalonia.Interactivity.RoutedEventArgs args)
    {
        _viewModel?.OpenSearchInput();
    }

    private void GlobalSearchLostFocus(object? sender, Avalonia.Interactivity.RoutedEventArgs args)
    {
        if (_viewModel is not null) _viewModel.IsSearchEditing = false;
    }
    private void SearchBadgesFocused(object? sender, Avalonia.Interactivity.RoutedEventArgs args)
    {
        if (_viewModel is not null) _viewModel.IsSearchEditing = true;
        Avalonia.Threading.Dispatcher.UIThread.Post(() => MailSearch.Focus());
    }

    private void GlobalSearchKeyDown(object? sender, KeyEventArgs args)
    {
        if (args.Key == Key.Enter && _viewModel is { HasSearchText: false })
        {
            _viewModel.OpenSearchInput();
            args.Handled = true;
            return;
        }
        if (args.Key == Key.Enter && _viewModel?.SubmitGlobalSearchCommand.CanExecute(null) == true)
        {
            _viewModel.SubmitGlobalSearchCommand.Execute(null);
            args.Handled = true;
        }
    }

    private async void CopyContactTextClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs args)
    {
        if (sender is Button { CommandParameter: string text } button &&
            TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard &&
            !string.IsNullOrWhiteSpace(text))
        {
            await clipboard.SetValueAsync(DataFormat.Text, text);
            var content = button.Content;
            button.Content = "✓";
            await Task.Delay(1200);
            button.Content = content;
        }
    }

    private void PeopleTableClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_viewModel is not null) _viewModel.PeopleCardView = false;
    }

    private void ComposeContactClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs args)
    {
        if (sender is Button { DataContext: PersonEntry person })
        {
            _viewModel?.ComposeTo(person);
        }
    }

    private void ViewContactMailClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs args)
    {
        if (sender is Button { DataContext: PersonEntry person })
        {
            _viewModel?.ViewMailFor(person);
        }
    }

    private async void SaveAllAttachments(MailMessage message, IReadOnlyList<MailAttachment> attachments)
    {
        if (_viewModel is null)
        {
            return;
        }
        try
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = "Save all attachments",
                AllowMultiple = false
            });
            var folder = folders.FirstOrDefault();
            if (folder is null)
            {
                return;
            }

            var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var attachment in attachments)
            {
                var name = UniqueAttachmentName(attachment.Name, usedNames);
                var file = await folder.CreateFileAsync(name);
                if (file is null)
                {
                    continue;
                }
                await using var stream = await file.OpenWriteAsync();
                stream.SetLength(0);
                await _viewModel.DownloadAttachmentAsync(message, attachment, stream);
            }
        }
        catch (Exception exception)
        {
            _viewModel.ReportError($"Attachments could not be saved: {exception.Message}");
        }
    }

    internal static string UniqueAttachmentName(string name, HashSet<string> usedNames)
    {
        var clean = string.Concat((string.IsNullOrWhiteSpace(name) ? "attachment" : name)
            .Select(character => character < ' ' || "<>:\"/\\|?*".Contains(character) ? '_' : character));
        var stem = Path.GetFileNameWithoutExtension(clean);
        var extension = Path.GetExtension(clean);
        var candidate = clean;
        for (var index = 2; !usedNames.Add(candidate); index++)
        {
            candidate = $"{stem} ({index}){extension}";
        }
        return candidate;
    }

    private async void CopyErrorClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs args)
    {
        if (_viewModel?.Error is { Length: > 0 } error && TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
        {
            await clipboard.SetValueAsync(DataFormat.Text, error);
        }
    }

    private void CloseErrorClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs args) =>
        _viewModel?.DismissError();

    private async Task OpenMessagePreviewAsync(MailMessage message)
    {
        if (_viewModel is null)
        {
            return;
        }

        var viewModel = _viewModel;
        var session = new PreviewWindowSession(message.MailboxId, message.ProviderId);
        // Show the clicked message immediately; hydrate the rest without delaying the window.
        ShowPreviewWindow(session, new CachedMailPreview(message, [message], []));
        if (!_previewWindows.TryGetValue(session, out var opened)) return;
        try
        {
            var preview = await viewModel.GetCachedPreviewAsync(session);
            if (preview is not null && _previewWindows.TryGetValue(session, out var current) && ReferenceEquals(current, opened) &&
                opened.Content is ConversationThreadView { DataContext: ConversationThreadViewModel thread })
            {
                var selected = thread.SelectedMessage?.Message;
                thread.Reconcile(preview.Messages, selected ?? preview.Selected);
                thread.ReconcileDrafts(preview.Drafts);
            }
        }
        catch (Exception) { /* Keep the immediately displayed message available if cache hydration fails. */ }
    }

    internal async Task OpenNotificationAsync(
        string mailboxId,
        string folderProviderId,
        string messageProviderId)
    {
        if (_viewModel is null)
        {
            return;
        }
        var preview = await _viewModel.OpenNotificationAsync(mailboxId, folderProviderId, messageProviderId);
        if (preview is not null)
        {
            ShowPreviewWindow(new(mailboxId, messageProviderId), preview);
        }
    }
    public async Task RestorePreviewWindowsAsync(CancellationToken cancellationToken = default)
    {
        if (_viewModel is null || _windowSessions is null)
        {
            return;
        }

        var saved = _windowSessions.Load();
        foreach (var session in saved.Previews)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var preview = await _viewModel.GetCachedPreviewAsync(session, cancellationToken);
            if (preview is not null)
            {
                ShowPreviewWindow(session, preview);
            }
        }

        foreach (var session in saved.Composes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var draft = _viewModel.Drafts.FirstOrDefault(candidate => candidate.Id == session.DraftId);
            OpenCompose(draft is null
                ? new ComposeRequest(DraftId: session.DraftId)
                : new ComposeRequest(
                    draft.To, draft.Subject, draft.Body, draft.Cc, draft.Bcc,
                    draft.Id, draft.AccountId, draft.MailboxId, draft.Attachments,
                    draft.IsHtml, ConversationIdentity: draft.ConversationIdentity));
        }

        foreach (var session in saved.Events)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (await _viewModel.GetCachedCalendarEventSourceAsync(session, cancellationToken) is { } source)
            {
                ShowCalendarEventWindow(source);
            }
        }

        SaveWindowSessions();
    }

    private void ShowPreviewWindow(PreviewWindowSession session, CachedMailPreview preview)
    {
        var viewModel = _viewModel;
        if (viewModel is null)
        {
            return;
        }
        if (_previewWindows.TryGetValue(session, out var existing))
        {
            existing.Activate();
            return;
        }

        Window window = null!;
        var previewViewModel = new ConversationThreadViewModel(
            loadMessage: message => viewModel.GetCachedMessageAsync(message),
            openDraft: viewModel.OpenLocalDraftAsync,
            action: request => viewModel.HandlePreviewActionAsync(request with
            {
                Accepted = () => { if (request.Action == ConversationAction.CreateEvent) Activate(); if (viewModel.ShouldClosePreview(request.Action)) window?.Close(); }
            }),
            moveFolders: viewModel.MoveFoldersFor,
            showActions: true,
            loadAttachments: message => viewModel.GetAttachmentsAsync(message),
            openAttachment: async (message, attachment) =>
            {
                var hydrated = await viewModel.LoadAttachmentContentAsync(message, attachment);
                if (hydrated is not null && window is not null)
                {
                    IndependentWindow.Show(new FilePreviewWindow(
                        hydrated.Name,
                        hydrated.ContentType,
                        hydrated.Size,
                        hydrated.ContentBytes,
                        viewModel.FilesProvider, viewModel.Accounts.ToArray()));
                }
            });
        previewViewModel.DefaultReplyAll = viewModel.DefaultReplyAll;
        void ReplyPreferenceChanged(object? _, PropertyChangedEventArgs change)
        {
            if (change.PropertyName == nameof(MainWindowViewModel.DefaultReplyAll)) previewViewModel.DefaultReplyAll = viewModel.DefaultReplyAll;
        }
        viewModel.PropertyChanged += ReplyPreferenceChanged;
        previewViewModel.Reconcile(preview.Messages, preview.Selected);
        previewViewModel.ReconcileDrafts(preview.Drafts);
        window = new Window
        {
            Title = preview.Selected.Subject,
            Icon = Icon,
            Width = 920,
            Height = 720,
            MinWidth = 420,
            MinHeight = 360,
            Content = new ConversationThreadView { DataContext = previewViewModel, FeedbackOwner = viewModel }
        };
        ((ConversationThreadView)window.Content!).Bind(ConversationThreadView.ShowSenderImagesProperty,
            new Avalonia.Data.Binding(nameof(MainWindowViewModel.MailSenderImagesEnabled)) { Source = viewModel });
        _previewWindows[session] = window;
        window.Closing += (_, _) =>
        {
            if (!_isClosing)
            {
                _previewWindows.Remove(session);
                SaveWindowSessions();
            }
        };
        window.Closed += (_, _) => { viewModel.PropertyChanged -= ReplyPreferenceChanged; _previewWindows.Remove(session); };
        IndependentWindow.Show(window);
        SaveWindowSessions();
    }

    private void MessageReplyClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs args) =>
        Execute(_viewModel?.ReplyCommand);
    private void MessageReplyAllClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs args) =>
        Execute(_viewModel?.ReplyAllCommand);
    private async void MessageCreateEventClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs args)
    {
        if (_viewModel?.SelectedMessage is { } message) await _viewModel.CreateEventFromEmailAsync(message);
    }
    private void MessageForwardClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs args) =>
        Execute(_viewModel?.ForwardCommand);
    private void MessageArchiveClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs args) =>
        Execute(_viewModel?.ArchiveCommand);
    private void MessageDeleteClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs args) =>
        Execute(_viewModel?.DeleteCommand);
    private void MessageJunkClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs args) =>
        Execute(_viewModel?.JunkCommand);
    private void MessageNotJunkClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs args) =>
        Execute(_viewModel?.NotJunkCommand);
    private void MessageFlagClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs args) =>
        Execute(_viewModel?.ToggleFlagCommand);
    private void MessagePinClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs args) =>
        Execute(_viewModel?.TogglePinCommand);
    private void MessageReadClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs args) =>
        Execute(_viewModel?.ToggleReadCommand);
    private void MessageHeadersClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs args) =>
        Execute(_viewModel?.ViewHeadersCommand);

    private async void DraftDeleteClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs args)
    {
        args.Handled = true;
        if (_viewModel is not null && sender is Button { DataContext: LocalDraft draft })
            await _viewModel.DeleteDraftQuickAsync(draft);
    }

    private void SearchOptionsClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs args)
    {
        if (_viewModel is null) return;
        _viewModel.IsGlobalSearchOpen = false;
        var viewModel = _viewModel;
        IndependentWindow.Show(new SearchOptionsWindow(viewModel.SearchText, query =>
        {
            viewModel.SearchText = query;
            viewModel.SearchCommand.Execute(null);
        }, viewModel));
    }

    private async void MoveMessagesClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs args)
    {
        if (_viewModel is null) return;
        if (sender is Button { CommandParameter: MailMessage message }) SelectMessage(message, preserveExisting: true);
        var messages = _viewModel.MoveSelectionSnapshot();
        if (messages.Count == 0) return;
        var dialog = new MailMoveWindow(_viewModel.Folders, messages.Count,
            folder => MainWindowViewModel.CanMoveMessagesToFolder(messages, folder));
        var destination = await dialog.ChooseAsync(this);
        if (destination is not null) await _viewModel.MoveSnapshotToFolderAsync(messages, destination);
    }

    private async void QuickActionClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs args)
    {
        if (_viewModel is null || sender is not Button button ||
            button.DataContext is not MailQuickActionOption action ||
            button.CommandParameter is not MailMessage message)
        {
            return;
        }
        var command = action.Id switch
        {
            "read" => _viewModel.ToggleReadCommand,
            "flag" => _viewModel.ToggleFlagCommand,
            "archive" => _viewModel.ArchiveCommand,
            "delete" => _viewModel.DeleteCommand,
            "junk" => _viewModel.IsMessageInJunk(message)
                ? _viewModel.NotJunkCommand
                : _viewModel.JunkCommand,
            _ => null
        };
        SelectMessage(message);
        if (command is AsyncCommand asyncCommand)
        {
            await asyncCommand.ExecuteAsync();
        }
    }

    private void QuickActionPressed(object? sender, PointerPressedEventArgs args)
    {
        if (sender is Button { CommandParameter: MailMessage message })
        {
            SelectMessage(message, preserveExisting: true);
        }
    }

    private void SelectMessage(MailMessage message, bool preserveExisting = false)
    {
        if (_viewModel is null)
        {
            return;
        }
        var selectedItems = MessageList.SelectedItems;
        if (selectedItems is null)
        {
            return;
        }
        if (!selectedItems.Contains(message) || (!preserveExisting && selectedItems.Count != 1))
        {
            selectedItems.Clear();
            selectedItems.Add(message);
        }
        _viewModel.SetSelectedMessages(selectedItems.OfType<MailMessage>(), message);
    }

    internal static bool PreservesMultiSelection(KeyModifiers modifiers) =>
        modifiers.HasFlag(KeyModifiers.Control) || modifiers.HasFlag(KeyModifiers.Meta) || modifiers.HasFlag(KeyModifiers.Shift);

    private static bool IsButtonSource(object? source) =>
        source is Visual visual &&
        (visual is Button || visual.GetVisualAncestors().Any(static ancestor => ancestor is Button));

    private static MailMessage? MessageFrom(object? source)
    {
        if (source is not Control control)
        {
            return null;
        }
        return control.DataContext as MailMessage ??
            control.GetVisualAncestors().OfType<Control>()
                .Select(static ancestor => ancestor.DataContext)
                .OfType<MailMessage>()
                .FirstOrDefault();
    }

    private static void Execute(ICommand? command)
    {
        if (command?.CanExecute(null) == true)
        {
            command.Execute(null);
        }
    }

    private void ShowPhoneMessage()
    {
        if (_layoutMode != ResponsiveLayoutMode.Phone || _viewModel?.SelectedMessage is null)
        {
            return;
        }

        _showPhoneMessage = true;
        UpdateMailPanes();
    }

    private void PhoneBackClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs args)
    {
        _showPhoneMessage = false;
        UpdateMailPanes();
    }

    private void BindViewModel(MainWindowViewModel? viewModel)
    {
        if (_viewModel is not null)
        {
            _viewModel.ComposeRequested -= OpenCompose;
            _viewModel.SharedMailboxRequested -= OpenSharedMailbox;
            _viewModel.SearchFocusRequested -= FocusMailSearch;
            _viewModel.SaveRawMailRequested = null;
            _viewModel.HeadersRequested -= OpenHeaders;
            _viewModel.AttachmentPreviewRequested -= PreviewAttachment;
            _viewModel.SaveAttachmentsRequested -= SaveAllAttachments;
            _viewModel.CalendarEventDetailsRequested -= ShowCalendarEventWindow;
            _viewModel.PropertyChanged -= ViewModelPropertyChanged;
            _viewModel.Messages.CollectionChanged -= MessagesCollectionChanged;
            _viewModel.MessageListReconciled -= RestoreMessageListSelection;
            _viewModel.MessageListReconciling -= CaptureMessageListScroll;
            AttachCalendarWorkspace(null);
        }

        _messageListScroll = null;
        _viewModel = viewModel;
        if (_viewModel is not null)
        {
            _windowSessions = new WindowSessionStore(_viewModel.DataDirectory);
            _viewModel.ComposeRequested += OpenCompose;
            _viewModel.SharedMailboxRequested += OpenSharedMailbox;
            _viewModel.SearchFocusRequested += FocusMailSearch;
            _viewModel.SaveRawMailRequested = SaveRawMailAsync;
            _viewModel.HeadersRequested += OpenHeaders;
            _viewModel.AttachmentPreviewRequested += PreviewAttachment;
            _viewModel.SaveAttachmentsRequested += SaveAllAttachments;
            _viewModel.CalendarEventDetailsRequested += ShowCalendarEventWindow;
            _viewModel.PropertyChanged += ViewModelPropertyChanged;
            _viewModel.Messages.CollectionChanged += MessagesCollectionChanged;
            _viewModel.MessageListReconciled += RestoreMessageListSelection;
            _viewModel.MessageListReconciling += CaptureMessageListScroll;
            AttachCalendarWorkspace(_viewModel.CalendarWorkspace);
            MessageList.SelectedItem = _viewModel.SelectedMessage;
        }
        UpdateMailPanes();
        UpdateLoadOlderVisibility();
    }

    private void ViewModelPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(MainWindowViewModel.SelectedMessage) && !_updatingMessageSelection && _viewModel?.IsReconcilingMessages != true)
        {
            var primary = _viewModel?.SelectedMessage;
            if (primary is null) MessageList.SelectedItems?.Clear();
            else if (MessageList.SelectedItems?.OfType<MailMessage>().Any(message =>
                message.MailboxId == primary.MailboxId && message.ProviderId == primary.ProviderId) != true &&
                _viewModel?.Messages.FirstOrDefault(message =>
                    message.MailboxId == primary.MailboxId && message.ProviderId == primary.ProviderId) is { } row)
            {
                MessageList.SelectedItem = row;
                _messageListInputVersion++;
                if (MessageList.IsEffectivelyVisible) MessageList.ScrollIntoView(row);
            }
        }
        if (args.PropertyName is nameof(MainWindowViewModel.ShowMailSurface)
            or nameof(MainWindowViewModel.IsSettingsOpen)
            or nameof(MainWindowViewModel.ActiveModule))
        {
            UpdateMailPanes();
        }
        if (args.PropertyName == nameof(MainWindowViewModel.Folders) && !FolderBrowser.IsVisible)
        {
            RefreshFolderMatches(FolderMatches.SelectedItem as FolderMatch);
        }
        if (args.PropertyName == nameof(MainWindowViewModel.HasMoreMessages))
        {
            UpdateLoadOlderVisibility();
        }
        if (args.PropertyName == nameof(MainWindowViewModel.CalendarWorkspace))
        {
            AttachCalendarWorkspace(_viewModel?.CalendarWorkspace);
        }
    }

    private void FocusMailSearch() => FocusGlobalSearch();

    private void OpenCompose(ComposeRequest request)
    {
        if (_viewModel is null)
        {
            return;
        }

        var window = new ComposeWindow(
            _viewModel.Accounts,
            _viewModel.Mailboxes,
            request,
            _viewModel.QueueSendAsync,
            _viewModel.SaveLocalDraftAsync,
            _viewModel.DeleteLocalDraftAsync,
            _viewModel.SignatureForSender,
            _viewModel.FilesProvider,
            _viewModel.SearchRecipientSuggestionsAsync);
        if (window.DataContext is not ComposeWindowViewModel composeViewModel)
        {
            return;
        }
        var session = new ComposeWindowSession(composeViewModel.DraftId);
        if (_composeWindows.TryGetValue(session, out var existing))
        {
            existing.Activate();
            return;
        }
        _composeWindows[session] = window;
        var recipientOwner = _viewModel;
        void RefreshRecipients()
        {
            if (window.FocusManager?.GetFocusedElement() is TextBox { DataContext: ComposeRecipientField field } &&
                !string.IsNullOrWhiteSpace(field.Query)) field.RefreshSearch();
        }
        recipientOwner.RecipientDirectoryChanged += RefreshRecipients;
        window.Closed += (_, _) =>
        {
            recipientOwner.RecipientDirectoryChanged -= RefreshRecipients;
            _composeWindows.Remove(session);
            if (!_isClosing)
            {
                SaveWindowSessions();
            }
        };
        SaveWindowSessions();
        _ = composeViewModel.FlushDraftAsync();
        IndependentWindow.Show(window);
    }

    private void SaveWindowSessions() => _windowSessions?.Save(new WindowSessionState(
        _previewWindows.Keys.ToArray(),
        _calendarEventWindows.Keys.ToArray(),
        _composeWindows.Keys.ToArray()));

    private void AttachCalendarWorkspace(CalendarWorkspaceViewModel? workspace)
    {
        if (ReferenceEquals(_subscribedCalendarWorkspace, workspace))
        {
            return;
        }
        if (_subscribedCalendarWorkspace is not null)
        {
            _subscribedCalendarWorkspace.EventDetailsRequested -= ShowCalendarEventWindow;
        }
        _subscribedCalendarWorkspace = workspace;
        if (workspace is not null)
        {
            workspace.EventDetailsRequested += ShowCalendarEventWindow;
        }
    }

    private void ShowCalendarEventWindow(CalendarEventSource source)
    {
        var window = new CalendarEventWindow(source, Icon);
        var session = window.Session;
        if (_calendarEventWindows.TryGetValue(session, out var existing))
        {
            existing.Activate();
            return;
        }
        _calendarEventWindows[session] = window;
        window.Closed += (_, _) =>
        {
            _calendarEventWindows.Remove(session);
            if (!_isClosing)
            {
                SaveWindowSessions();
            }
        };
        IndependentWindow.Show(window);
        SaveWindowSessions();
    }

    private void OpenSharedMailbox(MailAccount account)
    {
        if (_viewModel is null)
        {
            return;
        }

        var window = new SharedMailboxWindow(account, _viewModel.AddSharedMailboxAsync);
        IndependentWindow.Show(window);
    }

    private async Task<bool> SaveRawMailAsync(byte[] bytes)
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save original message", SuggestedFileName = "message.eml", DefaultExtension = "eml",
            FileTypeChoices = [new FilePickerFileType("Email message") { Patterns = ["*.eml"] }]
        });
        if (file is null) return false;
        await using var stream = await file.OpenWriteAsync();
        stream.SetLength(0);
        await stream.WriteAsync(bytes);
        return true;
    }

    private void OpenHeaders(MailHeadersDocument document) =>
        IndependentWindow.Show(new MailHeadersWindow(document));

    private void PreviewAttachment(MailAttachment attachment)
    {
        IndependentWindow.Show(new FilePreviewWindow(
            attachment.Name,
            attachment.ContentType,
            attachment.Size,
            attachment.ContentBytes,
            _viewModel?.FilesProvider, _viewModel?.Accounts.ToArray()));
    }

    private async void OpenEmlFileClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Open email file",
                AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType("Email message") { Patterns = ["*.eml"] }]
            });
            if (files.FirstOrDefault() is not { } file) return;
            await using var stream = await file.OpenReadAsync();
            await ShowEmlFileAsync(file.Name, stream);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or InvalidDataException)
        {
            _viewModel?.ReportError($"Could not open email file: {exception.Message}");
        }
    }

    internal async Task OpenEmlFileAsync(string path)
    {
        try
        {
            await using var stream = File.OpenRead(path);
            await ShowEmlFileAsync(Path.GetFileName(path), stream);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or InvalidDataException)
        {
            _viewModel?.ReportError($"Could not open email file: {exception.Message}");
        }
    }

    private async Task ShowEmlFileAsync(string name, Stream source)
    {
        if (!string.Equals(Path.GetExtension(name), ".eml", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Choose a .eml file.");
        using var content = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while ((read = await source.ReadAsync(buffer)) != 0)
        {
            if (content.Length + read > FilePreviewWindow.MaximumEmailPreviewBytes)
                throw new InvalidDataException("Email previews are limited to 50 MB.");
            content.Write(buffer, 0, read);
        }
        IndependentWindow.Show(new FilePreviewWindow(name, "message/rfc822", content.Length, content.ToArray(),
            _viewModel?.FilesProvider, _viewModel?.Accounts.ToArray()));
    }

}

internal enum ResponsiveLayoutMode
{
    Phone,
    Compact,
    Wide
}

internal enum ShellKeyAction
{
    None,
    CloseSettings,
    BackToMessageList,
    Archive,
    Delete
}
