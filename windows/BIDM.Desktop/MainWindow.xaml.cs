using System.Collections.ObjectModel;
using System.Diagnostics;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.Storage;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace BDM.Desktop;

public sealed partial class MainWindow : Window
{
    private readonly IDownloadService _service;
    private readonly SettingsStore _settingsStore = new();
    private BdmSettings _settings = new();
    private string _filter = "all";
    private bool _settingsLoading = true;
    private bool _settingsLoaded;
    private BrowserMessageServer? _browserMessageServer;
    private DispatcherQueueTimer? _refreshTimer;
    private bool _closeInProgress;
    private bool _allowClose;

    public ObservableCollection<DownloadItem> Items { get; } = [];
    public ObservableCollection<DownloadItem> QueueItems { get; } = [];

    private static SolidColorBrush UiBrush(byte red, byte green, byte blue) =>
        new(ColorHelper.FromArgb(255, red, green, blue));

    private static FontFamily UiFont()
    {
        try { return new FontFamily("ms-appx:///Assets/Nunito/Nunito-Variable.ttf#Nunito"); }
        catch { return new FontFamily("Segoe UI"); }
    }

    private static TextBlock UiText(string text, double size = 14, bool strong = false) => new()
    {
        Text = text,
        FontFamily = UiFont(),
        FontSize = size,
        FontWeight = strong ? FontWeights.ExtraBold : FontWeights.Normal,
        Foreground = UiBrush(237, 246, 252),
        TextTrimming = TextTrimming.CharacterEllipsis,
    };

    private static void ApplyButtonStyle(Button button, string styleKey)
    {
        var isFilter = styleKey.StartsWith("Filter", StringComparison.Ordinal);
        var selected = styleKey is "AccentButtonStyle" or "SelectedNavButtonStyle" or "FilterSelectedButtonStyle";
        button.MinHeight = isFilter ? 27 : 30;
        button.Padding = isFilter ? new Thickness(10, 0, 10, 0) : new Thickness(10, 0, 10, 0);
        button.FontFamily = UiFont();
        button.FontSize = 13;
        button.FontWeight = FontWeights.ExtraBold;
        button.CornerRadius = isFilter ? new CornerRadius(7) : new CornerRadius(8);
        button.BorderThickness = isFilter && !selected ? new Thickness(0) : new Thickness(1);
        button.Background = selected ? UiBrush(7, 137, 215) : UiBrush(12, 41, 71);
        button.Foreground = selected ? UiBrush(255, 255, 255) : UiBrush(216, 231, 243);
        button.BorderBrush = selected ? UiBrush(8, 127, 201) : UiBrush(36, 81, 116);
    }

    private static Button UiButton(string text, string styleKey = "OutlineButtonStyle")
    {
        var button = new Button { Content = text, Margin = new Thickness(3) };
        ApplyButtonStyle(button, styleKey);
        return button;
    }

    private static void SetAutomationId(DependencyObject element, string automationId) =>
        AutomationProperties.SetAutomationId(element, automationId);

    private void BuildUi()
    {
        Title = "BDM — Boitier Download Manager";
        // The app's packaged App.xaml loads, but any generated Window.InitializeComponent
        // currently throws XamlParseException on the Windows runner. Build this same
        // interaction surface in code so the actual desktop window remains usable.
        ActiveSummary = UiText("0 ACTIF", 12, true);
        PausedSummary = UiText("0 EN PAUSE", 12, true);
        CompleteSummary = UiText("0 TERMINÉ", 12, true);
        SetAutomationId(ActiveSummary, "Bdm.ActiveSummary");
        SetAutomationId(PausedSummary, "Bdm.PausedSummary");
        SetAutomationId(CompleteSummary, "Bdm.CompleteSummary");
        HomeNav = UiButton("Accueil", "SelectedNavButtonStyle");
        QueueNav = UiButton("File d’attente");
        SettingsNav = UiButton("Paramètres");
        SetAutomationId(HomeNav, "Bdm.Home");
        SetAutomationId(QueueNav, "Bdm.Queue");
        SetAutomationId(SettingsNav, "Bdm.Settings");
        HomePage = new Border();
        QueuePage = new Border { Visibility = Visibility.Collapsed };
        SettingsPage = new Border { Visibility = Visibility.Collapsed };
        EngineStateText = UiText("Initialisation du moteur…", 12, true);
        FilterAll = UiButton("Tout", "FilterSelectedButtonStyle");
        SearchBox = new TextBox { PlaceholderText = "Rechercher un téléchargement…", Width = 280 };
        DownloadList = new ListView { SelectionMode = ListViewSelectionMode.Single, DisplayMemberPath = nameof(DownloadItem.Name) };
        SetAutomationId(FilterAll, "Bdm.Filter.all");
        SetAutomationId(SearchBox, "Bdm.Search");
        SetAutomationId(DownloadList, "Bdm.DownloadList");
        HomeEmptyState = new StackPanel { Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center };
        HomeEmptyTitle = UiText("Votre file est vide", 20, true);
        HomeEmptyMessage = UiText("Ajoutez une adresse ou importez un fichier torrent ou Metalink.");
        SetAutomationId(HomeEmptyTitle, "Bdm.EmptyTitle");
        QueueLimitInfo = UiText("Limite transmise au moteur aria2.", 13);
        QueueLimitText = UiText("3", 16, true);
        QueueCountText = UiText("0 tâche(s)", 13);
        QueueList = new ListView { SelectionMode = ListViewSelectionMode.Single, DisplayMemberPath = nameof(DownloadItem.Name) };
        SetAutomationId(QueueList, "Bdm.QueueList");
        QueueEmptyState = new StackPanel { Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center };
        StartupToggle = new ToggleSwitch { Header = "Démarrer avec Windows", OnContent = "Oui", OffContent = "Non" };
        CloseBehaviorCombo = new ComboBox { MinWidth = 260 };
        CloseBehaviorCombo.Items.Add(new ComboBoxItem { Content = "Demander à chaque fois" });
        CloseBehaviorCombo.Items.Add(new ComboBoxItem { Content = "Continuer en arrière-plan" });
        CloseBehaviorCombo.Items.Add(new ComboBoxItem { Content = "Quitter après sauvegarde" });
        DownloadFolderBox = new TextBox { PlaceholderText = "Dossier de téléchargement" };
        SetAutomationId(DownloadFolderBox, "Bdm.DownloadFolder");
        GlobalSpeedCombo = new ComboBox { MinWidth = 220 };
        SetAutomationId(GlobalSpeedCombo, "Bdm.GlobalSpeed");
        SetAutomationId(StartupToggle, "Bdm.StartupToggle");
        SetAutomationId(CloseBehaviorCombo, "Bdm.CloseBehavior");
        foreach (var option in new[] { "Sans limite", "1 Mo/s", "5 Mo/s", "10 Mo/s" })
            GlobalSpeedCombo.Items.Add(new ComboBoxItem { Content = option });
        EdgeCaptureToggle = new ToggleSwitch { Header = "Détection automatique", IsEnabled = false };
        ItemCount = UiText("0 éléments", 12, true);

        var root = new Grid { Background = UiBrush(7, 24, 45) };
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(58) });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(52) });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(30) });

        var header = new Border { Padding = new Thickness(20, 0, 20, 0), Background = UiBrush(12, 33, 59) };
        var headerBar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 20, VerticalAlignment = VerticalAlignment.Center };
        var brand = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        brand.Children.Add(UiText("BDM", 20, true));
        brand.Children.Add(UiText("BOITIER DOWNLOAD MANAGER", 11, true));
        headerBar.Children.Add(brand);
        headerBar.Children.Add(ActiveSummary);
        headerBar.Children.Add(PausedSummary);
        headerBar.Children.Add(CompleteSummary);
        headerBar.Children.Add(EngineStateText);
        header.Child = headerBar;
        Grid.SetRow(header, 0);
        root.Children.Add(header);

        var navigation = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Padding = new Thickness(14, 7, 14, 7), Background = UiBrush(10, 32, 56) };
        var addLink = UiButton("＋ Ajouter un lien", "AccentButtonStyle");
        addLink.Click += AddLink_Click;
        navigation.Children.Add(addLink);
        HomeNav.Click += Home_Click;
        QueueNav.Click += Queue_Click;
        SettingsNav.Click += Settings_Click;
        navigation.Children.Add(HomeNav);
        navigation.Children.Add(QueueNav);
        var torrent = UiButton("Torrent / Metalink");
        SetAutomationId(torrent, "Bdm.Torrent");
        torrent.Click += Torrent_Click;
        navigation.Children.Add(torrent);
        var pauseAll = UiButton("Tout mettre en pause");
        pauseAll.Click += PauseAll_Click;
        navigation.Children.Add(pauseAll);
        var clearCompleted = UiButton("Retirer les terminés");
        clearCompleted.Click += ClearCompleted_Click;
        navigation.Children.Add(clearCompleted);
        navigation.Children.Add(SettingsNav);
        Grid.SetRow(navigation, 1);
        root.Children.Add(navigation);

        var body = new Grid { Margin = new Thickness(20, 14, 20, 10) };
        var home = new StackPanel { Spacing = 10 };
        home.Children.Add(UiText("Téléchargements", 28, true));
        home.Children.Add(UiText("Retrouvez et gérez vos téléchargements depuis un seul endroit.", 14));
        var homeToolbar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        FilterAll.Tag = "all";
        FilterAll.Click += Filter_Click;
        homeToolbar.Children.Add(FilterAll);
        foreach (var (label, key) in new[] { ("Actifs", "active"), ("En attente", "waiting"), ("En pause", "paused"), ("Terminés", "complete"), ("Erreurs", "error") })
        {
            var filter = UiButton(label, "FilterButtonStyle");
            SetAutomationId(filter, $"Bdm.Filter.{key}");
            filter.Tag = key;
            filter.Click += Filter_Click;
            homeToolbar.Children.Add(filter);
        }
        SearchBox.TextChanged += Search_TextChanged;
        homeToolbar.Children.Add(SearchBox);
        home.Children.Add(homeToolbar);
        var itemActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        var pauseSelected = UiButton("Pause / reprendre");
        SetAutomationId(pauseSelected, "Bdm.ToggleSelected");
        pauseSelected.Click += (sender, args) =>
        {
            if (sender is Button button && DownloadList.SelectedItem is DownloadItem item)
            {
                button.Tag = item;
                ToggleDownload_Click(sender, args);
            }
        };
        itemActions.Children.Add(pauseSelected);
        var limitSelected = UiButton("Limite de débit");
        limitSelected.Click += (sender, args) =>
        {
            if (sender is Button button && DownloadList.SelectedItem is DownloadItem item)
            {
                button.Tag = item;
                Limit_Click(sender, args);
            }
        };
        itemActions.Children.Add(limitSelected);
        var detailsSelected = UiButton("Détails");
        detailsSelected.Click += (sender, args) =>
        {
            if (sender is Button button && DownloadList.SelectedItem is DownloadItem item)
            {
                button.Tag = item;
                Details_Click(sender, args);
            }
        };
        itemActions.Children.Add(detailsSelected);
        var removeSelected = UiButton("Retirer");
        removeSelected.Click += (sender, args) =>
        {
            if (sender is Button button && DownloadList.SelectedItem is DownloadItem item)
            {
                button.Tag = item;
                Remove_Click(sender, args);
            }
        };
        itemActions.Children.Add(removeSelected);
        home.Children.Add(itemActions);
        DownloadList.ItemsSource = Items;
        DownloadList.Height = 390;
        home.Children.Add(DownloadList);
        HomeEmptyState.Children.Add(HomeEmptyTitle);
        HomeEmptyState.Children.Add(HomeEmptyMessage);
        var emptyAdd = UiButton("Ajouter un téléchargement", "AccentButtonStyle");
        emptyAdd.Click += AddLink_Click;
        HomeEmptyState.Children.Add(emptyAdd);
        home.Children.Add(HomeEmptyState);
        HomePage.Padding = new Thickness(0);
        HomePage.Child = home;
        body.Children.Add(HomePage);

        var queue = new StackPanel { Spacing = 12 };
        queue.Children.Add(UiText("Gestionnaire de file", 28, true));
        queue.Children.Add(UiText("Choisissez l’ordre et le nombre de téléchargements lancés en même temps."));
        queue.Children.Add(QueueLimitInfo);
        var queueControls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var minus = UiButton("−");
        minus.Click += QueueLimitMinus_Click;
        var plus = UiButton("+");
        plus.Click += QueueLimitPlus_Click;
        queueControls.Children.Add(minus);
        queueControls.Children.Add(QueueLimitText);
        queueControls.Children.Add(plus);
        queueControls.Children.Add(QueueCountText);
        queue.Children.Add(queueControls);
        QueueList.ItemsSource = QueueItems;
        QueueList.Height = 420;
        queue.Children.Add(QueueList);
        QueueEmptyState.Children.Add(UiText("La file est à jour", 18, true));
        queue.Children.Add(QueueEmptyState);
        QueuePage.Child = queue;
        body.Children.Add(QueuePage);

        var settings = new StackPanel { Spacing = 12, MaxWidth = 720 };
        settings.Children.Add(UiText("Paramètres", 28, true));
        settings.Children.Add(StartupToggle);
        settings.Children.Add(UiText("À la fermeture de la fenêtre"));
        settings.Children.Add(CloseBehaviorCombo);
        settings.Children.Add(UiText("Dossier de téléchargement"));
        settings.Children.Add(DownloadFolderBox);
        var browse = UiButton("Parcourir…");
        browse.Click += BrowseFolder_Click;
        settings.Children.Add(browse);
        settings.Children.Add(UiText("Limite globale de débit"));
        settings.Children.Add(GlobalSpeedCombo);
        settings.Children.Add(EdgeCaptureToggle);
        SettingsPage.Child = settings;
        body.Children.Add(SettingsPage);
        Grid.SetRow(body, 2);
        root.Children.Add(body);

        var footer = new Border { Padding = new Thickness(18, 0, 18, 0), Background = UiBrush(10, 32, 56) };
        var footerBar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
        footerBar.Children.Add(ItemCount);
        footerBar.Children.Add(UiText("BDM · alpha", 12, true));
        footer.Child = footerBar;
        Grid.SetRow(footer, 3);
        root.Children.Add(footer);

        StartupToggle.Toggled += StartupToggle_Toggled;
        CloseBehaviorCombo.SelectionChanged += CloseBehaviorCombo_SelectionChanged;
        GlobalSpeedCombo.SelectionChanged += GlobalSpeedCombo_SelectionChanged;
        DownloadFolderBox.LostFocus += DownloadFolderBox_LostFocus;
        root.Loaded += RootGrid_Loaded;
        Content = root;
        ShowPage("home");
    }

    public MainWindow() : this(new Aria2DownloadService()) { }

    public MainWindow(IDownloadService service)
    {
        _service = service;
        App.WriteStartupDiagnostic("MainWindow constructor entered; composing the WinUI tree in code because compiled Window XAML fails in the unpackaged runtime.");
        BuildUi();
        App.WriteStartupDiagnostic("MainWindow control tree constructed without compiled Window XAML.");
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
        {
            try { SystemBackdrop = new MicaBackdrop(); }
            catch (Exception exception) { App.WriteStartupDiagnostic($"Mica backdrop unavailable; continuing without it: {exception}"); }
        }
        var hwnd = WindowNative.GetWindowHandle(this);
        var appWindow = AppWindow.GetFromWindowId(Win32Interop.GetWindowIdFromWindow(hwnd));
        appWindow.Resize(new SizeInt32(1180, 760));
        appWindow.Closing += AppWindow_Closing;
        EngineStateText.Text = _service.IsConnected ? "Moteur connecté" : "Initialisation du moteur…";
        RefreshList();
    }

    private async void RootGrid_Loaded(object sender, RoutedEventArgs e)
    {
        if (_settingsLoaded) return;
        _settingsLoaded = true;

        var loaded = await _settingsStore.LoadAsync();
        _settings = loaded.Settings;
        StartupToggle.IsOn = _settings.LaunchAtStartup;
        CloseBehaviorCombo.SelectedIndex = _settings.CloseBehaviorIndex;
        DownloadFolderBox.Text = _settings.DownloadDirectory;
        var speedOptions = new long[] { 0, 1_000_000, 5_000_000, 10_000_000 };
        GlobalSpeedCombo.SelectedIndex = Array.IndexOf(speedOptions, _settings.GlobalSpeedLimitBytesPerSecond);

        string? engineWarning = null;
        try
        {
            await _service.InitializeAsync(_settings);
            EngineStateText.Text = _service.IsConnected ? "Moteur connecté" : "Moteur non connecté";
            QueueLimitInfo.Text = _service.IsConnected ? "Limite transmise à aria2." : "Valeur d’aperçu uniquement.";
        }
        catch (Exception exception)
        {
            App.WriteStartupDiagnostic($"aria2 initialization failed: {exception}");
            EngineStateText.Text = "Moteur indisponible";
            QueueLimitInfo.Text = "Limite non appliquée : moteur aria2 indisponible.";
            engineWarning = "Le moteur aria2 n’a pas pu démarrer. Vérifiez que aria2c.exe et ses bibliothèques sont installés dans le dossier aria2 de BDM.";
        }

        if (_service.IsConnected)
        {
            try { await _service.SetConcurrentLimitAsync(_settings.MaxConcurrentDownloads); }
            catch { engineWarning = "Les préférences du moteur n’ont pas pu être appliquées."; }
        }

        SessionRestoreResult session;
        try { session = await _service.RestoreSessionAsync(); }
        catch { session = new SessionRestoreResult(false, "La session aria2 n’a pas pu être lue ; la file affichera les tâches disponibles dans le moteur."); }

        _settingsLoading = false;
        RefreshList();
        var warnings = new[] { loaded.Warning, session.Warning, engineWarning }
            .Where(message => !string.IsNullOrWhiteSpace(message))
            .ToArray();
        if (warnings.Length > 0)
        {
            // Keep startup non-modal: a dialog here blocks the UI dispatcher and prevents
            // browser-bridge requests from being handled while the main window is visible.
            QueueLimitInfo.Text = string.Join(" ", warnings);
            EngineStateText.Text = _service.IsConnected ? "Attention requise" : "Moteur indisponible";
        }

        _browserMessageServer = new BrowserMessageServer(HandleBrowserRequestAsync);
        _browserMessageServer.Start();
        if (_service.IsConnected)
        {
            _refreshTimer = DispatcherQueue.CreateTimer();
            _refreshTimer.Interval = TimeSpan.FromSeconds(1);
            _refreshTimer.Tick += async (_, _) =>
            {
                try
                {
                    await _service.RefreshAsync();
                    RefreshList();
                    EngineStateText.Text = _service.IsConnected ? "Moteur connecté" : "Moteur indisponible";
                }
                catch
                {
                    EngineStateText.Text = "Moteur indisponible";
                }
            };
            _refreshTimer.Start();
        }
    }

    private async Task<BrowserBridgeReply> HandleBrowserRequestAsync(BrowserBridgeRequest request, CancellationToken cancellationToken)
    {
        if (!_service.IsConnected)
            return new BrowserBridgeReply("rejected", false, "Le moteur aria2 n’est pas prêt ; le téléchargement du navigateur reste inchangé.");
        if (request.Version != 1 || request.Type != "add-downloads" || request.Urls is null || request.Urls.Count is < 1 or > 20)
            return new BrowserBridgeReply("rejected", false, "La demande du navigateur est invalide.");

        var parsed = new List<Uri>();
        foreach (var value in request.Urls)
        {
            if (string.IsNullOrWhiteSpace(value) || value.Length > 8192 ||
                !Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
                !new[] { "http", "https", "ftp", "sftp", "magnet" }.Contains(uri.Scheme, StringComparer.OrdinalIgnoreCase))
                return new BrowserBridgeReply("rejected", false, "Un ou plusieurs liens ne sont pas compatibles avec BDM.");
            parsed.Add(uri);
        }

        var completion = new TaskCompletionSource<BrowserBridgeReply>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var requestDeadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        requestDeadline.CancelAfter(TimeSpan.FromSeconds(18));
        var requestToken = requestDeadline.Token;
        if (!DispatcherQueue.TryEnqueue(async () =>
        {
            var acceptedCount = 0;
            try
            {
                foreach (var uri in parsed)
                {
                    requestToken.ThrowIfCancellationRequested();
                    await _service.AddUriAsync(uri.AbsoluteUri, DownloadFolderBox.Text, new DownloadOptions(), startPaused: false, cancellationToken: requestToken);
                    acceptedCount++;
                }
                _filter = "all";
                UpdateFilterButtons();
                completion.TrySetResult(new BrowserBridgeReply("accepted", true, $"{acceptedCount} lien(s) ajouté(s) à la file de BDM."));
            }
            catch (OperationCanceledException)
            {
                completion.TrySetResult(acceptedCount > 0
                    ? new BrowserBridgeReply("accepted", true, $"{acceptedCount} lien(s) ajouté(s) ; le reste de la demande a été interrompu.")
                    : new BrowserBridgeReply("rejected", false, "La demande a été interrompue avant l’ajout d’un lien."));
            }
            catch
            {
                completion.TrySetResult(acceptedCount > 0
                    ? new BrowserBridgeReply("accepted", true, $"{acceptedCount} lien(s) ajouté(s) ; certains liens n’ont pas pu être ajoutés.")
                    : new BrowserBridgeReply("rejected", false, "BDM n’a pas pu ajouter ces liens."));
            }

            if (acceptedCount > 0)
            {
                // Acknowledge successful additions before slower refresh/session RPCs so the
                // browser never falls back to a duplicate download just because saving is slow.
                try
                {
                    await _service.RefreshAsync(CancellationToken.None);
                    RefreshList();
                    await _service.SaveSessionAsync(CancellationToken.None);
                }
                catch
                {
                    // aria2 keeps its session periodically and on clean shutdown; the timer also refreshes the UI.
                }
            }
        }))
            return new BrowserBridgeReply("rejected", false, "La fenêtre BDM n’est pas disponible.");

        try { return await completion.Task.WaitAsync(TimeSpan.FromSeconds(20), cancellationToken); }
        catch (TimeoutException)
        {
            requestDeadline.Cancel();
            return new BrowserBridgeReply("rejected", false, "BDM n’a pas répondu avant le délai de commande.");
        }
    }

    private async void AppWindow_Closing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_allowClose) return;
        args.Cancel = true;
        if (_closeInProgress) return;
        _closeInProgress = true;
        _refreshTimer?.Stop();
        try
        {
            if (_browserMessageServer is not null)
            {
                await _browserMessageServer.DisposeAsync();
                _browserMessageServer = null;
            }
            if (_service.IsConnected) await _service.SaveSessionAsync();
            await _service.ShutdownAsync();
            _allowClose = true;
            Close();
        }
        catch
        {
            _closeInProgress = false;
            _refreshTimer?.Start();
            if (_browserMessageServer is null)
            {
                _browserMessageServer = new BrowserMessageServer(HandleBrowserRequestAsync);
                _browserMessageServer.Start();
            }
            await ShowMessageAsync("Arrêt différé", "BDM n’a pas pu arrêter le moteur proprement. La fenêtre reste ouverte afin d’éviter de laisser un processus aria2 sans contrôle.");
        }
    }

    private async Task PersistSettingsAsync(BdmSettings settings)
    {
        if (_settingsLoading || !_settingsLoaded) return;
        _settings = settings;
        try
        {
            await _settingsStore.SaveAsync(_settings);
        }
        catch
        {
            await ShowMessageAsync("Préférences non enregistrées", "BDM n’a pas pu écrire le fichier de préférences dans le profil Windows. Vérifiez les droits d’accès et réessayez.");
        }
    }

    private async void StartupToggle_Toggled(object sender, RoutedEventArgs e)
    {
        await PersistSettingsAsync(_settings with { LaunchAtStartup = StartupToggle.IsOn });
    }

    private async void CloseBehaviorCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (CloseBehaviorCombo.SelectedIndex >= 0)
            await PersistSettingsAsync(_settings with { CloseBehaviorIndex = CloseBehaviorCombo.SelectedIndex });
    }

    private async void GlobalSpeedCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var values = new long[] { 0, 1_000_000, 5_000_000, 10_000_000 };
        if (GlobalSpeedCombo.SelectedIndex >= 0 && GlobalSpeedCombo.SelectedIndex < values.Length)
        {
            var limit = values[GlobalSpeedCombo.SelectedIndex];
            await PersistSettingsAsync(_settings with { GlobalSpeedLimitBytesPerSecond = limit });
            if (_service.IsConnected)
                await TryRunServiceActionAsync("appliquer la limite globale de débit", () => _service.SetGlobalSpeedLimitAsync(limit));
        }
    }

    private async void DownloadFolderBox_LostFocus(object sender, RoutedEventArgs e)
    {
        await PersistSettingsAsync(_settings with { DownloadDirectory = DownloadFolderBox.Text });
    }

    private void RefreshList()
    {
        var query = SearchBox.Text.Trim();
        IEnumerable<DownloadItem> visible = _service.Items;
        if (_filter != "all") visible = visible.Where(item => StatusKey(item.Status) == _filter);
        if (!string.IsNullOrWhiteSpace(query))
            visible = visible.Where(item => item.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase) || item.Source.Contains(query, StringComparison.CurrentCultureIgnoreCase));

        Items.Clear();
        foreach (var item in visible) Items.Add(item);
        var isEmpty = Items.Count == 0;
        DownloadList.Visibility = isEmpty ? Visibility.Collapsed : Visibility.Visible;
        HomeEmptyState.Visibility = isEmpty ? Visibility.Visible : Visibility.Collapsed;
        HomeEmptyTitle.Text = string.IsNullOrWhiteSpace(query) ? "Aucun téléchargement dans cette vue" : "Aucun résultat";
        HomeEmptyMessage.Text = string.IsNullOrWhiteSpace(query)
            ? $"Aucun élément pour le filtre « {FilterLabel(_filter)} ». Ajoutez une adresse ou importez un fichier."
            : "Aucun téléchargement ne correspond à votre recherche. Essayez un autre nom ou une autre adresse.";

        ActiveSummary.Text = $"{_service.Items.Count(x => x.Status == "En cours")} ACTIF";
        PausedSummary.Text = $"{_service.Items.Count(x => x.Status == "En pause")} EN PAUSE";
        CompleteSummary.Text = $"{_service.Items.Count(x => x.Status == "Terminé")} TERMINÉ";
        ItemCount.Text = $"{Items.Count} élément{(Items.Count == 1 ? "" : "s")}";
        RefreshQueue();
    }

    private void RefreshQueue()
    {
        var queued = _service.Items.Where(x => x.Status is "En attente" or "En pause").ToList();
        QueueItems.Clear();
        foreach (var item in queued) QueueItems.Add(item);
        QueueLimitText.Text = _service.ConcurrentLimit.ToString();
        QueueCountText.Text = $"{queued.Count} tâche{(queued.Count == 1 ? "" : "s")}";
        QueueEmptyState.Visibility = queued.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        QueueList.Visibility = queued.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private static string StatusKey(string status) => status switch
    {
        "En cours" => "active",
        "En attente" => "waiting",
        "En pause" => "paused",
        "Terminé" => "complete",
        "Erreur" => "error",
        _ => "all",
    };

    private static string FilterLabel(string filter) => filter switch
    {
        "active" => "actifs",
        "waiting" => "en attente",
        "paused" => "en pause",
        "complete" => "terminés",
        "error" => "en erreur",
        _ => "tous",
    };

    private void ShowPage(string page)
    {
        HomePage.Visibility = page == "home" ? Visibility.Visible : Visibility.Collapsed;
        QueuePage.Visibility = page == "queue" ? Visibility.Visible : Visibility.Collapsed;
        SettingsPage.Visibility = page == "settings" ? Visibility.Visible : Visibility.Collapsed;

        ApplyButtonStyle(HomeNav, page == "home" ? "SelectedNavButtonStyle" : "OutlineButtonStyle");
        ApplyButtonStyle(QueueNav, page == "queue" ? "SelectedNavButtonStyle" : "OutlineButtonStyle");
        ApplyButtonStyle(SettingsNav, page == "settings" ? "SelectedNavButtonStyle" : "OutlineButtonStyle");
        if (page == "home") RefreshList();
        if (page == "queue") RefreshQueue();
    }

    private void Home_Click(object sender, RoutedEventArgs e) => ShowPage("home");
    private void Queue_Click(object sender, RoutedEventArgs e) => ShowPage("queue");
    private void Settings_Click(object sender, RoutedEventArgs e) => ShowPage("settings");

    private void Filter_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not string key) return;
        _filter = key;
        foreach (var filter in FindFilterButtons())
            ApplyButtonStyle(filter, filter.Tag?.ToString() == key ? "FilterSelectedButtonStyle" : "FilterButtonStyle");
        RefreshList();
    }

    private IEnumerable<Button> FindFilterButtons()
    {
        yield return FilterAll;
        if (Content is not FrameworkElement root) yield break;
        foreach (var button in FindVisualChildren<Button>(root))
            if (!ReferenceEquals(button, FilterAll) && button.Tag is string tag && new[] { "active", "waiting", "paused", "complete", "error" }.Contains(tag))
                yield return button;
    }

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject parent) where T : DependencyObject
    {
        var count = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(parent);
        for (var i = 0; i < count; i++)
        {
            var child = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(parent, i);
            if (child is T match) yield return match;
            foreach (var nested in FindVisualChildren<T>(child)) yield return nested;
        }
    }

    private void Search_TextChanged(object sender, TextChangedEventArgs e) => RefreshList();

    private async void AddLink_Click(object sender, RoutedEventArgs e)
    {
        var urls = new TextBox
        {
            PlaceholderText = "https://exemple.fr/fichier.zip",
            AcceptsReturn = true,
            MinHeight = 75,
            TextWrapping = TextWrapping.Wrap,
        };
        var destination = new TextBox { Text = DownloadFolderBox.Text, PlaceholderText = "Téléchargements" };
        var browse = UiButton("Parcourir…");
        browse.Click += async (_, _) =>
        {
            var folder = await PickFolderAsync();
            if (!string.IsNullOrWhiteSpace(folder)) destination.Text = folder;
        };
        var destinationRow = new Grid { ColumnSpacing = 8 };
        destinationRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        destinationRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        destinationRow.Children.Add(destination);
        Grid.SetColumn(browse, 1);
        destinationRow.Children.Add(browse);

        var startMode = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, SelectedIndex = 0 };
        startMode.Items.Add(new ComboBoxItem { Content = "Dès l’ajout" });
        startMode.Items.Add(new ComboBoxItem { Content = "Ajouter en pause" });
        var speedLimit = CreateSpeedLimitCombo();
        var connections = CreateConnectionsCombo();
        var continueOnInterruption = new CheckBox { Content = "Reprendre après une interruption", IsChecked = true };
        var content = new StackPanel { Spacing = 11 };
        content.Children.Add(new TextBlock { Text = "Une adresse par ligne. Les liens seront ajoutés séparément.", FontSize = 13, TextWrapping = TextWrapping.Wrap });
        content.Children.Add(urls);
        content.Children.Add(new TextBlock { Text = "Dossier de destination", FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        content.Children.Add(destinationRow);
        content.Children.Add(new TextBlock { Text = "Démarrage", FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        content.Children.Add(startMode);
        content.Children.Add(new TextBlock { Text = "Options avancées · appliquées au moteur aria2", FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Margin = new Thickness(0, 4, 0, 0) });
        content.Children.Add(new TextBlock { Text = "Limite de débit par tâche", FontSize = 12 });
        content.Children.Add(speedLimit);
        content.Children.Add(new TextBlock { Text = "Connexions au serveur", FontSize = 12 });
        content.Children.Add(connections);
        content.Children.Add(continueOnInterruption);
        content.Children.Add(new TextBlock { Text = "La destination, la reprise, les connexions et la limite par tâche sont transmis à aria2.", FontSize = 12, TextWrapping = TextWrapping.Wrap });

        var dialog = new ContentDialog
        {
            Title = "Ajouter un téléchargement",
            Content = content,
            PrimaryButtonText = "Ajouter à la file",
            CloseButtonText = "Annuler",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = Content.XamlRoot,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

        var entries = urls.Text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (entries.Length == 0)
        {
            await ShowMessageAsync("Adresse manquante", "Saisissez au moins une adresse de téléchargement.");
            return;
        }

        var parsed = new List<Uri>();
        foreach (var raw in entries)
        {
            if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri) || !new[] { "http", "https", "ftp", "sftp", "magnet" }.Contains(uri.Scheme, StringComparer.OrdinalIgnoreCase))
            {
                await ShowMessageAsync("Lien non reconnu", "Utilisez HTTP, HTTPS, FTP, SFTP ou un lien magnet.");
                return;
            }
            parsed.Add(uri);
        }

        var advancedOptions = ReadDownloadOptions(speedLimit, connections, continueOnInterruption);
        foreach (var uri in parsed)
        {
            if (!await TryRunServiceActionAsync("ajouter le téléchargement", () => _service.AddUriAsync(
                uri.AbsoluteUri,
                destination.Text,
                advancedOptions,
                startPaused: startMode.SelectedIndex == 1))) return;
        }

        if (!await TryRunServiceActionAsync("actualiser la file", () => _service.RefreshAsync())) return;
        DownloadFolderBox.Text = destination.Text;
        await PersistSettingsAsync(_settings with { DownloadDirectory = destination.Text });
        _filter = "all";
        UpdateFilterButtons();
        ShowPage("home");
        await ShowMessageAsync(_service.IsConnected ? "Ajouté à aria2" : "Ajout simulé", _service.IsConnected
            ? "Les tâches ont été transmises au moteur aria2."
            : "Les éléments ont été ajoutés à la file de démonstration ; aucun transfert réel n’est lancé.");
    }

    private async void Torrent_Click(object sender, RoutedEventArgs e)
    {
        var magnetInput = new TextBox
        {
            PlaceholderText = "magnet:?xt=urn:btih:… ou URL Metalink",
            MinHeight = 40,
        };
        var torrentSpeedLimit = CreateSpeedLimitCombo();
        var torrentConnections = CreateConnectionsCombo();
        var torrentContinue = new CheckBox { Content = "Reprendre après une interruption", IsChecked = true };
        var torrentAdvancedToggle = new CheckBox { Content = "Options BitTorrent avancées" };
        var torrentPeerLimit = CreateBitTorrentPeerLimitCombo();
        var torrentSeedRatio = CreateBitTorrentSeedRatioCombo();
        var torrentAdvancedPanel = new StackPanel { Spacing = 7, Visibility = Visibility.Collapsed };
        torrentAdvancedPanel.Children.Add(new TextBlock { Text = "Nombre maximal de pairs", FontSize = 12 });
        torrentAdvancedPanel.Children.Add(torrentPeerLimit);
        torrentAdvancedPanel.Children.Add(new TextBlock { Text = "Arrêter le partage après ce ratio", FontSize = 12 });
        torrentAdvancedPanel.Children.Add(torrentSeedRatio);
        torrentAdvancedToggle.Checked += (_, _) => torrentAdvancedPanel.Visibility = Visibility.Visible;
        torrentAdvancedToggle.Unchecked += (_, _) => torrentAdvancedPanel.Visibility = Visibility.Collapsed;
        var torrentContent = new StackPanel { Spacing = 9 };
        torrentContent.Children.Add(new TextBlock { Text = "Collez un magnet ou une URL Metalink, ou choisissez un fichier local.", FontSize = 14, TextWrapping = TextWrapping.Wrap });
        torrentContent.Children.Add(magnetInput);
        torrentContent.Children.Add(new TextBlock { Text = "Formats locaux acceptés : .torrent, .metalink et .meta4.", FontSize = 12, Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(Colors.LightGray) });
        torrentContent.Children.Add(new TextBlock { Text = "Options avancées · appliquées au moteur aria2", FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Margin = new Thickness(0, 4, 0, 0) });
        torrentContent.Children.Add(new TextBlock { Text = "Limite de débit", FontSize = 12 });
        torrentContent.Children.Add(torrentSpeedLimit);
        torrentContent.Children.Add(new TextBlock { Text = "Connexions au serveur", FontSize = 12 });
        torrentContent.Children.Add(torrentConnections);
        torrentContent.Children.Add(torrentContinue);
        torrentContent.Children.Add(torrentAdvancedToggle);
        torrentContent.Children.Add(torrentAdvancedPanel);
        var dialog = new ContentDialog
        {
            Title = "Ajouter un torrent ou un Metalink",
            Content = torrentContent,
            PrimaryButtonText = "Ajouter le lien",
            SecondaryButtonText = "Choisir un fichier…",
            CloseButtonText = "Annuler",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = Content.XamlRoot,
        };
        var result = await dialog.ShowAsync();
        var torrentOptions = ReadDownloadOptions(torrentSpeedLimit, torrentConnections, torrentContinue) with
        {
            BitTorrentMaxPeers = torrentAdvancedToggle.IsChecked == true ? ReadSelectedInt(torrentPeerLimit) : null,
            BitTorrentSeedRatio = torrentAdvancedToggle.IsChecked == true ? ReadSelectedDouble(torrentSeedRatio) : null,
        };
        if (result == ContentDialogResult.Secondary)
        {
            var automationTorrentPath = Environment.GetEnvironmentVariable("BDM_UI_AUTOMATION_TORRENT_PATH");
            Environment.SetEnvironmentVariable("BDM_UI_AUTOMATION_TORRENT_PATH", null);
            var file = string.IsNullOrWhiteSpace(automationTorrentPath)
                ? await PickTorrentOrMetalinkAsync()
                : await StorageFile.GetFileFromPathAsync(automationTorrentPath);
            if (file is null) return;
            var extension = Path.GetExtension(file.Name).ToLowerInvariant();
            byte[] document;
            try { document = await ReadMetadataFileAsync(file); }
            catch (Exception)
            {
                await ShowMessageAsync("Fichier illisible", "BDM n’a pas pu lire ce fichier ou il dépasse la limite de 16 Mo.");
                return;
            }
            var bytes = (ReadOnlyMemory<byte>)document;
            var optionsForFile = torrentOptions;
            if (extension == ".torrent")
            {
                IReadOnlyList<TorrentFileDescriptor> torrentFiles;
                try { torrentFiles = TorrentMetainfoReader.ReadMultiFileEntries(document); }
                catch (InvalidDataException)
                {
                    await ShowMessageAsync("Métadonnées torrent invalides", "BDM ne peut pas afficher la sélection des fichiers de ce torrent. Vérifiez le fichier puis réessayez.");
                    return;
                }
                if (torrentFiles.Count > 1)
                {
                    var selection = await SelectTorrentFilesAsync(file.Name, torrentFiles);
                    if (!selection.Confirmed) return;
                    optionsForFile = optionsForFile with { SelectedTorrentFiles = selection.SelectedIndices };
                }
            }
            Func<Task> addOperation = extension == ".torrent"
                ? () => _service.AddTorrentAsync(bytes, file.Name, DownloadFolderBox.Text, optionsForFile, startPaused: false)
                : () => _service.AddMetalinkAsync(bytes, file.Name, DownloadFolderBox.Text, torrentOptions, startPaused: false);
            if (!await TryRunServiceActionAsync("importer le fichier", addOperation)) return;
        }
        else if (result == ContentDialogResult.Primary)
        {
            var value = magnetInput.Text.Trim();
            if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
                !(uri.Scheme.Equals("magnet", StringComparison.OrdinalIgnoreCase) ||
                  (uri.Scheme is "http" or "https") && uri.AbsolutePath.EndsWith(".metalink", StringComparison.OrdinalIgnoreCase) ||
                  (uri.Scheme is "http" or "https") && uri.AbsolutePath.EndsWith(".meta4", StringComparison.OrdinalIgnoreCase)))
            {
                await ShowMessageAsync("Lien invalide", "Saisissez un magnet ou une URL se terminant par .metalink ou .meta4.");
                return;
            }
            if (!await TryRunServiceActionAsync("ajouter le lien", () => _service.AddUriAsync(uri.AbsoluteUri, DownloadFolderBox.Text, torrentOptions, startPaused: false))) return;
        }
        else return;

        if (!await TryRunServiceActionAsync("actualiser la file", () => _service.RefreshAsync())) return;
        _filter = "all";
        UpdateFilterButtons();
        ShowPage("home");
        await ShowMessageAsync(_service.IsConnected ? "Envoyé à aria2" : "Ajout simulé", _service.IsConnected
            ? "Le contenu ou lien a été transmis au moteur aria2."
            : "L’élément est visible dans la file de démonstration ; aucun transfert réel n’est lancé.");
    }

    private static ComboBox CreateSpeedLimitCombo()
    {
        var combo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, SelectedIndex = 0 };
        combo.Items.Add(new ComboBoxItem { Content = "Sans limite par tâche", Tag = 0L });
        combo.Items.Add(new ComboBoxItem { Content = "1 Mo/s", Tag = 1_000_000L });
        combo.Items.Add(new ComboBoxItem { Content = "5 Mo/s", Tag = 5_000_000L });
        combo.Items.Add(new ComboBoxItem { Content = "10 Mo/s", Tag = 10_000_000L });
        return combo;
    }

    private static ComboBox CreateConnectionsCombo()
    {
        var combo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, SelectedIndex = 0 };
        foreach (var count in new[] { 1, 2, 4, 8 })
            combo.Items.Add(new ComboBoxItem { Content = count == 1 ? "1 connexion" : $"{count} connexions", Tag = count });
        return combo;
    }

    private static ComboBox CreateBitTorrentPeerLimitCombo()
    {
        var combo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, SelectedIndex = 0 };
        combo.Items.Add(new ComboBoxItem { Content = "Par défaut aria2", Tag = 0 });
        foreach (var count in new[] { 20, 50, 100, 200 })
            combo.Items.Add(new ComboBoxItem { Content = count.ToString(), Tag = count });
        return combo;
    }

    private static ComboBox CreateBitTorrentSeedRatioCombo()
    {
        var combo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, SelectedIndex = 0 };
        combo.Items.Add(new ComboBoxItem { Content = "Par défaut aria2", Tag = 0d });
        combo.Items.Add(new ComboBoxItem { Content = "1:1", Tag = 1d });
        combo.Items.Add(new ComboBoxItem { Content = "2:1", Tag = 2d });
        combo.Items.Add(new ComboBoxItem { Content = "5:1", Tag = 5d });
        return combo;
    }

    private static int? ReadSelectedInt(ComboBox combo) =>
        (combo.SelectedItem as ComboBoxItem)?.Tag is int value && value > 0 ? value : null;

    private static double? ReadSelectedDouble(ComboBox combo) =>
        (combo.SelectedItem as ComboBoxItem)?.Tag is double value && value > 0 ? value : null;

    private static DownloadOptions ReadDownloadOptions(ComboBox speedLimit, ComboBox connections, CheckBox continueOnInterruption)
    {
        var speed = (speedLimit.SelectedItem as ComboBoxItem)?.Tag is long limit ? limit : 0;
        var connectionCount = (connections.SelectedItem as ComboBoxItem)?.Tag is int count ? count : 1;
        return new DownloadOptions
        {
            MaxDownloadBytesPerSecond = speed,
            MaxConnectionsPerServer = connectionCount,
            ContinueOnInterruption = continueOnInterruption.IsChecked == true,
        };
    }

    private static string GlyphFor(string name)
    {
        var extension = Path.GetExtension(name).ToLowerInvariant();
        return extension switch
        {
            ".mp4" or ".mkv" or ".mov" => "\uE714",
            ".mp3" or ".flac" or ".wav" => "\uE8D6",
            ".pdf" or ".txt" or ".csv" => "\uE8A5",
            _ => "\uE8B7",
        };
    }

    private async Task<string?> PickFolderAsync()
    {
        var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.Downloads };
        picker.FileTypeFilter.Add("*");
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
        var folder = await picker.PickSingleFolderAsync();
        return folder?.Path;
    }

    private async Task<StorageFile?> PickTorrentOrMetalinkAsync()
    {
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.Downloads };
        picker.FileTypeFilter.Add(".torrent");
        picker.FileTypeFilter.Add(".metalink");
        picker.FileTypeFilter.Add(".meta4");
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
        return await picker.PickSingleFileAsync();
    }

    private static async Task<byte[]> ReadMetadataFileAsync(StorageFile file)
    {
        const int maximumBytes = 16 * 1024 * 1024;
        var properties = await file.GetBasicPropertiesAsync();
        if (properties.Size is 0 or > maximumBytes)
            throw new InvalidDataException("Le fichier est vide ou dépasse la taille maximale.");

        await using var input = await file.OpenStreamForReadAsync();
        using var output = new MemoryStream((int)properties.Size);
        var buffer = new byte[32 * 1024];
        while (true)
        {
            var read = await input.ReadAsync(buffer.AsMemory());
            if (read == 0) break;
            if (output.Length + read > maximumBytes)
                throw new InvalidDataException("Le fichier dépasse la taille maximale.");
            output.Write(buffer, 0, read);
        }
        if (output.Length == 0) throw new InvalidDataException("Le fichier est vide.");
        return output.ToArray();
    }

    private async Task<TorrentFileSelectionResult> SelectTorrentFilesAsync(string torrentName, IReadOnlyList<TorrentFileDescriptor> files)
    {
        var selectionItems = new ObservableCollection<TorrentFileSelectionItem>(files.Select(file => new TorrentFileSelectionItem(file)));
        var selectedSize = new TextBlock { FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
        void RefreshSelectedSize()
        {
            var selected = selectionItems.Where(item => item.IsSelected).ToList();
            selectedSize.Text = $"Sélection : {selected.Count} fichier(s) · {DownloadItem.FormatBytes(selected.Sum(item => item.Length))}";
        }
        foreach (var item in selectionItems)
            item.PropertyChanged += (_, args) => { if (args.PropertyName == nameof(TorrentFileSelectionItem.IsSelected)) RefreshSelectedSize(); };
        RefreshSelectedSize();

        var fileList = new ListView
        {
            ItemsSource = selectionItems,
            ItemTemplate = (DataTemplate)((Grid)Content).Resources["TorrentFileSelectionTemplate"],
            SelectionMode = ListViewSelectionMode.None,
            MaxHeight = 340,
            MinHeight = 120,
        };
        SetAutomationId(fileList, "Bdm.TorrentFileList");
        AutomationProperties.SetName(fileList, "Fichiers contenus dans le torrent");
        SetAutomationId(selectedSize, "Bdm.TorrentSelectionSummary");
        var content = new StackPanel { Spacing = 8 };
        content.Children.Add(new TextBlock { Text = $"Choisissez les fichiers à télécharger depuis « {torrentName} ». Tout est sélectionné par défaut.", TextWrapping = TextWrapping.Wrap });
        content.Children.Add(fileList);
        content.Children.Add(selectedSize);
        var dialog = new ContentDialog
        {
            Title = "Sélectionner les fichiers du torrent",
            Content = content,
            PrimaryButtonText = "Ajouter la sélection",
            CloseButtonText = "Annuler",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = Content.XamlRoot,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
            return new TorrentFileSelectionResult(false, null);

        var selectedFiles = selectionItems.Where(item => item.IsSelected).ToList();
        if (selectedFiles.Count == 0)
        {
            await ShowMessageAsync("Aucun fichier sélectionné", "Sélectionnez au moins un fichier à télécharger.");
            return new TorrentFileSelectionResult(false, null);
        }

        var indices = selectedFiles.Count == selectionItems.Count
            ? null
            : string.Join(',', selectedFiles.Select(item => item.Index));
        return new TorrentFileSelectionResult(true, indices);
    }

    private sealed record TorrentFileSelectionResult(bool Confirmed, string? SelectedIndices);

    private async void BrowseFolder_Click(object sender, RoutedEventArgs e)
    {
        var folder = await PickFolderAsync();
        if (string.IsNullOrWhiteSpace(folder)) return;
        DownloadFolderBox.Text = folder;
        await PersistSettingsAsync(_settings with { DownloadDirectory = folder });
    }

    private async void QueueLimitMinus_Click(object sender, RoutedEventArgs e)
    {
        if (!await TryRunServiceActionAsync("modifier la limite de file", () => _service.SetConcurrentLimitAsync(_service.ConcurrentLimit - 1))) return;
        await PersistSettingsAsync(_settings with { MaxConcurrentDownloads = _service.ConcurrentLimit });
        RefreshQueue();
        QueueLimitInfo.Text = _service.IsConnected ? "Limite appliquée au moteur aria2." : "Valeur d’aperçu uniquement.";
    }

    private async void QueueLimitPlus_Click(object sender, RoutedEventArgs e)
    {
        if (!await TryRunServiceActionAsync("modifier la limite de file", () => _service.SetConcurrentLimitAsync(_service.ConcurrentLimit + 1))) return;
        await PersistSettingsAsync(_settings with { MaxConcurrentDownloads = _service.ConcurrentLimit });
        RefreshQueue();
        QueueLimitInfo.Text = _service.IsConnected ? "Limite appliquée au moteur aria2." : "Valeur d’aperçu uniquement.";
    }

    private async void MoveQueue_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: DownloadItem item, CommandParameter: string direction }) return;
        if (!await TryRunServiceActionAsync("réorganiser la file", () => _service.MoveQueuedAsync(item, direction == "up" ? -1 : 1))) return;
        RefreshQueue();
    }

    private void UpdateFilterButtons()
    {
        foreach (var filter in FindFilterButtons())
            ApplyButtonStyle(filter, filter.Tag?.ToString() == _filter ? "FilterSelectedButtonStyle" : "FilterButtonStyle");
    }

    private async void ToggleDownload_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: DownloadItem item }) return;
        if (item.Status == "Terminé")
        {
            try
            {
                if (File.Exists(item.TargetPath))
                    Process.Start(new ProcessStartInfo(item.TargetPath) { UseShellExecute = true });
                else
                    await ShowMessageAsync("Fichier introuvable", "Le téléchargement est marqué terminé, mais le fichier n’est pas présent à l’emplacement connu.");
            }
            catch { await ShowMessageAsync("Ouverture impossible", "Windows n’a pas pu ouvrir ce fichier."); }
            return;
        }
        if (!await TryRunServiceActionAsync("modifier l’état du téléchargement", () => _service.ToggleAsync(item))) return;
        RefreshList();
    }

    private async void Limit_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: DownloadItem item }) return;
        if (!await TryRunServiceActionAsync("modifier la limite de débit", () => _service.SetLimitedAsync(item, !item.Limited))) return;
        await ShowMessageAsync("Limite de débit", item.Limited
            ? $"Limite activée à {Math.Max(1, item.Options.MaxDownloadBytesPerSecond / 1_000_000d):0.#} Mo/s."
            : "Limite personnalisée désactivée pour cette tâche.");
    }

    private async void Details_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: DownloadItem item }) return;
        var limitBytes = item.Limited && item.Options.MaxDownloadBytesPerSecond == 0 ? 1_000_000 : item.Options.MaxDownloadBytesPerSecond;
        var speed = limitBytes == 0 ? "Sans limite par tâche" : $"{limitBytes / 1_000_000d:0.#} Mo/s";
        var details = $"État : {item.Status}\nTaille : {item.SizeText}\nSource : {item.Source}\nDébit actuel : {item.Speed}\nTemps restant : {item.Eta}\nLimite par tâche : {speed}\nConnexions au serveur : {item.Options.MaxConnectionsPerServer}\nReprise après interruption : {(item.Options.ContinueOnInterruption ? "Oui" : "Non")}";
        if (item.Options.BitTorrentMaxPeers is { } maxPeers) details += $"\nMaximum de pairs BitTorrent : {maxPeers}";
        if (item.Options.BitTorrentSeedRatio is { } seedRatio) details += $"\nRatio d’arrêt du partage : {seedRatio:0.##}:1";
        if (!string.IsNullOrWhiteSpace(item.ErrorMessage)) details += $"\n{item.ErrorMessage}";
        await ShowMessageAsync(item.Name, details);
    }

    private async void Folder_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: DownloadItem item }) return;
        var path = item.TargetPath;
        var directory = Path.GetDirectoryName(path);
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
            await ShowMessageAsync("Dossier indisponible", "Le dossier du téléchargement n’est pas disponible sur ce poste.");
            return;
        }

        try
        {
            var startInfo = new ProcessStartInfo("explorer.exe") { UseShellExecute = true };
            if (File.Exists(path)) startInfo.ArgumentList.Add($"/select,{path}");
            else startInfo.ArgumentList.Add(directory);
            Process.Start(startInfo);
        }
        catch { await ShowMessageAsync("Ouverture impossible", "Windows n’a pas pu ouvrir le dossier de destination."); }
    }

    private async void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: DownloadItem item }) return;
        var dialog = new ContentDialog
        {
            Title = "Retirer ce téléchargement ?",
            Content = "La tâche sera retirée d’aria2. Le fichier téléchargé ne sera pas supprimé.",
            PrimaryButtonText = "Retirer",
            CloseButtonText = "Annuler",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = Content.XamlRoot,
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            if (!await TryRunServiceActionAsync("retirer le téléchargement", () => _service.RemoveAsync(item))) return;
            RefreshList();
        }
    }

    private async void PauseAll_Click(object sender, RoutedEventArgs e)
    {
        if (!await TryRunServiceActionAsync("mettre les téléchargements en pause", () => _service.PauseAllAsync())) return;
        RefreshList();
    }

    private async void ClearCompleted_Click(object sender, RoutedEventArgs e)
    {
        var completed = _service.Items.Where(x => x.Status == "Terminé").ToList();
        if (completed.Count == 0) { await ShowMessageAsync("Aucun résultat", "Il n’y a aucun téléchargement terminé à retirer."); return; }
        var dialog = new ContentDialog
        {
            Title = "Retirer les téléchargements terminés ?",
            Content = $"{completed.Count} résultat(s) seront retirés de la liste. Les fichiers ne seront pas supprimés.",
            PrimaryButtonText = "Retirer les résultats",
            CloseButtonText = "Annuler",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = Content.XamlRoot,
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            if (!await TryRunServiceActionAsync("retirer les téléchargements terminés", async () => { await _service.ClearCompletedAsync(); })) return;
            RefreshList();
        }
    }

    private async Task<bool> TryRunServiceActionAsync(string action, Func<Task> operation)
    {
        try
        {
            await operation();
            try
            {
                await _service.SaveSessionAsync();
            }
            catch
            {
                await ShowMessageAsync("Session non enregistrée", "L’action a été appliquée, mais BDM n’a pas pu sauvegarder l’état de la file. La reprise au prochain lancement pourrait être incomplète.");
            }
            return true;
        }
        catch (OperationCanceledException)
        {
            await ShowMessageAsync("Délai dépassé", $"La commande « {action} » n’a pas répondu à temps. Vérifiez l’état du moteur avant de réessayer.");
            return false;
        }
        catch
        {
            // Ne pas afficher d’exception RPC brute : elle peut contenir des URL ou identifiants.
            await ShowMessageAsync("Action indisponible", $"Impossible de {action}. Vérifiez l’état du moteur, puis réessayez.");
            return false;
        }
    }

    private async Task ShowMessageAsync(string title, string message)
    {
        var dialog = new ContentDialog
        {
            Title = title,
            Content = message,
            CloseButtonText = "Compris",
            XamlRoot = Content.XamlRoot,
        };
        await dialog.ShowAsync();
    }
}
