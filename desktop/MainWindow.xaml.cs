using System.Diagnostics;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.Storage.Pickers;
using Windows.System;
using WinRT.Interop;
using WebGallery.Admin.Services;

namespace WebGallery.Admin;

public sealed partial class MainWindow : Window
{
    private readonly IntPtr _hwnd;
    private readonly ServerController _server = new();
    private readonly TrayIconService _tray;
    private readonly AdminPrefs _prefs;

    private EnvConfig _config;
    private bool _loading = true;
    private bool _dirty;
    private bool _updatingMasterSwitch;
    private bool _forceExit;

    public MainWindow(bool startMinimized)
    {
        InitializeComponent();
        NavView.SelectedItem = NavOverview;

        _hwnd = WindowNative.GetWindowHandle(this);
        TryConfigureWindowChrome();

        _prefs = AdminPrefs.Load();
        _config = EnvConfig.Load(AppPaths.EnvFilePath);

        // If AppData .env doesn't exist yet and we're running in dev repo with server/.env, copy defaults into AppData once
        SeedInitialEnvIfMissing();

        _tray = new TrayIconService(_hwnd, AppPaths.IconPath)
        {
            IsServerRunning = () => _server.State is ServerState.Running or ServerState.Starting,
        };
        _tray.OpenAdminRequested += () => DispatcherQueue.TryEnqueue(ShowFromTray);
        _tray.OpenGalleryRequested += () => DispatcherQueue.TryEnqueue(OpenGalleryInBrowser);
        _tray.ToggleServerRequested += () => DispatcherQueue.TryEnqueue(async () => await ToggleServerAsync());
        _tray.RestartServerRequested += () => DispatcherQueue.TryEnqueue(async () => await RestartServerAsync());
        _tray.ExitRequested += () => DispatcherQueue.TryEnqueue(async () => await ExitApplicationAsync());

        _server.StateChanged += (state, detail) => DispatcherQueue.TryEnqueue(() => UpdateServerStatusUi(state, detail));
        _server.LogAppended += line => DispatcherQueue.TryEnqueue(() => AppendLogLine(line));

        AppWindow.Closing += AppWindow_Closing;

        LoadConfigIntoUi();
        RefreshCertificatePanels();
        UpdateServerStatusUi(_server.State, _server.StatusDetail);

        if (startMinimized)
            AppWindow.Hide();

        if (_prefs.AutoStartServer)
            DispatcherQueue.TryEnqueue(async () => await StartServerAsync());
    }

    private void TryConfigureWindowChrome()
    {
        try
        {
            SystemBackdrop = new MicaBackdrop();
        }
        catch { /* Windows 10 fallback */ }

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);

        if (File.Exists(AppPaths.IconPath))
            AppWindow.SetIcon(AppPaths.IconPath);

        AppWindow.Resize(new SizeInt32(1040, 740));
        var display = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary);
        if (display is not null)
        {
            var wa = display.WorkArea;
            var x = wa.X + Math.Max(0, (wa.Width - 1040) / 2);
            var y = wa.Y + Math.Max(0, (wa.Height - 740) / 2);
            AppWindow.Move(new PointInt32(x, y));
        }

        if (AppWindow.TitleBar is { } tb)
        {
            tb.ButtonBackgroundColor = Colors.Transparent;
            tb.ButtonInactiveBackgroundColor = Colors.Transparent;
        }
    }

    private void SeedInitialEnvIfMissing()
    {
        if (File.Exists(AppPaths.EnvFilePath)) return;
        var (_, workDir) = AppPaths.FindServerBinary();
        if (workDir is null) return;
        var devEnv = Path.Combine(workDir, ".env");
        if (!File.Exists(devEnv)) return;

        try
        {
            File.Copy(devEnv, AppPaths.EnvFilePath, overwrite: false);
            _config = EnvConfig.Load(AppPaths.EnvFilePath);
        }
        catch { }
    }

    private void AppWindow_Closing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (!_forceExit && _prefs.MinimizeToTrayOnClose)
        {
            args.Cancel = true;
            AppWindow.Hide();
            return;
        }

        _tray.Dispose();
        _server.Dispose();
    }

    private void ShowFromTray()
    {
        AppWindow.Show();
        Activate();
    }

    private async Task ExitApplicationAsync()
    {
        _forceExit = true;
        await _server.StopAsync();
        _tray.Dispose();
        _server.Dispose();
        Close();
        Application.Current.Exit();
    }

    // -------------------------------------------------------------------------
    // Navigation
    // -------------------------------------------------------------------------
    private void NavView_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (PageOverview is null) return;
        var tag = (args.SelectedItemContainer?.Tag as string) ?? "overview";
        PageOverview.Visibility = tag == "overview" ? Visibility.Visible : Visibility.Collapsed;
        PageAccess.Visibility = tag == "access" ? Visibility.Visible : Visibility.Collapsed;
        PageNetwork.Visibility = tag == "network" ? Visibility.Visible : Visibility.Collapsed;
        PageSecurity.Visibility = tag == "security" ? Visibility.Visible : Visibility.Collapsed;
        PagePerf.Visibility = tag == "perf" ? Visibility.Visible : Visibility.Collapsed;

        if (tag == "security")
            RefreshCertificatePanels();
    }

    // -------------------------------------------------------------------------
    // Load / Read Config <-> UI
    // -------------------------------------------------------------------------
    private void LoadConfigIntoUi()
    {
        _loading = true;
        try
        {
            // Overview
            var (exe, _) = AppPaths.FindServerBinary();
            ServerBinaryHint.Text = exe is not null
                ? $"Server binary: {exe}"
                : "Server binary not found — run scripts\\install-app.ps1 or build server\\WebGallery.csproj.";
            DataDirText.Text = AppPaths.DataDir;
            StartWithWindowsSwitch.IsOn = AdminPrefs.IsStartWithWindowsEnabled();
            AutoStartServerSwitch.IsOn = _prefs.AutoStartServer;
            MinimizeToTraySwitch.IsOn = _prefs.MinimizeToTrayOnClose;

            // Access & Folders
            RadioAllDrives.IsChecked = _config.FullAccess;
            RadioScoped.IsChecked = !_config.FullAccess;
            UpdateAccessModeVisuals();
            RenderScopedFolders();

            // Network & mDNS
            HttpsSwitch.IsOn = _config.HttpsEnabled;
            SelectBindPreset(_config.BindHost);
            HttpsPortBox.Value = _config.HttpsPort;
            HttpPortBox.Value = _config.HttpPort;
            ExtraTlsHostsBox.Text = _config.ExtraTlsHosts;
            CustomCertBox.Text = _config.CustomTlsCert;
            CustomCertPwdBox.Password = _config.CustomTlsPassword;
            CustomKeyBox.Text = _config.CustomTlsKey;

            MdnsSwitch.IsOn = _config.MdnsEnabled;
            MdnsHostBox.Text = _config.MdnsHost;
            MdnsIpBox.Text = _config.MdnsExplicitIp;
            MdnsLegacySwitch.IsOn = _config.MdnsLegacyUnicast;

            // Security
            MtlsSwitch.IsOn = _config.RequireClientCert;

            // Performance & Logging
            var autoDefault = Math.Clamp(Environment.ProcessorCount / 2, 2, 8);
            ThumbThreadHint.Text = $"Auto uses half of your {Environment.ProcessorCount} logical CPU cores ({autoDefault} workers). Active media playback always preempts background workers.";
            ThumbAutoSwitch.IsOn = _config.ThumbThreadsAuto;
            ThumbCountBox.Value = _config.ThumbThreadsCount;
            ThumbCountBox.IsEnabled = !_config.ThumbThreadsAuto;

            MetaAutoSwitch.IsOn = _config.MetaThreadsAuto;
            MetaCountBox.Value = _config.MetaThreadsCount;
            MetaCountBox.IsEnabled = !_config.MetaThreadsAuto;

            FlattenUnlimitedSwitch.IsOn = _config.FlattenUnlimited;
            FlattenCapBox.Value = _config.MaxFlatEntries;
            FlattenCapBox.IsEnabled = !_config.FlattenUnlimited;

            SelectLogLevel(_config.LogLevel);
            UpdateQuickLinks();
            SetDirty(false);
        }
        finally
        {
            _loading = false;
        }
    }

    private void SyncUiIntoConfig()
    {
        _config.FullAccess = RadioAllDrives.IsChecked == true;
        _config.HttpsEnabled = HttpsSwitch.IsOn;

        var bindTag = (BindPresetCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "0.0.0.0";
        _config.BindHost = bindTag == "custom"
            ? (string.IsNullOrWhiteSpace(BindCustomBox.Text) ? "localhost" : BindCustomBox.Text.Trim())
            : bindTag;

        _config.HttpsPort = double.IsNaN(HttpsPortBox.Value) ? 5211 : Math.Clamp((int)HttpsPortBox.Value, 1, 65535);
        _config.HttpPort = double.IsNaN(HttpPortBox.Value) ? 5210 : Math.Clamp((int)HttpPortBox.Value, 0, 65535);
        _config.ExtraTlsHosts = ExtraTlsHostsBox.Text.Trim();
        _config.CustomTlsCert = CustomCertBox.Text.Trim();
        _config.CustomTlsPassword = CustomCertPwdBox.Password;
        _config.CustomTlsKey = CustomKeyBox.Text.Trim();

        _config.RequireClientCert = MtlsSwitch.IsOn;

        _config.MdnsEnabled = MdnsSwitch.IsOn;
        _config.MdnsHost = string.IsNullOrWhiteSpace(MdnsHostBox.Text) ? "webgallery.local" : MdnsHostBox.Text.Trim();
        _config.MdnsExplicitIp = MdnsIpBox.Text.Trim();
        _config.MdnsLegacyUnicast = MdnsLegacySwitch.IsOn;

        _config.ThumbThreadsAuto = ThumbAutoSwitch.IsOn;
        _config.ThumbThreadsCount = double.IsNaN(ThumbCountBox.Value) ? 4 : Math.Clamp((int)ThumbCountBox.Value, 1, 64);

        _config.MetaThreadsAuto = MetaAutoSwitch.IsOn;
        _config.MetaThreadsCount = double.IsNaN(MetaCountBox.Value) ? 4 : Math.Clamp((int)MetaCountBox.Value, 1, 64);

        _config.FlattenUnlimited = FlattenUnlimitedSwitch.IsOn;
        _config.MaxFlatEntries = double.IsNaN(FlattenCapBox.Value) ? 100000 : Math.Clamp((int)FlattenCapBox.Value, 1000, 10_000_000);

        _config.LogLevel = (LogLevelCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "none";
        UpdateQuickLinks();
    }

    private void SelectBindPreset(string bindHost)
    {
        if (bindHost is "0.0.0.0" or "*" or "+" or "::")
        {
            BindPresetCombo.SelectedIndex = 0;
            BindCustomBox.Visibility = Visibility.Collapsed;
            BindCustomBox.Text = "";
        }
        else if (bindHost.Equals("localhost", StringComparison.OrdinalIgnoreCase) || bindHost == "127.0.0.1")
        {
            BindPresetCombo.SelectedIndex = 1;
            BindCustomBox.Visibility = Visibility.Collapsed;
            BindCustomBox.Text = "";
        }
        else
        {
            BindPresetCombo.SelectedIndex = 2;
            BindCustomBox.Visibility = Visibility.Visible;
            BindCustomBox.Text = bindHost;
        }
    }

    private void SelectLogLevel(string level)
    {
        for (int i = 0; i < LogLevelCombo.Items.Count; i++)
        {
            if (LogLevelCombo.Items[i] is ComboBoxItem item &&
                string.Equals(item.Tag as string, level, StringComparison.OrdinalIgnoreCase))
            {
                LogLevelCombo.SelectedIndex = i;
                return;
            }
        }
        LogLevelCombo.SelectedIndex = 0;
    }

    private void UpdateQuickLinks()
    {
        GalleryUrlText.Text = _config.PrimaryGalleryUrl;
        OpenSetupPageBtn.IsEnabled = _config.HttpsEnabled && _config.HttpPort > 0;
    }

    private void SetDirty(bool dirty)
    {
        _dirty = dirty;
        DirtyBar.Visibility = dirty ? Visibility.Visible : Visibility.Collapsed;
        var running = _server.State is ServerState.Running or ServerState.Starting;
        SaveAndRestartBtn.Content = running ? "Save & Restart Server" : "Save & Start Server";
    }

    private void ShowBanner(string title, string message, InfoBarSeverity severity = InfoBarSeverity.Informational)
    {
        BannerInfo.Title = title;
        BannerInfo.Message = message;
        BannerInfo.Severity = severity;
        BannerInfo.IsOpen = true;
    }

    // -------------------------------------------------------------------------
    // Master Switch & Server Lifecycle
    // -------------------------------------------------------------------------
    private void UpdateServerStatusUi(ServerState state, string detail)
    {
        var isRunning = state == ServerState.Running;
        var isBusy = state is ServerState.Starting or ServerState.Stopping;

        StatusTitle.Text = state switch
        {
            ServerState.Running => "Server Running",
            ServerState.Starting => "Starting Server…",
            ServerState.Stopping => "Stopping Server…",
            ServerState.Error => "Server Error",
            _ => "Server Stopped",
        };
        StatusSubtitle.Text = detail;

        StatusDot.Fill = new SolidColorBrush(state switch
        {
            ServerState.Running => ColorHelper.FromArgb(255, 52, 199, 89),
            ServerState.Starting or ServerState.Stopping => ColorHelper.FromArgb(255, 255, 185, 0),
            ServerState.Error => ColorHelper.FromArgb(255, 242, 92, 78),
            _ => ColorHelper.FromArgb(255, 138, 138, 138),
        });

        _updatingMasterSwitch = true;
        MasterSwitch.IsOn = state is ServerState.Running or ServerState.Starting;
        MasterSwitch.IsEnabled = !isBusy;
        _updatingMasterSwitch = false;

        RestartServerBtn.IsEnabled = isRunning;
        OpenGalleryBtn.IsEnabled = isRunning;

        var runningLabel = isRunning ? "Running" : state.ToString();
        _tray.UpdateTooltip($"Web Gallery — {runningLabel}");

        if (_dirty)
            SaveAndRestartBtn.Content = isRunning ? "Save & Restart Server" : "Save & Start Server";
    }

    private async void MasterSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (_updatingMasterSwitch || _loading) return;
        if (MasterSwitch.IsOn)
            await StartServerAsync();
        else
            await _server.StopAsync();
    }

    private async Task ToggleServerAsync()
    {
        if (_server.State is ServerState.Running or ServerState.Starting)
            await _server.StopAsync();
        else
            await StartServerAsync();
    }

    private async Task StartServerAsync()
    {
        SyncUiIntoConfig();
        if (_config.RequireClientCert && !_config.HttpsEnabled)
        {
            ShowBanner("Invalid TLS configuration", "Mutual TLS requires HTTPS-Only Transport to be enabled.", InfoBarSeverity.Error);
            UpdateServerStatusUi(ServerState.Stopped, "mTLS requires HTTPS");
            return;
        }
        SetDirty(false);
        var ok = await _server.StartAsync(_config);
        if (ok)
        {
            BannerInfo.IsOpen = false;
            RefreshCertificatePanels();
        }
        else
        {
            ShowBanner("Could not start server", _server.StatusDetail, InfoBarSeverity.Error);
        }
    }

    private async Task RestartServerAsync()
    {
        SyncUiIntoConfig();
        SetDirty(false);
        var ok = await _server.RestartAsync(_config);
        if (ok)
        {
            ShowBanner("Server restarted", _server.StatusDetail, InfoBarSeverity.Success);
            RefreshCertificatePanels();
        }
        else
        {
            ShowBanner("Restart failed", _server.StatusDetail, InfoBarSeverity.Error);
        }
    }

    private async void RestartServerBtn_Click(object sender, RoutedEventArgs e) => await RestartServerAsync();

    // -------------------------------------------------------------------------
    // Dynamic Access Control (All Drives <-> Scoped Folders)
    // -------------------------------------------------------------------------
    private void AccessModeRadio_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        UpdateAccessModeVisuals();
        SyncUiIntoConfig();
        SetDirty(true);
    }

    private void UpdateAccessModeVisuals()
    {
        var full = RadioAllDrives.IsChecked == true;
        FullAccessNotice.Visibility = full ? Visibility.Visible : Visibility.Collapsed;
        ScopedFoldersPanel.Visibility = full ? Visibility.Collapsed : Visibility.Visible;

        var accent = (Brush)Application.Current.Resources["SwissAccentBrush"];
        var subtle = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"];
        ModeAllDrivesCard.BorderBrush = full ? accent : subtle;
        ModeAllDrivesCard.BorderThickness = new Thickness(full ? 2 : 1);
        ModeScopedCard.BorderBrush = !full ? accent : subtle;
        ModeScopedCard.BorderThickness = new Thickness(!full ? 2 : 1);
    }

    private void RenderScopedFolders()
    {
        ScopedFoldersList.Children.Clear();
        ScopedCountHeader.Text = $"Allowed Folders ({_config.ScopedRoots.Count})";
        EmptyFoldersState.Visibility = _config.ScopedRoots.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        foreach (var folder in _config.ScopedRoots)
        {
            var exists = Directory.Exists(folder);
            var row = new Border
            {
                Background = (Brush)Application.Current.Resources["LayerFillColorDefaultBrush"],
                BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 10, 10, 10),
            };

            var grid = new Grid { ColumnSpacing = 10 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var icon = new FontIcon
            {
                Glyph = "\uE8B7",
                FontSize = 16,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = exists
                    ? (Brush)Application.Current.Resources["TextFillColorPrimaryBrush"]
                    : new SolidColorBrush(ColorHelper.FromArgb(255, 255, 185, 0)),
            };
            Grid.SetColumn(icon, 0);

            var pathStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
            pathStack.Children.Add(new TextBlock
            {
                Text = folder,
                FontFamily = new FontFamily("Consolas"),
                FontSize = 13,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            pathStack.Children.Add(new TextBlock
            {
                Text = exists ? "Ready — accessible to gallery" : "Folder currently not found on disk",
                FontSize = 11,
                Foreground = exists
                    ? (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"]
                    : new SolidColorBrush(ColorHelper.FromArgb(255, 255, 185, 0)),
            });
            Grid.SetColumn(pathStack, 1);

            var openBtn = new Button
            {
                Content = new FontIcon { Glyph = "\uE8DA", FontSize = 14 },
                IsEnabled = exists,
                VerticalAlignment = VerticalAlignment.Center,
            };
            ToolTipService.SetToolTip(openBtn, "Open in File Explorer");
            var folderCopy = folder;
            openBtn.Click += (_, _) => OpenInExplorer(folderCopy);
            Grid.SetColumn(openBtn, 2);

            var removeBtn = new Button
            {
                Content = new FontIcon { Glyph = "\uE74D", FontSize = 14 },
                VerticalAlignment = VerticalAlignment.Center,
            };
            ToolTipService.SetToolTip(removeBtn, "Remove folder");
            removeBtn.Click += (_, _) =>
            {
                _config.ScopedRoots.RemoveAll(r => r.Equals(folderCopy, StringComparison.OrdinalIgnoreCase));
                RenderScopedFolders();
                SetDirty(true);
            };
            Grid.SetColumn(removeBtn, 3);

            grid.Children.Add(icon);
            grid.Children.Add(pathStack);
            grid.Children.Add(openBtn);
            grid.Children.Add(removeBtn);
            row.Child = grid;
            ScopedFoldersList.Children.Add(row);
        }
    }

    private async void BrowseFolderBtn_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.PicturesLibrary };
        picker.FileTypeFilter.Add("*");
        InitializeWithWindow.Initialize(picker, _hwnd);

        var picked = await picker.PickSingleFolderAsync();
        if (picked is null || string.IsNullOrWhiteSpace(picked.Path)) return;

        AddScopedFolder(picked.Path);
    }

    private void AddManualFolderBtn_Click(object sender, RoutedEventArgs e)
    {
        var path = ManualFolderBox.Text.Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(path)) return;
        if (AddScopedFolder(path))
            ManualFolderBox.Text = "";
    }

    private void ManualFolderBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            AddManualFolderBtn_Click(sender, e);
            e.Handled = true;
        }
    }

    private bool AddScopedFolder(string rawPath)
    {
        try
        {
            var full = Path.GetFullPath(rawPath).TrimEnd('\\', '/');
            if (full.Length == 2 && full[1] == ':') full += "\\";
            if (_config.ScopedRoots.Any(r => r.Equals(full, StringComparison.OrdinalIgnoreCase)))
            {
                ShowBanner("Folder already added", full, InfoBarSeverity.Informational);
                return false;
            }
            _config.ScopedRoots.Add(full);
            RenderScopedFolders();
            SetDirty(true);
            return true;
        }
        catch (Exception ex)
        {
            ShowBanner("Invalid folder path", ex.Message, InfoBarSeverity.Warning);
            return false;
        }
    }

    // -------------------------------------------------------------------------
    // Network, Custom Certs, Performance & Logging Event Handlers
    // -------------------------------------------------------------------------
    private void EnvField_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        SyncUiIntoConfig();
        SetDirty(true);
    }

    private void EnvText_Changed(object sender, TextChangedEventArgs e)
    {
        if (_loading) return;
        SyncUiIntoConfig();
        SetDirty(true);
    }

    private void CustomCertPwdBox_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        SyncUiIntoConfig();
        SetDirty(true);
    }

    private void EnvNumber_Changed(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_loading) return;
        SyncUiIntoConfig();
        SetDirty(true);
    }

    private void BindPresetCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        var tag = (BindPresetCombo.SelectedItem as ComboBoxItem)?.Tag as string;
        BindCustomBox.Visibility = tag == "custom" ? Visibility.Visible : Visibility.Collapsed;
        SyncUiIntoConfig();
        SetDirty(true);
    }

    private void ThreadAutoSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        ThumbCountBox.IsEnabled = !ThumbAutoSwitch.IsOn;
        MetaCountBox.IsEnabled = !MetaAutoSwitch.IsOn;
        SyncUiIntoConfig();
        SetDirty(true);
    }

    private void FlattenUnlimitedSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        FlattenCapBox.IsEnabled = !FlattenUnlimitedSwitch.IsOn;
        SyncUiIntoConfig();
        SetDirty(true);
    }

    private void LogLevelCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        SyncUiIntoConfig();
        SetDirty(true);
    }

    private async void BrowseCustomCertBtn_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker();
        picker.FileTypeFilter.Add(".pfx");
        picker.FileTypeFilter.Add(".p12");
        picker.FileTypeFilter.Add(".crt");
        picker.FileTypeFilter.Add(".pem");
        InitializeWithWindow.Initialize(picker, _hwnd);
        var file = await picker.PickSingleFileAsync();
        if (file is not null) CustomCertBox.Text = file.Path;
    }

    private async void BrowseCustomKeyBtn_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker();
        picker.FileTypeFilter.Add(".key");
        picker.FileTypeFilter.Add(".pem");
        InitializeWithWindow.Initialize(picker, _hwnd);
        var file = await picker.PickSingleFileAsync();
        if (file is not null) CustomKeyBox.Text = file.Path;
    }

    // -------------------------------------------------------------------------
    // Security & Client Certificate Manager
    // -------------------------------------------------------------------------
    private void RefreshCertificatePanels()
    {
        var fp = ServerController.GetRootCaFingerprint();
        CaFingerprintText.Text = fp is not null
            ? fp
            : "Not generated yet — start the server once with HTTPS enabled to auto-create your Local Root CA.";
        InstallCaBtn.IsEnabled = fp is not null;

        var clients = ServerController.LoadIssuedClients();
        IssuedClientsList.Children.Clear();
        EmptyClientsText.Visibility = clients.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        foreach (var c in clients)
        {
            var row = new Border
            {
                Background = (Brush)Application.Current.Resources["LayerFillColorDefaultBrush"],
                BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 10, 10, 10),
            };

            var grid = new Grid { ColumnSpacing = 10 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var info = new StackPanel { Spacing = 2 };
            info.Children.Add(new TextBlock { Text = c.Name, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, FontSize = 14 });
            info.Children.Add(new TextBlock
            {
                Text = $"Serial: {c.Serial}  ·  Expires: {c.ExpiresUtc:yyyy-MM-dd}",
                FontFamily = new FontFamily("Consolas"),
                FontSize = 11.5,
                Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
            });
            Grid.SetColumn(info, 0);

            var badgeColor = c.Status switch
            {
                "ACTIVE" => ColorHelper.FromArgb(255, 45, 164, 78),
                "REVOKED" => ColorHelper.FromArgb(255, 220, 68, 55),
                _ => ColorHelper.FromArgb(255, 180, 130, 30),
            };
            var badge = new Border
            {
                Background = new SolidColorBrush(badgeColor),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(8, 3, 8, 3),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = c.Status,
                    FontSize = 11,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    Foreground = new SolidColorBrush(Colors.White),
                },
            };
            Grid.SetColumn(badge, 1);

            var revokeBtn = new Button
            {
                Content = "Revoke",
                IsEnabled = c.Status == "ACTIVE",
                VerticalAlignment = VerticalAlignment.Center,
            };
            var serialCopy = c.Serial;
            var nameCopy = c.Name;
            revokeBtn.Click += async (_, _) =>
            {
                var (ok, output) = await _server.RevokeClientCertAsync(serialCopy);
                ShowBanner(ok ? $"Revoked {nameCopy}" : "Revocation failed", output,
                    ok ? InfoBarSeverity.Success : InfoBarSeverity.Error);
                RefreshCertificatePanels();
            };
            Grid.SetColumn(revokeBtn, 2);

            grid.Children.Add(info);
            grid.Children.Add(badge);
            grid.Children.Add(revokeBtn);
            row.Child = grid;
            IssuedClientsList.Children.Add(row);
        }
    }

    private void InstallCaBtn_Click(object sender, RoutedEventArgs e)
    {
        var (ok, msg) = ServerController.InstallRootCaForCurrentUser();
        ShowBanner(ok ? "Root CA Trusted" : "Trust Failed", msg, ok ? InfoBarSeverity.Success : InfoBarSeverity.Error);
    }

    private async void IssueCertBtn_Click(object sender, RoutedEventArgs e)
    {
        var name = IssueDeviceNameBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            ShowBanner("Device name required", "Enter a device name (e.g. My-Phone) before issuing a certificate.", InfoBarSeverity.Warning);
            return;
        }

        IssueCertBtn.IsEnabled = false;
        try
        {
            var days = double.IsNaN(IssueDaysBox.Value) ? 1095 : Math.Clamp((int)IssueDaysBox.Value, 1, 3650);
            var (ok, output, p12Path) = await _server.IssueClientCertAsync(
                name, IssuePinBox.Password, days, IssueInstallLocalCheck.IsChecked == true);

            ShowBanner(ok ? $"Issued certificate for {name}" : "Failed to issue certificate", output,
                ok ? InfoBarSeverity.Success : InfoBarSeverity.Error);

            if (ok)
            {
                IssueDeviceNameBox.Text = "";
                IssuePinBox.Password = "";
                RefreshCertificatePanels();
                if (p12Path is not null && File.Exists(p12Path))
                    Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{p12Path}\"") { UseShellExecute = true });
            }
        }
        finally
        {
            IssueCertBtn.IsEnabled = true;
        }
    }

    private void RefreshClientsBtn_Click(object sender, RoutedEventArgs e) => RefreshCertificatePanels();

    // -------------------------------------------------------------------------
    // Quick Actions, Startup Prefs, Save/Discard & Logs
    // -------------------------------------------------------------------------
    private void OpenGalleryInBrowser()
    {
        SyncUiIntoConfig();
        try { Process.Start(new ProcessStartInfo(_config.PrimaryGalleryUrl) { UseShellExecute = true }); }
        catch (Exception ex) { ShowBanner("Could not open browser", ex.Message, InfoBarSeverity.Error); }
    }

    private void OpenGalleryBtn_Click(object sender, RoutedEventArgs e) => OpenGalleryInBrowser();

    private void CopyUrlBtn_Click(object sender, RoutedEventArgs e)
    {
        SyncUiIntoConfig();
        var dp = new DataPackage();
        dp.SetText(_config.PrimaryGalleryUrl);
        Clipboard.SetContent(dp);
        ShowBanner("Copied to clipboard", _config.PrimaryGalleryUrl, InfoBarSeverity.Success);
    }

    private void OpenSetupPageBtn_Click(object sender, RoutedEventArgs e)
    {
        SyncUiIntoConfig();
        try { Process.Start(new ProcessStartInfo(_config.SetupHttpsUrl) { UseShellExecute = true }); }
        catch (Exception ex) { ShowBanner("Could not open setup page", ex.Message, InfoBarSeverity.Error); }
    }

    private void OpenDataDirBtn_Click(object sender, RoutedEventArgs e) => OpenInExplorer(AppPaths.DataDir);
    private void OpenCertsDirBtn_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(AppPaths.CertsDir);
        OpenInExplorer(AppPaths.CertsDir);
    }

    private static void OpenInExplorer(string path)
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true }); }
        catch { }
    }

    private void StartWithWindowsSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        try
        {
            AdminPrefs.SetStartWithWindows(StartWithWindowsSwitch.IsOn);
        }
        catch (Exception ex)
        {
            ShowBanner("Startup registry error", ex.Message, InfoBarSeverity.Error);
        }
    }

    private void AutoStartServerSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _prefs.AutoStartServer = AutoStartServerSwitch.IsOn;
        _prefs.Save();
    }

    private void MinimizeToTraySwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _prefs.MinimizeToTrayOnClose = MinimizeToTraySwitch.IsOn;
        _prefs.Save();
    }

    private void DiscardBtn_Click(object sender, RoutedEventArgs e)
    {
        _config = EnvConfig.Load(AppPaths.EnvFilePath);
        LoadConfigIntoUi();
        ShowBanner("Changes discarded", "Reloaded saved configuration from AppData.", InfoBarSeverity.Informational);
    }

    private void SaveOnlyBtn_Click(object sender, RoutedEventArgs e)
    {
        SyncUiIntoConfig();
        _config.Save(AppPaths.EnvFilePath);
        SetDirty(false);
        ShowBanner("Settings saved", $"Written to {AppPaths.EnvFilePath}. Restart the server to apply changes.", InfoBarSeverity.Success);
    }

    private async void SaveAndRestartBtn_Click(object sender, RoutedEventArgs e)
    {
        SyncUiIntoConfig();
        if (_config.RequireClientCert && !_config.HttpsEnabled)
        {
            ShowBanner("Invalid TLS configuration", "Mutual TLS requires HTTPS-Only Transport to be enabled.", InfoBarSeverity.Error);
            return;
        }
        _config.Save(AppPaths.EnvFilePath);
        SetDirty(false);

        if (_server.State is ServerState.Running or ServerState.Starting)
            await RestartServerAsync();
        else
            await StartServerAsync();
    }

    private void AppendLogLine(string line)
    {
        LiveLogBox.Text = _server.GetAllLogs();
    }

    private void ClearLogsBtn_Click(object sender, RoutedEventArgs e)
    {
        _server.ClearLogs();
        LiveLogBox.Text = "";
    }
}
