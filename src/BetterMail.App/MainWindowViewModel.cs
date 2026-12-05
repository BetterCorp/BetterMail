using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Net;
using System.Windows.Input;
using BetterMail.Core;
using BetterMail.Google;
using BetterMail.Microsoft365;

namespace BetterMail.App;

public sealed partial class MainWindowViewModel : ViewModelBase
{
    private const long InlineAttachmentLimitBytes = 10L * 1024 * 1024;
    private static readonly string[] SyncFrames = ["◴", "◷", "◶", "◵"];
    private static readonly IReadOnlyDictionary<string, string> Accents = new Dictionary<string, string>
    {
        ["Violet"] = "#615FFF",
        ["Blue"] = "#157EFB",
        ["Teal"] = "#008C7A",
        ["Rose"] = "#C84B71",
        ["Orange"] = "#D66A1F"
    };
    private static readonly MailQuickActionOption[] AvailableMailQuickActions =
    [
        new("none", "None", "\u2014"),
        new("read", "Read / unread", "✉"),
        new("flag", "Flag / clear flag", "⚑"),
        new("archive", "Archive", "▣"),
        new("delete", "Delete", "×"),
        new("move", "Move to folder", "↪", IsMove: true),
        new("junk", "Junk / not junk", "!"),
        new("more", "More actions", "\u22EF", IsMore: true)
    ];
    private static readonly string[] DefaultMailQuickActionIds = ["read", "flag", "archive", "delete"];
    private static readonly string[] GlobalSearchCategoryOrder =
        ["Mail", "People", "Calendar", "To Do", "Drive", "Notes"];
    private const ProviderCapabilities WorkspaceCapabilities =
        ProviderCapabilities.Calendar | ProviderCapabilities.Contacts | ProviderCapabilities.Tasks |
        ProviderCapabilities.Files | ProviderCapabilities.Notes;

    private readonly EncryptedMailStore? _store;
    private readonly string _dataDirectory;
    private readonly Action<string> _applyTheme;
    private readonly Action<string> _applyAccent;
    private readonly MailContentRenderer _renderer = new();
    private readonly TimeSpan _markReadDelay;
    private readonly Func<TimeSpan, CancellationToken, Task> _waitForMarkRead;
    private readonly NewMailNotificationCoordinator _newMailNotifications;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _draftSyncLocks = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _providerInitializationLocks = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IAccountProvider> _accountProviders = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IMailProvider> _mailProviders = new(StringComparer.Ordinal);
    private Microsoft365AuthService? _microsoftAuthentication;
    private GoogleAuthService? _googleAuthentication;
    private IMailProvider? _provider;
    private IWorkspaceProvider? _workspaceProvider;
    private CalendarWorkspaceViewModel? _calendarWorkspace;
    private NotesWorkspaceViewModel? _notesWorkspace;
    private DriveWorkspaceViewModel? _driveWorkspace;
    private TasksWorkspaceViewModel? _tasksWorkspace;
    private CancellationTokenSource? _driveAttachmentCancellation;
    private MailMessage? _selectedMessage;
    private MailFolderItem? _selectedFolder;
    private MailAccount? _pendingRemovalAccount;
    private string _searchText = "";
    private string _status = "Loading mailbox…";
    private string? _error;
    private bool _isBusy;
    private bool _isCompact;
    private bool _desktopNotificationsEnabled = true;
    private bool _defaultMailPromptShown;
    private string _mailSyncRange = "All mail";
    private bool _isLoadingAttachments;
    private bool _isSyncing;
    private bool _animateSyncIcon;
    private int _syncRunning;
    private int _syncPending;
    private int _workspaceSyncRunning;
    private int _storageMaintenanceRunning;
    private DateTimeOffset _lastWorkspaceSyncAt = DateTimeOffset.MinValue;
    private bool _isMailActionRunning;
    private string _mailActionStatus = "";
    private bool _allowRemoteContent;
    private bool _contactImagesEnabled;
    public bool ContactImagesEnabled
    {
        get => _contactImagesEnabled;
        set
        {
            if (SetProperty(ref _contactImagesEnabled, value) && !ContactImagesEnabled && !MailSenderImagesEnabled)
                StopContactPhotoSync();
        }
    }
    private bool _mailSenderImagesEnabled;
    public bool MailSenderImagesEnabled
    {
        get => _mailSenderImagesEnabled;
        set
        {
            if (SetProperty(ref _mailSenderImagesEnabled, value) && !ContactImagesEnabled && !MailSenderImagesEnabled)
                StopContactPhotoSync();
        }
    }
    private bool _autoSyncStarted;
    private int _syncFrame;
    private int _selectionVersion;
    private CancellationTokenSource? _selectionWorkCancellation;
    private CancellationTokenSource? _globalSearchCancellation;
    private bool _isGlobalSearchDebouncing;
    private CancellationTokenSource? _signInCancellation;
    // ponytail: one small shared result set; use UI-thread dispatch if search mutation grows.
    private readonly object _globalSearchResultsGate = new();
    private string? _dismissedSearchText;
    private readonly List<MailMessage> _latestMailSearchResults = [];
    private readonly HashSet<string> _subjectRepairAttempts = new(StringComparer.Ordinal);
    private bool _initializationComplete;
    private bool _isSettingsOpen;
    private bool _isConfirmingAccountRemoval;
    private bool _isWorkspaceLoading;
    private bool _isDraftsView;
    private DraftListFilter _draftListFilter;
    private string? _draftMailboxId;
    private MailMessageFilter _unifiedFilter;
    private int _pinnedMessageCount;
    private int _flaggedMessageCount;
    private int _unifiedMessageCount;
    private bool _isGlobalSearchOpen;
    private bool _isGlobalSearchRunning;
    private bool _isSearchResultsView;
    private SearchAccountFilter? _selectedSearchAccountFilter;
    private SearchFolderFilter? _selectedSearchFolderFilter;
    private string _selectedSearchScope = "Everything";
    private bool _includeArchivedMailInSearch;
    private string _activeModule = "Mail";
    private string _moduleSearchText = "";
    private string _selectedThemeMode = "System";
    private string _selectedAccentName = "Blue";
    private string? _defaultSenderMailboxId;
    private readonly Dictionary<string, MailboxSignaturePreferences> _mailboxSignatures = new(StringComparer.Ordinal);
    private string? _legacyFallbackSignatureId;
    private SignatureItem? _selectedSignature;
    private SignatureTemplate? _selectedSignatureTemplate =
        SignatureCatalog.Templates.FirstOrDefault(static template => template.Id == "minimal");
    private string _signatureEditorName = "";
    private string _signatureEditorHtml = "";
    private string? _signatureEditorError;
    private bool _isSignatureTemplatePickerOpen;
    private SignatureItem? _pendingSignatureDelete;
    private bool _isCreatingSignature;
    private SettingsTabItem? _selectedSettingsTab;
    private int _senderPreferencesVersion;
    private int _mailQuickActionsVersion;
    private bool _configuringMailQuickActions;
    private PersonEntry? _editingContact;
    private PersonEntry? _pendingDeleteContact;
    private ContactOwnerOption? _selectedContactOwner;
    private bool _isContactEditorOpen;
    private string _contactName = "";
    private string _contactEmails = "";
    private string _peopleErrorText = "";
    private bool _isContactActionRunning;
    private bool _isLoadingMailStatistics;
    private int _errorVersion;
    private MailPageCursor? _messagePageCursor;
    private MailPageCursor? _messagePageBoundary;
    private readonly SemaphoreSlim _messagePagingGate = new(1, 1);
    private IReadOnlyList<MailFolderKey> _messagePageFolders = [];
    private bool _isLoadingMoreMessages;
    private RecipientDirectoryCache? _recipientDirectory;
    private string[] _recipientDirectoryScope = [];
    internal event Action? RecipientDirectoryChanged;
    private RecipientDirectoryCache RecipientDirectory
    {
        get
        {
            if (_recipientDirectory is not null) return _recipientDirectory;
            var directory = new RecipientDirectoryCache(LoadRecipientContactsAsync, LoadRecipientHistoryAsync);
            directory.Changed += () =>
            {
                if (ReferenceEquals(directory, _recipientDirectory)) RecipientDirectoryChanged?.Invoke();
            };
            return _recipientDirectory = directory;
        }
    }
    private CalendarEventSource? _nextCalendarEvent;

    internal string DataDirectory => _dataDirectory;
    internal string MailListContextKey => IsSearchResultsView
        ? $"search:{SearchText}"
        : IsDraftsView
            ? _draftMailboxId is null ? "drafts" : $"drafts:{_draftMailboxId}"
            : _selectedFolder is null
                ? "unified"
                : $"{_selectedFolder.MailboxId}:{_selectedFolder.ProviderId}";

    public MainWindowViewModel(
        EncryptedMailStore? store,
        string dataDirectory,
        Action<string> applyTheme,
        Action<string> applyAccent,
        string? startupError,
        IMailProvider? provider = null,
        TimeSpan? markReadDelay = null,
        IWorkspaceProvider? workspaceProvider = null,
        IDesktopNotificationService? desktopNotificationService = null,
        Func<TimeSpan, CancellationToken, Task>? waitForMarkRead = null)
    {
        _store = store;
        _dataDirectory = dataDirectory;
        _applyTheme = applyTheme;
        _applyAccent = applyAccent;
        _error = startupError;
        _provider = provider;
        _workspaceProvider = workspaceProvider;
        _markReadDelay = markReadDelay ?? TimeSpan.FromSeconds(2);
        _waitForMarkRead = waitForMarkRead ?? Task.Delay;
        _newMailNotifications = new NewMailNotificationCoordinator(
            desktopNotificationService ?? NoOpDesktopNotificationService.Instance);

        ConnectCommand = new AsyncCommand(ConnectAsync, () => _store is not null);
        ConnectGoogleCommand = new AsyncCommand(ConnectGoogleAsync, () => _store is not null);
        CancelSignInCommand = new AsyncCommand(CancelSignInAsync, () => CanCancelSignIn);
        AddSharedMailboxForAccountCommand = new AsyncCommand<MailAccount>(RequestSharedMailboxAsync);
        ReauthenticateAccountCommand = new AsyncCommand<MailAccount>(ReauthenticateAccountAsync);
        SyncCommand = new AsyncCommand(SyncAsync, () => Accounts.Count > 0 && _provider is not null && !IsSyncing);
        ToggleReadCommand = new AsyncCommand(ToggleReadAsync, CanRunSelectedMailAction, allowConcurrent: true);
        ArchiveCommand = new AsyncCommand(() => MoveSelectedMessageAsync("archive", "Archiving...", "Archived"), CanRunSelectedMailAction, allowConcurrent: true);
        DeleteCommand = new AsyncCommand(() => MoveSelectedMessageAsync("deleteditems", "Moving to Deleted Items...", "Moved to Deleted Items"), CanRunSelectedMailAction, allowConcurrent: true);
        JunkCommand = new AsyncCommand(() => MoveSelectedMessageAsync("junkemail", "Moving to Junk Email...", "Moved to Junk Email"), CanRunSelectedMailAction, allowConcurrent: true);
        NotJunkCommand = new AsyncCommand(() => MoveSelectedMessageAsync("inbox", "Moving to Inbox...", "Marked as not junk"), CanRunSelectedMailAction, allowConcurrent: true);
        ToggleFlagCommand = new AsyncCommand(ToggleFlagAsync, CanRunSelectedMailAction, allowConcurrent: true);
        TogglePinCommand = new AsyncCommand(TogglePinAsync, CanRunSelectedMailAction, allowConcurrent: true);
        MoveToFolderCommand = new AsyncCommand<MailFolderItem>(MoveSelectionToFolderAsync, CanMoveSelectionToFolder, allowConcurrent: true);
        ShowUnifiedInboxCommand = new AsyncCommand(ShowUnifiedInboxAsync, allowConcurrent: true);
        ShowPinnedCommand = new AsyncCommand(() => ShowUnifiedFilterAsync(MailMessageFilter.Pinned), allowConcurrent: true);
        ShowFlaggedCommand = new AsyncCommand(() => ShowUnifiedFilterAsync(MailMessageFilter.Flagged), allowConcurrent: true);
        ShowDraftsCommand = new AsyncCommand(ShowDraftsAsync);
        RecoverBusyActionCommand = new AsyncCommand<MailAction>(RecoverBusyActionAsync, static action => action.CanRecover);
        RetryBusyActionCommand = new AsyncCommand<MailAction>(RetryBusyActionAsync, static action => action.CanRetry);
        CheckBusyActionCommand = new AsyncCommand<MailAction>(CheckBusyActionAsync, static action => !action.Running);
        CancelBusyActionCommand = new AsyncCommand<MailAction>(CancelBusyActionAsync, static action => action.CanCancel);
        ReturnUnconfirmedSendCommand = new AsyncCommand<MailAction>(ReturnUnconfirmedSendAsync, static action => action.NeedsSendReview);
        ConfirmSentCommand = new AsyncCommand<MailAction>(ConfirmSentAsync, static action => action.NeedsSendReview);
        ShowOutboxCommand = new AsyncCommand(() => ShowDraftListAsync(DraftListFilter.Outbox));
        ShowSyncIssuesCommand = new AsyncCommand(() => ShowDraftListAsync(DraftListFilter.SyncIssues));
        ShowDraftConflictsCommand = new AsyncCommand(() => ShowDraftListAsync(DraftListFilter.Conflicts));
        ShowCalendarCommand = new AsyncCommand(() => ShowWorkspaceModuleAsync("Calendar"), CanOpenWorkspaceModule, allowConcurrent: true);
        MoveMailboxUpCommand = new AsyncCommand<MailboxLayoutItem>(item => MoveMailboxAsync(item, -1), item => OrderedMailboxes.FirstOrDefault()?.Id != item.Mailbox.Id);
        MoveMailboxDownCommand = new AsyncCommand<MailboxLayoutItem>(item => MoveMailboxAsync(item, 1), item => OrderedMailboxes.LastOrDefault()?.Id != item.Mailbox.Id);
        MoveAccountUpCommand = new AsyncCommand<MailAccount>(account => MoveAccountAsync(account, -1), account => OrderedAccounts.FirstOrDefault() != account);
        MoveAccountDownCommand = new AsyncCommand<MailAccount>(account => MoveAccountAsync(account, 1), account => OrderedAccounts.LastOrDefault() != account);
        ShowContactsCommand = new AsyncCommand(() => ShowWorkspaceModuleAsync("People"), CanOpenWorkspaceModule, allowConcurrent: true);
        ShowTasksCommand = new AsyncCommand(() => ShowWorkspaceModuleAsync("To Do"), CanOpenWorkspaceModule, allowConcurrent: true);
        ShowFilesCommand = new AsyncCommand(() => ShowWorkspaceModuleAsync("Drive"), CanOpenWorkspaceModule, allowConcurrent: true);
        ShowNotesCommand = new AsyncCommand(() => ShowWorkspaceModuleAsync("Notes"), CanOpenWorkspaceModule, allowConcurrent: true);
        RefreshWorkspaceCommand = new AsyncCommand(RefreshWorkspaceAsync, CanOpenWorkspaceModule);
        SearchWorkspaceCommand = new AsyncCommand(RefreshWorkspaceAsync, CanOpenWorkspaceModule);
        SelectFolderCommand = new AsyncCommand<MailFolderItem>(SelectFolderAsync, allowConcurrent: true);
        LoadMoreMessagesCommand = new AsyncCommand(LoadMoreMessagesAsync, () => HasMoreMessages && !_isLoadingMoreMessages);
        SearchCommand = new AsyncCommand(() => StartGlobalSearchAsync(debounce: false, forceOpen: true), () => _store is not null, allowConcurrent: true);
        SubmitGlobalSearchCommand = new AsyncCommand(SubmitGlobalSearchAsync, () => _store is not null, allowConcurrent: true);
        OpenGlobalSearchResultCommand = new AsyncCommand<GlobalSearchResult>(OpenGlobalSearchResultAsync);
        OpenGlobalSearchGroupCommand = new AsyncCommand<GlobalSearchResult>(OpenGlobalSearchGroupAsync);
        OpenAllGlobalMailResultsCommand = new AsyncCommand(OpenAllGlobalMailResultsAsync, () =>
            !IsGlobalSearchRunning && _latestMailSearchResults.Count > 0);
        ClearWorkspaceSearchResultsCommand = new AsyncCommand(() =>
        {
            WorkspaceSearchResults = [];
            return Task.CompletedTask;
        });
        CloseGlobalSearchCommand = new AsyncCommand(CloseGlobalSearchAsync);
        ClearGlobalSearchCommand = new AsyncCommand(ClearGlobalSearchAsync);
        ClearSearchResultsCommand = new AsyncCommand(ClearSearchResultsAsync);
        FocusSearchCommand = new AsyncCommand(FocusSearchAsync);
        ComposeCommand = new AsyncCommand(() => RequestComposeAsync(new ComposeRequest()));
        OpenNextCalendarEventCommand = new AsyncCommand(OpenNextCalendarEventAsync, () => NextCalendarEvent is not null);
        ChooseDefaultMailAppCommand = new AsyncCommand(ChooseDefaultMailAppAsync);
        OpenDraftCommand = new AsyncCommand<LocalDraft>(OpenLocalDraftAsync, static draft => !draft.IsQueued);
        SetDefaultSenderCommand = new AsyncCommand<SenderSettingsItem>(SetDefaultSenderAsync);
        NewSignatureCommand = new AsyncCommand(OpenSignatureTemplatesAsync);
        CreateSignatureFromTemplateCommand = new AsyncCommand(
            CreateSignatureFromTemplateAsync,
            () => SelectedSignatureTemplate is not null);
        SaveSignatureCommand = new AsyncCommand(SaveSignatureAsync, () => HasUnsavedSignatureChanges);
        ResetSignatureCommand = new AsyncCommand(ResetSignatureAsync, () => HasUnsavedSignatureChanges);
        DuplicateSignatureCommand = new AsyncCommand(DuplicateSignatureAsync, () => CanManageSavedSignature);
        DeleteSignatureCommand = new AsyncCommand(RequestDeleteSignatureAsync, () => CanDeleteSelectedSignature);
        ConfirmDeleteSignatureCommand = new AsyncCommand(
            ConfirmDeleteSignatureAsync,
            () => _pendingSignatureDelete is not null);
        CancelDeleteSignatureCommand = new AsyncCommand(CancelDeleteSignatureAsync);
        CloseSignatureTemplatesCommand = new AsyncCommand(CloseSignatureTemplatesAsync);
        ReplyCommand = new AsyncCommand(ReplyAsync, CanReplyToSelectedMessage);
        ReplyAllCommand = new AsyncCommand(ReplyAllAsync, CanReplyToSelectedMessage);
        ForwardCommand = new AsyncCommand(ForwardAsync, CanReplyToSelectedMessage);
        ExportMailCommand = new AsyncCommand(ExportSelectedMailAsync, CanViewHeaders);
        ViewHeadersCommand = new AsyncCommand(ViewHeadersAsync, CanViewHeaders);
        SelectNextMessageCommand = new AsyncCommand(
            () => SelectAdjacentMessageAsync(1),
            () => SelectedMessage is not null && Messages.Count > 1);
        SelectPreviousMessageCommand = new AsyncCommand(
            () => SelectAdjacentMessageAsync(-1),
            () => SelectedMessage is not null && Messages.Count > 1);
        AllowRemoteContentCommand = new AsyncCommand(AllowRemoteContentAsync);
        OpenSettingsCommand = new AsyncCommand(OpenSettingsAsync);
        CloseSettingsCommand = new AsyncCommand(CloseSettingsAsync);
        RequestRemoveAccountCommand = new AsyncCommand<MailAccount>(RequestRemoveAccountAsync);
        CancelRemoveAccountCommand = new AsyncCommand(CancelRemoveAccountAsync);
        ConfirmRemoveAccountCommand = new AsyncCommand(RemovePendingAccountAsync, () => _pendingRemovalAccount is not null);
        EditContactCommand = new AsyncCommand<PersonEntry>(EditContactAsync);
        ClearPeopleFilterCommand = new AsyncCommand(ClearPeopleFilterAsync);
        ContactOwners.CollectionChanged += (_, _) => RaisePropertyChanged(nameof(DefaultContactOwner));
        NewContactCommand = new AsyncCommand(OpenNewContactAsync, () => ContactOwners.Count > 0 && !_isContactActionRunning);
        RequestDeleteContactCommand = new AsyncCommand<PersonEntry>(RequestDeleteContactAsync);
        SaveContactCommand = new AsyncCommand(SaveContactAsync, () => IsContactEditorOpen && SelectedContactOwner is not null && !_isContactActionRunning);
        CancelEditContactCommand = new AsyncCommand(CancelEditContactAsync);
        ConfirmDeleteContactCommand = new AsyncCommand(ConfirmDeleteContactAsync, () => _pendingDeleteContact?.SavedContact is not null && !_isContactActionRunning);
        CancelDeleteContactCommand = new AsyncCommand(CancelDeleteContactAsync);
        ConversationThread = new ConversationThreadViewModel(
            _renderer,
            HandleConversationAction,
            loadMessage: message => GetCachedMessageAsync(message),
            location: MailLocation,
            openDraft: OpenLocalDraftAsync,
            loadAttachments: message => LoadAttachmentsAsync(message, _selectionWorkCancellation?.Token ?? default),
            openAttachment: async (message, attachment) =>
            {
                var hydrated = await LoadAttachmentContentAsync(message, attachment);
                if (hydrated is not null)
                {
                    AttachmentPreviewRequested?.Invoke(hydrated);
                }
            },
            saveAttachments: (message, attachments) =>
            {
                SaveAttachmentsRequested?.Invoke(message, attachments);
                return Task.CompletedTask;
            });
        SearchAccountFilters.Add(new SearchAccountFilter("All accounts", null));
        SearchFolderFilters.Add(new SearchFolderFilter("All mail folders", null, null));
        _selectedSearchAccountFilter = SearchAccountFilters[0];
        _selectedSearchFolderFilter = SearchFolderFilters[0];
        SettingsTabs.Add(new("Appearance"));
        SettingsTabs.Add(new("Mail & notifications"));
        SettingsTabs.Add(new("Signatures"));
        SettingsTabs.Add(new("Accounts"));
        SettingsTabs.Add(new("MCP"));
        SettingsTabs.Add(new("Tunnels/Web"));
        SettingsTabs.Add(new("About"));
        var evidence = _store is null ? null : new EvidenceService(_store, () => _provider, new AttachmentTextExtractor(EvidenceOcr.RecognizeAsync));
        Tunnels = new(_store, () => _provider as IMailWebhookProvider,
            async account => await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => SyncWebhookAccountAsync(account)));
        Tunnels.Accounts.CollectionChanged += (_, _) => RaisePropertyChanged(nameof(SettingsAccounts));
        Accounts.CollectionChanged += (_, _) => _ = Tunnels.RefreshAccountsAsync();
        Mcp = new(_store,
            async () => await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(RefreshMcpChangesAsync),
            async (sender, id, message) => await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => QueueSendAsync(sender, id, message)), evidence, () => _workspaceProvider, () => _provider, Tunnels);
        _selectedSettingsTab = SettingsTabs[0];
        Drafts.CollectionChanged += (_, _) => RaiseDraftState();
        BusyActions.CollectionChanged += (_, _) => { RaiseDraftState(); MailActionStateChanged(); };
        foreach (var id in DefaultMailQuickActionIds)
        {
            MailQuickActionSlots.Add(new(
                MailQuickActionSlots.Count + 1,
                AvailableMailQuickActions.First(action => action.Id == id),
                MailQuickActionChanged));
        }
        RebuildMailQuickActions();
        var defaultSignature = new SignatureItem(
            SignatureCatalog.Default.Id,
            SignatureCatalog.Default.Name,
            SignatureCatalog.Default.Html,
            isReadOnly: true);
        SignatureChoices.Add(new SignatureItem("", "None", "", isReadOnly: true));
        Signatures.Add(defaultSignature);
        SignatureChoices.Add(defaultSignature);
        _selectedSignature = defaultSignature;
        LoadSelectedSignatureEditor();
    }

    public event Action<ComposeRequest>? ComposeRequested;
    public event Action? SearchFocusRequested;
    public event Action<MailAccount>? SharedMailboxRequested;
    public event Action<MailHeadersDocument>? HeadersRequested;
    public event Action<MailAttachment>? AttachmentPreviewRequested;
    public event Action<MailMessage, IReadOnlyList<MailAttachment>>? SaveAttachmentsRequested;
    public event Action<CalendarEventSource>? CalendarEventDetailsRequested;
    public ObservableCollection<MailAccount> Accounts { get; } = [];
    public ObservableCollection<Mailbox> Mailboxes { get; } = [];
    public IEnumerable<Mailbox> SharedMailboxes => Mailboxes.Where(static mailbox => mailbox.IsShared);
    public IEnumerable<AccountSettingsItem> SettingsAccounts => OrderedAccounts.Select(account => new AccountSettingsItem(
        account,
        Mailboxes.Where(mailbox => mailbox.AccountId == account.AccountId && mailbox.IsShared)
            .Select(mailbox => new SharedMailboxSettingsItem(
                mailbox,
                permission => ChangeSharedMailboxPermissionAsync(mailbox, permission)))
            .ToArray(), Tunnels.ForAccount(account)));
    public ObservableCollection<MailMessage> Messages { get; } = [];
    public ObservableCollection<MailMessage> SelectedMessages { get; } = [];
    public ObservableCollection<MailQuickActionOption> MailQuickActions { get; } = [];
    public bool HasMailQuickActions => MailQuickActions.Count > 0;
    public ObservableCollection<MailQuickActionSlot> MailQuickActionSlots { get; } = [];
    public ObservableCollection<MailFolderItem> Folders { get; } = [];
    public ObservableCollection<MailboxFolderGroup> FolderGroups { get; } = [];
    public ObservableCollection<MailAttachment> Attachments { get; } = [];
    public ObservableCollection<LocalDraft> Drafts { get; } = [];
    public ObservableCollection<LocalDraft> Outbox { get; } = [];
    public ObservableCollection<MailAction> BusyActions { get; } = [];
    public ObservableCollection<LocalDraft> VisibleDrafts { get; } = [];
    public ObservableCollection<MailboxStatisticsItem> MailStatistics { get; } = [];
    public ObservableCollection<GlobalSearchResult> GlobalSearchResults { get; } = [];
    public ObservableCollection<SearchAccountFilter> SearchAccountFilters { get; } = [];
    public ObservableCollection<SearchFolderFilter> SearchFolderFilters { get; } = [];
    internal IFilesProvider? FilesProvider => _workspaceProvider;
    public ObservableCollection<SenderSettingsItem> SenderSettings { get; } = [];
    public ObservableCollection<SignatureAccountSettingsItem> SignatureAccountSettings { get; } = [];
    public ObservableCollection<SignatureItem> Signatures { get; } = [];
    public ObservableCollection<SignatureItem> SignatureChoices { get; } = [];
    public ObservableCollection<SettingsTabItem> SettingsTabs { get; } = [];
    public IReadOnlyList<SignatureTemplate> SignatureTemplates { get; } = SignatureCatalog.Templates;
    public ObservableCollection<ContactInfo> Contacts { get; } = [];
    public ObservableCollection<ContactOwnerOption> ContactOwners { get; } = [];
    public ObservableCollection<PersonEntry> People { get; } = [];
    public IReadOnlyList<string> ThemeModes { get; } = ["System", "Light", "Dark"];
    public IReadOnlyList<string> AccentNames { get; } = Accents.Keys.ToArray();
    public IReadOnlyList<string> MailSyncRanges { get; } = ["1 month", "3 months", "6 months", "1 year", "All mail"];
    public IReadOnlyList<string> SearchScopes { get; } = ["Everything", "Mail", "Drive", "People", "Calendar", "To Do", "Notes"];
    public IReadOnlyList<MailQuickActionOption> MailQuickActionOptions => AvailableMailQuickActions;
    public bool IsLoadingMailStatistics
    {
        get => _isLoadingMailStatistics;
        private set => SetProperty(ref _isLoadingMailStatistics, value);
    }
    public bool HasMailStatistics => MailStatistics.Count > 0;
    public CalendarEventSource? NextCalendarEvent
    {
        get => _nextCalendarEvent;
        private set
        {
            if (SetProperty(ref _nextCalendarEvent, value))
            {
                RaisePropertyChanged(nameof(HasNextCalendarEvent));
                RaisePropertyChanged(nameof(NextCalendarEventSubject));
                RaisePropertyChanged(nameof(NextCalendarEventTime));
                RaisePropertyChanged(nameof(NextCalendarEventColor));
                ((AsyncCommand)OpenNextCalendarEventCommand).Refresh();
            }
        }
    }
    public bool HasNextCalendarEvent => NextCalendarEvent is not null;
    public string NextCalendarEventSubject => NextCalendarEvent?.Event.Subject ?? "";
    public string NextCalendarEventColor => NextCalendarEvent?.Calendar.Color ?? "#157EFB";
    public string NextCalendarEventTime
    {
        get
        {
            if (NextCalendarEvent?.Event is not { } calendarEvent)
            {
                return "";
            }
            if (calendarEvent.StartsAt <= DateTimeOffset.Now && calendarEvent.EndsAt > DateTimeOffset.Now)
            {
                return calendarEvent.IsAllDay ? "All day" : "Now";
            }
            var start = calendarEvent.StartsAt.ToLocalTime();
            var futureDay = start.Date != DateTime.Today;
            if (calendarEvent.IsAllDay)
            {
                return futureDay ? $"{start:ddd} All day" : "All day";
            }
            return start.ToString(futureDay ? "ddd HH:mm" : "HH:mm");
        }
    }
    public string MailStatisticsSummary =>
        $"{MailStatistics.Sum(static item => item.SyncedMessages):N0} synced locally ({MailSyncRange}) | " +
        $"{MailStatistics.Sum(static item => item.CloudMessages):N0} total in cloud | " +
        $"{Folders.Count:N0} folders | {Drafts.Count:N0} local drafts";

    public ICommand ConnectCommand { get; }
    public ICommand ConnectGoogleCommand { get; }
    public ICommand CancelSignInCommand { get; }
    public ICommand AddSharedMailboxForAccountCommand { get; }
    public ICommand ReauthenticateAccountCommand { get; }
    public ICommand SyncCommand { get; }
    public ICommand ToggleReadCommand { get; }
    public ICommand ArchiveCommand { get; }
    public ICommand DeleteCommand { get; }
    public ICommand JunkCommand { get; }
    public ICommand NotJunkCommand { get; }
    public ICommand ToggleFlagCommand { get; }
    public ICommand TogglePinCommand { get; }
    public ICommand MoveToFolderCommand { get; }
    public ICommand ShowUnifiedInboxCommand { get; }
    public ICommand ShowPinnedCommand { get; }
    public ICommand ShowFlaggedCommand { get; }
    public ICommand ShowDraftsCommand { get; }
    public ICommand ShowOutboxCommand { get; }
    public ICommand ShowSyncIssuesCommand { get; }
    public ICommand ShowDraftConflictsCommand { get; }
    public ICommand ShowCalendarCommand { get; }
    public ICommand ShowContactsCommand { get; }
    public ICommand ShowTasksCommand { get; }
    public ICommand ShowFilesCommand { get; }
    public ICommand ShowNotesCommand { get; }
    public ICommand RefreshWorkspaceCommand { get; }
    public ICommand SearchWorkspaceCommand { get; }
    public ICommand SelectFolderCommand { get; }
    public ICommand LoadMoreMessagesCommand { get; }
    public ICommand SearchCommand { get; }
    public ICommand OpenGlobalSearchResultCommand { get; }
    public ICommand OpenGlobalSearchGroupCommand { get; }
    public ICommand SubmitGlobalSearchCommand { get; }
    public ICommand OpenAllGlobalMailResultsCommand { get; }
    public ICommand ClearWorkspaceSearchResultsCommand { get; }
    public ICommand CloseGlobalSearchCommand { get; }
    public ICommand ClearGlobalSearchCommand { get; }
    public ICommand ClearSearchResultsCommand { get; }
    public ICommand FocusSearchCommand { get; }
    public ICommand ComposeCommand { get; }
    public ICommand OpenNextCalendarEventCommand { get; }
    public ICommand ChooseDefaultMailAppCommand { get; }
    public ICommand OpenDraftCommand { get; }
    public ICommand SetDefaultSenderCommand { get; }
    public ICommand NewSignatureCommand { get; }
    public ICommand CreateSignatureFromTemplateCommand { get; }
    public ICommand SaveSignatureCommand { get; }
    public ICommand ResetSignatureCommand { get; }
    public ICommand DuplicateSignatureCommand { get; }
    public ICommand DeleteSignatureCommand { get; }
    public ICommand ConfirmDeleteSignatureCommand { get; }
    public ICommand CancelDeleteSignatureCommand { get; }
    public ICommand CloseSignatureTemplatesCommand { get; }
    public ICommand ReplyCommand { get; }
    public ICommand ReplyAllCommand { get; }
    public ICommand ForwardCommand { get; }
    public ICommand ExportMailCommand { get; }
    public Func<byte[], Task<bool>>? SaveRawMailRequested { get; set; }
    public ICommand ViewHeadersCommand { get; }
    public ICommand SelectNextMessageCommand { get; }
    public ICommand SelectPreviousMessageCommand { get; }
    public ICommand AllowRemoteContentCommand { get; }
    public ICommand OpenSettingsCommand { get; }
    public ICommand CloseSettingsCommand { get; }
    public ICommand RequestRemoveAccountCommand { get; }
    public ICommand CancelRemoveAccountCommand { get; }
    public ICommand ConfirmRemoveAccountCommand { get; }
    public ICommand EditContactCommand { get; }
    public ICommand NewContactCommand { get; }
    public ICommand RequestDeleteContactCommand { get; }
    public ICommand SaveContactCommand { get; }
    public ICommand CancelEditContactCommand { get; }
    public ICommand ConfirmDeleteContactCommand { get; }
    public ICommand CancelDeleteContactCommand { get; }
    public CalendarWorkspaceViewModel? CalendarWorkspace
    {
        get => _calendarWorkspace;
        private set
        {
            if (SetProperty(ref _calendarWorkspace, value))
            {
                RaisePropertyChanged(nameof(ActiveWorkspace));
            }
        }
    }
    public NotesWorkspaceViewModel? NotesWorkspace
    {
        get => _notesWorkspace;
        private set
        {
            if (SetProperty(ref _notesWorkspace, value))
            {
                RaisePropertyChanged(nameof(ActiveWorkspace));
            }
        }
    }
    public DriveWorkspaceViewModel? DriveWorkspace
    {
        get => _driveWorkspace;
        private set
        {
            if (SetProperty(ref _driveWorkspace, value))
            {
                RaisePropertyChanged(nameof(ActiveWorkspace));
            }
        }
    }
    public TasksWorkspaceViewModel? TasksWorkspace
    {
        get => _tasksWorkspace;
        private set
        {
            if (SetProperty(ref _tasksWorkspace, value))
            {
                RaisePropertyChanged(nameof(ActiveWorkspace));
            }
        }
    }
    public ConversationThreadViewModel ConversationThread { get; }

    public MailMessage? SelectedMessage
    {
        get => _selectedMessage;
        set
        {
            var isMetadataUpdate = SameMessage(_selectedMessage, value);
            if (isMetadataUpdate && value is { Body: null } && _selectedMessage?.Body is { } body)
            {
                value = value with { Body = body };
            }
            if (SetProperty(ref _selectedMessage, value))
            {
                if (isMetadataUpdate)
                {
                    ReconcileConversation(value);
                    if (value is not null)
                    {
                        ConversationThread.SetAttachments(value, Attachments.ToArray());
                    }
                    RaisePropertyChanged(nameof(SenderInitials));
                    RaisePropertyChanged(nameof(SelectedSenderName));
                    RaisePropertyChanged(nameof(SelectedSenderAddress));
                    RaisePropertyChanged(nameof(SelectedRecipientsText));
                    RaisePropertyChanged(nameof(SelectedMessageTime));
                    RaisePropertyChanged(nameof(ToggleReadText));
                    RaisePropertyChanged(nameof(ToggleFlagText));
                    RaisePropertyChanged(nameof(TogglePinText));
                    RaisePropertyChanged(nameof(HasSelectedAttachments));
                    RefreshMailActionCommands();
                    return;
                }

                var selectionVersion = ++_selectionVersion;
                _selectionWorkCancellation?.Cancel();
                _selectionWorkCancellation?.Dispose();
                _selectionWorkCancellation = new CancellationTokenSource();
                var selectionToken = _selectionWorkCancellation.Token;
                _allowRemoteContent = false;
                RaisePropertyChanged(nameof(HasSelectedMessage));
                RaisePropertyChanged(nameof(HasNoSelectedMessage));
                RaisePropertyChanged(nameof(SelectedMessageBodyUri));
                RaisePropertyChanged(nameof(HasBlockedRemoteContent));
                RaisePropertyChanged(nameof(ShowMessageBody));
                RaisePropertyChanged(nameof(SenderInitials));
                RaisePropertyChanged(nameof(SelectedSenderName));
                RaisePropertyChanged(nameof(SelectedSenderAddress));
                RaisePropertyChanged(nameof(SelectedRecipientsText));
                RaisePropertyChanged(nameof(SelectedMessageTime));
                RaisePropertyChanged(nameof(ToggleReadText));
                RaisePropertyChanged(nameof(ToggleFlagText));
                RaisePropertyChanged(nameof(TogglePinText));
                RaisePropertyChanged(nameof(HasSelectedAttachments));
                Attachments.Clear();
                RaisePropertyChanged(nameof(HasMultipleAttachments));
                ReconcileConversation(value, selectMessage: true);
                RaisePropertyChanged(nameof(AttachmentSummary));
                IsLoadingAttachments = false;
                ((AsyncCommand)ReplyCommand).Refresh();
                ((AsyncCommand)ReplyAllCommand).Refresh();
                ((AsyncCommand)ForwardCommand).Refresh();
                ((AsyncCommand)SelectNextMessageCommand).Refresh();
                ((AsyncCommand)SelectPreviousMessageCommand).Refresh();
                ((AsyncCommand)ToggleReadCommand).Refresh();
                RefreshMailActionCommands();
                _ = LoadConversationAsync(value, selectionVersion, selectionToken);
                _ = MarkReadAfterDelayAsync(value, selectionVersion, selectionToken);
            }
        }
    }

    public Uri SelectedMessageBodyUri => _renderer.Render(
        SelectedMessage?.Body ?? SelectedMessage?.Preview,
        SelectedMessage?.IsHtml == true && SelectedMessage.Body is not null,
        Attachments,
        _allowRemoteContent);

    public bool HasMailSelection => SelectedMessages.Count > 1;
    public string MailSelectionText => SelectedMessages.Count > 1 ? $"{SelectedMessages.Count} selected · drag to move or Delete" : "";

    public void SetSelectedMessages(IEnumerable<MailMessage> messages, MailMessage? primary = null)
    {
        var selected = messages.DistinctBy(MessageKey).ToArray();
        Replace(SelectedMessages, selected);
        RaisePropertyChanged(nameof(MailSelectionText));
        RaisePropertyChanged(nameof(HasMailSelection));
        var selectedPrimary = primary is null
            ? null
            : selected.FirstOrDefault(message => SameMessage(message, primary));
        if (selectedPrimary is not null && !SameMessage(selectedPrimary, SelectedMessage))
        {
            SelectedMessage = selectedPrimary;
        }
        else if (selected.Length > 0 && !selected.Any(message => SameMessage(message, SelectedMessage)))
        {
            SelectedMessage = selected[^1];
        }
        ((AsyncCommand)ReplyCommand).Refresh();
        ((AsyncCommand)ReplyAllCommand).Refresh();
        ((AsyncCommand)ForwardCommand).Refresh();
        RefreshMailActionCommands();
    }

    internal async Task<CachedMailPreview?> GetCachedPreviewAsync(
        PreviewWindowSession session,
        CancellationToken cancellationToken = default)
    {
        if (_store is null)
        {
            return null;
        }

        var selected = await _store.GetMessageAsync(
            session.MailboxId,
            session.ProviderMessageId,
            cancellationToken);
        if (selected is null)
        {
            return null;
        }

        var thread = BetterMail.Core.ConversationThread.ThreadIdentity(selected);
        var messages = (await _store.GetThreadMessagesAsync(thread, cancellationToken))
            .Select(message => SameMessage(message, selected) ? selected : message)
            .ToList();
        if (messages.All(message => !SameMessage(message, selected)))
        {
            messages.Add(selected);
        }
        return new CachedMailPreview(selected, messages, Drafts
            .Where(draft => draft.ConversationIdentity == thread)
            .ToArray());
    }

    internal async Task<CalendarEventSource?> GetCachedCalendarEventSourceAsync(
        CalendarEventWindowSession session,
        CancellationToken cancellationToken = default)
    {
        if (_store is null)
        {
            return null;
        }
        var account = Accounts.FirstOrDefault(candidate => candidate.AccountId == session.AccountId);
        var calendarEvent = await _store.GetCalendarEventAsync(
            session.AccountId, session.CalendarId, session.ProviderEventId, cancellationToken);
        var calendar = (await _store.GetCalendarInfosAsync(session.AccountId, cancellationToken))
            .FirstOrDefault(candidate => candidate.ProviderId == session.CalendarId);
        if (account is null || calendarEvent is null || calendar is null)
        {
            return null;
        }
        var color = !string.IsNullOrWhiteSpace(calendar.Color) && calendar.Color.StartsWith('#')
            ? calendar.Color
            : AccountColors.For(calendar.ProviderId);
        return new(account, new CalendarChoice(calendar, color, () => { }), calendarEvent);
    }

    internal Task<MailMessage?> GetCachedMessageAsync(
        MailMessage message,
        CancellationToken cancellationToken = default) =>
        _store?.GetMessageAsync(message.MailboxId, message.ProviderId, cancellationToken) ??
        Task.FromResult<MailMessage?>(message);

    public bool HasSelectedMessage => SelectedMessage is not null;
    public bool HasBlockedRemoteContent => HasSelectedMessage && !_allowRemoteContent && _renderer.HasRemoteImages(
        SelectedMessage?.Body,
        SelectedMessage?.IsHtml == true);
    public bool HasNoSelectedMessage => !HasSelectedMessage;
    public bool ShowMessageBody => HasSelectedMessage && IsMailModule && !IsSettingsOpen && !IsBusy;
    public bool IsMailModule => ActiveModule == "Mail";
    public bool IsWorkspaceModule => !IsMailModule;
    public bool ShowMailSurface => IsMailModule && !IsSettingsOpen;
    public bool ShowWorkspaceSurface => IsWorkspaceModule && !IsSettingsOpen;
    public bool IsCalendarModule => ActiveModule == "Calendar";
    public bool IsGenericWorkspaceModule =>
        IsWorkspaceModule && !IsCalendarModule && !IsNotesModule && !IsFilesModule && !IsTasksModule;
    public bool IsContactsModule => ActiveModule == "People";
    public bool IsTasksModule => ActiveModule == "To Do";
    public bool IsFilesModule => ActiveModule == "Drive";
    public bool IsNotesModule => ActiveModule == "Notes";
    public object? ActiveWorkspace => ActiveModule switch
    {
        "Calendar" => CalendarWorkspace,
        "To Do" => TasksWorkspace,
        "Drive" => DriveWorkspace,
        "Notes" => NotesWorkspace,
        _ => null
    };
    public bool ShowWorkspaceSearch => IsContactsModule;
    public bool ShowWorkspaceRefresh => IsGenericWorkspaceModule;
    public bool IsWorkspaceEmpty => !IsWorkspaceLoading && ActiveModule switch
    {
        "Calendar" => false,
        "People" => People.Count == 0 && !IsPeopleRefreshing,
        "To Do" => false,
        "Drive" => false,
        "Notes" => false,
        _ => false
    };
    public bool HasAccounts => Accounts.Count > 0;
    public bool ShowOnboarding => _initializationComplete && !HasAccounts;
    public bool ShowFullScreenLoader => !_initializationComplete || IsBusy;
    public bool CanCancelSignIn => _signInCancellation is { IsCancellationRequested: false };
    public bool IsDraftsView
    {
        get => _isDraftsView;
        private set
        {
            if (SetProperty(ref _isDraftsView, value))
            {
                MessageListContextVersion++;
                RaisePropertyChanged(nameof(IsMessageListView));
                RaisePropertyChanged(nameof(CurrentFolderName));
                RaisePropertyChanged(nameof(IsUnifiedInbox));
                RaisePropertyChanged(nameof(IsUnifiedSection));
                RaisePropertyChanged(nameof(IsPinnedView));
                RaisePropertyChanged(nameof(IsFlaggedView));
                RaisePropertyChanged(nameof(IsAllDraftsView));
                RaisePropertyChanged(nameof(IsOutboxView));
                RaisePropertyChanged(nameof(ShowDraftRows));
                RaisePropertyChanged(nameof(IsSyncIssuesView));
                RaisePropertyChanged(nameof(IsDraftConflictsView));
                RaisePropertyChanged(nameof(CurrentItemCountText));
                RaisePropertyChanged(nameof(ShowEmptyState));
                RaisePropertyChanged(nameof(ShowDraftEmptyState));
                RefreshMailActionCommands();
            }
        }
    }
    public bool IsMessageListView => !IsDraftsView;
    public bool IsUnifiedInbox => IsUnifiedSection && _unifiedFilter == MailMessageFilter.All;
    public bool IsUnifiedSection => _selectedFolder is null && !IsDraftsView && !IsSearchResultsView;
    public bool IsPinnedView => IsUnifiedSection && _unifiedFilter == MailMessageFilter.Pinned;
    public bool IsFlaggedView => IsUnifiedSection && _unifiedFilter == MailMessageFilter.Flagged;
    public bool IsAllDraftsView => IsDraftsView && _draftListFilter == DraftListFilter.All && _draftMailboxId is null;
    public bool IsOutboxView => IsDraftsView && _draftListFilter == DraftListFilter.Outbox;
    public bool ShowDraftRows => IsDraftsView && !IsOutboxView;
    public bool HasOutbox => BusyActions.Count > 0;
    public string OutboxCountText => BusyActions.Count > 0 ? BusyActions.Count.ToString("N0") : "";
    public string DraftEmptyTitle => IsOutboxView ? "Nothing pending" : "No drafts";
    public string DraftEmptyDescription => IsOutboxView ? "Pending mail actions will appear here." : "Saved drafts will appear here.";
    public bool IsSyncIssuesView => IsDraftsView && _draftListFilter == DraftListFilter.SyncIssues;
    public bool IsDraftConflictsView => IsDraftsView && _draftListFilter == DraftListFilter.Conflicts;
    public bool ShowEmptyState => IsMessageListView && Messages.Count == 0 && !IsBusy && !IsLoadingMessages;
    public bool ShowDraftEmptyState => IsDraftsView && (IsOutboxView ? BusyActions.Count == 0 : VisibleDrafts.Count == 0);
    public string MessageCountText => $"{Messages.Count:N0} messages";
    public bool HasMoreMessages => _messagePageCursor is not null && !IsSearchResultsView;
    public string CurrentItemCountText => IsDraftsView
        ? IsOutboxView ? $"{BusyActions.Count:N0} pending" : $"{VisibleDrafts.Count:N0} draft{(VisibleDrafts.Count == 1 ? "" : "s")}"
        : MessageCountText;
    public string DraftCountText => Drafts.Count == 0 ? "Drafts" : $"Drafts ({Drafts.Count:N0})";
    public bool HasDrafts => Drafts.Count > 0;
    public int SyncIssueCount => Drafts.Count(static draft => draft.HasSyncIssue);
    public int DraftConflictCount => Drafts.Count(static draft => draft.HasSyncConflict);
    public string SyncIssueCountText => SyncIssueCount > 0 ? SyncIssueCount.ToString("N0") : "";
    public string DraftConflictCountText => DraftConflictCount > 0 ? DraftConflictCount.ToString("N0") : "";
    public int PinnedMessageCount => _pinnedMessageCount;
    public int FlaggedMessageCount => _flaggedMessageCount;
    public string UnifiedMessageCountText => _unifiedMessageCount > 0 ? _unifiedMessageCount.ToString("N0") : "";
    public string PinnedMessageCountText => PinnedMessageCount > 0 ? PinnedMessageCount.ToString("N0") : "";
    public string FlaggedMessageCountText => FlaggedMessageCount > 0 ? FlaggedMessageCount.ToString("N0") : "";
    public bool HasPeopleErrors => !string.IsNullOrWhiteSpace(PeopleErrorText);
    public bool IsEditingContact => _editingContact is not null;
    public bool IsCreatingContact => IsContactEditorOpen && _editingContact is null;
    public bool IsContactEditorOpen
    {
        get => _isContactEditorOpen;
        private set
        {
            if (SetProperty(ref _isContactEditorOpen, value))
            {
                RaisePropertyChanged(nameof(IsContactPaneOpen));
                RaisePropertyChanged(nameof(IsCreatingContact));
                RaisePropertyChanged(nameof(ContactEditorTitle));
            }
        }
    }
    public bool IsConfirmingContactDelete => _pendingDeleteContact is not null;
    public bool IsContactPaneOpen => IsContactEditorOpen || IsConfirmingContactDelete;
    public string ContactEditorTitle => IsCreatingContact ? "New contact" : "Edit contact";
    public ContactOwnerOption? SelectedContactOwner
    {
        get => _selectedContactOwner;
        set
        {
            if (SetProperty(ref _selectedContactOwner, value))
            {
                ((AsyncCommand)SaveContactCommand).Refresh();
            }
        }
    }
    public string ContactDeleteText => _pendingDeleteContact is null
        ? ""
        : $"Delete {_pendingDeleteContact.DisplayName} from {_pendingDeleteContact.ProvenanceText}?";

    public string ContactName
    {
        get => _contactName;
        set => SetProperty(ref _contactName, value);
    }

    public string ContactEmails
    {
        get => _contactEmails;
        set => SetProperty(ref _contactEmails, value);
    }

    public string PeopleErrorText
    {
        get => _peopleErrorText;
        private set
        {
            if (SetProperty(ref _peopleErrorText, value))
            {
                RaisePropertyChanged(nameof(HasPeopleErrors));
            }
        }
    }
    public string CurrentFolderName => IsSearchResultsView
        ? "Search results"
        : IsDraftsView
            ? _draftListFilter switch
            {
                DraftListFilter.SyncIssues => "Sync issues",
                DraftListFilter.Conflicts => "Draft conflicts",
                DraftListFilter.Outbox => "Busy",
                _ => "Drafts"
            }
            : _unifiedFilter switch
            {
                MailMessageFilter.Pinned => "Pinned",
                MailMessageFilter.Flagged => "Flagged",
                _ => _selectedFolder?.DisplayName ?? "Inbox"
            };
    public double MessageRowHeight => (IsCompact ? 58 : 78) + (IsSearchResultsView ? 18 : 0);
    public Avalonia.Thickness MessageRowMargin => IsCompact
        ? new(10, 2, 9, 3)
        : new(12, 8, 11, 9);
    public string SenderInitials => Initials(SelectedMessage?.SenderDisplayName);
    public string SelectedSenderName => SelectedMessage?.SenderDisplayName ?? "";
    public string SelectedSenderAddress => SelectedMessage?.From.Address ?? "";
    public string SelectedRecipientsText => SelectedMessage is null
        ? ""
        : $"To: {string.Join(", ", SelectedMessage.To.Select(static recipient => string.IsNullOrWhiteSpace(recipient.Name) ? recipient.Address : recipient.Name))}";
    public string SelectedMessageTime => SelectedMessage?.ReceivedAt.ToLocalTime().ToString("dddd, MMMM d, yyyy, h:mm tt") ?? "";
    public string ToggleReadText => SelectedMessage?.IsRead == true ? "Mark unread" : "Mark read";
    public string ToggleFlagText => SelectedMessage?.IsFlagged == true ? "Clear flag" : "Flag";
    public string TogglePinText => SelectedMessage?.IsPinned == true ? "Unpin" : "Pin";
    public string SyncIcon => IsSyncing && _animateSyncIcon ? SyncFrames[_syncFrame] : "↻";
    public string SyncButtonText => $"{SyncIcon} Sync";
    public bool HasSelectedAttachments => SelectedMessage?.HasAttachments == true;
    public bool HasMultipleAttachments => Attachments.Count > 1;
    public string AttachmentSummary => IsLoadingAttachments
        ? "Loading attachments…"
        : Attachments.Count == 0 ? "Attachments" : $"{Attachments.Count:N0} attachment{(Attachments.Count == 1 ? "" : "s")}";

    public bool IsLoadingAttachments
    {
        get => _isLoadingAttachments;
        private set
        {
            if (SetProperty(ref _isLoadingAttachments, value))
            {
                RaisePropertyChanged(nameof(AttachmentSummary));
            }
        }
    }

    public string ActiveModule
    {
        get => _activeModule;
        private set
        {
            if (!SetProperty(ref _activeModule, value))
            {
                return;
            }

            if (value != "Mail")
            {
                _messageLoadCancellation?.Cancel();
                ++_messageLoadVersion;
                MessageListContextVersion++;
                IsLoadingMessages = false;
            }
            WorkspaceSearchResults = [];

            RaisePropertyChanged(nameof(IsMailModule));
            RaisePropertyChanged(nameof(IsWorkspaceModule));
            RaisePropertyChanged(nameof(IsCalendarModule));
            RaisePropertyChanged(nameof(IsGenericWorkspaceModule));
            RaisePropertyChanged(nameof(IsContactsModule));
            RaisePropertyChanged(nameof(GlobalSearchPlaceholder));
            RaisePropertyChanged(nameof(IsTasksModule));
            RaisePropertyChanged(nameof(IsFilesModule));
            RaisePropertyChanged(nameof(IsNotesModule));
            RaisePropertyChanged(nameof(ShowWorkspaceSearch));
            RaisePropertyChanged(nameof(ShowWorkspaceRefresh));
            RaisePropertyChanged(nameof(ActiveWorkspace));
            RaisePropertyChanged(nameof(IsWorkspaceEmpty));
            RaisePropertyChanged(nameof(ShowMessageBody));
            RaisePropertyChanged(nameof(ShowMailSurface));
            RaisePropertyChanged(nameof(ShowWorkspaceSurface));
            lock (_globalSearchResultsGate)
            {
                ReorderGlobalSearchResults();
            }
            ((AsyncCommand)ReplyCommand).Refresh();
            ((AsyncCommand)ReplyAllCommand).Refresh();
            ((AsyncCommand)ForwardCommand).Refresh();
            RefreshMailActionCommands();
        }
    }

    public string ModuleSearchText
    {
        get => _moduleSearchText;
        set { if (SetProperty(ref _moduleSearchText, value)) RaisePropertyChanged(nameof(HasPeopleFilter)); }
    }

    public bool IsWorkspaceLoading
    {
        get => _isWorkspaceLoading;
        private set
        {
            if (SetProperty(ref _isWorkspaceLoading, value))
            {
                RaisePropertyChanged(nameof(IsWorkspaceEmpty));
            }
        }
    }

    public bool IsSyncing
    {
        get => _isSyncing;
        private set
        {
            if (SetProperty(ref _isSyncing, value))
            {
                RaisePropertyChanged(nameof(SyncIcon));
                RaisePropertyChanged(nameof(SyncButtonText));
                ((AsyncCommand)SyncCommand).Refresh();
            }
        }
    }

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value))
            {
                RaisePropertyChanged(nameof(SearchResultSummary));
                RaisePropertyChanged(nameof(HasSearchText));
                RaisePropertyChanged(nameof(ShowSearchBadges));
                RaisePropertyChanged(nameof(SearchBadges));
                _ = StartGlobalSearchAsync(debounce: true);
            }
        }
    }

    public string SelectedSearchScope
    {
        get => _selectedSearchScope;
        set
        {
            if (SetProperty(ref _selectedSearchScope, value))
            {
                RaisePropertyChanged(nameof(ShowSearchFolderFilter));
                RaisePropertyChanged(nameof(ShowMailSearchOptions));
                RaisePropertyChanged(nameof(IsMailSearchScope));
                if (IsGlobalSearchOpen)
                {
                    _ = StartGlobalSearchAsync(debounce: false, forceOpen: true);
                }
            }
        }
    }

    public SearchAccountFilter? SelectedSearchAccountFilter
    {
        get => _selectedSearchAccountFilter;
        set
        {
            if (SetProperty(ref _selectedSearchAccountFilter, value) && IsGlobalSearchOpen)
            {
                _ = StartGlobalSearchAsync(debounce: false, forceOpen: true);
            }
        }
    }

    public SearchFolderFilter? SelectedSearchFolderFilter
    {
        get => _selectedSearchFolderFilter;
        set
        {
            if (SetProperty(ref _selectedSearchFolderFilter, value) && IsGlobalSearchOpen)
            {
                _ = StartGlobalSearchAsync(debounce: false, forceOpen: true);
            }
        }
    }

    public bool IsMailSearchScope => SelectedSearchScope == "Mail";
    public bool ShowSearchFolderFilter => IsMailSearchScope;
    public bool ShowMailSearchOptions => SelectedSearchScope is "Everything" or "Mail";
    public bool IncludeArchivedMailInSearch
    {
        get => _includeArchivedMailInSearch;
        set
        {
            if (!SetProperty(ref _includeArchivedMailInSearch, value))
            {
                return;
            }
            RebuildSearchFilters();
            if (IsGlobalSearchOpen)
            {
                _ = StartGlobalSearchAsync(debounce: false, forceOpen: true);
            }
        }
    }
    public bool IsSearchResultsView
    {
        get => _isSearchResultsView;
        private set
        {
            if (SetProperty(ref _isSearchResultsView, value))
            {
                MessageListContextVersion++;
                RaisePropertyChanged(nameof(MessageRowHeight));
                RaisePropertyChanged(nameof(CurrentFolderName));
                RaisePropertyChanged(nameof(IsUnifiedInbox));
                RaisePropertyChanged(nameof(IsUnifiedSection));
                RaisePropertyChanged(nameof(IsPinnedView));
                RaisePropertyChanged(nameof(IsFlaggedView));
                RaisePropertyChanged(nameof(CurrentItemCountText));
                RaisePropertyChanged(nameof(SearchResultSummary));
            }
        }
    }
    public string SearchResultSummary => _mailSearchSummary;

    public bool HasSearchText => !string.IsNullOrWhiteSpace(SearchText);

    public bool IsGlobalSearchOpen
    {
        get => _isGlobalSearchOpen;
        set
        {
            if (SetProperty(ref _isGlobalSearchOpen, value))
            {
                _dismissedSearchText = value ? null : SearchText.Trim();
                ((AsyncCommand)ReplyCommand).Refresh();
                ((AsyncCommand)ReplyAllCommand).Refresh();
                ((AsyncCommand)ForwardCommand).Refresh();
                RefreshMailActionCommands();
            }
        }
    }

    public bool IsGlobalSearchRunning
    {
        get => _isGlobalSearchRunning;
        private set
        {
            if (SetProperty(ref _isGlobalSearchRunning, value))
            {
                ((AsyncCommand)OpenAllGlobalMailResultsCommand).Refresh();
            }
        }
    }

    public bool IsSettingsOpen
    {
        get => _isSettingsOpen;
        private set
        {
            if (SetProperty(ref _isSettingsOpen, value))
            {
                RaisePropertyChanged(nameof(ShowMessageBody));
                RaisePropertyChanged(nameof(ShowMailSurface));
                RaisePropertyChanged(nameof(ShowWorkspaceSurface));
                ((AsyncCommand)ReplyCommand).Refresh();
                ((AsyncCommand)ReplyAllCommand).Refresh();
                ((AsyncCommand)ForwardCommand).Refresh();
                RefreshMailActionCommands();
            }
        }
    }

    public bool IsConfirmingAccountRemoval
    {
        get => _isConfirmingAccountRemoval;
        private set => SetProperty(ref _isConfirmingAccountRemoval, value);
    }

    public string RemovalAccountText => _pendingRemovalAccount is null
        ? ""
        : $"Remove {_pendingRemovalAccount.EmailAddress} and its cached mail from this device?";

    public string Status
    {
        get => _status;
        private set => SetProperty(ref _status, value);
    }

    public bool IsMailActionRunning => _isMailActionRunning;

    public string MailActionStatus
    {
        get => _mailActionStatus;
        private set => SetProperty(ref _mailActionStatus, value);
    }

    public string? Error
    {
        get => _error;
        private set
        {
            if (SetProperty(ref _error, value))
            {
                var version = ++_errorVersion;
                RaisePropertyChanged(nameof(HasError));
                if (!string.IsNullOrWhiteSpace(value))
                {
                    _ = DismissErrorAfterDelayAsync(value, version);
                }
            }
        }
    }

    public bool HasError => !string.IsNullOrWhiteSpace(Error);

    public void DismissError() => Error = null;

    private async Task DismissErrorAfterDelayAsync(string error, int version)
    {
        await Task.Delay(TimeSpan.FromSeconds(12));
        if (_errorVersion == version && Error == error)
        {
            Error = null;
        }
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                RaisePropertyChanged(nameof(ShowEmptyState));
                RaisePropertyChanged(nameof(ShowMessageBody));
                RaisePropertyChanged(nameof(ShowFullScreenLoader));
            }
        }
    }

    public bool IsCompact
    {
        get => _isCompact;
        set
        {
            if (SetProperty(ref _isCompact, value))
            {
                RaisePropertyChanged(nameof(MessageRowHeight));
                RaisePropertyChanged(nameof(MessageRowMargin));
            }
        }
    }

    public bool DesktopNotificationsEnabled
    {
        get => _desktopNotificationsEnabled;
        set => SetProperty(ref _desktopNotificationsEnabled, value);
    }

    public bool DefaultMailPromptShown
    {
        get => _defaultMailPromptShown;
        set => SetProperty(ref _defaultMailPromptShown, value);
    }

    public string MailSyncRange
    {
        get => _mailSyncRange;
        set
        {
            var normalized = MailSyncRanges.Contains(value) ? value : "All mail";
            if (SetProperty(ref _mailSyncRange, normalized) && _initializationComplete)
            {
                _ = SyncAsync();
            }
        }
    }

    private int MailSyncHistoryDays => MailSyncRange switch
    {
        "1 month" => 30,
        "3 months" => 90,
        "6 months" => 180,
        "1 year" => 365,
        _ => 0
    };

    public string SelectedThemeMode
    {
        get => _selectedThemeMode;
        set
        {
            if (SetProperty(ref _selectedThemeMode, value))
            {
                _renderer.ThemeMode = value;
                ConversationThread.RefreshTheme();
                RaisePropertyChanged(nameof(SelectedSignatureTemplatePreviewUri));
                _applyTheme(value);
            }
        }
    }

    public string SelectedAccentName
    {
        get => _selectedAccentName;
        set
        {
            if (SetProperty(ref _selectedAccentName, value) && Accents.TryGetValue(value, out var color))
            {
                _applyAccent(color);
            }
        }
    }

    public SettingsTabItem? SelectedSettingsTab
    {
        get => _selectedSettingsTab;
        set
        {
            if (SetProperty(ref _selectedSettingsTab, value))
            {
                RaisePropertyChanged(nameof(ShowAppearanceSettings));
                RaisePropertyChanged(nameof(ShowMailSettings));
                RaisePropertyChanged(nameof(ShowSignatureSettings));
                RaisePropertyChanged(nameof(ShowAccountSettings));
                RaisePropertyChanged(nameof(ShowMcpSettings));
                RaisePropertyChanged(nameof(ShowTunnelsSettings));
                RaisePropertyChanged(nameof(ShowAboutSettings));
            }
        }
    }

    public bool ShowAppearanceSettings => SelectedSettingsTab?.Name == "Appearance";
    public bool ShowMailSettings => SelectedSettingsTab?.Name == "Mail & notifications";
    public bool ShowSignatureSettings => SelectedSettingsTab?.Name == "Signatures";
    public bool ShowAccountSettings => SelectedSettingsTab?.Name == "Accounts";
    public bool ShowMcpSettings => SelectedSettingsTab?.Name == "MCP";
    public McpSettingsViewModel Mcp { get; }
    public TunnelsSettingsViewModel Tunnels { get; }
    public bool ShowTunnelsSettings => SelectedSettingsTab?.Name == "Tunnels/Web";
    public bool ShowAboutSettings => SelectedSettingsTab?.Name == "About";

    public SignatureItem? SelectedSignature
    {
        get => _selectedSignature;
        set
        {
            if (_isCreatingSignature && _selectedSignature is { } draft && value != draft)
            {
                _isCreatingSignature = false;
                Signatures.Remove(draft);
            }
            if (SetProperty(ref _selectedSignature, value))
            {
                LoadSelectedSignatureEditor();
                RaisePropertyChanged(nameof(CanEditSelectedSignature));
                RefreshSignatureEditorState();
            }
        }
    }

    public bool CanEditSelectedSignature => SelectedSignature?.CanEdit == true;
    public bool HasUnsavedSignatureChanges =>
        CanEditSelectedSignature &&
        (_isCreatingSignature ||
         !string.Equals(SignatureEditorName, SelectedSignature?.Name, StringComparison.Ordinal) ||
         !string.Equals(SignatureEditorHtml, SelectedSignature?.Html, StringComparison.Ordinal));
    public bool CanManageSavedSignature =>
        SelectedSignature is not null && !HasUnsavedSignatureChanges && !IsConfirmingSignatureDelete;
    public bool CanDeleteSelectedSignature =>
        CanEditSelectedSignature && CanManageSavedSignature;
    public bool IsConfirmingSignatureDelete => _pendingSignatureDelete is not null;
    public string SignatureDeleteText
    {
        get
        {
            if (_pendingSignatureDelete is not { } signature)
            {
                return "";
            }
            var usageCount = SignatureUsageCount(signature);
            return usageCount == 0
                ? $"Delete “{signature.Name}”? This cannot be undone."
                : $"Delete “{signature.Name}”? It is used by {usageCount} mailbox{(usageCount == 1 ? "" : "es")}; those choices will be set to None.";
        }
    }

    public SignatureTemplate? SelectedSignatureTemplate
    {
        get => _selectedSignatureTemplate;
        set
        {
            if (SetProperty(ref _selectedSignatureTemplate, value))
            {
                RaisePropertyChanged(nameof(SelectedSignatureTemplatePreviewUri));
                ((AsyncCommand)CreateSignatureFromTemplateCommand).Refresh();
            }
        }
    }

    public Uri SelectedSignatureTemplatePreviewUri
    {
        get
        {
            var content = string.IsNullOrWhiteSpace(SelectedSignatureTemplate?.Html)
                ? "<p style=\"font:14px 'Segoe UI',Arial,sans-serif;color:#666\">Blank signature</p>"
                : SelectedSignatureTemplate.Html;
            return _renderer.Render(
                $"<html><body style=\"margin:0;background:#fff;color:#1b1b1b\">{content}</body></html>",
                isHtml: true);
        }
    }

    public string SignatureEditorName
    {
        get => _signatureEditorName;
        set
        {
            if (SetProperty(ref _signatureEditorName, value))
            {
                SignatureEditorChanged();
            }
        }
    }

    public string SignatureEditorHtml
    {
        get => _signatureEditorHtml;
        set
        {
            if (SetProperty(ref _signatureEditorHtml, value))
            {
                SignatureEditorChanged();
            }
        }
    }

    public string? SignatureEditorError
    {
        get => _signatureEditorError;
        private set
        {
            if (SetProperty(ref _signatureEditorError, value))
            {
                RaisePropertyChanged(nameof(HasSignatureEditorError));
            }
        }
    }

    public bool HasSignatureEditorError => !string.IsNullOrWhiteSpace(SignatureEditorError);

    public bool IsSignatureTemplatePickerOpen
    {
        get => _isSignatureTemplatePickerOpen;
        private set => SetProperty(ref _isSignatureTemplatePickerOpen, value);
    }

    public string? DefaultSenderMailboxId => _defaultSenderMailboxId;
    public int SenderPreferencesVersion => _senderPreferencesVersion;
    public int MailQuickActionsVersion => _mailQuickActionsVersion;

    public void ConfigureMailQuickActions(IReadOnlyList<string>? actionIds)
    {
        _configuringMailQuickActions = true;
        for (var index = 0; index < MailQuickActionSlots.Count; index++)
        {
            var id = actionIds is not null && index < actionIds.Count
                ? actionIds[index]
                : DefaultMailQuickActionIds[index];
            MailQuickActionSlots[index].SelectedOption =
                AvailableMailQuickActions.FirstOrDefault(action => action.Id == id) ??
                AvailableMailQuickActions.First(action => action.Id == DefaultMailQuickActionIds[index]);
        }
        _configuringMailQuickActions = false;
        RebuildMailQuickActions();
    }

    public List<string> GetMailQuickActionPreferences() =>
        MailQuickActionSlots.Select(static slot => slot.SelectedOption.Id).ToList();

    private void MailQuickActionChanged()
    {
        if (_configuringMailQuickActions)
        {
            return;
        }
        RebuildMailQuickActions();
        _mailQuickActionsVersion++;
        RaisePropertyChanged(nameof(MailQuickActionsVersion));
    }

    private void RebuildMailQuickActions()
    {
        Replace(MailQuickActions, MailQuickActionSlots
            .Select(static slot => slot.SelectedOption)
            .Where(static action => action.Id != "none"));
        RaisePropertyChanged(nameof(HasMailQuickActions));
    }

    public async Task InitializeAsync()
    {
        if (_store is null)
        {
            Status = "Storage unavailable";
            _initializationComplete = true;
            RaisePropertyChanged(nameof(ShowOnboarding));
            RaisePropertyChanged(nameof(ShowFullScreenLoader));
            return;
        }

        await RunBusyAsync("Loading mailbox…", async () =>
        {
            await _store.InitializeAsync();
            Replace(Accounts, await _store.GetAccountsAsync());
            Replace(Mailboxes, await _store.GetMailboxesAsync());
            await RefreshSyncHealthAsync();
            await RefreshDraftsAsync();
            foreach (var account in Accounts.Where(account => Mailboxes.All(mailbox => mailbox.AccountId != account.AccountId || mailbox.IsShared)))
            {
                var primary = new Mailbox(account.AccountId, account.EmailAddress, account.DisplayName);
                await _store.SaveMailboxAsync(primary);
                Mailboxes.Add(primary);
            }
            RebuildSenderSettings();
            await LoadFoldersAsync();
            await PrimeNewMailNotificationsAsync();
            await LoadMessagesAsync();
        });
        RaisePropertyChanged(nameof(SettingsAccounts));
        RaisePropertyChanged(nameof(SettingsMailboxes));
        _initializationComplete = true;
        RaisePropertyChanged(nameof(HasAccounts));
        RaisePropertyChanged(nameof(ShowOnboarding));
        RaisePropertyChanged(nameof(ShowFullScreenLoader));

        // Local mail is ready. Account/keyring setup must not keep the full-window loader open.
        try
        {
            if (_provider is null)
            {
                foreach (var providerId in Accounts.Select(static account => account.ProviderId).Distinct(StringComparer.Ordinal).ToArray())
                {
                    try { await EnsureProviderAsync(providerId); }
                    catch (Exception exception) when (exception is not OperationCanceledException)
                    {
                        Error = exception.Message;
                        Status = "Cached mail ready — account setup needs attention";
                    }
                }
                RefreshMailProviderRouter();
            }
            ((AsyncCommand)SyncCommand).Refresh();
            ((AsyncCommand)ToggleReadCommand).Refresh();
            RefreshWorkspaceCommands();
            await LoadAttachmentsAsync(SelectedMessage);
            _ = RepairMissingSubjectsAsync(Messages);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Error = exception.Message;
        }
        await RefreshNextCalendarEventAsync();
        StartAutoSync();
        _ = ReconcileAllDraftsInBackgroundAsync();
        _ = RecipientDirectory.RefreshAsync();
    }

    private async Task ConnectAsync()
    {
        if (_store is null)
        {
            return;
        }

        MailAccount? connectedAccount = null;
        await RunSignInAsync("Opening Microsoft sign-in…", async cancellationToken =>
        {
            await EnsureProviderAsync(Microsoft365AuthService.Id, cancellationToken);
            StartAutoSync();
            var account = await _accountProviders[Microsoft365AuthService.Id].SignInAsync(cancellationToken);
            await AddConnectedAccountAsync(account);
            connectedAccount = account;
        });
        if (connectedAccount is not null)
        {
            _ = SyncAfterConnectAsync();
        }
    }

    private async Task ConnectGoogleAsync()
    {
        if (_store is null)
        {
            return;
        }

        MailAccount? connectedAccount = null;
        await RunSignInAsync("Opening Google sign-in...", async cancellationToken =>
        {
            await EnsureProviderAsync(GoogleAuthService.Id, cancellationToken);
            StartAutoSync();
            var account = await _accountProviders[GoogleAuthService.Id].SignInAsync(cancellationToken);
            await AddConnectedAccountAsync(account);
            connectedAccount = account;
        });
        if (connectedAccount is not null)
        {
            _ = SyncAfterConnectAsync();
        }
    }

    private async Task AddConnectedAccountAsync(MailAccount account)
    {
        await _store!.SaveAccountAsync(account);
        var primaryMailbox = new Mailbox(account.AccountId, account.EmailAddress, account.DisplayName);
        await _store.SaveMailboxAsync(primaryMailbox);
        var existing = Accounts.FirstOrDefault(candidate =>
            candidate.ProviderId == account.ProviderId && candidate.AccountId == account.AccountId);
        if (existing is not null)
        {
            Accounts.Remove(existing);
        }
        Accounts.Add(account);
        if (Mailboxes.All(mailbox => mailbox.Id != primaryMailbox.Id))
        {
            Mailboxes.Add(primaryMailbox);
        }
        RebuildSenderSettings();
        await LoadFoldersAsync();
        await RefreshOwnedWorkspaceAccountsIfCreatedAsync();
        ((AsyncCommand)SyncCommand).Refresh();
        ((AsyncCommand)ToggleReadCommand).Refresh();
        RefreshWorkspaceCommands();
        RaisePropertyChanged(nameof(HasAccounts));
        RaisePropertyChanged(nameof(ShowOnboarding));
        RaisePropertyChanged(nameof(SettingsAccounts));
        RaisePropertyChanged(nameof(SettingsMailboxes));
    }

    private async Task EnsureProviderAsync(string providerId, CancellationToken cancellationToken = default)
    {
        if (_store is null) return;
        // Cached mail is usable during startup, so a concurrent retry must share provider setup.
        var gate = _providerInitializationLocks.GetOrAdd(providerId, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        try
        {
            if (_accountProviders.ContainsKey(providerId)) return;
            switch (providerId)
            {
                case Microsoft365AuthService.Id:
                    _microsoftAuthentication = await Microsoft365AuthService.CreateAsync(
                        Microsoft365Options.Create(_dataDirectory), cancellationToken);
                    _accountProviders[providerId] = _microsoftAuthentication;
                    _mailProviders[providerId] = new Microsoft365MailProvider(_microsoftAuthentication);
                    _workspaceProvider ??= new Microsoft365WorkspaceProvider(_microsoftAuthentication);
                    break;
                case GoogleAuthService.Id:
                    cancellationToken.ThrowIfCancellationRequested();
                    _googleAuthentication = new GoogleAuthService(GoogleOptions.Create(), _store);
                    _accountProviders[providerId] = _googleAuthentication;
                    _mailProviders[providerId] = new GoogleGmailProvider(_googleAuthentication);
                    break;
                default:
                    throw new InvalidOperationException($"The account provider '{providerId}' is not installed.");
            }
            RefreshMailProviderRouter();
        }
        finally { gate.Release(); }
    }

    private void RefreshMailProviderRouter()
    {
        if (_mailProviders.Count > 0)
        {
            _provider = new MailProviderRouter(_mailProviders.Select(static pair => (pair.Key, pair.Value)));
            _ = Tunnels.RefreshAccountsAsync();
            RefreshMailActionCommands();
        }
    }

    private async Task SyncAfterConnectAsync()
    {
        try
        {
            await SyncAsync();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Error = exception.Message;
            Status = "Initial sync failed";
        }
    }

    private async Task OpenSettingsAsync()
    {
        IsSettingsOpen = true;
        await Mcp.RefreshMailboxesAsync();
        await LoadMailStatisticsAsync();
    }

    private async Task LoadMailStatisticsAsync()
    {
        if (_store is null || IsLoadingMailStatistics)
        {
            return;
        }

        IsLoadingMailStatistics = true;
        try
        {
            var statistics = new List<MailboxStatisticsItem>();
            foreach (var mailbox in Mailboxes)
            {
                var local = await _store.GetMessageCountsAsync(mailbox.Id);
                var folders = Folders.Where(folder => folder.MailboxId == mailbox.Id).ToArray();
                statistics.Add(new(
                    mailbox.DisplayName,
                    mailbox.Address,
                    mailbox.IsShared,
                    local.Total,
                    folders.Sum(static folder => folder.TotalCount),
                    local.Unread,
                    folders.Sum(static folder => folder.UnreadCount),
                    local.Flagged,
                    folders.Length));
            }
            Replace(MailStatistics, statistics);
            RaisePropertyChanged(nameof(HasMailStatistics));
            RaisePropertyChanged(nameof(MailStatisticsSummary));
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Error = $"Mail statistics could not be loaded: {exception.Message}";
        }
        finally
        {
            IsLoadingMailStatistics = false;
        }
    }

    private Task CloseSettingsAsync()
    {
        _pendingRemovalAccount = null;
        IsConfirmingAccountRemoval = false;
        IsSettingsOpen = false;
        return Task.CompletedTask;
    }

    private Task RequestRemoveAccountAsync(MailAccount account)
    {
        _pendingRemovalAccount = account;
        RaisePropertyChanged(nameof(RemovalAccountText));
        IsConfirmingAccountRemoval = true;
        ((AsyncCommand)ConfirmRemoveAccountCommand).Refresh();
        return Task.CompletedTask;
    }

    private Task CancelRemoveAccountAsync()
    {
        _pendingRemovalAccount = null;
        RaisePropertyChanged(nameof(RemovalAccountText));
        IsConfirmingAccountRemoval = false;
        ((AsyncCommand)ConfirmRemoveAccountCommand).Refresh();
        return Task.CompletedTask;
    }

    private async Task RemovePendingAccountAsync()
    {
        var account = _pendingRemovalAccount;
        if (account is null || _store is null)
        {
            return;
        }

        StopContactPhotoSync();
        await RunBusyAsync("Removing account…", async () =>
        {
            await Tunnels.RemoveAccountAsync(account);
            if (_accountProviders.TryGetValue(account.ProviderId, out var accountProvider))
            {
                await accountProvider.SignOutAsync(account.AccountId);
            }

            await _store.DeleteAccountAsync(account.ProviderId, account.AccountId);
            Accounts.Remove(account);
            _driveAttachmentCancellation?.Cancel();
            await RefreshOwnedWorkspaceAccountsIfCreatedAsync();
            foreach (var draft in Drafts.Where(candidate => candidate.AccountId == account.AccountId).ToArray())
            {
                Drafts.Remove(draft);
            }
            foreach (var draft in Outbox.Where(candidate => candidate.AccountId == account.AccountId).ToArray())
            {
                Outbox.Remove(draft);
            }
            await RefreshBusyActionsAsync();
            RebuildVisibleDrafts();
            foreach (var mailbox in Mailboxes.Where(candidate => candidate.AccountId == account.AccountId).ToArray())
            {
                _mailboxSignatures.Remove(mailbox.Id);
                Mailboxes.Remove(mailbox);
            }
            RebuildSenderSettings();
            RaiseSenderPreferencesChanged();

            _pendingRemovalAccount = null;
            SelectedMessage = null;
            IsConfirmingAccountRemoval = false;
            RaisePropertyChanged(nameof(RemovalAccountText));
            RaisePropertyChanged(nameof(SharedMailboxes));
            RaisePropertyChanged(nameof(SettingsAccounts));
            RaisePropertyChanged(nameof(SettingsMailboxes));
            RaisePropertyChanged(nameof(HasAccounts));
            RaisePropertyChanged(nameof(ShowOnboarding));
            ((AsyncCommand)SyncCommand).Refresh();
            ((AsyncCommand)ConfirmRemoveAccountCommand).Refresh();
            if (_selectedFolder is not null && _selectedFolder.MailboxId.StartsWith(account.AccountId + ":", StringComparison.Ordinal))
            {
                SetSelectedFolder(null);
                RaisePropertyChanged(nameof(CurrentFolderName));
            }
            await LoadFoldersAsync();
            await LoadMessagesAsync();

            if (!HasAccounts)
            {
                IsSettingsOpen = false;
            }
        });
    }

    private async Task ReauthenticateAccountAsync(MailAccount account)
    {
        if (_store is null)
        {
            return;
        }

        await RunSignInAsync($"Re-authenticating {account.EmailAddress}...", async cancellationToken =>
        {
            await EnsureProviderAsync(account.ProviderId, cancellationToken);
            var refreshed = await _accountProviders[account.ProviderId].ReauthenticateAsync(account.AccountId, cancellationToken);
            await _store.SaveAccountAsync(refreshed);
            var index = Accounts.IndexOf(account);
            if (index >= 0)
            {
                Accounts[index] = refreshed;
            }
            await RefreshOwnedWorkspaceAccountsIfCreatedAsync();
            RebuildSenderSettings();
            RaisePropertyChanged(nameof(SettingsAccounts));
            RaisePropertyChanged(nameof(SettingsMailboxes));
        });
    }

    private async Task<IReadOnlyList<string>> ReconcileAllDraftsAsync()
    {
        if (_provider is null || _store is null)
        {
            return [];
        }

        var issues = new List<string>();
        foreach (var account in Accounts.ToArray())
        {
            if (!_provider.SupportsCloudDraftsFor(account))
            {
                continue;
            }
            foreach (var mailbox in Mailboxes.Where(candidate => candidate.AccountId == account.AccountId).ToArray())
            {
                var issue = await ReconcileDraftMailboxAsync(account, mailbox);
                if (issue is not null)
                {
                    issues.Add(issue);
                }
            }
        }
        await RefreshDraftsAsync();
        return issues;
    }

    private async Task ReconcileAllDraftsInBackgroundAsync()
    {
        try
        {
            await ReconcileAllDraftsAsync();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Drafts remain local when cloud reconciliation fails; do not interrupt the user.
        }
    }

    private async Task<string?> ReconcileDraftMailboxAsync(MailAccount account, Mailbox mailbox)
    {
        if (_provider is null || !_provider.SupportsCloudDraftsFor(account) || _store is null)
        {
            return null;
        }

        var mailboxLock = _draftSyncLocks.GetOrAdd(mailbox.Id, static _ => new SemaphoreSlim(1, 1));
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        if (!await mailboxLock.WaitAsync(0, timeout.Token))
        {
            return null;
        }
        try
        {
            var result = await new DraftSynchronizationService(_provider, _store)
                .SynchronizeAsync(account, mailbox, timeout.Token);
            var issue = result.Items.FirstOrDefault(static item =>
                item.Status is DraftSyncStatus.Conflict or
                    DraftSyncStatus.MissingRemote or
                    DraftSyncStatus.UnsupportedAttachment or
                    DraftSyncStatus.Failed);
            return issue is null
                ? null
                : $"{mailbox.Address}: {issue.Error ?? issue.Status.ToString()}";
        }
        catch (OperationCanceledException)
        {
            return $"{mailbox.Address}: Draft sync timed out; local drafts were kept.";
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return $"{mailbox.Address}: {exception.Message}";
        }
        finally
        {
            mailboxLock.Release();
        }
    }

    private int _draftRefreshVersion;

    private async Task RefreshDraftsAsync()
    {
        if (_store is null)
        {
            return;
        }
        var version = Interlocked.Increment(ref _draftRefreshVersion);
        var drafts = await _store.GetLocalDraftSummariesAsync();
        if (!TryApplyDraftSnapshot(version, drafts)) return;
        await RefreshBusyActionsAsync();
        RebuildVisibleDrafts();
    }

    private bool TryApplyDraftSnapshot(int version, IReadOnlyList<LocalDraft> drafts)
    {
        if (version != Volatile.Read(ref _draftRefreshVersion)) return false;
        Replace(Drafts, drafts.Where(static draft => !draft.IsQueued));
        Replace(Outbox, drafts.Where(static draft => draft.IsQueued && !draft.SendAccepted));
        return true;
    }

    private async Task PrimeNewMailNotificationsAsync()
    {
        if (_store is null)
        {
            return;
        }
        foreach (var folder in Folders.Where(folder =>
                     folder.WellKnownName?.Equals("inbox", StringComparison.OrdinalIgnoreCase) == true))
        {
            var mailbox = Mailboxes.FirstOrDefault(candidate => candidate.Id == folder.MailboxId);
            var account = mailbox is null
                ? null
                : Accounts.FirstOrDefault(candidate => candidate.AccountId == mailbox.AccountId);
            if (mailbox is null || account is null)
            {
                continue;
            }
            var context = new InboxNotificationContext(account, mailbox, folder.Folder);
            _newMailNotifications.Prime(
                context,
                await GetInboxSnapshotAsync(mailbox.Id, folder.ProviderId));
        }
    }

    public async Task AddSharedMailboxAsync(MailAccount account, string address, string permissionMode)
    {
        if (_provider is not ISharedMailboxProvider sharedMailboxProvider || _store is null)
        {
            throw new InvalidOperationException("Connect to Microsoft 365 before adding a shared mailbox.");
        }

        var mailbox = await sharedMailboxProvider.ValidateSharedMailboxAsync(account, address);
        mailbox = permissionMode switch
        {
            "Send As" => mailbox with { CanSendAs = true },
            "Send on behalf" => mailbox with { CanSendOnBehalf = true },
            _ => mailbox
        };
        await _store.SaveMailboxAsync(mailbox);
        var existing = Mailboxes.FirstOrDefault(candidate => candidate.Id == mailbox.Id);
        if (existing is not null)
        {
            Mailboxes.Remove(existing);
        }

        Mailboxes.Add(mailbox);
        RebuildSenderSettings();
        RaisePropertyChanged(nameof(SharedMailboxes));
        RaisePropertyChanged(nameof(SettingsAccounts));
        RaisePropertyChanged(nameof(SettingsMailboxes));
        var folders = await _provider.GetFoldersAsync(account, mailbox);
        await _store.SaveFoldersAsync(mailbox.Id, folders);
        await LoadFoldersAsync();
        var engine = new SyncEngine(_provider, _store);
        foreach (var folder in folders.Where(static folder => folder.TotalCount > 0))
        {
            await engine.SyncFolderAsync(account, mailbox, folder, MailSyncHistoryDays);
            if (folder.WellKnownName?.Equals("inbox", StringComparison.OrdinalIgnoreCase) == true)
            {
                var context = new InboxNotificationContext(account, mailbox, folder);
                _newMailNotifications.Prime(
                    context,
                    await GetInboxSnapshotAsync(mailbox.Id, folder.ProviderId));
            }
        }
        await LoadFoldersAsync();
        await LoadMessagesAsync();
    }

    private async Task ChangeSharedMailboxPermissionAsync(Mailbox mailbox, string permission)
    {
        if (_store is null)
        {
            return;
        }
        try
        {
            var updated = mailbox with
            {
                CanSendAs = permission == "Send As",
                CanSendOnBehalf = permission == "Send on behalf"
            };
            await _store.SaveMailboxAsync(updated);
            var index = Mailboxes.IndexOf(mailbox);
            if (index >= 0)
            {
                Mailboxes[index] = updated;
            }
            RebuildSenderSettings();
            RaisePropertyChanged(nameof(SharedMailboxes));
            RaisePropertyChanged(nameof(SettingsAccounts));
            RaisePropertyChanged(nameof(SettingsMailboxes));
        }
        catch (Exception exception)
        {
            Error = $"Shared mailbox access could not be changed: {exception.Message}";
            RaisePropertyChanged(nameof(SettingsAccounts));
            RaisePropertyChanged(nameof(SettingsMailboxes));
        }
    }
    internal async Task<CachedMailPreview?> OpenNotificationAsync(
        string mailboxId,
        string folderProviderId,
        string messageProviderId)
    {
        _ = folderProviderId;
        var preview = await GetCachedPreviewAsync(new(mailboxId, messageProviderId));
        if (preview is null)
        {
            return null;
        }
        if (!preview.Selected.IsRead)
        {
            try
            {
                await UpdateReadStateAsync(preview.Selected, isRead: true);
                var selected = preview.Selected with { IsRead = true };
                preview = preview with
                {
                    Selected = selected,
                    Messages = preview.Messages
                        .Select(message => SameMessage(message, selected) ? selected : message)
                        .ToArray()
                };
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                Error = $"Message could not be marked as read: {exception.Message}";
            }
        }
        return preview;
    }
    private Task RequestSharedMailboxAsync(MailAccount account)
    {
        SharedMailboxRequested?.Invoke(account);
        return Task.CompletedTask;
    }

    private async Task StartGlobalSearchAsync(bool debounce, bool forceOpen = false)
    {
        _globalSearchCancellation?.Cancel();
        _globalSearchCancellation?.Dispose();
        _globalSearchCancellation = new CancellationTokenSource();
        var source = _globalSearchCancellation;
        var token = source.Token;
        _isGlobalSearchDebouncing = false;
        var rawQuery = SearchText.Trim();
        var query = rawQuery;
        SearchError = null;
        lock (_globalSearchResultsGate)
        {
            GlobalSearchResults.Clear();
            _latestMailSearchResults.Clear();
        }
        _latestDriveSearchResults = [];
        if (_store is null || query.Length == 0)
        {
            IsGlobalSearchRunning = false;
            IsGlobalSearchOpen = false;
            return;
        }
        if (!forceOpen && string.Equals(_dismissedSearchText, query, StringComparison.Ordinal))
        {
            IsGlobalSearchRunning = false;
            return;
        }

        SearchQuery parsed;
        IReadOnlyList<MailFolderKey> searchFolders;
        try
        {
            parsed = SearchQuery.Parse(rawQuery);
            ValidateSearchReferences(parsed);
            _selectedSearchScope = parsed.Scope;
            _queryAccounts = parsed.Values("account").Select(value => ResolveQueryAccount(value)!).ToArray();
            _selectedSearchAccountFilter = _queryAccounts.Count == 1 ? _queryAccounts[0] : null;
            if (_queryAccounts.Any(item => item.MailboxId is not null) && !parsed.Includes("Mail"))
                throw new FormatException("Shared-mailbox searches require type:mail. Other workspace searches use the linked account's address.");
            _selectedSearchFolderFilter = null;
            _includeArchivedMailInSearch = parsed["archives"] == "true";
            query = parsed.Text;
            searchFolders = ResolveQueryFolders(parsed);
            SearchNotice = parsed.IsDrivePathSearch && parsed.Values("in").Count + parsed.Values("notin").Count > 0
                ? "Drive folder filters search the synced file index. Sync Drive to include more files."
                : parsed.HasMailFilters
                ? "Advanced filters search synced mail. Sync first to include mail that is not cached yet."
                : "";
        }
        catch (FormatException exception)
        {
            SearchError = exception.Message;
            IsGlobalSearchRunning = false;
            IsGlobalSearchOpen = true;
            return;
        }

        _isGlobalSearchDebouncing = debounce;
        IsGlobalSearchRunning = true;
        IsGlobalSearchOpen = true;
        try
        {
            if (debounce)
            {
                await Task.Delay(300, token);
                token.ThrowIfCancellationRequested();
                _isGlobalSearchDebouncing = false;
            }

            var searches = new List<Task>();
            if (parsed.Includes("Mail"))
            {
                var localMailSearch = AddGlobalResultsAsync(
                    "Mail",
                    SearchCachedMailGloballyAsync(parsed, searchFolders, token),
                    source);
                searches.Add(localMailSearch);
                if (!parsed.HasMailFilters && query.Length > 0)
                    searches.Add(EnrichMailSearchFromProviderAsync(query, localMailSearch, token));
            }
            AddSearch("People", () => SearchPeopleGloballyAsync(query, token));
            AddSearch("Calendar", () => SearchCalendarGloballyAsync(query, token));
            AddSearch("To Do", () => SearchTasksGloballyAsync(query, token));
            AddSearch("Drive", () => SearchDriveGloballyAsync(query, token, parsed));
            AddSearch("Notes", () => SearchNotesGloballyAsync(query, token));
            await Task.WhenAll(searches);

            void AddSearch(string category, Func<Task<IReadOnlyList<GlobalSearchResult>>> search)
            {
                if (parsed.Includes(category))
                {
                    searches.Add(AddGlobalResultsAsync(category, search(), source));
                }
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }
        finally
        {
            if (ReferenceEquals(_globalSearchCancellation, source))
            {
                _isGlobalSearchDebouncing = false;
                IsGlobalSearchRunning = false;
            }
        }
    }

    private async Task AddGlobalResultsAsync(
        string category,
        Task<IReadOnlyList<GlobalSearchResult>> search,
        CancellationTokenSource source)
    {
        IReadOnlyList<GlobalSearchResult> results;
        try
        {
            results = await search;
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception exception)
        {
            results = [new(category, $"{category} search unavailable", exception.Message, category)];
        }

        lock (_globalSearchResultsGate)
        {
            if (!ReferenceEquals(_globalSearchCancellation, source) || source.IsCancellationRequested)
            {
                return;
            }
            if (category == "Drive")
            {
                _latestDriveSearchResults = results.Select(result => result.Value).OfType<CloudFile>().ToArray();
                results = results.Take(40).ToArray();
            }
            foreach (var result in results
                .Select(result => result with { AccountGroup = SearchGroupFor(result.Value) }))
            {
                GlobalSearchResults.Add(result);
            }
            ReorderGlobalSearchResults();
        }
    }

    private async Task<IReadOnlyList<GlobalSearchResult>> SearchCachedMailGloballyAsync(
        SearchQuery query,
        IReadOnlyList<MailFolderKey> folders,
        CancellationToken cancellationToken)
    {
        var account = SelectedSearchAccountFilter;
        var selectedAccounts = _queryAccounts;
        var cachedMailboxes = Mailboxes.Count > 0 ? Mailboxes.ToArray() : await _store!.GetMailboxesAsync(cancellationToken);
        var mailboxIds = selectedAccounts.Count == 0 ? null : cachedMailboxes.Where(mailbox => selectedAccounts.Any(item =>
            item.MailboxId is { } id ? mailbox.Id == id : mailbox.AccountId == item.AccountId)).Select(mailbox => mailbox.Id).ToArray();
        cancellationToken.ThrowIfCancellationRequested();
        _latestMailMailboxIds = mailboxIds;
        _latestMailAccount = account;
        _latestMailQuery = query;
        _latestMailFolders = folders;
        var messages = (await _store!.SearchFilteredMailAsync(query, folders, 500, cancellationToken,
                account?.AccountId, account?.MailboxId, includeUnknownFolders: query.Values("in").Count == 0 && query.Values("notin").Count == 0, knownFolders: Folders.Select(folder => new MailFolderKey(folder.MailboxId, folder.ProviderId)).ToArray(), allowedMailboxIds: mailboxIds))
            .OrderByDescending(static message => message.ReceivedAt)
            .ThenByDescending(static message => message.ProviderId, StringComparer.Ordinal)
            .ToArray();
        cancellationToken.ThrowIfCancellationRequested();
        _latestMailSearchResults.Clear();
        _latestMailSearchResults.AddRange(messages);
        return messages.Take(100)
            .Select(MailSearchResult)
            .ToArray();
    }

    private async Task EnrichMailSearchFromProviderAsync(
        string query,
        Task localResultsAdded,
        CancellationToken token)
    {
        await localResultsAdded;
        if (_provider is null || _store is null || token.IsCancellationRequested)
        {
            return;
        }

        var remoteMessages = new List<MailMessage>();
        foreach (var mailbox in Mailboxes.Where(MailboxMatchesSearchFilters))
        {
            token.ThrowIfCancellationRequested();
            if (await IsMailboxSearchCoverageCompleteAsync(mailbox, token))
            {
                continue;
            }

            var account = Accounts.FirstOrDefault(candidate => candidate.AccountId == mailbox.AccountId);
            if (account is null)
            {
                continue;
            }

            try
            {
                var found = await _provider.SearchMessagesAsync(account, mailbox, query, 250, token);
                if (found.Count == 0)
                {
                    continue;
                }
                await _store.ApplySyncPageAsync(
                    $"search-import:{mailbox.Id}",
                    new MailSyncPage(found, null, false),
                    token);
                foreach (var message in found)
                {
                    var local = await _store.GetMessageSummaryAsync(message.MailboxId, message.ProviderId, token);
                    if (local is not null && IsSearchableMail(local)) remoteMessages.Add(local);
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // Local results stay usable when the optional provider search is unavailable.
            }
        }

        if (remoteMessages.Count == 0 || token.IsCancellationRequested)
        {
            return;
        }

        var merged = _latestMailSearchResults
            .Concat(remoteMessages)
            .GroupBy(MessageKey, StringComparer.Ordinal)
            .Select(static group => group.First())
            .OrderByDescending(static message => message.ReceivedAt)
            .ToArray();
        _latestMailSearchResults.Clear();
        _latestMailSearchResults.AddRange(merged);
        ReplaceGlobalMailSearchResults(merged.Take(100));
    }

    private bool MailboxMatchesSearchFilters(Mailbox mailbox) => QueryMailboxMatches(mailbox) &&
        (!IsMailSearchScope || SelectedSearchFolderFilter?.MailboxId is null || SelectedSearchFolderFilter.MailboxId == mailbox.Id);

    private async Task<bool> IsMailboxSearchCoverageCompleteAsync(
        Mailbox mailbox,
        CancellationToken cancellationToken)
    {
        var mailboxFolders = Folders.Where(folder => folder.MailboxId == mailbox.Id).ToArray();
        if (mailboxFolders.Length == 0)
        {
            return false;
        }

        var relevantFolders = mailboxFolders.Where(folder =>
            folder.TotalCount > 0 &&
            IsFolderIncludedInSearch(folder, mailbox.Id) &&
            (!IsMailSearchScope || SelectedSearchFolderFilter?.FolderId is null ||
                SelectedSearchFolderFilter.FolderId == folder.ProviderId));
        foreach (var folder in relevantFolders)
        {
            var state = await _store!.GetSyncStateAsync(
                SyncEngine.CursorId(mailbox.Id, folder.ProviderId, 0),
                cancellationToken);
            if (!state.IsComplete)
            {
                return false;
            }
        }
        return true;
    }

    private void ReplaceGlobalMailSearchResults(IEnumerable<MailMessage> messages)
    {
        lock (_globalSearchResultsGate)
        {
            for (var index = GlobalSearchResults.Count - 1; index >= 0; index--)
            {
                if (GlobalSearchResults[index].Category == "Mail")
                {
                    GlobalSearchResults.RemoveAt(index);
                }
            }

            foreach (var result in messages
                .Select(MailSearchResult)
                .Select(result => result with { AccountGroup = SearchGroupFor(result.Value) }))
            {
                GlobalSearchResults.Add(result);
            }
            ReorderGlobalSearchResults();
        }
    }

    private void ReorderGlobalSearchResults()
    {
        if (GlobalSearchResults.Count == 0)
        {
            return;
        }

        string? previousCategory = null;
        string? previousAccountGroup = null;
        var ordered = GlobalSearchResults
            .OrderBy(result => SearchCategoryRank(ActiveModule, result.Category))
            .ThenByDescending(static result => result.Category == "Mail" ? result.SortAt : null)
            .ThenBy(static result => result.AccountGroup, StringComparer.OrdinalIgnoreCase)
            .Select(result =>
            {
                var startsCategory = !string.Equals(
                    previousCategory, result.Category, StringComparison.OrdinalIgnoreCase);
                var startsAccountGroup = startsCategory || !string.Equals(
                    previousAccountGroup, result.AccountGroup, StringComparison.OrdinalIgnoreCase);
                previousCategory = result.Category;
                previousAccountGroup = result.AccountGroup;
                return result with
                {
                    StartsCategory = startsCategory,
                    StartsAccountGroup = startsAccountGroup
                };
            })
            .ToArray();
        Replace(GlobalSearchResults, ordered);
    }

    internal static int SearchCategoryRank(string activeModule, string category)
    {
        if (string.Equals(activeModule, category, StringComparison.OrdinalIgnoreCase))
        {
            return 0;
        }
        var rank = Array.FindIndex(GlobalSearchCategoryOrder, candidate =>
            string.Equals(candidate, category, StringComparison.OrdinalIgnoreCase));
        return rank < 0 ? int.MaxValue : rank + 1;
    }

    private async Task<IReadOnlyList<GlobalSearchResult>> SearchPeopleGloballyAsync(
        string query,
        CancellationToken cancellationToken)
    {
        var allowedMailboxes = Mailboxes.Where(MailboxMatchesSearchFilters).Select(mailbox => mailbox.Id).ToArray();
        var discoveredTask = _store!.GetDiscoveredPeopleAsync(query, 8, cancellationToken, allowedMailboxes);
        var savedTask = _workspaceProvider is null
            ? Task.FromResult<IReadOnlyList<ContactInfo>>([])
            : SearchAccountsAsync(
                ProviderCapabilities.Contacts,
                (account, token) => GetSavedContactsAsync(account, query, token),
                cancellationToken);
        await Task.WhenAll(discoveredTask, savedTask);
        return savedTask.Result.Select(contact => new GlobalSearchResult(
                "People", contact.DisplayName, contact.EmailText, "People", contact))
            .Concat(discoveredTask.Result.Select(person => new GlobalSearchResult(
                "People", person.DisplayName, person.EmailAddress, "People", person)))
            .OrderBy(result => result.Title, StringComparer.OrdinalIgnoreCase)
            .ThenBy(result => result.Subtitle, StringComparer.OrdinalIgnoreCase)
            .ThenBy(result => (result.Value as ContactInfo)?.AccountId, StringComparer.Ordinal)
            .ThenBy(result => (result.Value as ContactInfo)?.ProviderId, StringComparer.Ordinal)
            .Take(30)
            .ToArray();
    }

    private async Task<IReadOnlyList<GlobalSearchResult>> SearchCalendarGloballyAsync(
        string query,
        CancellationToken cancellationToken)
    {
        var cached = await SearchSelectedWorkspaceCacheAsync<CalendarEvent>(
            "calendar-event", query, 30, cancellationToken);
        if (cached.Count > 0 || _workspaceProvider is null)
        {
            return CalendarResults(cached, query);
        }
        var now = DateTimeOffset.Now;
        var events = await SearchAccountsAsync(
            ProviderCapabilities.Calendar,
            (account, token) => _workspaceProvider.GetEventsAsync(
                account, now.AddYears(-1), now.AddYears(2), token),
            cancellationToken);
        foreach (var group in events.GroupBy(item => (item.AccountId, item.CalendarId)))
        {
            if (group.Key.AccountId is not null)
            {
                await _store!.ReplaceCalendarEventsAsync(
                    group.Key.AccountId, group.Key.CalendarId,
                    now.AddYears(-1), now.AddYears(2), group.ToArray(), cancellationToken);
            }
        }
        return CalendarResults(events, query);

        static IReadOnlyList<GlobalSearchResult> CalendarResults(
            IEnumerable<CalendarEvent> source,
            string search) => source
            .Where(item => Contains(item.Subject, search) || Contains(item.Location, search))
            .OrderBy(item => item.StartsAt)
            .Take(30)
            .Select(item => new GlobalSearchResult(
                "Calendar", item.Subject, item.TimeText, "Calendar", item))
            .ToArray();
    }

    private async Task<IReadOnlyList<GlobalSearchResult>> SearchTasksGloballyAsync(
        string query,
        CancellationToken cancellationToken)
    {
        var cached = await SearchSelectedWorkspaceCacheAsync<TaskInfo>(
            "task", query, 30, cancellationToken);
        if (cached.Count > 0 || _workspaceProvider is null)
        {
            return TaskResults(cached, query);
        }
        var tasks = await SearchAccountsAsync(
            ProviderCapabilities.Tasks,
            (account, token) => _workspaceProvider.GetTasksAsync(account, token),
            cancellationToken);
        foreach (var group in tasks.GroupBy(item => (item.AccountId, item.ListId)))
        {
            if (group.Key.AccountId is not null)
            {
                await _store!.ReplaceWorkspaceItemsAsync(
                    "task", group.Key.AccountId, group.Key.ListId, group.ToArray(),
                    static item => item.ProviderId,
                    static item => $"{item.Title} {item.Notes} {string.Join(' ', item.Categories ?? [])}",
                    cancellationToken);
            }
        }
        return TaskResults(tasks, query);

        static IReadOnlyList<GlobalSearchResult> TaskResults(
            IEnumerable<TaskInfo> source,
            string search) => source
            .Where(item => Contains(item.Title, search) || Contains(item.Notes, search))
            .Take(30)
            .Select(item => new GlobalSearchResult("To Do", item.Title, item.DueText, "To Do", item))
            .ToArray();
    }

    private async Task<IReadOnlyList<GlobalSearchResult>> SearchDriveGloballyAsync(
        string query,
        CancellationToken cancellationToken, SearchQuery parsed)
    {
        if (parsed.IsDrivePathSearch && parsed.Values("in").Count + parsed.Values("notin").Count > 0)
        {
            var ids = _queryAccounts.Count == 0 ? null : _queryAccounts.Where(item => item.MailboxId is null).Select(item => item.AccountId!).Distinct().ToArray();
            return DriveResults(await _store!.SearchFilteredDriveFilesAsync(parsed, ids, limit: 200, cancellationToken: cancellationToken));
        }
        var cached = await SearchSelectedWorkspaceCacheAsync<CloudFile>(
            "drive-file", query, 200, cancellationToken);
        if (cached.Count > 0 || _workspaceProvider is null)
        {
            return DriveResults(cached);
        }
        var files = await SearchAccountsAsync(
            ProviderCapabilities.Files,
            (account, token) => _workspaceProvider.SearchFilesAsync(account, query, token),
            cancellationToken);
        foreach (var group in files.GroupBy(static item => item.AccountId))
        {
            if (group.Key is not null)
            {
                await _store!.UpsertWorkspaceItemsAsync(
                    "drive-file", group.Key, "index", group.ToArray(),
                    static item => item.ProviderId,
                    static item => $"{item.Name} {item.Path}", cancellationToken);
            }
        }
        return DriveResults(files);

        static IReadOnlyList<GlobalSearchResult> DriveResults(IEnumerable<CloudFile> source) => source
            .Select(item => new GlobalSearchResult("Drive", item.Name, item.Path, "Drive", item))
            .ToArray();
    }

    private async Task<IReadOnlyList<GlobalSearchResult>> SearchNotesGloballyAsync(
        string query,
        CancellationToken cancellationToken)
    {
        var cached = await SearchSelectedWorkspaceCacheAsync<NoteInfo>(
            "note", query, 30, cancellationToken);
        if (cached.Count > 0 || _workspaceProvider is null)
        {
            return NoteResults(cached, query);
        }
        var notes = await SearchAccountsAsync(
            ProviderCapabilities.Notes,
            (account, token) => _workspaceProvider.GetNotesAsync(account, token),
            cancellationToken);
        foreach (var group in notes.GroupBy(static item => item.AccountId))
        {
            if (group.Key is not null)
            {
                await _store!.ReplaceWorkspaceItemsAsync(
                    "note", group.Key, "all", group.ToArray(),
                    static item => item.ProviderId,
                    static item => item.Title, cancellationToken);
            }
        }
        return NoteResults(notes, query);

        static IReadOnlyList<GlobalSearchResult> NoteResults(
            IEnumerable<NoteInfo> source,
            string search) => source.Where(item => Contains(item.Title, search))
            .OrderByDescending(item => item.ModifiedAt)
            .Take(30)
            .Select(item => new GlobalSearchResult("Notes", item.Title, item.ModifiedText, "Notes", item))
            .ToArray();
    }

    private async Task<IReadOnlyList<T>> SearchAccountsAsync<T>(
        ProviderCapabilities capability,
        Func<MailAccount, CancellationToken, Task<IReadOnlyList<T>>> search,
        CancellationToken cancellationToken)
    {
        var batches = await Task.WhenAll(Accounts
            .Where(account => account.Capabilities.HasFlag(capability) &&
                QueryAccountMatches(account.AccountId))
            .Select(async account =>
        {
            try
            {
                return await search(account, cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                return Array.Empty<T>();
            }
        }));
        return batches.SelectMany(static batch => batch).ToArray();
    }

    private static bool Contains(string? value, string query) =>
        value?.Contains(query, StringComparison.OrdinalIgnoreCase) == true;

    private MailAccount[] AccountsWith(ProviderCapabilities capability) =>
        OrderedAccounts.Where(account => account.Capabilities.HasFlag(capability)).ToArray();

    private async Task<IReadOnlyList<ContactInfo>> GetSavedContactsAsync(
        MailAccount account,
        string query,
        CancellationToken cancellationToken)
    {
        var cached = string.IsNullOrWhiteSpace(query)
            ? Array.Empty<ContactInfo>()
            : await _store!.SearchWorkspaceItemsAsync<ContactInfo>(
                "contact", query, 500, account.AccountId, cancellationToken);
        if (cached.Count > 0)
        {
            return Filter(cached);
        }

        try
        {
            var contacts = await _workspaceProvider!.SearchContactsAsync(account, query, cancellationToken);
            if (string.IsNullOrWhiteSpace(query))
            {
                await _store!.ReplaceWorkspaceItemsAsync(
                    "contact", account.AccountId, "all", contacts,
                    static item => item.ProviderId,
                    static item => item.SearchText,
                    cancellationToken);
            }
            else
            {
                await _store!.UpsertWorkspaceItemsAsync(
                    "contact", account.AccountId, "all", contacts,
                    static item => item.ProviderId,
                    static item => item.SearchText,
                    cancellationToken);
            }
            return Filter(contacts);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return Filter(cached);
        }

        IReadOnlyList<ContactInfo> Filter(IEnumerable<ContactInfo> contacts) => contacts
            .Where(contact => string.IsNullOrWhiteSpace(query) ||
                Contains(contact.SearchText, query) ||
                contact.EmailAddresses.Any(address => Contains(address, query)))
            .ToArray();
    }

    private bool IsSearchableMail(MailMessage message)
    {
        if (message.IsDeleted)
        {
            return false;
        }
        var mailbox = Mailboxes.FirstOrDefault(candidate => candidate.Id == message.MailboxId);
        if ((SelectedSearchAccountFilter?.MailboxId is { } mailboxId && message.MailboxId != mailboxId) ||
            (SelectedSearchAccountFilter is { MailboxId: null, AccountId: { } accountId } && mailbox?.AccountId != accountId))
        {
            return false;
        }
        if (IsMailSearchScope && SelectedSearchFolderFilter is { FolderId: not null } folderFilter &&
            (message.MailboxId != folderFilter.MailboxId || message.FolderId != folderFilter.FolderId))
        {
            return false;
        }
        var folder = Folders.FirstOrDefault(candidate =>
            candidate.MailboxId == message.MailboxId && candidate.ProviderId == message.FolderId);
        return IsFolderIncludedInSearch(folder, message.MailboxId);
    }

    private bool IsFolderIncludedInSearch(MailFolderItem? folder, string mailboxId) =>
        !IsDeletedOrJunkFolder(folder) &&
        (IncludeArchivedMailInSearch ||
            (!IsArchiveFolder(folder) && !IsArchiveMailbox(mailboxId)));

    private static bool IsDeletedOrJunkFolder(MailFolderItem? folder) =>
        folder?.WellKnownName is "deleteditems" ||
        string.Equals(folder?.DisplayName, "Deleted Items", StringComparison.OrdinalIgnoreCase) ||
        IsJunkFolder(folder);

    private static bool IsJunkFolder(MailFolderItem? folder) =>
        string.Equals(folder?.WellKnownName, "junkemail", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(folder?.DisplayName, "Junk Email", StringComparison.OrdinalIgnoreCase);

    internal bool IsMessageInJunk(MailMessage message) =>
        IsJunkFolder(Folders.FirstOrDefault(folder =>
            folder.MailboxId == message.MailboxId && folder.ProviderId == message.FolderId));

    private bool IsArchiveFolder(MailFolderItem? folder)
    {
        while (folder is not null)
        {
            if (string.Equals(folder.WellKnownName, "archive", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(folder.DisplayName, "Archive", StringComparison.OrdinalIgnoreCase) ||
                folder.DisplayName.StartsWith("Online Archive", StringComparison.OrdinalIgnoreCase) ||
                folder.DisplayName.StartsWith("In-Place Archive", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            folder = Folders.FirstOrDefault(candidate =>
                candidate.MailboxId == folder.MailboxId && candidate.ProviderId == folder.ParentProviderId);
        }
        return false;
    }

    private bool IsArchiveMailbox(string mailboxId)
    {
        var name = Mailboxes.FirstOrDefault(mailbox => mailbox.Id == mailboxId)?.DisplayName;
        return name?.StartsWith("Online Archive", StringComparison.OrdinalIgnoreCase) == true ||
            name?.StartsWith("In-Place Archive", StringComparison.OrdinalIgnoreCase) == true;
    }

    private GlobalSearchResult MailSearchResult(MailMessage message) => new(
        "Mail",
        string.IsNullOrWhiteSpace(message.Subject) ? "(no subject)" : message.Subject,
        message.DisplayPreview,
        "Mail",
        message,
        SortAt: message.ReceivedAt,
        Badge: MailFolderPath(message.MailboxId, message.FolderId));

    private string MailFolderPath(string mailboxId, string folderProviderId)
    {
        var folders = Folders.Where(candidate => candidate.MailboxId == mailboxId)
            .ToDictionary(static folder => folder.ProviderId, StringComparer.Ordinal);
        var parts = new Stack<string>();
        var folderId = folderProviderId;
        var visited = new HashSet<string>(StringComparer.Ordinal);
        while (visited.Add(folderId) && folders.TryGetValue(folderId, out var folder))
        {
            parts.Push(folder.DisplayName);
            folderId = folder.ParentProviderId ?? "";
        }
        return parts.Count == 0 ? "Unknown folder" : string.Join(" / ", parts);
    }

    internal string MailLocation(MailMessage message)
    {
        var mailbox = Mailboxes.FirstOrDefault(candidate => candidate.Id == message.MailboxId);
        var folder = MailFolderPath(message.MailboxId, message.FolderId);
        return mailbox is null ? folder : $"{mailbox.Address} · {folder}";
    }

    private void RebuildSearchFilters()
    {
        var accountId = SelectedSearchAccountFilter?.AccountId;
        var mailboxId = SelectedSearchAccountFilter?.MailboxId;
        var folderId = SelectedSearchFolderFilter?.FolderId;
        var folderMailboxId = SelectedSearchFolderFilter?.MailboxId;
        Replace(SearchAccountFilters,
        [
            new SearchAccountFilter("All accounts", null),
            .. Accounts.Select(account => new SearchAccountFilter(
                $"{account.DisplayName} - {account.EmailAddress}", account.AccountId)),
            .. Mailboxes.Where(static mailbox => mailbox.IsShared)
                .OrderBy(static mailbox => mailbox.DisplayName, StringComparer.OrdinalIgnoreCase)
                .Select(mailbox => new SearchAccountFilter(
                    $"Shared: {mailbox.DisplayName} - {mailbox.Address}", mailbox.AccountId, mailbox.Id))
        ]);
        Replace(SearchFolderFilters,
        [
            new SearchFolderFilter("All mail folders", null, null),
            .. Folders.Where(folder => !IsDeletedOrJunkFolder(folder) &&
                    (IncludeArchivedMailInSearch || !IsArchiveFolder(folder)))
                .Select(folder => new SearchFolderFilter(
                    MailFolderFilterName(folder), folder.MailboxId, folder.ProviderId))
        ]);
        _selectedSearchAccountFilter = SearchAccountFilters.FirstOrDefault(filter =>
                filter.AccountId == accountId && filter.MailboxId == mailboxId)
            ?? SearchAccountFilters[0];
        _selectedSearchFolderFilter = SearchFolderFilters.FirstOrDefault(filter =>
            filter.MailboxId == folderMailboxId && filter.FolderId == folderId) ?? SearchFolderFilters[0];
        RaisePropertyChanged(nameof(SelectedSearchAccountFilter));
        RaisePropertyChanged(nameof(SelectedSearchFolderFilter));
    }

    private string MailFolderFilterName(MailFolderItem folder)
        => $"{Mailboxes.FirstOrDefault(mailbox => mailbox.Id == folder.MailboxId)?.Address ?? folder.MailboxId} / " +
            MailFolderPath(folder.MailboxId, folder.ProviderId);

    private string SearchGroupFor(object? value) => value switch
    {
        MailMessage message => MailboxSearchGroup(message.MailboxId),
        DiscoveredPerson person => MailboxSearchGroup(person.MailboxIds.FirstOrDefault()),
        ContactInfo contact => AccountSearchGroup(contact.AccountId),
        CalendarEvent calendarEvent => AccountSearchGroup(calendarEvent.AccountId),
        TaskInfo task => AccountSearchGroup(task.AccountId),
        CloudFile file => AccountSearchGroup(file.AccountId),
        NoteInfo note => AccountSearchGroup(note.AccountId),
        _ => "All accounts"
    };

    private string MailboxSearchGroup(string? mailboxId)
    {
        var mailbox = Mailboxes.FirstOrDefault(candidate => candidate.Id == mailboxId);
        if (mailbox is null)
        {
            var account = Accounts.FirstOrDefault(candidate =>
                mailboxId?.StartsWith(candidate.AccountId + ":", StringComparison.Ordinal) == true);
            if (account is not null)
            {
                return $"{account.DisplayName} - {account.EmailAddress}";
            }
            return "Local mail cache";
        }
        return mailbox.IsShared
            ? $"Shared mailbox - {mailbox.Address}"
            : $"{mailbox.DisplayName} - {mailbox.Address}";
    }

    private string AccountSearchGroup(string? accountId)
    {
        var account = Accounts.FirstOrDefault(candidate => candidate.AccountId == accountId);
        return account is null ? "Connected account" : $"{account.DisplayName} - {account.EmailAddress}";
    }

    private async Task OpenGlobalSearchResultAsync(GlobalSearchResult result)
    {
        var query = IsGlobalSearchOpen ? SearchText : _workspaceSearchQuery ?? SearchText;
        IsGlobalSearchOpen = false;
        switch (result.Module)
        {
            case "Mail" when result.Value is MailMessage message:
                ShowMailSearchResults(message);
                break;
            case "People":
                ModuleSearchText = SearchQuery.Parse(query).Text;
                await ShowWorkspaceModuleAsync("People");
                break;
            case "Calendar":
                await ShowWorkspaceModuleAsync("Calendar");
                if (CalendarWorkspace is not null && result.Value is CalendarEvent calendarEvent)
                {
                    CalendarWorkspace.SelectedDate = calendarEvent.StartsAt.ToLocalTime();
                }
                break;
            case "To Do":
                await ShowWorkspaceModuleAsync("To Do");
                if (TasksWorkspace is not null)
                {
                    TasksWorkspace.SearchText = SearchQuery.Parse(query).Text;
                    TasksWorkspace.SearchCommand.Execute(null);
                }
                break;
            case "Drive" when result.Value is CloudFile file:
                await OpenGlobalDriveResultsAsync(query, file);
                break;
            case "Notes":
                await ShowWorkspaceModuleAsync("Notes");
                if (NotesWorkspace is not null)
                {
                    NotesWorkspace.SearchText = SearchQuery.Parse(query).Text;
                    await ((AsyncCommand)NotesWorkspace.SearchCommand).ExecuteAsync();
                }
                break;
        }
    }

    private async Task SubmitGlobalSearchAsync()
    {
        if (!IsGlobalSearchOpen || _isGlobalSearchDebouncing)
        {
            await StartGlobalSearchAsync(debounce: false, forceOpen: true);
            return;
        }
        if (IsGlobalSearchRunning || GlobalSearchResults.FirstOrDefault(result => result.Value is not null) is not { } first)
        {
            return;
        }
        switch (first.Module)
        {
            case "Mail":
                await OpenAllGlobalMailResultsAsync();
                break;
            case "Drive":
                await OpenGlobalDriveResultsAsync(SearchText);
                break;
            default:
                var results = GlobalSearchResults
                    .Where(result => result.Module == first.Module && result.Value is not null)
                    .ToArray();
                IsGlobalSearchOpen = false;
                await ShowWorkspaceModuleAsync(first.Module, results);
                break;
        }
    }

    private async Task OpenGlobalDriveResultsAsync(string query, CloudFile? file = null, bool accountOnly = false)
    {
        if (_workspaceProvider is null || !CanOpenWorkspaceModule()) return;

        var terms = SearchQuery.Parse(query).Text;
        var drive = GetOrCreateDriveWorkspace(_workspaceProvider);
        var filter = accountOnly && file is not null
            ? drive.AccountFilters.FirstOrDefault(item => item.Account is { } account &&
                account.AccountId == file.AccountId &&
                (file.AccountProviderId is null || account.ProviderId == file.AccountProviderId))
            : null;
        if (accountOnly && filter is null) return;

        IsGlobalSearchOpen = false;
        drive.ShowGlobalSearchResults(terms, _latestDriveSearchResults, accountOnly ? null : file, filter);
        await ShowWorkspaceModuleAsync("Drive");
    }

    private Task OpenAllGlobalMailResultsAsync()
    {
        ShowMailSearchResults(null);
        return Task.CompletedTask;
    }

    private Task CloseGlobalSearchAsync()
    {
        IsGlobalSearchOpen = false;
        return Task.CompletedTask;
    }

    private Task ClearGlobalSearchAsync()
    {
        SearchText = "";
        IsGlobalSearchOpen = false;
        return Task.CompletedTask;
    }

    private async Task OpenGlobalSearchGroupAsync(GlobalSearchResult result)
    {
        if (result.Value is CloudFile file)
        {
            await OpenGlobalDriveResultsAsync(SearchText, file, accountOnly: true);
            return;
        }
        if (result.Module != "Mail")
        {
            await OpenGlobalSearchResultAsync(result);
            return;
        }

        var messages = _latestMailSearchResults
            .Where(message => string.Equals(
                SearchGroupFor(message), result.AccountGroup, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        ShowMailSearchResults(messages.FirstOrDefault(), messages);
    }

    private void ShowMailSearchResults(
        MailMessage? selected,
        IReadOnlyList<MailMessage>? results = null)
    {
        MessageListContextVersion++;
        _messageLoadCancellation?.Cancel();
        ++_messageLoadVersion;
        _messagePageCursor = null;
        _messagePageBoundary = null;
        IsLoadingMessages = false;
        IsGlobalSearchOpen = false;
        IsSettingsOpen = false;
        ActiveModule = "Mail";
        IsDraftsView = false;
        SetSelectedFolder(null);
        _displayedMailMailboxIds = _latestMailMailboxIds;
        _displayedMailAccount = _latestMailAccount;
        _displayedMailQuery = _latestMailQuery;
        _displayedMailFolders = results is null ? _latestMailFolders
            : _latestMailFolders.Where(folder => results.Any(message => message.MailboxId == folder.MailboxId)).ToArray();
        _mailSearchSummary = $"Query: {_latestMailQuery?.Serialize()}\nAccount: {(_latestMailQuery?.Values("account").Count > 0 ? string.Join(", ", _latestMailQuery.Values("account")) : "All linked accounts")}\nFolder: {(_latestMailQuery?.Values("in").Count > 0 ? string.Join(", ", _latestMailQuery.Values("in")) : "All searchable folders")}\nArchives: {(_latestMailQuery?["archives"] == "true" ? "included" : "excluded unless explicitly selected")}";
        if (results is not null && selected is not null)
        {
            _mailSearchSummary += $"\nShowing group: {SearchGroupFor(selected)}";
            _displayedMailAccount = new SearchAccountFilter(SearchGroupFor(selected), null, selected.MailboxId);
        }
        RaisePropertyChanged(nameof(SearchResultSummary));
        IsSearchResultsView = true;
        Replace(Messages, (results ?? _latestMailSearchResults)
            .Select(message => _store is null || message.Body is null ? message : message with { Body = null })
            .OrderByDescending(static message => message.ReceivedAt)
            .ThenByDescending(static message => message.ProviderId, StringComparer.Ordinal));
        SelectedMessages.Clear();
        SelectedMessage = selected is not null && Messages.Any(candidate => SameMessage(candidate, selected))
            ? selected
            : Messages.FirstOrDefault();
        RaisePropertyChanged(nameof(CurrentFolderName));
        RaisePropertyChanged(nameof(HasMoreMessages));
        ((AsyncCommand)LoadMoreMessagesCommand).Refresh();
        RaiseMessageState();
    }

    private async Task ClearSearchResultsAsync()
    {
        IsSearchResultsView = false;
        SearchText = "";
        await ShowUnifiedInboxAsync();
    }

    private Task FocusSearchAsync()
    {
        SearchFocusRequested?.Invoke();
        return Task.CompletedTask;
    }

    private int _messageLoadVersion;
    internal int MessageListContextVersion { get; private set; }
    private CancellationTokenSource? _messageLoadCancellation;
    private bool _isLoadingMessages;
    public bool IsLoadingMessages
    {
        get => _isLoadingMessages;
        private set
        {
            if (SetProperty(ref _isLoadingMessages, value)) RaisePropertyChanged(nameof(ShowEmptyState));
        }
    }
    private async Task LoadMessagesAsync(bool showLoading = true)
    {
        var loadVersion = ++_messageLoadVersion;
        _messageLoadCancellation?.Cancel();
        _messageLoadCancellation?.Dispose();
        var cancellation = _messageLoadCancellation = new CancellationTokenSource();
        var token = cancellation.Token;
        if (showLoading)
        {
            MessageListContextVersion++;
            _messagePageBoundary = null;
            IsLoadingMessages = true;
        }
        try
        {
            var contextVersion = MessageListContextVersion;
            var requestedFolder = _selectedFolder;
            var requestedModule = ActiveModule;
            if (_store is null)
            {
                return;
            }
            if (IsSearchResultsView && _displayedMailQuery is { } displayedQuery)
            {
                _messagePageCursor = null;
                _messagePageBoundary = null;
                var found = await _store.SearchFilteredMailAsync(displayedQuery, _displayedMailFolders, 500, token,
                    _displayedMailAccount?.AccountId, _displayedMailAccount?.MailboxId, includeUnknownFolders: displayedQuery.Values("in").Count == 0 && displayedQuery.Values("notin").Count == 0, knownFolders: Folders.Select(folder => new MailFolderKey(folder.MailboxId, folder.ProviderId)).ToArray(), allowedMailboxIds: _displayedMailMailboxIds);
                if (loadVersion != _messageLoadVersion || contextVersion != MessageListContextVersion) return;
                ReconcileMessages(found);
                RaiseMessageState();
                RaisePropertyChanged(nameof(HasMoreMessages));
                return;
            }

            IReadOnlyList<MailFolderKey> requestedFolders = requestedFolder is not null
                ? [new(requestedFolder.MailboxId, requestedFolder.ProviderId)]
                : Folders.Where(static folder => folder.WellKnownName == "inbox")
                    .Select(static folder => new MailFolderKey(folder.MailboxId, folder.ProviderId))
                    .ToArray();
            var filter = requestedFolder is null ? _unifiedFilter : MailMessageFilter.All;
            var through = !showLoading && !IsLoadingMessages ? _messagePageBoundary : null;
            var page = await _store.GetMessagesPageAsync(requestedFolders, cancellationToken: token, filter: filter);
            var messages = page.Messages;
            var boundary = page.LastCursor;
            if (through is not null && page.NextCursor is not null)
            {
                const int refreshPageSize = 500;
                var loaded = messages.ToList();
                while (page.NextCursor is { } cursor)
                {
                    page = await _store.GetMessagesPageAsync(requestedFolders, cursor,
                        pageSize: refreshPageSize, cancellationToken: token, filter: filter, through: through);
                    loaded.AddRange(page.Messages);
                    boundary = page.LastCursor ?? boundary;
                    if (page.Messages.Count < refreshPageSize) break;
                }
                messages = loaded;
            }
            if (loadVersion != _messageLoadVersion || contextVersion != MessageListContextVersion ||
                requestedFolder != _selectedFolder || requestedModule != ActiveModule) return;
            _messagePageFolders = requestedFolders;
            _messagePageCursor = page.NextCursor;
            _messagePageBoundary = boundary;
            ReconcileMessages(messages);
            RaiseMessageState();
            RaisePropertyChanged(nameof(HasMoreMessages));
            ((AsyncCommand)LoadMoreMessagesCommand).Refresh();
            IsLoadingMessages = false;
            _ = RepairMissingSubjectsAsync(messages);
            if (requestedFolder is null) _ = RefreshUnifiedCountsAsync(token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            if (loadVersion == _messageLoadVersion) IsLoadingMessages = false;
        }
    }

    private async Task RefreshDisplayedMessagesAsync()
    {
        await _messagePagingGate.WaitAsync();
        try
        {
            if (IsMailModule && !IsGlobalSearchOpen && !IsSearchResultsView && !IsLoadingMessages)
                await LoadMessagesAsync(showLoading: false);
        }
        finally { _messagePagingGate.Release(); }
    }

    private async Task LoadMoreMessagesAsync()
    {
        if (_store is null || _messagePageCursor is null || _isLoadingMoreMessages)
        {
            return;
        }
        _isLoadingMoreMessages = true;
        var contextVersion = MessageListContextVersion;
        ((AsyncCommand)LoadMoreMessagesCommand).Refresh();
        await _messagePagingGate.WaitAsync();
        try
        {
            if (contextVersion != MessageListContextVersion || _messagePageCursor is not { } cursor) return;
            var loadVersion = _messageLoadVersion;
            var requestedFolder = _selectedFolder;
            var requestedModule = ActiveModule;
            var filter = requestedFolder is null ? _unifiedFilter : MailMessageFilter.All;
            var page = await _store.GetMessagesPageAsync(_messagePageFolders, cursor, filter: filter);
            if (loadVersion != _messageLoadVersion || contextVersion != MessageListContextVersion ||
                requestedFolder != _selectedFolder || requestedModule != ActiveModule) return;
            _messagePageCursor = page.NextCursor;
            _messagePageBoundary = page.LastCursor ?? _messagePageBoundary;
            ReconcileMessages(Messages.Concat(page.Messages).DistinctBy(MessageKey).ToArray());
            RaiseMessageState();
            RaisePropertyChanged(nameof(HasMoreMessages));
        }
        finally
        {
            _isLoadingMoreMessages = false;
            _messagePagingGate.Release();
            ((AsyncCommand)LoadMoreMessagesCommand).Refresh();
        }
    }

    private async Task RepairMissingSubjectsAsync(IEnumerable<MailMessage> messages)
    {
        if (_provider is null || _store is null)
        {
            return;
        }

        foreach (var stale in messages.Where(static message => message.Subject == "(no subject)"))
        {
            var key = $"{stale.MailboxId}:{stale.ProviderId}";
            if (!_subjectRepairAttempts.Add(key) ||
                !TryGetMessageContext(stale, out var account, out var mailbox))
            {
                continue;
            }

            try
            {
                var hydrated = await _provider.GetMessageAsync(account, mailbox, stale.ProviderId);
                if (hydrated.Subject == "(no subject)")
                {
                    continue;
                }

                var repaired = stale with { Subject = hydrated.Subject };
                await _store.ApplySyncPageAsync(
                    $"manual:{mailbox.Id}",
                    new MailSyncPage([repaired], null, false));
                var displayed = Messages.FirstOrDefault(message => SameMessage(message, stale));
                if (displayed is not null)
                {
                    ApplyMessageUpdate(displayed, repaired);
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                _subjectRepairAttempts.Remove(key);
                // A legitimate subjectless message should not disrupt navigation or sync.
            }
        }
    }

    private async Task LoadFoldersAsync()
    {
        if (_store is null)
        {
            return;
        }

        var mailboxes = Mailboxes.ToDictionary(static mailbox => mailbox.Id);
        var refreshed = (await _store.GetFoldersAsync()).Select(folder => new MailFolderItem(
            folder,
            mailboxes.TryGetValue(folder.MailboxId, out var mailbox) ? mailbox.DisplayName : folder.MailboxId))
            .ToArray();
        var structureChanged =
            Folders.Count != refreshed.Length ||
            FolderGroups.Count != Mailboxes.Count ||
            !Folders.Zip(refreshed).All(static pair =>
                pair.First.MailboxId == pair.Second.MailboxId &&
                pair.First.ProviderId == pair.Second.ProviderId &&
                pair.First.ParentProviderId == pair.Second.ParentProviderId) ||
            !FolderGroups.Select(static group => group.Mailbox.Id)
                .SequenceEqual(OrderedMailboxes.Select(static mailbox => mailbox.Id));
        var filtersChanged = structureChanged;
        if (structureChanged)
        {
            var selectedFolderId = _selectedFolder?.ProviderId;
            var selectedMailboxId = _selectedFolder?.MailboxId;
            Replace(Folders, refreshed);
            SetSelectedFolder(Folders.FirstOrDefault(folder =>
                folder.ProviderId == selectedFolderId && folder.MailboxId == selectedMailboxId));
            var expanded = FolderGroups.ToDictionary(group => group.Mailbox.Id, group => group.IsExpanded);
            Replace(FolderGroups, OrderedMailboxes.Select(mailbox => new MailboxFolderGroup(
                mailbox,
                BuildFolderTree(Folders.Where(folder => folder.MailboxId == mailbox.Id)))
                { IsExpanded = expanded.GetValueOrDefault(mailbox.Id, !_collapsedMailboxes.Contains(mailbox.Id)) }));
        }
        else
        {
            for (var index = 0; index < Folders.Count; index++)
            {
                filtersChanged |= Folders[index].Update(refreshed[index].Folder, refreshed[index].MailboxDisplayName);
            }
        }
        if (filtersChanged && !IsGlobalSearchOpen && !IsSearchResultsView)
        {
            RebuildSearchFilters();
        }
    }

    private static IReadOnlyList<MailFolderNode> BuildFolderTree(IEnumerable<MailFolderItem> source)
    {
        var folders = source.ToArray();
        var ids = folders.Select(static folder => folder.ProviderId).ToHashSet(StringComparer.Ordinal);
        var children = folders.ToLookup(static folder => folder.ParentProviderId, StringComparer.Ordinal);

        MailFolderNode Build(MailFolderItem folder) =>
            new(folder, children[folder.ProviderId].Select(Build).ToArray());

        return folders
            .Where(folder => folder.ParentProviderId is null || !ids.Contains(folder.ParentProviderId))
            .Select(Build)
            .ToArray();
    }

    private void SetSelectedFolder(MailFolderItem? folder)
    {
        if (ReferenceEquals(_selectedFolder, folder))
        {
            return;
        }
        if ((_selectedFolder?.MailboxId, _selectedFolder?.ProviderId) != (folder?.MailboxId, folder?.ProviderId))
        {
            MessageListContextVersion++;
            _messagePageBoundary = null;
        }
        if (_selectedFolder is not null) _selectedFolder.IsSelected = false;
        _selectedFolder = folder;
        if (_selectedFolder is not null) _selectedFolder.IsSelected = true;
        RaisePropertyChanged(nameof(CurrentFolderName));
        RaisePropertyChanged(nameof(IsUnifiedInbox));
        RaisePropertyChanged(nameof(IsUnifiedSection));
        RaisePropertyChanged(nameof(IsPinnedView));
        RaisePropertyChanged(nameof(IsFlaggedView));
    }

    private async Task ShowUnifiedInboxAsync()
    {
        IsSettingsOpen = false;
        ActiveModule = "Mail";
        IsDraftsView = false;
        IsSearchResultsView = false;
        _unifiedFilter = MailMessageFilter.All;
        SetSelectedFolder(null);
        Messages.Clear();
        SelectedMessage = null;
        RaisePropertyChanged(nameof(CurrentFolderName));
        RaisePropertyChanged(nameof(IsUnifiedInbox));
        await LoadMessagesAsync();
    }

    private async Task ShowUnifiedFilterAsync(MailMessageFilter filter)
    {
        IsSettingsOpen = false;
        ActiveModule = "Mail";
        IsDraftsView = false;
        IsSearchResultsView = false;
        _unifiedFilter = filter;
        SetSelectedFolder(null);
        Messages.Clear();
        SelectedMessage = null;
        RaisePropertyChanged(nameof(CurrentFolderName));
        RaisePropertyChanged(nameof(IsUnifiedInbox));
        RaisePropertyChanged(nameof(IsPinnedView));
        RaisePropertyChanged(nameof(IsFlaggedView));
        await LoadMessagesAsync();
    }

    private async Task SelectFolderAsync(MailFolderItem folder)
    {
        if (string.Equals(folder.WellKnownName, "outbox", StringComparison.OrdinalIgnoreCase))
        {
            await ShowDraftListAsync(DraftListFilter.Outbox, folder);
            return;
        }
        if (IsDraftFolder(folder))
        {
            await ShowDraftListAsync(DraftListFilter.All, folder);
            return;
        }
        IsSettingsOpen = false;
        ActiveModule = "Mail";
        IsDraftsView = false;
        _draftMailboxId = null;
        IsSearchResultsView = false;
        _unifiedFilter = MailMessageFilter.All;
        SetSelectedFolder(folder);
        Messages.Clear();
        SelectedMessage = null;
        RaisePropertyChanged(nameof(CurrentFolderName));
        RaisePropertyChanged(nameof(IsUnifiedInbox));
        await LoadMessagesAsync();
    }

    private Task ShowDraftsAsync()
        => ShowDraftListAsync(DraftListFilter.All);

    private Task ShowDraftListAsync(DraftListFilter filter, MailFolderItem? folder = null)
    {
        IsSettingsOpen = false;
        ActiveModule = "Mail";
        IsDraftsView = true;
        IsSearchResultsView = false;
        _draftListFilter = filter;
        _draftMailboxId = folder?.MailboxId;
        SelectedMessage = null;
        SetSelectedFolder(folder);
        RebuildVisibleDrafts();
        RaisePropertyChanged(nameof(IsAllDraftsView));
        RaisePropertyChanged(nameof(IsOutboxView));
        RaisePropertyChanged(nameof(ShowDraftRows));
        RaisePropertyChanged(nameof(DraftEmptyTitle));
        RaisePropertyChanged(nameof(DraftEmptyDescription));
        RaisePropertyChanged(nameof(IsSyncIssuesView));
        RaisePropertyChanged(nameof(IsDraftConflictsView));
        RaisePropertyChanged(nameof(CurrentFolderName));
        return Task.CompletedTask;
    }

    private static bool IsDraftFolder(MailFolderItem folder) =>
        string.Equals(folder.WellKnownName, "drafts", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(folder.DisplayName, "Drafts", StringComparison.OrdinalIgnoreCase);

    private bool CanOpenWorkspaceModule() =>
        _workspaceProvider is not null &&
        Accounts.Any(static account => (account.Capabilities & WorkspaceCapabilities) != 0);

    private Task RefreshWorkspaceAsync() => IsMailModule
        ? Task.CompletedTask
        : IsCalendarModule
            ? CalendarWorkspace is null ? LoadCalendarWorkspaceAsync() : ((AsyncCommand)CalendarWorkspace.RefreshCommand).ExecuteAsync()
            : IsFilesModule
                ? DriveWorkspace is null ? LoadDriveWorkspaceAsync() : ((AsyncCommand)DriveWorkspace.RefreshCommand).ExecuteAsync()
            : IsNotesModule
                ? NotesWorkspace is null ? LoadNotesWorkspaceAsync() : ((AsyncCommand)NotesWorkspace.RefreshCommand).ExecuteAsync()
            : IsTasksModule
                ? TasksWorkspace is null ? LoadTasksWorkspaceAsync() : ((AsyncCommand)TasksWorkspace.RefreshCommand).ExecuteAsync()
            : LoadPeopleAsync();

    private async Task ShowWorkspaceModuleAsync(string module, IReadOnlyList<GlobalSearchResult>? searchResults = null)
    {
        if (_workspaceProvider is null || !CanOpenWorkspaceModule())
        {
            return;
        }

        IsSettingsOpen = false;
        ActiveModule = module;
        _workspaceSearchQuery = searchResults is null ? null : SearchText;
        WorkspaceSearchResults = searchResults ?? [];
        if (module == "Calendar")
        {
            Error = null;
            Status = "Loading Calendar...";
            try
            {
                await LoadCalendarWorkspaceAsync();
                Status = BusyActions.Any(action => action.NeedsSendReview || action.Error is not null)
                    ? "Mail synced — review actions in Busy" : "Up to date";
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                Error = exception.Message;
                Status = "Calendar could not be loaded";
            }
            return;
        }
        if (module == "Notes")
        {
            Error = null;
            Status = "Loading Notes...";
            try
            {
                await LoadNotesWorkspaceAsync();
                Status = BusyActions.Any(action => action.NeedsSendReview || action.Error is not null)
                    ? "Mail synced — review actions in Busy" : "Up to date";
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                Error = exception.Message;
                Status = "Notes could not be loaded";
            }
            return;
        }
        if (module == "Drive")
        {
            Error = null;
            Status = "Loading Drive...";
            try
            {
                await LoadDriveWorkspaceAsync();
                Status = BusyActions.Any(action => action.NeedsSendReview || action.Error is not null)
                    ? "Mail synced — review actions in Busy" : "Up to date";
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                Error = exception.Message;
                Status = "Drive could not be loaded";
            }
            return;
        }
        if (module == "To Do")
        {
            Error = null;
            Status = "Loading To Do...";
            try
            {
                await LoadTasksWorkspaceAsync();
                Status = BusyActions.Any(action => action.NeedsSendReview || action.Error is not null)
                    ? "Mail synced — review actions in Busy" : "Up to date";
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                Error = exception.Message;
                Status = "To Do could not be loaded";
            }
            return;
        }

        if (module == "People")
        {
            await OpenPeopleAsync();
            return;
        }
        IsWorkspaceLoading = true;
        RefreshWorkspaceCommands();
        Error = null;
        Status = $"Loading {module}...";
        try
        {
            switch (module)
            {
                case "People":
                    if (_loadedPeopleQuery != ModuleSearchText || People.Count == 0)
                    {
                        await LoadPeopleAsync();
                    }
                    break;
            }
            Status = "Up to date";
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Error = exception.Message;
            Status = $"{module} could not be loaded";
        }
        finally
        {
            IsWorkspaceLoading = false;
            RaisePropertyChanged(nameof(IsWorkspaceEmpty));
            RefreshWorkspaceCommands();
        }
    }

    private readonly Dictionary<string, Task> _workspaceLoads = [];
    private Task LoadWorkspaceOnceAsync(string module, Func<Task> load)
    {
        if (_workspaceLoads.TryGetValue(module, out var pending) && !pending.IsCompleted) return pending;
        return _workspaceLoads[module] = load();
    }

    private Task LoadCalendarWorkspaceAsync() => LoadWorkspaceOnceAsync("Calendar", LoadCalendarWorkspaceCoreAsync);

    private async Task LoadCalendarWorkspaceCoreAsync()
    {
        if (_workspaceProvider is null)
        {
            return;
        }

        if (CalendarWorkspace is null)
        {
            CalendarWorkspace = new CalendarWorkspaceViewModel(
                _workspaceProvider, AccountsWith(ProviderCapabilities.Calendar), store: _store);
            CalendarWorkspace.EventsChanged += () => _ = RefreshNextCalendarEventAsync();
        }
        await CalendarWorkspace.UpdateAccountsAsync(AccountsWith(ProviderCapabilities.Calendar));
    }

    private Task OpenNextCalendarEventAsync()
    {
        if (NextCalendarEvent is { } source)
        {
            CalendarEventDetailsRequested?.Invoke(source);
        }
        return Task.CompletedTask;
    }

    private async Task RefreshNextCalendarEventAsync()
    {
        if (_store is null)
        {
            NextCalendarEvent = null;
            return;
        }
        try
        {
            var calendarEvent = await _store.GetNextCalendarEventAsync(DateTimeOffset.Now);
            NextCalendarEvent = calendarEvent?.AccountId is { Length: > 0 } accountId
                ? await GetCachedCalendarEventSourceAsync(new(
                    accountId, calendarEvent.CalendarId, calendarEvent.ProviderId))
                : null;
            await RefreshDayAgendaAsync();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            NextCalendarEvent = null;
        }
    }

    private async Task RefreshUnifiedCountsAsync(CancellationToken cancellationToken)
    {
        if (_store is null)
        {
            return;
        }
        var inboxFolders = Folders.Where(static folder => folder.WellKnownName == "inbox")
            .Select(static folder => new MailFolderKey(folder.MailboxId, folder.ProviderId))
            .ToArray();
        MailMessageFilterCounts counts;
        try
        {
            counts = await _store.GetMessageFilterCountsAsync(inboxFolders, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { return; }
        catch (Exception exception)
        {
            if (!cancellationToken.IsCancellationRequested) Error = exception.Message;
            return;
        }
        if (cancellationToken.IsCancellationRequested) return;
        _unifiedMessageCount = counts.All;
        _pinnedMessageCount = counts.Pinned;
        _flaggedMessageCount = counts.Flagged;
        RaisePropertyChanged(nameof(UnifiedMessageCountText));
        RaisePropertyChanged(nameof(PinnedMessageCount));
        RaisePropertyChanged(nameof(FlaggedMessageCount));
        RaisePropertyChanged(nameof(PinnedMessageCountText));
        RaisePropertyChanged(nameof(FlaggedMessageCountText));
    }

    private Task LoadNotesWorkspaceAsync() => LoadWorkspaceOnceAsync("Notes", LoadNotesWorkspaceCoreAsync);

    private async Task LoadNotesWorkspaceCoreAsync()
    {
        if (_workspaceProvider is null)
        {
            return;
        }

        NotesWorkspace ??= new NotesWorkspaceViewModel(
            _workspaceProvider, AccountsWith(ProviderCapabilities.Notes), _renderer, _store);
        await NotesWorkspace.UpdateAccountsAsync(AccountsWith(ProviderCapabilities.Notes));
    }

    private Task LoadDriveWorkspaceAsync() => LoadWorkspaceOnceAsync("Drive", LoadDriveWorkspaceCoreAsync);

    private async Task LoadDriveWorkspaceCoreAsync()
    {
        if (_workspaceProvider is null)
        {
            return;
        }

        var drive = GetOrCreateDriveWorkspace(_workspaceProvider);
        await drive.UpdateAccountsAsync(AccountsWith(ProviderCapabilities.Files));
        await drive.InitializeAsync();
    }

    private DriveWorkspaceViewModel GetOrCreateDriveWorkspace(IWorkspaceProvider provider)
    {
        if (DriveWorkspace is { } existing)
        {
            return existing;
        }
        var drive = new DriveWorkspaceViewModel(provider, AccountsWith(ProviderCapabilities.Files), _store);
        drive.ItemChosen += HandleDriveItemChosen;
        drive.LinkChosen += HandleDriveLinkChosen;
        DriveWorkspace = drive;
        return drive;
    }

    private Task LoadTasksWorkspaceAsync() => LoadWorkspaceOnceAsync("Tasks", LoadTasksWorkspaceCoreAsync);

    private async Task LoadTasksWorkspaceCoreAsync()
    {
        if (_workspaceProvider is null)
        {
            return;
        }

        TasksWorkspace ??= new TasksWorkspaceViewModel(
            _workspaceProvider, AccountsWith(ProviderCapabilities.Tasks), _store);
        await TasksWorkspace.UpdateAccountsAsync(AccountsWith(ProviderCapabilities.Tasks));
    }

    private async Task RefreshOwnedWorkspaceAccountsIfCreatedAsync()
    {
        if (CalendarWorkspace is not null)
        {
            await CalendarWorkspace.UpdateAccountsAsync(AccountsWith(ProviderCapabilities.Calendar));
        }
        if (NotesWorkspace is not null)
        {
            await NotesWorkspace.UpdateAccountsAsync(AccountsWith(ProviderCapabilities.Notes));
        }
        if (DriveWorkspace is not null)
        {
            await DriveWorkspace.UpdateAccountsAsync(AccountsWith(ProviderCapabilities.Files));
        }
        if (TasksWorkspace is not null)
        {
            await TasksWorkspace.UpdateAccountsAsync(AccountsWith(ProviderCapabilities.Tasks));
        }
    }

    internal Task RefreshConnectedAccountsAsync() =>
        RefreshOwnedWorkspaceAccountsIfCreatedAsync();

    private void HandleDriveItemChosen(DriveProviderSelection selection) =>
        _ = AttachDriveItemAsync(selection);

    private void HandleDriveLinkChosen(DriveProviderSelection selection)
    {
        if (selection.Item.WebUrl is null)
        {
            Error = "Drive did not provide a sharing link for this file.";
            return;
        }

        var mailbox = Mailboxes.FirstOrDefault(candidate =>
            candidate.AccountId == selection.Account.AccountId && !candidate.IsShared) ??
            Mailboxes.FirstOrDefault(candidate => candidate.AccountId == selection.Account.AccountId);
        ComposeRequested?.Invoke(new ComposeRequest(
            Body: $"<p><a href='{WebUtility.HtmlEncode(selection.Item.WebUrl.AbsoluteUri)}'>{WebUtility.HtmlEncode(selection.Item.Name)}</a></p>",
            AccountId: selection.Account.AccountId,
            MailboxId: mailbox?.Id,
            IsHtml: true));
    }

    internal async Task AttachDriveItemAsync(
        DriveProviderSelection selection,
        CancellationToken cancellationToken = default)
    {
        if (_workspaceProvider is null)
        {
            Error = "Drive is unavailable.";
            return;
        }
        if (selection.Item.IsFolder)
        {
            Error = "Folders cannot be attached to a message.";
            return;
        }
        if (selection.Item.Size > DraftAttachment.MaximumSizeBytes)
        {
            Error = $"'{selection.Item.Name}' is larger than the 150 MB Microsoft Graph attachment limit.";
            return;
        }

        var account = Accounts.FirstOrDefault(candidate =>
            candidate.ProviderId == selection.Account.ProviderId &&
            candidate.AccountId == selection.Account.AccountId);
        var mailbox = Mailboxes.FirstOrDefault(candidate =>
            candidate.AccountId == selection.Account.AccountId &&
            !candidate.IsShared) ??
            Mailboxes.FirstOrDefault(candidate => candidate.AccountId == selection.Account.AccountId);
        if (account is null || mailbox is null ||
            selection.Item.AccountId != selection.Account.AccountId ||
            selection.Item.AccountProviderId != selection.Account.ProviderId)
        {
            Error = "The drive file's owning account is no longer available.";
            return;
        }

        var linkedCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var previous = Interlocked.Exchange(ref _driveAttachmentCancellation, linkedCancellation);
        previous?.Cancel();
        Error = null;
        Status = $"Downloading {selection.Item.Name} from Drive...";
        try
        {
            await using var content = new LimitedMemoryStream(DraftAttachment.MaximumSizeBytes);
            await _workspaceProvider.DownloadFileAsync(
                account,
                selection.Item,
                content,
                linkedCancellation.Token);
            linkedCancellation.Token.ThrowIfCancellationRequested();
            ComposeRequested?.Invoke(new ComposeRequest(
                AccountId: account.AccountId,
                MailboxId: mailbox.Id,
                Attachments:
                [
                    new DraftAttachment(
                        selection.Item.Name,
                        selection.Item.ContentType ?? "application/octet-stream",
                        content.ToArray())
                ]));
            Status = "Drive file attached";
        }
        catch (OperationCanceledException) when (linkedCancellation.IsCancellationRequested)
        {
            if (ReferenceEquals(_driveAttachmentCancellation, linkedCancellation))
            {
                Status = "Drive attachment download cancelled";
            }
        }
        catch (Exception exception)
        {
            Error = $"'{selection.Item.Name}' could not be attached: {exception.Message}";
            Status = "Drive attachment failed";
        }
        finally
        {
            Interlocked.CompareExchange(ref _driveAttachmentCancellation, null, linkedCancellation);
            linkedCancellation.Dispose();
        }
    }

    private void RefreshWorkspaceCommands()
    {
        ((AsyncCommand)ShowCalendarCommand).Refresh();
        ((AsyncCommand)ShowContactsCommand).Refresh();
        ((AsyncCommand)ShowTasksCommand).Refresh();
        ((AsyncCommand)ShowFilesCommand).Refresh();
        ((AsyncCommand)ShowNotesCommand).Refresh();
        ((AsyncCommand)RefreshWorkspaceCommand).Refresh();
        ((AsyncCommand)SearchWorkspaceCommand).Refresh();
        RefreshContactCommands();
    }

    public bool PeopleCardView
    {
        get => _peopleCardView;
        set
        {
            if (SetProperty(ref _peopleCardView, value))
            {
                RaisePropertyChanged(nameof(PeopleTableView));
                if (value) RebuildPeopleCardRows();
            }
        }
    }
    public ObservableCollection<PeopleCardRow> PeopleCardRows { get; } = [];
    private int _peopleCardColumns = 3;
    internal void SetPeopleViewportWidth(double width)
    {
        var columns = Math.Clamp((int)(Math.Max(0, width) / 290), 1, 4);
        if (_peopleCardColumns == columns) return;
        _peopleCardColumns = columns;
        if (PeopleCardView) RebuildPeopleCardRows();
    }
    private void RebuildPeopleCardRows() => CollectionUpdates.Reconcile(PeopleCardRows,
        People.Chunk(_peopleCardColumns).Select(items => new PeopleCardRow(items, _peopleCardColumns)).ToArray(),
        row => row.People[0].Identity);
    private bool _peopleCardView;
    public bool PeopleTableView => !PeopleCardView;

    internal Task PeopleBackgroundRefresh { get; private set; } = Task.CompletedTask;

    private async Task OpenPeopleAsync()
    {
        _peopleRefreshCount++;
        RaisePeopleProgress();
        try
        {
            RebuildContactOwners();
            if (_loadedPeopleQuery != ModuleSearchText || People.Count == 0)
                await LoadPeopleCoreAsync(ModuleSearchText, cacheOnly: true);
            PeopleBackgroundRefresh = RefreshPeopleInBackgroundAsync();
        }
        finally { _peopleRefreshCount--; RaisePeopleProgress(); }
    }

    private int _peopleRefreshCount;
    public bool IsPeopleRefreshing => _peopleRefreshCount > 0;
    private void RaisePeopleProgress()
    {
        RaisePropertyChanged(nameof(IsPeopleRefreshing));
        RaisePropertyChanged(nameof(IsWorkspaceEmpty));
    }

    private async Task RefreshPeopleInBackgroundAsync()
    {
        _peopleRefreshCount++;
        RaisePeopleProgress();
        try { await LoadPeopleAsync(); }
        catch (Exception error) { PeopleErrorText = error.Message; }
        finally
        {
            _peopleRefreshCount--;
            RaisePeopleProgress();
        }
    }

    private Task? _peopleLoadTask;
    private string? _loadedPeopleQuery;
    private string? _refreshedPeopleQuery;
    private async Task LoadPeopleAsync()
    {
        if (_peopleLoadTask is { IsCompleted: false })
        {
            await _peopleLoadTask;
            if (_refreshedPeopleQuery == ModuleSearchText) return;
        }
        await (_peopleLoadTask = LoadPeopleCoreAsync(ModuleSearchText));
    }

    private async Task LoadPeopleCoreAsync(string query, bool cacheOnly = false)
    {
        if (_workspaceProvider is null)
        {
            return;
        }

        var results = await Task.WhenAll(ContactOwners.ToArray().Select(async owner =>
        {
            try
            {
                if (cacheOnly)
                {
                    var cached = _store is null ? Contacts.Where(contact => contact.AccountId == owner.Account.AccountId && contact.OwnerAddress == owner.OwnerAddress).ToArray()
                        : await _store.GetWorkspaceItemsAsync<ContactInfo>("contact", owner.CacheId, "all");
                    return new AccountContactResult(owner, cached.Where(contact => string.IsNullOrWhiteSpace(query) || Contains(contact.SearchText, query) ||
                        contact.EmailAddresses.Any(email => Contains(email, query))).ToArray(), null);
                }
                var contacts = owner.Mailbox.IsShared
                    ? await _workspaceProvider.SearchSharedContactsAsync(
                        owner.Account, owner.Mailbox.Address, query)
                    : await _workspaceProvider.SearchContactsAsync(owner.Account, query);
                if (_store is not null)
                {
                    if (string.IsNullOrWhiteSpace(query))
                    {
                        await _store.ReplaceWorkspaceItemsAsync(
                            "contact", owner.CacheId, "all", contacts,
                            static item => item.ProviderId,
                            static item => item.SearchText);
                    }
                    else
                    {
                        await _store.UpsertWorkspaceItemsAsync(
                            "contact", owner.CacheId, "all", contacts,
                            static item => item.ProviderId,
                            static item => item.SearchText);
                    }
                }
                return new AccountContactResult(owner, contacts, null);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                return new AccountContactResult(owner, Contacts.Where(contact =>
                    contact.AccountId == owner.Account.AccountId && contact.OwnerAddress == owner.OwnerAddress &&
                    (string.IsNullOrWhiteSpace(query) || Contains(contact.SearchText, query) || contact.EmailAddresses.Any(email => Contains(email, query)))).ToArray(), exception.Message);
            }
        }));
        if (query != ModuleSearchText) return;
        _loadedPeopleQuery = query;
        if (!cacheOnly) _refreshedPeopleQuery = query;
        var saved = results.SelectMany(static result => result.Contacts).ToArray();
        Replace(Contacts, saved);

        IReadOnlyList<DiscoveredPerson> discovered = _store is null
            ? Array.Empty<DiscoveredPerson>()
            : await _store.GetDiscoveredPeopleAsync(query);
        if (query != ModuleSearchText) return;
        var ownAddresses = Accounts.Select(static account => account.EmailAddress)
            .Concat(Mailboxes.Select(static mailbox => mailbox.Address))
            .Select(NormalizeEmail)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var savedAddresses = saved.SelectMany(static contact => contact.EmailAddresses)
            .Select(NormalizeEmail)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var people = saved
            .GroupBy(contact => $"{contact.AccountId}\n{contact.OwnerAddress}\n{contact.ProviderId}", StringComparer.Ordinal)
            .Select(group =>
            {
                var contact = group.First();
                var owner = ContactOwners.FirstOrDefault(candidate =>
                    candidate.Account.AccountId == contact.AccountId &&
                    candidate.OwnerAddress == contact.OwnerAddress);
                return PersonEntry.Saved(contact, owner?.DisplayName ?? "Unknown account");
            })
            .Concat(discovered
                .Where(person => !ownAddresses.Contains(NormalizeEmail(person.EmailAddress)) &&
                    !savedAddresses.Contains(NormalizeEmail(person.EmailAddress)))
                .Select(person => PersonEntry.Discovered(
                    person,
                    string.Join(", ", person.MailboxIds
                        .Select(id => Mailboxes.FirstOrDefault(mailbox => mailbox.Id == id))
                        .Where(static mailbox => mailbox is not null)
                        .Select(static mailbox => mailbox!)
                        .Select(mailbox =>
                        {
                            var account = Accounts.FirstOrDefault(candidate =>
                                candidate.AccountId == mailbox.AccountId);
                            return $"{mailbox.DisplayName} ({account?.EmailAddress ?? mailbox.Address})";
                        })
                        .Distinct(StringComparer.OrdinalIgnoreCase)))))
            .OrderBy(static person => person.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(static person => person.PrimaryEmail, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        CollectionUpdates.Reconcile(People, people, static person => person.Identity);
        if (PeopleCardView) RebuildPeopleCardRows();

        PeopleErrorText = string.Join(Environment.NewLine, results
            .Where(static result => result.Error is not null)
            .Select(result =>
                $"{result.Owner.DisplayName}: {result.Error} Open Settings > Accounts and re-authenticate if access expired."));
        RaisePropertyChanged(nameof(IsWorkspaceEmpty));
        _ = RecipientDirectory.RefreshAsync();
    }

    internal Task<IReadOnlyList<RecipientSuggestion>> SearchRecipientSuggestionsAsync(
        string query, CancellationToken cancellationToken) =>
        RecipientDirectory.SearchAsync(query.Trim(), cancellationToken);

    private async Task<IReadOnlyList<RecipientSuggestion>> LoadRecipientContactsAsync()
    {
        if (_store is null) return [];
        var suggestions = new List<RecipientSuggestion>();
        foreach (var owner in ContactOwners.ToArray())
        {
            var contacts = await _store.GetWorkspaceItemsAsync<ContactInfo>(
                "contact", owner.CacheId, "all");
            suggestions.AddRange(contacts.SelectMany(contact => contact.EmailAddresses.Select(address =>
                new RecipientSuggestion(contact.DisplayName, address, owner.DisplayName))));
        }
        return suggestions;
    }

    private async Task<IReadOnlyList<RecipientSuggestion>> LoadRecipientHistoryAsync()
    {
        if (_store is null || !_store.HasIndexedCorrespondents) return [];
        return (await _store.GetDiscoveredPeopleAsync("", 5000))
            .Select(person => new RecipientSuggestion(person.DisplayName, person.EmailAddress, "Mail history"))
            .ToArray();
    }
    private Task EditContactAsync(PersonEntry person)
    {
        if (person.SavedContact is null)
        {
            OpenNewContactAsync();
            ContactName = person.DisplayName;
            ContactEmails = person.EmailText;
            return Task.CompletedTask;
        }
        _editingContact = person;
        _pendingDeleteContact = null;
        SelectedContactOwner = ContactOwners.FirstOrDefault(owner =>
            owner.Account.AccountId == person.SavedContact.AccountId &&
            owner.OwnerAddress == person.SavedContact.OwnerAddress);
        LoadContactDetails(person.SavedContact.Details);
        ContactName = person.SavedContact.DisplayName;
        ContactEmails = string.Join("; ", person.SavedContact.EmailAddresses);
        IsContactEditorOpen = true;
        RaisePropertyChanged(nameof(IsEditingContact));
        RaisePropertyChanged(nameof(EditingContact));
        RaisePropertyChanged(nameof(IsConfirmingContactDelete));
        RaisePropertyChanged(nameof(IsContactPaneOpen));
        ((AsyncCommand)SaveContactCommand).Refresh();
        return Task.CompletedTask;
    }

    private Task OpenNewContactAsync()
    {
        _editingContact = null;
        _pendingDeleteContact = null;
        SelectedContactOwner = DefaultContactOwner;
        LoadContactDetails(null);
        ContactName = "";
        ContactEmails = "";
        IsContactEditorOpen = true;
        RaisePropertyChanged(nameof(IsEditingContact));
        RaisePropertyChanged(nameof(EditingContact));
        RaisePropertyChanged(nameof(IsConfirmingContactDelete));
        RaisePropertyChanged(nameof(IsContactPaneOpen));
        ((AsyncCommand)SaveContactCommand).Refresh();
        return Task.CompletedTask;
    }

    private Task CancelEditContactAsync()
    {
        _editingContact = null;
        _pendingDeleteContact = null;
        IsContactEditorOpen = false;
        RaisePropertyChanged(nameof(IsEditingContact));
        RaisePropertyChanged(nameof(EditingContact));
        RaisePropertyChanged(nameof(IsConfirmingContactDelete));
        RaisePropertyChanged(nameof(IsContactPaneOpen));
        ((AsyncCommand)SaveContactCommand).Refresh();
        ((AsyncCommand)ConfirmDeleteContactCommand).Refresh();
        return Task.CompletedTask;
    }

    private async Task SaveContactAsync()
    {
        var contact = _editingContact?.SavedContact;
        var owner = SelectedContactOwner;
        var account = owner?.Account;
        if (!IsContactEditorOpen || owner is null || account is null || _workspaceProvider is null || _isContactActionRunning)
        {
            return;
        }

        try
        {
            _isContactActionRunning = true;
            RefreshContactCommands();
            var addresses = ComposeWindowViewModel.ParseRecipients(ContactEmails)
                .Select(static address => address.Address)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            var displayName = ContactDraft.ResolveDisplayName(ContactName, ContactGivenName, ContactSurname);
            if (addresses.Length == 0 && displayName.Length == 0)
            {
                throw new InvalidOperationException("Add a name or email address.");
            }
            var draft = new ContactDraft(account.AccountId, displayName, addresses, owner.OwnerAddress, EditedContactDetails());
            if (contact is null)
            {
                await _workspaceProvider.CreateContactAsync(account, draft);
            }
            else
            {
                await _workspaceProvider.UpdateContactAsync(account, contact.ProviderId, draft);
            }
            _editingContact = null;
            IsContactEditorOpen = false;
            RaisePropertyChanged(nameof(IsEditingContact));
        RaisePropertyChanged(nameof(EditingContact));
            await LoadPeopleAsync();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            PeopleErrorText = $"{owner.DisplayName}: contact could not be saved: {exception.Message}";
        }
        finally
        {
            _isContactActionRunning = false;
            RefreshContactCommands();
        }
    }

    private Task RequestDeleteContactAsync(PersonEntry person)
    {
        if (person.SavedContact is not null)
        {
            _pendingDeleteContact = person;
            IsContactEditorOpen = false;
            RaisePropertyChanged(nameof(IsConfirmingContactDelete));
            RaisePropertyChanged(nameof(IsContactPaneOpen));
            RaisePropertyChanged(nameof(ContactDeleteText));
            ((AsyncCommand)ConfirmDeleteContactCommand).Refresh();
        }
        return Task.CompletedTask;
    }

    private Task CancelDeleteContactAsync()
    {
        _pendingDeleteContact = null;
        RaisePropertyChanged(nameof(IsConfirmingContactDelete));
        RaisePropertyChanged(nameof(IsContactPaneOpen));
        RaisePropertyChanged(nameof(ContactDeleteText));
        ((AsyncCommand)ConfirmDeleteContactCommand).Refresh();
        return Task.CompletedTask;
    }

    private async Task ConfirmDeleteContactAsync()
    {
        var contact = _pendingDeleteContact?.SavedContact;
        var account = contact?.AccountId is null
            ? null
            : Accounts.FirstOrDefault(candidate => candidate.AccountId == contact.AccountId);
        if (contact is null || account is null || _workspaceProvider is null || _isContactActionRunning)
        {
            return;
        }

        try
        {
            _isContactActionRunning = true;
            RefreshContactCommands();
            await _workspaceProvider.DeleteContactAsync(account, contact);
            _pendingDeleteContact = null;
            RaisePropertyChanged(nameof(IsConfirmingContactDelete));
            RaisePropertyChanged(nameof(IsContactPaneOpen));
            RaisePropertyChanged(nameof(ContactDeleteText));
            await LoadPeopleAsync();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            PeopleErrorText = $"{account.EmailAddress}: contact could not be deleted: {exception.Message}";
        }
        finally
        {
            _isContactActionRunning = false;
            RefreshContactCommands();
        }
    }

    private void RefreshContactCommands()
    {
        ((AsyncCommand)SaveContactCommand).Refresh();
        ((AsyncCommand)ConfirmDeleteContactCommand).Refresh();
        ((AsyncCommand)NewContactCommand).Refresh();
    }

    private static string NormalizeEmail(string value) => value.Trim().ToLowerInvariant();

    internal void ReportError(string message) => Error = message;

    internal void ComposeTo(PersonEntry person)
    {
        if (!string.IsNullOrWhiteSpace(person.PrimaryEmail))
        {
            ComposeRequested?.Invoke(new ComposeRequest(To: new MailAddress(person.DisplayName, person.PrimaryEmail).ToString()));
        }
    }

    internal void ViewMailFor(PersonEntry person)
    {
        if (string.IsNullOrWhiteSpace(person.PrimaryEmail))
        {
            return;
        }
        SelectedSearchScope = "Mail";
        SearchText = person.PrimaryEmail;
        SearchCommand.Execute(null);
    }

    private Task ToggleReadAsync() => ToggleReadMessagesAsync(ActionMessages());

    private Task ToggleReadMessagesAsync(IReadOnlyList<MailMessage> messages) =>
        QueueMessageStateChangesAsync(messages, read: messages.Count > 0 ? !messages[0].IsRead : null);

    private bool CanRunSelectedMailAction() =>
        IsMailInteractionContext && ActionMessages().Count > 0 && _provider is not null && !_isMailActionRunning;

    private bool CanReplyToSelectedMessage() =>
        IsMailInteractionContext && ActionMessages().Count == 1;

    private bool CanViewHeaders() =>
        CanReplyToSelectedMessage() && !_isMailActionRunning;

    private bool IsMailInteractionContext => IsMailModule && !IsDraftsView && !IsSettingsOpen && !IsGlobalSearchOpen;

    private IReadOnlyList<MailMessage> ActionMessages()
    {
        if (SelectedMessages.Count <= 1)
        {
            return SelectedMessage is null ? [] : [SelectedMessage];
        }
        var selectedKeys = SelectedMessages.Select(MessageKey).ToHashSet(StringComparer.Ordinal);
        var current = Messages.Where(message => selectedKeys.Contains(MessageKey(message))).ToArray();
        return current.Length > 0
            ? current
            : SelectedMessage is null ? [] : [SelectedMessage];
    }

    private async Task MoveSelectedMessageAsync(
        string destinationFolderId,
        string actionStatus,
        string successStatus)
    {
        await MoveMessagesAsync(ActionMessages(), destinationFolderId, actionStatus, successStatus);
    }

    internal bool CanMoveSelectionToFolder(MailFolderItem? folder)
    {
        var messages = ActionMessages();
        return folder is not null && IsMailInteractionContext && !_isMailActionRunning &&
            messages.Count > 0 && messages.All(message => message.MailboxId == folder.MailboxId);
    }

    internal IReadOnlyList<MailMessage> MoveSelectionSnapshot() =>
        IsMailInteractionContext && !_isMailActionRunning ? ActionMessages().ToArray() : [];

    internal static bool CanMoveMessagesToFolder(IReadOnlyList<MailMessage> messages, MailFolderItem folder) =>
        messages.Count > 0 && messages.All(message => message.MailboxId == folder.MailboxId);

    internal async Task MoveSnapshotToFolderAsync(IReadOnlyList<MailMessage> messages, MailFolderItem folder, Action? accepted = null)
    {
        // The picker keeps the identities selected when it opened, but sync may have
        // replaced their contents (or removed them) while the user chose a folder.
        var current = new List<MailMessage>();
        foreach (var snapshot in messages.DistinctBy(MessageKey))
        {
            var message = await GetCachedMessageAsync(snapshot);
            if (message is not null) current.Add(message);
        }
        var destination = Folders.FirstOrDefault(item => item.MailboxId == folder.MailboxId && item.ProviderId == folder.ProviderId);
        if (destination is not null && CanMoveMessagesToFolder(current, destination))
            await MoveMessagesAsync(current, destination.ProviderId, $"Moving to {destination.DisplayName}...", $"Moved to {destination.DisplayName}", accepted);
    }

    internal Task MoveSelectionToFolderAsync(MailFolderItem folder) =>
        MoveMessagesAsync(
            ActionMessages(),
            folder.ProviderId,
            $"Moving to {folder.DisplayName}...",
            $"Moved to {folder.DisplayName}");

    private async Task MoveMessagesAsync(
        IReadOnlyList<MailMessage> messages,
        string destinationFolderId,
        string actionStatus,
        string successStatus, Action? accepted = null)
    {
        if (messages.Count == 0 || _provider is null || _store is null) return;
        messages = messages.Where(message =>
        {
            var destination = Folders.FirstOrDefault(folder => folder.MailboxId == message.MailboxId &&
                (folder.ProviderId == destinationFolderId || folder.WellKnownName == destinationFolderId))?.ProviderId ?? destinationFolderId;
            var pending = BusyActions.LastOrDefault(action => action.Kind == MailActionKind.Move && ActionMatches(action, message));
            return pending is not null ? pending.DestinationId != destination : message.FolderId != destination;
        }).ToArray();
        if (messages.Count == 0) { Status = "Messages are already in this folder or queued for it"; return; }
        BeginMessageFeedback(messages);
        var feedback = Task.Delay(350);
        Error = null;
        Status = actionStatus;
        try
        {
            foreach (var message in messages)
            {
                if (!TryGetMessageContext(message, out var account, out var mailbox)) continue;
                var destination = Folders.FirstOrDefault(folder => folder.MailboxId == mailbox.Id &&
                    (folder.ProviderId == destinationFolderId || folder.WellKnownName == destinationFolderId))?.Folder
                    ?? new MailFolder(mailbox.Id, destinationFolderId, destinationFolderId, 0, 0);
                var action = await _store.QueueMoveAsync(account, message, destination);
                ShowQueuedAction(action);
                accepted?.Invoke();
            }
            await feedback;
            // Evaluate today's selection, not the selection from before the asynchronous queue writes.
            foreach (var message in messages)
            {
                var displayed = Messages.FirstOrDefault(candidate => SameMessage(candidate, message));
                var actualDestination = Folders.FirstOrDefault(folder => folder.MailboxId == message.MailboxId &&
                    (folder.ProviderId == destinationFolderId || folder.WellKnownName == destinationFolderId))?.ProviderId ?? destinationFolderId;
                // A body hydration can already contain the optimistic destination while
                // the row still belongs to the source list. Only the actual navigation
                // target determines whether the user has opened the destination folder.
                var destinationIsOpen = _selectedFolder is not null
                    ? _selectedFolder.MailboxId == message.MailboxId && _selectedFolder.ProviderId == actualDestination
                    : IsUnifiedSection && Folders.Any(folder => folder.MailboxId == message.MailboxId &&
                        folder.ProviderId == actualDestination && folder.WellKnownName == "inbox");
                if (destinationIsOpen) continue;
                if (displayed is not null && (displayed.FolderId == message.FolderId || displayed.FolderId == actualDestination))
                {
                    var index = Messages.IndexOf(displayed);
                    var wasCurrent = SameMessage(SelectedMessage, displayed);
                    Messages.Remove(displayed);
                    foreach (var selected in SelectedMessages.Where(item => SameMessage(item, displayed)).ToArray()) SelectedMessages.Remove(selected);
                    if (wasCurrent && (SelectedMessage is null || SameMessage(SelectedMessage, displayed)))
                        SelectedMessage = Messages.Count == 0 ? null : Messages[Math.Min(index, Messages.Count - 1)];
                }
                ConversationThread.Reconcile(ConversationThread.Threads.SelectMany(thread => thread.Messages)
                    .Select(item => item.Message).Where(candidate => !SameMessage(candidate, message)));
            }
            RaiseMessageState();
            Status = successStatus;
            _ = SyncAsync();
        }
        catch (Exception exception) { Error = exception.Message; Status = "Could not queue move"; }
        finally { EndMessageFeedback(messages); }
    }

    private Task ToggleFlagAsync() => ToggleFlagMessagesAsync(ActionMessages());

    private Task ToggleFlagMessagesAsync(IReadOnlyList<MailMessage> messages) =>
        QueueMessageStateChangesAsync(messages, flagged: messages.Count > 0 ? !messages[0].IsFlagged : null);

    private Task TogglePinAsync() => TogglePinMessagesAsync(ActionMessages());
    private Task TogglePinMessagesAsync(IReadOnlyList<MailMessage> messages) =>
        QueueMessageStateChangesAsync(messages, pinned: messages.Count > 0 ? !messages[0].IsPinned : null);

    private void BeginMailAction(string status)
    {
        MailActionStatus = status;
        _isMailActionRunning = true;
        RaisePropertyChanged(nameof(IsMailActionRunning));
        RefreshMailActionCommands();
    }

    private void EndMailAction()
    {
        _isMailActionRunning = false;
        RaisePropertyChanged(nameof(IsMailActionRunning));
        RefreshMailActionCommands();
    }

    private void RefreshMailActionCommands()
    {
        ((AsyncCommand)ReplyCommand).Refresh();
        ((AsyncCommand)ReplyAllCommand).Refresh();
        ((AsyncCommand)ForwardCommand).Refresh();
        ((AsyncCommand)ToggleReadCommand).Refresh();
        ((AsyncCommand)ArchiveCommand).Refresh();
        ((AsyncCommand)DeleteCommand).Refresh();
        ((AsyncCommand)JunkCommand).Refresh();
        ((AsyncCommand)NotJunkCommand).Refresh();
        ((AsyncCommand)ToggleFlagCommand).Refresh();
        ((AsyncCommand)TogglePinCommand).Refresh();
        ((AsyncCommand<MailFolderItem>)MoveToFolderCommand).Refresh();
        ((AsyncCommand)ExportMailCommand).Refresh();
        ((AsyncCommand)ViewHeadersCommand).Refresh();
    }

    public async Task OpenEvidenceLinkAsync(string recordId)
    {
        if (_store is null) return;
        try
        {
            var document = await _store.GetEvidenceDocumentAsync(recordId);
            var record = await _store.GetEvidenceMessageAsync(document?.MessageId ?? recordId);
            if (record is null) { Error = "This BetterMail link is unavailable in this profile."; return; }
            var message = await _store.GetMessageAsync(record.Message.MailboxId, record.Message.ProviderId) ?? record.Message;
            ShowMailSearchResults(message, [message]);
        }
        catch (Exception exception) { Error = $"BetterMail link could not be opened: {exception.Message}"; }
    }

    private Task ExportSelectedMailAsync() => ExportMailAsync(ConversationThread.SelectedMessage?.Message ?? SelectedMessage);

    private async Task ExportMailAsync(MailMessage? message)
    {
        if (message is null || _provider is null || _isMailActionRunning ||
            !TryGetMessageContext(message, out var account, out var mailbox) || SaveRawMailRequested is not { } save) return;
        BeginMailAction("Downloading original message...");
        try
        {
            var bytes = await _provider.GetMimeMessageAsync(account, mailbox, message.ProviderId);
            Status = await save(bytes) ? "Message saved as .eml" : "Message export canceled";
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Error = $"Message export failed: {exception.Message}";
        }
        finally { EndMailAction(); }
    }

    private Task ViewHeadersAsync() =>
        ViewHeadersAsync(ConversationThread.SelectedMessage?.Message ?? SelectedMessage);

    private async Task ViewHeadersAsync(MailMessage? message)
    {
        if (message is null || _provider is null || _isMailActionRunning ||
            !TryGetMessageContext(message, out var account, out var mailbox))
        {
            return;
        }
        BeginMailAction("Loading message headers...");
        try
        {
            Status = "Loading message headers...";
            var headers = await _provider.GetMessageHeadersAsync(account, mailbox, message.ProviderId);
            HeadersRequested?.Invoke(new MailHeadersDocument(message.Subject, headers));
            Status = "Message headers loaded";
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Error = $"Message headers could not be loaded: {exception.Message}";
            Status = "Header loading failed";
        }
        finally
        {
            EndMailAction();
        }
    }

    private async Task MarkReadAfterDelayAsync(
        MailMessage? message,
        int selectionVersion,
        CancellationToken cancellationToken)
    {
        if (message is null || message.IsRead)
        {
            return;
        }

        try
        {
            await _waitForMarkRead(_markReadDelay, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        if (selectionVersion != _selectionVersion || !IsCurrentMessage(message))
        {
            return;
        }

        try
        {
            await UpdateReadStateAsync(message, isRead: true, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            if (IsCurrentMessage(message))
            {
                Error = $"Message could not be marked as read: {exception.Message}";
            }
        }
    }

    private async Task UpdateReadStateAsync(
        MailMessage message,
        bool isRead,
        CancellationToken cancellationToken = default)
    {
        if (_provider is null || _store is null || !TryGetMessageContext(message, out var account, out var mailbox))
        {
            return;
        }

        await _provider.MarkReadAsync(account, mailbox, message.ProviderId, isRead, cancellationToken);
        await _store.UpdateMessageStateAsync(
            message.MailboxId,
            message.ProviderId,
            isRead: isRead,
            cancellationToken: cancellationToken);
        ApplyMessageStateUpdate(message, isRead: isRead);
    }

    private void ApplyMessageStateUpdate(
        MailMessage message,
        bool? isRead = null,
        bool? isFlagged = null,
        bool? isPinned = null)
    {
        var current = IsCurrentMessage(message)
            ? SelectedMessage!
            : Messages.FirstOrDefault(candidate => SameMessage(candidate, message)) ?? message;
        ApplyMessageUpdate(current, current with
        {
            IsRead = isRead ?? current.IsRead,
            IsFlagged = isFlagged ?? current.IsFlagged,
            IsPinned = isPinned ?? current.IsPinned
        });
    }

    private void ApplyMessageUpdate(MailMessage original, MailMessage updated)
    {
        MessageListReconciling?.Invoke();
        IsReconcilingMessages = true;
        try
        {
            var wasSelected = IsCurrentMessage(original);
            var row = _store is not null && updated.Body is not null ? updated with { Body = null } : updated;
            var selectedIndex = SelectedMessages.ToList().FindIndex(message => SameMessage(message, original));
            var index = Messages.ToList().FindIndex(message => SameMessage(message, original));
            if (index >= 0 && !Messages[index].HasSameContent(row))
            {
                Messages[index] = row;
            }
            if (wasSelected)
            {
                SelectedMessage = updated;
            }
            if (selectedIndex >= 0 && !SelectedMessages[selectedIndex].HasSameContent(row))
            {
                SelectedMessages[selectedIndex] = row;
            }
        }
        finally
        {
            IsReconcilingMessages = false;
            MessageListReconciled?.Invoke();
        }
    }

    internal bool IsReconcilingMessages { get; private set; }
    internal event Action? MessageListReconciled;
    internal event Action? MessageListReconciling;

    private void ReconcileMessages(IReadOnlyList<MailMessage> updated)
    {
        var selectedKeys = SelectedMessages.Select(MessageKey).ToHashSet(StringComparer.Ordinal);
        MessageListReconciling?.Invoke();
        IsReconcilingMessages = true;
        try
        {
            updated = updated
                .OrderByDescending(static message => message.ReceivedAt)
                .ThenByDescending(static message => message.ProviderId, StringComparer.Ordinal)
                .ToArray();
            var selected = SelectedMessage;
            var updatedKeys = updated.Select(MessageKey).ToHashSet(StringComparer.Ordinal);
            for (var index = Messages.Count - 1; index >= 0; index--)
            {
                if (!updatedKeys.Contains(MessageKey(Messages[index])))
                {
                    Messages.RemoveAt(index);
                }
            }

            for (var index = 0; index < updated.Count; index++)
            {
                var message = updated[index];
                if (index >= Messages.Count)
                {
                    Messages.Add(message);
                    continue;
                }

                if (!SameMessage(Messages[index], message))
                {
                    var existingIndex = IndexOfMessage(message, index + 1);
                    if (existingIndex < 0)
                    {
                        Messages.Insert(index, message);
                        continue;
                    }

                    Messages.Move(existingIndex, index);
                }

                if (!Messages[index].HasSameContent(message))
                {
                    var wasSelected = SameMessage(selected, message);
                    Messages[index] = message;
                    if (wasSelected)
                    {
                        SelectedMessage = message;
                    }
                }
            }

            var current = selected is null ? null : Messages.FirstOrDefault(message => SameMessage(message, selected));
            SelectedMessage = current ?? Messages.FirstOrDefault();
            CollectionUpdates.Reconcile(SelectedMessages, Messages.Where(message => selectedKeys.Contains(MessageKey(message))).ToArray(), MessageKey);
            RaisePropertyChanged(nameof(MailSelectionText));
            RaisePropertyChanged(nameof(HasMailSelection));
            ((AsyncCommand)ReplyCommand).Refresh();
            ((AsyncCommand)ReplyAllCommand).Refresh();
            ((AsyncCommand)ForwardCommand).Refresh();
            RefreshMailActionCommands();
        }
        finally
        {
            IsReconcilingMessages = false;
            MessageListReconciled?.Invoke();
        }
    }

    private int IndexOfMessage(MailMessage message, int startIndex)
    {
        for (var index = startIndex; index < Messages.Count; index++)
        {
            if (SameMessage(Messages[index], message))
            {
                return index;
            }
        }
        return -1;
    }

    private static string MessageKey(MailMessage message) => $"{message.MailboxId}\n{message.ProviderId}";

    private async Task<IReadOnlyList<MailAttachment>> LoadAttachmentsAsync(
        MailMessage? message,
        CancellationToken cancellationToken = default)
    {
        var hasCidImages = message?.Body?.Contains("cid:", StringComparison.OrdinalIgnoreCase) == true;
        if (message is null || (!message.HasAttachments && !hasCidImages) || _provider is null)
        {
            return [];
        }

        IsLoadingAttachments = true;
        try
        {
            var attachments = await GetAttachmentsAsync(message, cancellationToken);
            if (!IsCurrentMessage(message))
            {
                return attachments;
            }

            Replace(Attachments, attachments);
            RaisePropertyChanged(nameof(HasMultipleAttachments));
            ConversationThread.SetAttachments(message, attachments);
            RaisePropertyChanged(nameof(SelectedMessageBodyUri));
            RaisePropertyChanged(nameof(AttachmentSummary));
            return attachments;
        }
        catch (OperationCanceledException)
        {
            return [];
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            if (IsCurrentMessage(message))
            {
                Error = $"Attachments could not be loaded: {exception.Message}";
            }
            return [];
        }
        finally
        {
            if (IsCurrentMessage(message))
            {
                IsLoadingAttachments = false;
            }
        }
    }

    internal async Task<MailAttachment?> LoadAttachmentContentAsync(
        MailAttachment attachment,
        CancellationToken cancellationToken = default)
    {
        var message = SelectedMessage;
        return message is null
            ? null
            : await LoadAttachmentContentAsync(message, attachment, cancellationToken);
    }

    internal async Task<IReadOnlyList<MailAttachment>> GetAttachmentsAsync(
        MailMessage message,
        CancellationToken cancellationToken = default)
    {
        if (_provider is null || !TryGetMessageContext(message, out var account, out var mailbox))
        {
            return [];
        }
        try
        {
            var attachments = await _provider.GetAttachmentsAsync(
                account, mailbox, message.ProviderId, cancellationToken);
            return message.Body?.Contains("cid:", StringComparison.OrdinalIgnoreCase) == true
                ? await HydrateAttachmentsAsync(
                    account,
                    mailbox,
                    message.ProviderId,
                    attachments,
                    static attachment => attachment.IsInline && attachment.Size <= InlineAttachmentLimitBytes,
                    cancellationToken)
                : attachments;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Error = $"Attachments could not be loaded: {exception.Message}";
            return [];
        }
    }

    internal async Task<MailAttachment?> LoadAttachmentContentAsync(
        MailMessage message,
        MailAttachment attachment,
        CancellationToken cancellationToken = default)
    {
        if (attachment.ContentBytes is not null)
        {
            return attachment;
        }
        if (_provider is null ||
            !TryGetMessageContext(message, out var account, out var mailbox))
        {
            return null;
        }
        try
        {
            return await _provider.GetAttachmentAsync(
                account, mailbox, message.ProviderId, attachment.ProviderId, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Error = $"Attachment could not be loaded: {exception.Message}";
            return null;
        }
    }

    internal async Task DownloadAttachmentAsync(
        MailMessage message,
        MailAttachment attachment,
        Stream destination,
        CancellationToken cancellationToken = default)
    {
        if (_provider is null || !TryGetMessageContext(message, out var account, out var mailbox))
        {
            throw new InvalidOperationException("The selected message account is unavailable.");
        }
        await _provider.DownloadAttachmentAsync(
            account, mailbox, message.ProviderId, attachment, destination, cancellationToken);
    }

    private async Task<IReadOnlyList<MailAttachment>> HydrateAttachmentsAsync(
        MailAccount account,
        Mailbox mailbox,
        string messageId,
        IReadOnlyList<MailAttachment> attachments,
        Func<MailAttachment, bool> shouldHydrate,
        CancellationToken cancellationToken)
    {
        var hydrated = attachments.ToArray();
        for (var index = 0; index < hydrated.Length; index++)
        {
            if (hydrated[index].ContentBytes is not null || !shouldHydrate(hydrated[index]))
            {
                continue;
            }
            hydrated[index] = await _provider!.GetAttachmentAsync(
                account, mailbox, messageId, hydrated[index].ProviderId, cancellationToken) ?? hydrated[index];
        }
        return hydrated;
    }

    private Task AllowRemoteContentAsync()
    {
        _allowRemoteContent = true;
        RaisePropertyChanged(nameof(SelectedMessageBodyUri));
        RaisePropertyChanged(nameof(HasBlockedRemoteContent));
        return Task.CompletedTask;
    }

    private bool TryGetMessageContext(MailMessage message, out MailAccount account, out Mailbox mailbox)
    {
        mailbox = Mailboxes.FirstOrDefault(candidate => candidate.Id == message.MailboxId)!;
        var accountId = mailbox?.AccountId;
        account = accountId is null
            ? null!
            : Accounts.FirstOrDefault(candidate => candidate.AccountId == accountId)!;
        return mailbox is not null && account is not null;
    }

    private bool IsCurrentMessage(MailMessage message) =>
        SelectedMessage?.MailboxId == message.MailboxId && SelectedMessage.ProviderId == message.ProviderId;

    private static bool SameMessage(MailMessage? left, MailMessage? right) =>
        left is not null && right is not null &&
        left.MailboxId == right.MailboxId &&
        left.ProviderId == right.ProviderId;

    private static string Initials(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "?";
        }

        var parts = value.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return string.Concat(parts.Take(2).Select(static part => char.ToUpperInvariant(part[0])));
    }

    public async Task QueueSendAsync(ComposeSender sender, string localDraftId, DraftMessage message)
    {
        if (_store is null)
        {
            throw new InvalidOperationException("The encrypted outbox is unavailable. Your message has not been queued.");
        }
        if (sender.Mailbox.AccountId != sender.Account.AccountId || message.To.Count == 0)
        {
            throw new InvalidOperationException("Choose a sending account and add at least one recipient.");
        }

        var local = await GetStoredDraftAsync(localDraftId);
        await _store.SaveLocalDraftAsync(new LocalDraft(
            localDraftId, sender.Account.AccountId, sender.Mailbox.Id,
            string.Join("; ", message.To), string.Join("; ", message.Cc ?? []), string.Join("; ", message.Bcc ?? []),
            message.Subject, message.Body, message.Attachments ?? [], DateTimeOffset.UtcNow,
            message.IsHtml, ConversationIdentity: local?.ConversationIdentity, IsQueued: true,
            Importance: message.Importance, IsFlagged: message.IsFlagged,
            RequestReadReceipt: message.RequestReadReceipt, RequestDeliveryReceipt: message.RequestDeliveryReceipt));
        if (await _store.GetLocalDraftAsync(localDraftId) is not { IsQueued: true })
            throw new InvalidOperationException("This draft was deleted and cannot be sent.");
        await RefreshDraftsAsync();
        _ = SyncAsync();
    }

    private async Task ProcessOutboxAsync()
    {
        if (_store is null || _provider is null) return;
        var service = new OutboxService(_provider, _store);
        foreach (var summary in (await _store.GetLocalDraftSummariesAsync())
            .Where(static draft => draft.IsQueued).OrderBy(static draft => draft.UpdatedAt))
        {
            if (!TryGetDraftContext(summary, out var account, out var mailbox)) continue;
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            var mailboxLock = _draftSyncLocks.GetOrAdd(mailbox.Id, static _ => new SemaphoreSlim(1, 1));
            try
            {
                await mailboxLock.WaitAsync(timeout.Token);
                try
                {
                    var processing = service.ProcessAsync(account, mailbox, summary.Id, timeout.Token);
                    await RefreshBusyActionsAsync();
                    await processing;
                }
                finally { mailboxLock.Release(); }
            }
            catch (Exception error) { await _store.FailMailActionAsync("send:" + summary.Id, error.Message); }
            await RefreshBusyActionsAsync();
        }
        await RefreshDraftsAsync();
    }

    public void ConfigureSenderPreferences(
        string legacySignature,
        string? defaultSenderMailboxId,
        IReadOnlyDictionary<string, string>? senderSignatures,
        IReadOnlyList<SignaturePreference>? signatures = null,
        IReadOnlyDictionary<string, MailboxSignaturePreferences>? mailboxSignatures = null)
    {
        _defaultSenderMailboxId = defaultSenderMailboxId;
        _legacyFallbackSignatureId = null;
        _mailboxSignatures.Clear();
        while (Signatures.Count > 1)
        {
            SignatureChoices.Remove(Signatures[^1]);
            Signatures.RemoveAt(Signatures.Count - 1);
        }

        if (signatures is not null || mailboxSignatures is not null)
        {
            foreach (var preference in signatures ?? [])
            {
                if (string.IsNullOrWhiteSpace(preference.Id) || preference.Id == SignatureCatalog.DefaultId ||
                    Signatures.Any(candidate => candidate.Id == preference.Id))
                {
                    continue;
                }
                AddCustomSignature(new SignatureItem(
                    preference.Id,
                    UniqueSignatureName(preference.Name),
                    _renderer.SanitizeComposeHtml(preference.Html)));
            }
            foreach (var preference in mailboxSignatures ?? new Dictionary<string, MailboxSignaturePreferences>())
            {
                _mailboxSignatures[preference.Key] = NormalizeSignaturePreferences(preference.Value);
            }
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(legacySignature))
            {
                var imported = new SignatureItem(
                    Guid.NewGuid().ToString("N"),
                    UniqueSignatureName("Imported default"),
                    _renderer.PrepareComposeHtml(legacySignature, isHtml: false));
                AddCustomSignature(imported);
                _legacyFallbackSignatureId = imported.Id;
            }
            foreach (var preference in senderSignatures ?? new Dictionary<string, string>())
            {
                if (string.IsNullOrWhiteSpace(preference.Value))
                {
                    continue;
                }
                var imported = new SignatureItem(
                    Guid.NewGuid().ToString("N"),
                    UniqueSignatureName("Imported signature"),
                    _renderer.PrepareComposeHtml(preference.Value, isHtml: false));
                AddCustomSignature(imported);
                _mailboxSignatures[preference.Key] = AllSignatureActions(imported.Id);
            }
        }
        RebuildSenderSettings();
        SelectedSignature = Signatures[0];
        RaiseSenderPreferencesChanged();
    }

    public List<SignaturePreference> GetSignaturePreferences() =>
        Signatures.Where(signature =>
                !signature.IsReadOnly &&
                (!_isCreatingSignature || signature != SelectedSignature))
            .Select(static signature => signature.ToPreference()).ToList();

    public Dictionary<string, MailboxSignaturePreferences> GetMailboxSignaturePreferences() =>
        new(_mailboxSignatures, StringComparer.Ordinal);

    public Dictionary<string, string> GetSenderSignatures() => SenderSettings
        .Where(static sender => !string.IsNullOrWhiteSpace(sender.NewMailSignature.Html))
        .ToDictionary(static sender => sender.MailboxId, static sender => sender.NewMailSignature.Html, StringComparer.Ordinal);

    public SignatureContent? SignatureForSender(ComposeSender sender, ComposeIntent intent)
    {
        var preferences = _mailboxSignatures.TryGetValue(sender.Mailbox.Id, out var saved)
            ? saved
            : new MailboxSignaturePreferences();
        var id = preferences.For(intent);
        var signature = Signatures.FirstOrDefault(candidate => candidate.Id == id);
        return signature is null ? null : new SignatureContent(signature.Id, signature.Html);
    }

    private Task SetDefaultSenderAsync(SenderSettingsItem item)
    {
        _defaultSenderMailboxId = item.MailboxId;
        foreach (var sender in SenderSettings)
        {
            sender.IsDefault = sender.MailboxId == _defaultSenderMailboxId;
        }
        RaiseSenderPreferencesChanged();
        return Task.CompletedTask;
    }

    private void RebuildSenderSettings()
    {
        RebuildContactOwners();
        var senders = (
            from mailbox in Mailboxes
            join account in Accounts on mailbox.AccountId equals account.AccountId
            where !mailbox.IsShared || mailbox.CanSendAs || mailbox.CanSendOnBehalf
            select new ComposeSender(account, mailbox)).ToArray();
        var addedDefaults = false;
        foreach (var sender in senders)
        {
            if (_mailboxSignatures.ContainsKey(sender.Mailbox.Id))
            {
                continue;
            }
            _mailboxSignatures[sender.Mailbox.Id] = AllSignatureActions(
                _legacyFallbackSignatureId ?? SignatureCatalog.DefaultId);
            addedDefaults = true;
        }
        Replace(SenderSettings, senders.Select(sender => new SenderSettingsItem(
            sender,
            sender.Mailbox.Id == _defaultSenderMailboxId,
            SignatureChoices,
            _mailboxSignatures[sender.Mailbox.Id],
            OnSenderSignatureChanged)));
        Replace(SignatureAccountSettings, Accounts.Select(account => new SignatureAccountSettingsItem(
            account,
            SenderSettings.Where(sender => sender.Account.AccountId == account.AccountId).ToArray())));
        if (addedDefaults)
        {
            RaiseSenderPreferencesChanged();
        }
    }

    private void RebuildContactOwners()
    {
        var selectedMailboxId = SelectedContactOwner?.Mailbox.Id;
        Replace(ContactOwners,
            from mailbox in Mailboxes.Concat(Accounts
                .Where(account => !Mailboxes.Any(mailbox => mailbox.AccountId == account.AccountId && !mailbox.IsShared))
                .Select(account => new Mailbox(account.AccountId, account.EmailAddress, account.DisplayName)))
            join account in Accounts on mailbox.AccountId equals account.AccountId
            where account.Capabilities.HasFlag(ProviderCapabilities.Contacts) &&
                  (mailbox.IsShared || mailbox.Address.Equals(account.EmailAddress, StringComparison.OrdinalIgnoreCase))
            orderby mailbox.IsShared, mailbox.DisplayName
            select new ContactOwnerOption(account, mailbox));
        SelectedContactOwner = ContactOwners.FirstOrDefault(owner => owner.Mailbox.Id == selectedMailboxId)
            ?? ContactOwners.FirstOrDefault();
        RefreshContactCommands();
        var scope = ContactOwners.Select(owner => $"contact:{owner.CacheId}:{owner.DisplayName}")
            .Concat(Mailboxes.Select(mailbox => $"mail:{mailbox.Id}"))
            .Order(StringComparer.Ordinal).ToArray();
        if (!_recipientDirectoryScope.SequenceEqual(scope))
        {
            // Drop removed accounts immediately, but don't discard a warm cache on ordinary sync.
            _recipientDirectoryScope = scope;
            _recipientDirectory = null;
            if (_initializationComplete) _ = RecipientDirectory.RefreshAsync();
        }
    }

    private void OnSenderSignatureChanged(SenderSettingsItem item)
    {
        _mailboxSignatures[item.MailboxId] = item.ToPreferences();
        RaiseSenderPreferencesChanged();
    }

    private static MailboxSignaturePreferences AllSignatureActions(string? signatureId) =>
        new(signatureId, signatureId, signatureId, signatureId);

    private MailboxSignaturePreferences NormalizeSignaturePreferences(MailboxSignaturePreferences preferences)
    {
        string? Known(string? id) => string.IsNullOrWhiteSpace(id)
            ? null
            : Signatures.Any(signature => signature.Id == id) ? id : SignatureCatalog.DefaultId;
        return new(
            Known(preferences.NewMailSignatureId),
            Known(preferences.ReplySignatureId),
            Known(preferences.ReplyAllSignatureId),
            Known(preferences.ForwardSignatureId));
    }

    private Task OpenSignatureTemplatesAsync()
    {
        SelectedSignatureTemplate ??=
            SignatureTemplates.FirstOrDefault(static template => template.Id == "minimal");
        IsSignatureTemplatePickerOpen = true;
        SignatureEditorError = null;
        return Task.CompletedTask;
    }

    private Task CloseSignatureTemplatesAsync()
    {
        IsSignatureTemplatePickerOpen = false;
        return Task.CompletedTask;
    }

    private Task CreateSignatureFromTemplateAsync()
    {
        if (SelectedSignatureTemplate is not { } template)
        {
            return Task.CompletedTask;
        }
        var signature = new SignatureItem(
            Guid.NewGuid().ToString("N"),
            UniqueSignatureName(template.Id == "blank" ? "New signature" : template.Name),
            _renderer.SanitizeComposeHtml(template.Html));
        IsSignatureTemplatePickerOpen = false;
        BeginNewSignature(signature);
        return Task.CompletedTask;
    }

    private Task SaveSignatureAsync()
    {
        var signature = SelectedSignature;
        var name = SignatureEditorName.Trim();
        if (signature?.CanEdit != true)
        {
            return Task.CompletedTask;
        }
        if (string.IsNullOrWhiteSpace(name))
        {
            SignatureEditorError = "Give the signature a name.";
            return Task.CompletedTask;
        }
        if (Signatures.Any(candidate => candidate != signature &&
            candidate.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
        {
            SignatureEditorError = "Signature names must be unique.";
            return Task.CompletedTask;
        }
        signature.Name = name;
        signature.Html = _renderer.SanitizeComposeHtml(SignatureEditorHtml);
        if (_isCreatingSignature)
        {
            _isCreatingSignature = false;
            SignatureChoices.Add(signature);
        }
        SignatureEditorHtml = signature.Html;
        SignatureEditorError = null;
        RefreshSignatureEditorState();
        RaiseSenderPreferencesChanged();
        return Task.CompletedTask;
    }

    private Task ResetSignatureAsync()
    {
        if (_isCreatingSignature && SelectedSignature is { } draft)
        {
            _isCreatingSignature = false;
            Signatures.Remove(draft);
            SelectedSignature = Signatures.FirstOrDefault();
            return Task.CompletedTask;
        }
        LoadSelectedSignatureEditor();
        return Task.CompletedTask;
    }

    private Task DuplicateSignatureAsync()
    {
        if (SelectedSignature is not { } source)
        {
            return Task.CompletedTask;
        }
        var copy = new SignatureItem(
            Guid.NewGuid().ToString("N"),
            UniqueSignatureName($"{source.Name} copy"),
            source.Html);
        BeginNewSignature(copy);
        return Task.CompletedTask;
    }

    private Task RequestDeleteSignatureAsync()
    {
        if (SelectedSignature is not { CanEdit: true } signature)
        {
            return Task.CompletedTask;
        }
        _pendingSignatureDelete = signature;
        RaisePropertyChanged(nameof(IsConfirmingSignatureDelete));
        RaisePropertyChanged(nameof(SignatureDeleteText));
        RefreshSignatureEditorState();
        return Task.CompletedTask;
    }

    private Task CancelDeleteSignatureAsync()
    {
        ClearSignatureDeleteConfirmation();
        RefreshSignatureEditorState();
        return Task.CompletedTask;
    }

    private Task ConfirmDeleteSignatureAsync()
    {
        if (_pendingSignatureDelete is not { } signature)
        {
            return Task.CompletedTask;
        }
        ClearSignatureDeleteConfirmation();
        foreach (var mailboxId in _mailboxSignatures.Keys.ToArray())
        {
            var current = _mailboxSignatures[mailboxId];
            string? Clear(string? id) => id == signature.Id ? null : id;
            _mailboxSignatures[mailboxId] = new(
                Clear(current.NewMailSignatureId),
                Clear(current.ReplySignatureId),
                Clear(current.ReplyAllSignatureId),
                Clear(current.ForwardSignatureId));
        }
        Signatures.Remove(signature);
        SignatureChoices.Remove(signature);
        RebuildSenderSettings();
        if (SelectedSignature == signature)
        {
            SelectedSignature = Signatures.FirstOrDefault();
        }
        RaiseSenderPreferencesChanged();
        return Task.CompletedTask;
    }

    private int SignatureUsageCount(SignatureItem signature) =>
        _mailboxSignatures.Values.Count(preferences =>
            preferences.NewMailSignatureId == signature.Id ||
            preferences.ReplySignatureId == signature.Id ||
            preferences.ReplyAllSignatureId == signature.Id ||
            preferences.ForwardSignatureId == signature.Id);

    private void BeginNewSignature(SignatureItem signature)
    {
        Signatures.Add(signature);
        SelectedSignature = signature;
        _isCreatingSignature = true;
        RefreshSignatureEditorState();
    }

    private void AddCustomSignature(SignatureItem signature)
    {
        Signatures.Add(signature);
        SignatureChoices.Add(signature);
    }

    private string UniqueSignatureName(string proposed)
    {
        var root = string.IsNullOrWhiteSpace(proposed) ? "Signature" : proposed.Trim();
        var name = root;
        for (var number = 2; Signatures.Any(candidate => candidate.Name.Equals(name, StringComparison.OrdinalIgnoreCase)); number++)
        {
            name = $"{root} {number}";
        }
        return name;
    }

    private void LoadSelectedSignatureEditor()
    {
        ClearSignatureDeleteConfirmation();
        SignatureEditorName = SelectedSignature?.Name ?? "";
        SignatureEditorHtml = SelectedSignature?.Html ?? "";
        SignatureEditorError = null;
    }

    private void SignatureEditorChanged()
    {
        ClearSignatureDeleteConfirmation();
        RefreshSignatureEditorState();
    }

    private void ClearSignatureDeleteConfirmation()
    {
        if (_pendingSignatureDelete is null)
        {
            return;
        }
        _pendingSignatureDelete = null;
        RaisePropertyChanged(nameof(IsConfirmingSignatureDelete));
        RaisePropertyChanged(nameof(SignatureDeleteText));
    }

    private void RefreshSignatureEditorState()
    {
        RaisePropertyChanged(nameof(HasUnsavedSignatureChanges));
        RaisePropertyChanged(nameof(CanManageSavedSignature));
        RaisePropertyChanged(nameof(CanDeleteSelectedSignature));
        ((AsyncCommand)SaveSignatureCommand).Refresh();
        ((AsyncCommand)ResetSignatureCommand).Refresh();
        ((AsyncCommand)DuplicateSignatureCommand).Refresh();
        ((AsyncCommand)DeleteSignatureCommand).Refresh();
        ((AsyncCommand)ConfirmDeleteSignatureCommand).Refresh();
    }

    private void RaiseSenderPreferencesChanged()
    {
        _senderPreferencesVersion++;
        RaisePropertyChanged(nameof(SenderPreferencesVersion));
        RaisePropertyChanged(nameof(DefaultSenderMailboxId));
    }

    public async Task SaveLocalDraftAsync(LocalDraft draft)
    {
        if (_store is null)
        {
            throw new InvalidOperationException("The encrypted mail store is unavailable. The draft has not been saved.");
        }

        if (!await _store.TrySaveLocalDraftAsync(draft))
        {
            if (await _store.IsDraftPendingDeletionAsync(draft.Id)) throw new DraftRemovedException();
            throw new InvalidOperationException("This draft is already queued or sent. Your changes have not been saved.");
        }
        await RefreshDraftsAsync();
    }

    public async Task DeleteLocalDraftAsync(string id)
    {
        if (_store is null)
        {
            throw new InvalidOperationException("The encrypted mail store is unavailable. The draft has not been deleted.");
        }

        var draft = await GetStoredDraftAsync(id);
        if (draft?.IsQueued == true)
        {
            return;
        }
        if (draft is null) return;
        await _store.QueueDraftDeletionAsync(draft);
        if (!_draftSyncLocks.TryGetValue(draft.MailboxId, out var draftLock) || draftLock.CurrentCount != 0)
        {
            var current = await _store.GetLocalDraftAsync(id);
            if (current?.ProviderDraftId is null)
            {
                var deletion = (await _store.GetMailActionsAsync()).FirstOrDefault(action =>
                    action.Kind == MailActionKind.DeleteDraft && action.ItemId == id);
                if (deletion is not null) await _store.CompleteDraftDeletionAsync(deletion, null);
            }
        }
        await RefreshDraftsAsync();
        _ = SyncAsync();
    }

    private async Task<LocalDraft?> GetStoredDraftAsync(string id) =>
        _store is null
            ? null
            : await _store.GetLocalDraftAsync(id);

    private bool TryGetDraftContext(LocalDraft draft, out MailAccount account, out Mailbox mailbox)
    {
        account = Accounts.FirstOrDefault(candidate => candidate.AccountId == draft.AccountId)!;
        mailbox = Mailboxes.FirstOrDefault(candidate => candidate.Id == draft.MailboxId)!;
        return account is not null && mailbox is not null && mailbox.AccountId == account.AccountId;
    }

    internal async Task OpenLocalDraftAsync(LocalDraft draft)
    {
        if (_store is not null && await _store.IsDraftPendingDeletionAsync(draft.Id)) return;
        draft = await GetStoredDraftAsync(draft.Id) ?? draft;
        if (draft.IsQueued)
        {
            return;
        }
        IsSettingsOpen = false;
        ActiveModule = "Mail";
        ComposeRequested?.Invoke(new ComposeRequest(
            draft.To,
            draft.Subject,
            draft.Body,
            draft.Cc,
            draft.Bcc,
            draft.Id,
            draft.AccountId,
            draft.MailboxId,
            draft.Attachments,
            draft.IsHtml,
            ConversationIdentity: draft.ConversationIdentity, Importance: draft.Importance, IsFlagged: draft.IsFlagged,
            RequestReadReceipt: draft.RequestReadReceipt, RequestDeliveryReceipt: draft.RequestDeliveryReceipt));
    }

    private Task ReplyAsync()
    {
        var message = SelectedMessage ?? throw new InvalidOperationException("Select a message first.");
        return ReplyToAsync(message);
    }

    private async Task ReplyToAsync(MailMessage message, Action? accepted = null)
    {
        if (await LoadComposeSourceAsync(message, includeFiles: false) is not { } source)
        {
            return;
        }
        (message, var attachments) = source;
        var (accountId, mailboxId) = ReplySender(message);
        await RequestComposeAsync(new ComposeRequest(
            message.From.Address,
            PrefixSubject(message.Subject, "Re:"),
            Body: _renderer.PrepareQuotedMessageHtml(message, attachments),
            AccountId: accountId,
            MailboxId: mailboxId,
            IsHtml: true,
            Intent: ComposeIntent.Reply,
            ConversationIdentity: BetterMail.Core.ConversationThread.ThreadIdentity(message)), accepted);
    }

    private Task ReplyAllAsync()
    {
        var message = SelectedMessage ?? throw new InvalidOperationException("Select a message first.");
        return ReplyAllToAsync(message);
    }

    private async Task ReplyAllToAsync(MailMessage message, Action? accepted = null)
    {
        var recipients = MailReplyRecipients.ReplyAll(
            message,
            Accounts.Select(static account => account.EmailAddress)
                .Concat(Mailboxes.Select(static mailbox => mailbox.Address)));
        if (recipients.Count == 0)
        {
            Error = "Reply all has no external recipients after removing your linked addresses.";
            return;
        }

        if (await LoadComposeSourceAsync(message, includeFiles: false) is not { } source)
        {
            return;
        }
        (message, var attachments) = source;
        var (accountId, mailboxId) = ReplySender(message);
        await RequestComposeAsync(new ComposeRequest(
            recipients[0],
            PrefixSubject(message.Subject, "Re:"),
            Body: _renderer.PrepareQuotedMessageHtml(message, attachments),
            Cc: string.Join("; ", recipients.Skip(1)),
            AccountId: accountId,
            MailboxId: mailboxId,
            IsHtml: true,
            Intent: ComposeIntent.ReplyAll,
            ConversationIdentity: BetterMail.Core.ConversationThread.ThreadIdentity(message)), accepted);
    }

    private Task ForwardAsync()
    {
        var message = SelectedMessage ?? throw new InvalidOperationException("Select a message first.");
        return ForwardMessageAsync(message);
    }

    private async Task ForwardMessageAsync(MailMessage message, Action? accepted = null)
    {
        if (await LoadComposeSourceAsync(message, includeFiles: true) is not { } source)
        {
            return;
        }
        (message, var attachments) = source;
        var subject = PrefixSubject(message.Subject, "Fwd:");
        await RequestComposeAsync(new ComposeRequest(
            Subject: subject,
            Body: _renderer.PrepareQuotedMessageHtml(message, attachments),
            Attachments: attachments
                .Where(static attachment => !attachment.IsInline && attachment.ContentBytes is { Length: > 0 })
                .Select(static attachment => new DraftAttachment(
                    attachment.Name,
                    attachment.ContentType,
                    attachment.ContentBytes!))
                .ToArray(),
            IsHtml: true,
            Intent: ComposeIntent.Forward,
            ConversationIdentity: BetterMail.Core.ConversationThread.ThreadIdentity(message)), accepted);
    }

    private async Task<(MailMessage Message, IReadOnlyList<MailAttachment> Attachments)?> LoadComposeSourceAsync(
        MailMessage message,
        bool includeFiles)
    {
        if (message.Body is null && _store is not null)
        {
            try
            {
                var full = await GetCachedMessageAsync(message);
                if (full?.Body is null && _provider is not null && TryGetMessageContext(message, out var account, out var mailbox))
                {
                    full = await _provider.GetMessageAsync(account, mailbox, message.ProviderId);
                }
                if (full is null || (full.Body is null && !string.IsNullOrEmpty(full.Preview)))
                {
                    Error = "The original message body is unavailable.";
                    return null;
                }
                message = full;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                Error = $"The original message could not be loaded: {exception.Message}";
                return null;
            }
        }

        var attachments = await LoadComposeSourceAttachmentsAsync(message, includeFiles);
        return attachments is null ? null : (message, attachments);
    }

    private async Task<IReadOnlyList<MailAttachment>?> LoadComposeSourceAttachmentsAsync(
        MailMessage message,
        bool includeFiles)
    {
        var hasCidImages = _renderer.HasCidImages(message.Body, message.IsHtml);
        if (!hasCidImages && (!includeFiles || !message.HasAttachments))
        {
            return [];
        }
        if (_provider is null || !TryGetMessageContext(message, out var account, out var mailbox))
        {
            Error = "Original message pictures could not be loaded.";
            return null;
        }
        try
        {
            var attachments = IsCurrentMessage(message) && Attachments.Count > 0
                ? Attachments.ToArray()
                : await _provider.GetAttachmentsAsync(account, mailbox, message.ProviderId);
            return await HydrateAttachmentsAsync(
                account,
                mailbox,
                message.ProviderId,
                attachments,
                attachment =>
                    (hasCidImages && attachment.IsInline && attachment.Size <= InlineAttachmentLimitBytes) ||
                    includeFiles && !attachment.IsInline,
                CancellationToken.None);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Error = $"Original message pictures could not be loaded: {exception.Message}";
            return null;
        }
    }

    private Task SelectAdjacentMessageAsync(int offset)
    {
        if (SelectedMessage is null || Messages.Count < 2)
        {
            return Task.CompletedTask;
        }
        var index = IndexOfMessage(SelectedMessage, startIndex: 0);
        if (index < 0)
        {
            return Task.CompletedTask;
        }
        var next = Math.Clamp(index + offset, 0, Messages.Count - 1);
        if (next != index)
        {
            SelectedMessage = Messages[next];
        }
        return Task.CompletedTask;
    }

    private (string? AccountId, string? MailboxId) ReplySender(MailMessage message) =>
        TryGetMessageContext(message, out var account, out var mailbox)
            ? (account.AccountId, mailbox.Id)
            : (null, null);

    private static string PrefixSubject(string subject, string prefix) =>
        subject.TrimStart().StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            ? subject
            : string.IsNullOrWhiteSpace(subject) ? prefix : $"{prefix} {subject}";

    private Task RequestComposeAsync(ComposeRequest request, Action? accepted = null)
    {
        if (Accounts.Count == 0)
        {
            Error = "Connect a mail account before composing mail.";
            return Task.CompletedTask;
        }

        if (request.MailboxId is null)
        {
            var sender = SenderSettings.FirstOrDefault(candidate => candidate.IsDefault) ??
                SenderSettings.FirstOrDefault();
            if (sender is not null)
            {
                request = request with
                {
                    AccountId = sender.Account.AccountId,
                    MailboxId = sender.Mailbox.Id
                };
            }
        }

        if (ComposeRequested is { } openCompose)
        {
            openCompose(request);
            accepted?.Invoke();
        }
        return Task.CompletedTask;
    }

    internal Task OpenComposeAsync(ComposeRequest request) => RequestComposeAsync(request);

    private async Task ChooseDefaultMailAppAsync()
    {
        try
        {
            await DefaultMailApp.ChooseAsync();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
            InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            Error = exception.Message;
        }
    }

    private async Task RunBusyAsync(string status, Func<Task> work)
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        Status = status;
        Error = null;
        try
        {
            await work();
            Status = "Up to date";
        }
        catch (OperationCanceledException)
        {
            Status = "Action cancelled";
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Error = exception.Message;
            Status = "Action failed";
        }
        finally
        {
            IsBusy = false;
        }
    }

    internal async Task RunSignInAsync(string status, Func<CancellationToken, Task> work)
    {
        if (IsBusy)
        {
            return;
        }

        using var cancellation = new CancellationTokenSource();
        _signInCancellation = cancellation;
        RefreshSignInCancellationState();
        var completed = false;
        try
        {
            await RunBusyAsync(status, async () =>
            {
                await work(cancellation.Token);
                completed = true;
            });
            if (cancellation.IsCancellationRequested && !completed)
            {
                Status = "Sign-in cancelled";
            }
        }
        finally
        {
            if (ReferenceEquals(_signInCancellation, cancellation))
            {
                _signInCancellation = null;
                RefreshSignInCancellationState();
            }
        }
    }

    private Task CancelSignInAsync()
    {
        if (_signInCancellation is { IsCancellationRequested: false } cancellation)
        {
            cancellation.Cancel();
            Status = "Cancelling sign-in...";
            RefreshSignInCancellationState();
        }
        return Task.CompletedTask;
    }

    private void RefreshSignInCancellationState()
    {
        RaisePropertyChanged(nameof(CanCancelSignIn));
        ((AsyncCommand)CancelSignInCommand).Refresh();
    }

    private void RaiseMessageState()
    {
        if (Messages.Count == 0 && SelectedMessage is not null)
        {
            SelectedMessage = null;
        }
        else
        {
            ReconcileConversation(SelectedMessage);
        }
        RaisePropertyChanged(nameof(MessageCountText));
        RaisePropertyChanged(nameof(ShowEmptyState));
    }

    private void ReconcileConversation(MailMessage? selected, bool selectMessage = false)
    {
        if (selected is null)
        {
            ConversationThread.Reconcile([], null);
            return;
        }

        var threadIdentity = BetterMail.Core.ConversationThread.ThreadIdentity(selected);
        var messages = _store is null
            ? Messages.Where(message => BetterMail.Core.ConversationThread.ThreadIdentity(message) == threadIdentity).ToList()
            : ConversationThread.SelectedThread?.Identity == threadIdentity
                ? ConversationThread.SelectedThread.Messages.Select(item => item.Message).ToList()
                : [selected];
        for (var index = 0; index < messages.Count; index++)
        {
            if (SameMessage(messages[index], selected))
            {
                messages[index] = selected;
            }
        }
        if (messages.All(message => !SameMessage(message, selected)))
        {
            messages.Add(selected);
        }
        ConversationThread.Reconcile(messages, selectMessage || ConversationThread.SelectedThread?.Identity != threadIdentity
            ? selected : ConversationThread.SelectedMessage?.Message ?? selected);
    }

    private async Task LoadConversationAsync(
        MailMessage? selected,
        int selectionVersion,
        CancellationToken cancellationToken)
    {
        if (selected is null || _store is null)
        {
            return;
        }
        try
        {
            var hydrated = selected.Body is null
                ? await _store.GetMessageAsync(selected.MailboxId, selected.ProviderId, cancellationToken)
                : selected;
            if (selectionVersion != _selectionVersion || !IsCurrentMessage(selected))
            {
                return;
            }
            if (hydrated is not null && !selected.HasSameContent(hydrated))
            {
                ApplyMessageUpdate(selected, hydrated);
                selected = hydrated;
            }

            var messages = (await _store.GetThreadMessagesAsync(
                    BetterMail.Core.ConversationThread.ThreadIdentity(selected), cancellationToken))
                .ToList();
            if (selectionVersion != _selectionVersion || !IsCurrentMessage(selected))
            {
                return;
            }
            if (hydrated is not null)
            {
                var hydratedIndex = messages.FindIndex(message => SameMessage(message, selected));
                if (hydratedIndex >= 0)
                {
                    messages[hydratedIndex] = hydrated;
                }
                else
                {
                    messages.Add(hydrated);
                }
            }
            ConversationThread.Reconcile(messages, ConversationThread.SelectedMessage?.Message ?? selected);
            ConversationThread.SetAttachments(selected, Attachments.ToArray());
        }
        catch (OperationCanceledException)
        {
            // A newer selection owns the reading pane now.
        }
    }

    internal async Task CreateEventFromEmailAsync(MailMessage message, Action? accepted = null)
    {
        try
        {
            if (_workspaceProvider is null || !AccountsWith(ProviderCapabilities.Calendar).Any())
                throw new InvalidOperationException("Connect an account with a writable calendar to create an event.");
            var fullMessage = message.Body is null ? await GetCachedMessageAsync(message) : message;
            if (fullMessage?.Body is null)
                throw new InvalidOperationException("The full email content is not available yet. Try again after it has loaded.");
            await LoadCalendarWorkspaceAsync();
            if (CalendarWorkspace is null || CalendarWorkspace.EditableCalendars.Count == 0)
                throw new InvalidOperationException("No writable calendars are available.");
            if (CalendarWorkspace.IsEditorOpen)
                throw new InvalidOperationException("Save or close the current event editor before creating another event.");
            await CalendarWorkspace.OpenFromEmailAsync(fullMessage,
                Mailboxes.FirstOrDefault(mailbox => mailbox.Id == message.MailboxId)?.AccountId);
            IsSettingsOpen = false;
            ActiveModule = "Calendar";
            accepted?.Invoke();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Error = exception.Message;
        }
    }

    private Task HandleConversationAction(ConversationActionRequest request) =>
        request.Action switch
        {
            ConversationAction.Reply => ReplyToAsync(request.Message),
            ConversationAction.ReplyAll => ReplyAllToAsync(request.Message),
            ConversationAction.Forward => ForwardMessageAsync(request.Message),
            ConversationAction.CreateEvent => CreateEventFromEmailAsync(request.Message),
            ConversationAction.ExportMail => ExportMailAsync(request.Message),
            ConversationAction.ViewHeaders => ViewHeadersAsync(request.Message),
            _ => Task.CompletedTask
        };

    internal IReadOnlyList<MailFolderItem> MoveFoldersFor(MailMessage message) =>
        Folders.ToArray();

    internal Task HandlePreviewActionAsync(ConversationActionRequest request) => request.Action switch
    {
        ConversationAction.Reply => ReplyToAsync(request.Message, request.Accepted),
        ConversationAction.ReplyAll => ReplyAllToAsync(request.Message, request.Accepted),
        ConversationAction.Forward => ForwardMessageAsync(request.Message, request.Accepted),
        ConversationAction.CreateEvent => CreateEventFromEmailAsync(request.Message, request.Accepted),
        ConversationAction.Archive => MoveMessagesAsync([request.Message], "archive", "Archiving...", "Archived", request.Accepted),
        ConversationAction.Delete => MoveMessagesAsync([request.Message], "deleteditems", "Moving to Deleted Items...", "Moved to Deleted Items", request.Accepted),
        ConversationAction.Junk => MoveMessagesAsync([request.Message], "junkemail", "Moving to Junk Email...", "Moved to Junk Email", request.Accepted),
        ConversationAction.NotJunk => MoveMessagesAsync([request.Message], "inbox", "Moving to Inbox...", "Marked as not junk", request.Accepted),
        ConversationAction.ToggleRead => QueueMessageStateChangesAsync([request.Message], read: !request.Message.IsRead, accepted: request.Accepted),
        ConversationAction.ToggleFlag => QueueMessageStateChangesAsync([request.Message], flagged: !request.Message.IsFlagged, accepted: request.Accepted),
        ConversationAction.TogglePin => QueueMessageStateChangesAsync([request.Message], pinned: !request.Message.IsPinned, accepted: request.Accepted),
        ConversationAction.ExportMail => ExportMailAsync(request.Message),
        ConversationAction.ViewHeaders => ViewHeadersAsync(request.Message),
        ConversationAction.Move when request.Destination is not null =>
            MoveSnapshotToFolderAsync([request.Message], request.Destination, request.Accepted),
        _ => Task.CompletedTask
    };

    private void RaiseDraftState()
    {
        RaisePropertyChanged(nameof(ShowDraftRows));
        RaisePropertyChanged(nameof(DraftCountText));
        RaisePropertyChanged(nameof(OutboxCountText));
        RaisePropertyChanged(nameof(HasOutbox));
        RaisePropertyChanged(nameof(HasDrafts));
        RaisePropertyChanged(nameof(CurrentItemCountText));
        RaisePropertyChanged(nameof(ShowDraftEmptyState));
        RaisePropertyChanged(nameof(SyncIssueCount));
        RaisePropertyChanged(nameof(HasSyncIssues));
        RaisePropertyChanged(nameof(DraftConflictCount));
        RaisePropertyChanged(nameof(SyncIssueCountText));
        RaisePropertyChanged(nameof(DraftConflictCountText));
    }

    private void RebuildVisibleDrafts()
    {
        IEnumerable<LocalDraft> visible = _draftListFilter == DraftListFilter.Outbox ? Outbox : Drafts;
        if (_draftMailboxId is not null)
        {
            visible = visible.Where(draft => draft.MailboxId == _draftMailboxId);
        }
        visible = _draftListFilter switch
        {
            DraftListFilter.SyncIssues => visible.Where(static draft => draft.HasSyncIssue),
            DraftListFilter.Conflicts => visible.Where(static draft => draft.HasSyncConflict),
            _ => visible
        };
        Replace(VisibleDrafts, visible.OrderByDescending(static draft => draft.UpdatedAt));
        ConversationThread.ReconcileDrafts(Drafts);
        RaiseDraftState();
    }

    private static void Replace<T>(ObservableCollection<T> destination, IEnumerable<T> source)
    {
        destination.Clear();
        foreach (var item in source)
        {
            destination.Add(item);
        }
    }
}

internal enum DraftListFilter
{
    All,
    Outbox,
    SyncIssues,
    Conflicts
}

public sealed class MailFolderItem(MailFolder folder, string mailboxDisplayName) : ViewModelBase
{
    private bool _isSelected;
    public MailFolder Folder { get; private set; } = folder;
    public string MailboxDisplayName { get; private set; } = mailboxDisplayName;
    public string MailboxId => Folder.MailboxId;
    public string ProviderId => Folder.ProviderId;
    public string DisplayName => Folder.DisplayName;
    public int UnreadCount => Folder.UnreadCount;
    public int TotalCount => Folder.TotalCount;
    public string? WellKnownName => Folder.WellKnownName;
    public string? ParentProviderId => Folder.ParentProviderId;
    public string CountText => UnreadCount > 0 ? UnreadCount.ToString("N0") : "";
    public bool IsSelected { get => _isSelected; internal set => SetProperty(ref _isSelected, value); }

    internal bool Update(MailFolder folder, string mailboxDisplayName)
    {
        var filtersChanged =
            DisplayName != folder.DisplayName ||
            WellKnownName != folder.WellKnownName ||
            MailboxDisplayName != mailboxDisplayName;
        if (Folder == folder && MailboxDisplayName == mailboxDisplayName)
        {
            return false;
        }
        var countChanged = UnreadCount != folder.UnreadCount;
        Folder = folder;
        MailboxDisplayName = mailboxDisplayName;
        RaisePropertyChanged(nameof(Folder));
        RaisePropertyChanged(nameof(MailboxDisplayName));
        RaisePropertyChanged(nameof(DisplayName));
        RaisePropertyChanged(nameof(UnreadCount));
        RaisePropertyChanged(nameof(TotalCount));
        RaisePropertyChanged(nameof(WellKnownName));
        if (countChanged)
        {
            RaisePropertyChanged(nameof(CountText));
        }
        return filtersChanged;
    }
}

public sealed record MailFolderNode(MailFolderItem Item, IReadOnlyList<MailFolderNode> Children)
{
    public string DisplayName => Item.DisplayName;
    public string CountText => Item.CountText;
}

public sealed class MailboxFolderGroup(Mailbox mailbox, IReadOnlyList<MailFolderNode> folders) : ViewModelBase
{
    private bool _isExpanded = true;
    public Mailbox Mailbox => mailbox;
    public IReadOnlyList<MailFolderNode> Folders => folders;
    public bool IsExpanded { get => _isExpanded; set => SetProperty(ref _isExpanded, value); }
    public string DisplayName => Mailbox.DisplayName;
    public string Address => Mailbox.Address;
    public string Color => AccountColors.For(Mailbox.Id);
}

public sealed record AccountSettingsItem(MailAccount Account, IReadOnlyList<SharedMailboxSettingsItem> SharedMailboxes, WebhookAccountChoice? Webhooks = null)
{
    public string DisplayName => Account.DisplayName;
    public string EmailAddress => Account.EmailAddress;
    public string ProviderName => Account.ProviderId == GoogleAuthService.Id ? "Google Workspace" : "Microsoft 365";
    public string ProviderColor => Account.ProviderId == GoogleAuthService.Id ? "#4285F4" : "#0F6CBD";
    public bool CanAddSharedMailbox => Account.Capabilities.HasFlag(ProviderCapabilities.SharedMailboxes);
    public bool HasSharedMailboxes => SharedMailboxes.Count > 0;
}

public sealed class SharedMailboxSettingsItem : ViewModelBase
{
    private readonly Func<string, Task> _changePermission;
    private string _selectedPermission;

    public SharedMailboxSettingsItem(Mailbox mailbox, Func<string, Task> changePermission)
    {
        Mailbox = mailbox;
        _changePermission = changePermission;
        _selectedPermission = mailbox.CanSendAs
            ? "Send As"
            : mailbox.CanSendOnBehalf ? "Send on behalf" : "Read only";
    }

    public Mailbox Mailbox { get; }
    public string Address => Mailbox.Address;
    public string DisplayName => Mailbox.DisplayName;
    public string Color => AccountColors.For(Mailbox.Id);
    public IReadOnlyList<string> PermissionModes { get; } = ["Read only", "Send As", "Send on behalf"];
    public string SelectedPermission
    {
        get => _selectedPermission;
        set
        {
            if (SetProperty(ref _selectedPermission, value))
            {
                _ = _changePermission(value);
            }
        }
    }
}
public sealed record SettingsTabItem(string Name);

public sealed record MailQuickActionOption(
    string Id,
    string Label,
    string Icon,
    bool IsMove = false,
    bool IsMore = false)
{
    public bool IsStandard => !IsMove && !IsMore;
}

public sealed class MailQuickActionSlot(
    int position,
    MailQuickActionOption selectedOption,
    Action changed) : ViewModelBase
{
    private MailQuickActionOption _selectedOption = selectedOption;

    public string Label => $"Button {position}";

    public MailQuickActionOption SelectedOption
    {
        get => _selectedOption;
        set
        {
            if (SetProperty(ref _selectedOption, value))
            {
                changed();
            }
        }
    }
}

public sealed record SignatureAccountSettingsItem(
    MailAccount Account,
    IReadOnlyList<SenderSettingsItem> Mailboxes)
{
    public string DisplayName => Account.DisplayName;
    public string EmailAddress => Account.EmailAddress;
}

public sealed record MailboxStatisticsItem(
    string DisplayName,
    string Address,
    bool IsShared,
    int SyncedMessages,
    int CloudMessages,
    int SyncedUnread,
    int CloudUnread,
    int Flagged,
    int FolderCount)
{
    public string MailboxType => IsShared ? "Shared mailbox" : "Mailbox";
    public string MessageCounts => $"{SyncedMessages:N0} synced locally | {CloudMessages:N0} in cloud";
    public string DetailCounts =>
        $"Unread: {SyncedUnread:N0} local / {CloudUnread:N0} cloud | {Flagged:N0} flagged | {FolderCount:N0} folders";
}

public sealed class SenderSettingsItem(
    ComposeSender sender,
    bool isDefault,
    ObservableCollection<SignatureItem> signatureChoices,
    MailboxSignaturePreferences preferences,
    Action<SenderSettingsItem> signatureChanged) : ViewModelBase
{
    private SignatureItem _newMailSignature = Choice(signatureChoices, preferences.NewMailSignatureId);
    private SignatureItem _replySignature = Choice(signatureChoices, preferences.ReplySignatureId);
    private SignatureItem _replyAllSignature = Choice(signatureChoices, preferences.ReplyAllSignatureId);
    private SignatureItem _forwardSignature = Choice(signatureChoices, preferences.ForwardSignatureId);
    private bool _isDefault = isDefault;

    public MailAccount Account => sender.Account;
    public Mailbox Mailbox => sender.Mailbox;
    public string MailboxId => Mailbox.Id;
    public string DisplayName => sender.DisplayName;
    public string MailboxType => Mailbox.IsShared ? "Shared mailbox" : "Primary mailbox";
    public ObservableCollection<SignatureItem> SignatureChoices => signatureChoices;

    public SignatureItem NewMailSignature
    {
        get => _newMailSignature;
        set
        {
            if (SetProperty(ref _newMailSignature, value))
            {
                signatureChanged(this);
            }
        }
    }

    public SignatureItem ReplySignature
    {
        get => _replySignature;
        set
        {
            if (SetProperty(ref _replySignature, value))
            {
                signatureChanged(this);
            }
        }
    }

    public SignatureItem ReplyAllSignature
    {
        get => _replyAllSignature;
        set
        {
            if (SetProperty(ref _replyAllSignature, value))
            {
                signatureChanged(this);
            }
        }
    }

    public SignatureItem ForwardSignature
    {
        get => _forwardSignature;
        set
        {
            if (SetProperty(ref _forwardSignature, value))
            {
                signatureChanged(this);
            }
        }
    }

    public bool IsDefault
    {
        get => _isDefault;
        internal set
        {
            if (SetProperty(ref _isDefault, value))
            {
                RaisePropertyChanged(nameof(DefaultText));
            }
        }
    }

    public string DefaultText => IsDefault ? "Default sender" : "Make default";

    public MailboxSignaturePreferences ToPreferences() => new(
        IdOrNone(NewMailSignature),
        IdOrNone(ReplySignature),
        IdOrNone(ReplyAllSignature),
        IdOrNone(ForwardSignature));

    private static string? IdOrNone(SignatureItem signature) =>
        string.IsNullOrWhiteSpace(signature.Id) ? null : signature.Id;

    private static SignatureItem Choice(ObservableCollection<SignatureItem> choices, string? id) =>
        choices.FirstOrDefault(candidate => candidate.Id == id) ?? choices[0];
}

public sealed record PersonEntry(
    string DisplayName,
    string EmailText,
    string KindText,
    string ProvenanceText,
    int Frequency,
    string ActivityText,
    ContactInfo? SavedContact,
    DiscoveredPerson? DiscoveredPerson)
{
    public bool IsSaved => SavedContact is not null;
    public bool IsDiscovered => !IsSaved;
    public string DetailsActionText => IsSaved ? "Details" : "Save contact";
    public string WorkText => string.Join(" · ", new[] { SavedContact?.Details?.JobTitle, SavedContact?.Details?.CompanyName }.Where(value => !string.IsNullOrWhiteSpace(value)));
    public string Identity => SavedContact is { } contact
        ? $"saved\n{contact.AccountId}\n{contact.OwnerAddress}\n{contact.ProviderId}"
        : $"discovered\n{PrimaryEmail}";
    public string PrimaryEmail => SavedContact?.EmailAddresses.FirstOrDefault()
        ?? DiscoveredPerson?.EmailAddress
        ?? "";
    public string Color => AccountColors.For(
        SavedContact?.OwnerAddress
        ?? SavedContact?.AccountId
        ?? DiscoveredPerson?.MailboxIds.FirstOrDefault()
        ?? ProvenanceText);
    public ImageRequest Avatar => BackgroundImages.Contact(PrimaryEmail);
    public string AvatarText => string.IsNullOrWhiteSpace(DisplayName)
        ? "?"
        : char.ToUpperInvariant(DisplayName.Trim()[0]).ToString();

    public static PersonEntry Saved(ContactInfo contact, string account) => new(
        string.IsNullOrWhiteSpace(contact.DisplayName) ? contact.EmailText : contact.DisplayName,
        contact.EmailText,
        "Saved",
        account,
        0,
        "Saved contact",
        contact,
        null);

    public static PersonEntry Discovered(DiscoveredPerson person, string provenance) => new(
        person.DisplayName,
        person.EmailAddress,
        "Discovered",
        string.IsNullOrWhiteSpace(provenance) ? "Mail history" : provenance,
        person.Frequency,
        $"Seen {person.Frequency:N0} times · last {person.LastContactedAt.ToLocalTime():g}",
        null,
        person);
}

public sealed record ContactOwnerOption(MailAccount Account, Mailbox Mailbox)
{
    public string DisplayName => Mailbox.IsShared
        ? $"{Mailbox.DisplayName} - {Mailbox.Address} (shared)"
        : $"{Account.DisplayName} - {Account.EmailAddress}";
    public string CacheId => Mailbox.IsShared ? Mailbox.Id : Account.AccountId;
    public string? OwnerAddress => Mailbox.IsShared ? Mailbox.Address : null;
}

internal sealed record AccountContactResult(
    ContactOwnerOption Owner,
    IReadOnlyList<ContactInfo> Contacts,
    string? Error);

internal sealed record CachedMailPreview(
    MailMessage Selected,
    IReadOnlyList<MailMessage> Messages,
    IReadOnlyList<LocalDraft> Drafts);

public sealed record GlobalSearchResult(
    string Category,
    string Title,
    string Subtitle,
    string Module,
    object? Value = null,
    bool StartsCategory = false,
    string AccountGroup = "All accounts",
    bool StartsAccountGroup = false,
    DateTimeOffset? SortAt = null,
    string Badge = "")
{
    public bool IsMail => Value is MailMessage;
    public bool IsNotMail => !IsMail;
    public string MailFrom => Value is MailMessage message
        ? $"From: {message.SenderDisplayName} <{message.From.Address}>"
        : "";
    public string MailTo => Value is MailMessage message
        ? $"To: {string.Join(", ", message.To.Select(static recipient => recipient.Address))}"
        : "";
    public string MailWhen => Value is MailMessage message
        ? message.ReceivedAt.ToLocalTime().ToString("MMM d, yyyy · HH:mm")
        : "";
    public string MailboxColor => Value is MailMessage message ? message.MailboxColor : "Transparent";
    public string Glyph => Module switch
    {
        "Mail" => "✉",
        "People" => "♙",
        "Calendar" => "▦",
        "To Do" => "✓",
        "Drive" => "☁",
        "Notes" => "▤",
        _ => "•"
    };
}

public sealed record SearchAccountFilter(string DisplayName, string? AccountId, string? MailboxId = null);
public sealed record SearchFolderFilter(string DisplayName, string? MailboxId, string? FolderId);

public sealed record PeopleCardRow(IReadOnlyList<PersonEntry> People, int Columns);
