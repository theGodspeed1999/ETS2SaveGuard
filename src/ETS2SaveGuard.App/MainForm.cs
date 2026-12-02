using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Reflection;
using System.Runtime.InteropServices;
using ETS2SaveGuard.Core.Models;
using ETS2SaveGuard.Core.Services;
using Microsoft.Win32;

namespace ETS2SaveGuard.App;

/// <summary>
/// Main dark-neutral WinForms dashboard, system tray host, and orchestrator for ETS2 Save Guard.
/// </summary>
public sealed class MainForm : Form
{
    private const string StartupRunRegistryKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string StartupAppValueName = "ETS2SaveGuard";
    private const int MaxLogLines = 100;

    private static readonly Color BgDark = Color.FromArgb(30, 31, 34);
    private static readonly Color BgSurface = Color.FromArgb(43, 45, 49);
    private static readonly Color BgHeader = Color.FromArgb(35, 36, 40);
    private static readonly Color BorderColor = Color.FromArgb(63, 65, 71);
    private static readonly Color TextPrimary = Color.FromArgb(242, 243, 245);
    private static readonly Color TextMuted = Color.FromArgb(181, 186, 193);
    private static readonly Color HealthyGreen = Color.FromArgb(74, 222, 128);
    private static readonly Color CorruptedRed = Color.FromArgb(248, 113, 113);

    private readonly bool _startMinimized;
    private readonly ProfileDiscoveryService _discoveryService = new();
    private readonly SaveIntegrityChecker _integrityChecker = new();
    private readonly GameProcessMonitor _gameMonitor = new();
    private readonly GitHubUpdateService _updateService = new();
    private readonly DependencyCheckService _dependencyService = new();
    private readonly List<string> _logEntries = new();
    private readonly Dictionary<string, ProfileRowState> _rowStateByKey = new(StringComparer.OrdinalIgnoreCase);

    private AppSettings _settings;
    private BackupManager _backupManager;
    private SaveWatcherService _watcherService;

    private DataGridView _profilesGrid = null!;
    private Label _selectedInfoLabel = null!;
    private Label _gameStatusLabel = null!;
    private TextBox _logBox = null!;
    private Button _masterMenuButton = null!;
    private ContextMenuStrip _masterMenu = null!;
    private Button _backupNowButton = null!;
    private Button _restoreLatestButton = null!;
    private Button _restoreMasterButton = null!;
    private Button _quickScanLaunchButton = null!;
    private ContextMenuStrip _launchMenu = null!;
    private Button _scanAllButton = null!;
    private Button _settingsButton = null!;
    private Button _dependenciesButton = null!;
    private Button _checkUpdatesButton = null!;

    private NotifyIcon _trayIcon = null!;
    private Icon? _generatedIcon;
    private IntPtr _generatedIconHandle;
    private bool _isExplicitExit;
    private bool _isRestorePromptOpen;
    private bool _isPopulatingGrid;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    public MainForm(bool startMinimized = false)
    {
        _startMinimized = startMinimized;
        _settings = AppSettings.Load();
        _backupManager = new BackupManager(_settings.GetEffectiveBackupStoragePath(), _integrityChecker);
        _watcherService = new SaveWatcherService(_backupManager);

        InitializeLayout();
        InitializeTrayIcon();
        WireEvents();
    }

    private void InitializeLayout()
    {
        Version currentVersion = GetCurrentAppVersion();
        Text = $"ETS2 Save Guard v{currentVersion.ToString(3)}";
        MinimumSize = new Size(760, 500);
        Size = new Size(940, 620);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = BgDark;
        ForeColor = TextPrimary;
        Font = new Font("Segoe UI", 9.5F, FontStyle.Regular);
        Icon = CreateGuardIcon();

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 5,
            Padding = new Padding(12),
            BackColor = BgDark
        };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize)); // Title & status header
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 62F)); // Profiles DataGridView
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize)); // Selected profile secondary info + actions
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize)); // Log header
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 38F)); // Activity log

        // 1. Header bar
        var headerPanel = new Panel
        {
            Dock = DockStyle.Fill,
            Height = 36,
            Margin = new Padding(0, 0, 0, 8)
        };

        var appTitle = new Label
        {
            Text = "ETS2 Save Guard — Real-Time Crash & Power-Loss Protection",
            Font = new Font("Segoe UI", 11.5F, FontStyle.Bold),
            ForeColor = TextPrimary,
            AutoSize = true,
            Location = new Point(0, 6)
        };

        _gameStatusLabel = new Label
        {
            Text = "ETS2: Not Running",
            Font = new Font("Segoe UI", 9F, FontStyle.Bold),
            ForeColor = TextMuted,
            AutoSize = true,
            Anchor = AnchorStyles.Top | AnchorStyles.Right,
            Location = new Point(headerPanel.Width - 150, 8)
        };
        headerPanel.Resize += (_, _) =>
        {
            _gameStatusLabel.Location = new Point(
                Math.Max(0, headerPanel.ClientSize.Width - _gameStatusLabel.Width),
                8);
        };
        headerPanel.Controls.Add(appTitle);
        headerPanel.Controls.Add(_gameStatusLabel);

        // 2. Profiles DataGridView
        _profilesGrid = new DataGridView
        {
            Dock = DockStyle.Fill,
            BackgroundColor = BgSurface,
            GridColor = BorderColor,
            BorderStyle = BorderStyle.FixedSingle,
            AllowUserToAddRows = false,
            AllowUserToDeleteRows = false,
            AllowUserToResizeRows = false,
            MultiSelect = false,
            RowHeadersVisible = false,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            EnableHeadersVisualStyles = false,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
            ColumnHeadersHeight = 34,
            RowTemplate = { Height = 30 }
        };
        EnableDoubleBuffering(_profilesGrid);

        _profilesGrid.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = BgHeader,
            ForeColor = TextPrimary,
            Font = new Font("Segoe UI", 9F, FontStyle.Bold),
            SelectionBackColor = BgHeader,
            SelectionForeColor = TextPrimary
        };

        _profilesGrid.DefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = BgSurface,
            ForeColor = TextPrimary,
            SelectionBackColor = Color.FromArgb(59, 130, 246),
            SelectionForeColor = Color.White
        };

        var colName = new DataGridViewTextBoxColumn
        {
            Name = "ProfileName",
            HeaderText = "Profile Name",
            ReadOnly = true,
            FillWeight = 24
        };
        var colType = new DataGridViewTextBoxColumn
        {
            Name = "Type",
            HeaderText = "Type",
            ReadOnly = true,
            FillWeight = 13
        };
        var colHealth = new DataGridViewTextBoxColumn
        {
            Name = "Health",
            HeaderText = "Health",
            ReadOnly = true,
            FillWeight = 17
        };
        var colMaster = new DataGridViewTextBoxColumn
        {
            Name = "MasterCopy",
            HeaderText = "Master Copy",
            ReadOnly = true,
            FillWeight = 18
        };
        var colLatest = new DataGridViewTextBoxColumn
        {
            Name = "LatestCopy",
            HeaderText = "Latest Copy",
            ReadOnly = true,
            FillWeight = 18
        };
        var colWatch = new DataGridViewCheckBoxColumn
        {
            Name = "AutoWatch",
            HeaderText = "Auto-Watch",
            ReadOnly = false,
            FillWeight = 10
        };

        _profilesGrid.Columns.AddRange(colName, colType, colHealth, colMaster, colLatest, colWatch);

        // 3. Selected profile details + action toolbar
        var actionsContainer = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            AutoSize = true,
            Margin = new Padding(0, 8, 0, 8)
        };
        actionsContainer.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        actionsContainer.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        _selectedInfoLabel = new Label
        {
            Text = "Select a profile to manage backups.",
            Font = new Font("Segoe UI", 8.5F, FontStyle.Regular),
            ForeColor = TextMuted,
            AutoSize = true,
            Margin = new Padding(0, 0, 0, 8)
        };

        var buttonFlow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            WrapContents = true,
            Margin = new Padding(0)
        };

        _masterMenu = new ContextMenuStrip
        {
            BackColor = BgSurface,
            ForeColor = TextPrimary
        };
        var lockCurrentItem = new ToolStripMenuItem("Lock Current Profile as Master");
        lockCurrentItem.Click += (_, _) => HandleLockCurrentAsMaster();
        var importExternalItem = new ToolStripMenuItem("Import Folder as Master...");
        importExternalItem.Click += (_, _) => HandleImportFolderAsMaster();
        _masterMenu.Items.Add(lockCurrentItem);
        _masterMenu.Items.Add(importExternalItem);

        _masterMenuButton = CreateActionButton("Set / Import Master Copy ▾", Color.FromArgb(55, 65, 81));
        _masterMenuButton.Click += (_, _) =>
        {
            _masterMenu.Show(_masterMenuButton, new Point(0, _masterMenuButton.Height));
        };

        _backupNowButton = CreateActionButton("Backup Now", Color.FromArgb(37, 99, 235));
        _backupNowButton.Click += (_, _) => HandleBackupNow();

        _restoreLatestButton = CreateActionButton("Restore Latest", Color.FromArgb(71, 85, 105));
        _restoreLatestButton.Click += (_, _) => HandleRestoreSelected(BackupTier.Latest);

        _restoreMasterButton = CreateActionButton("Restore Master", Color.FromArgb(71, 85, 105));
        _restoreMasterButton.Click += (_, _) => HandleRestoreSelected(BackupTier.Master);

        _launchMenu = new ContextMenuStrip
        {
            BackColor = BgSurface,
            ForeColor = TextPrimary
        };
        var launchSteamItem = new ToolStripMenuItem("Launch via Steam (ETS2)");
        launchSteamItem.Click += (_, _) => HandleQuickScanAndLaunch(LaunchPlatform.Steam);
        var launchTmpItem = new ToolStripMenuItem("Launch via TruckersMP");
        launchTmpItem.Click += (_, _) => HandleQuickScanAndLaunch(LaunchPlatform.TruckersMP);
        var launchCustomItem = new ToolStripMenuItem("Launch Custom eurotrucks2.exe");
        launchCustomItem.Click += (_, _) => HandleQuickScanAndLaunch(LaunchPlatform.CustomExe);
        _launchMenu.Items.Add(launchSteamItem);
        _launchMenu.Items.Add(launchTmpItem);
        _launchMenu.Items.Add(launchCustomItem);

        _quickScanLaunchButton = CreateActionButton("Quick Scan & Launch ▾", Color.FromArgb(22, 163, 74));
        _quickScanLaunchButton.Click += (_, _) =>
        {
            launchCustomItem.Visible = !string.IsNullOrWhiteSpace(_settings.CustomGameExePath);
            _launchMenu.Show(_quickScanLaunchButton, new Point(0, _quickScanLaunchButton.Height));
        };

        _scanAllButton = CreateActionButton("Scan All Now", Color.FromArgb(56, 58, 64));
        _scanAllButton.Click += (_, _) => RunQuickScan(promptUserOnFailure: true, sourceLabel: "Manual scan");

        _settingsButton = CreateActionButton("Settings", Color.FromArgb(56, 58, 64));
        _settingsButton.Click += (_, _) => OpenSettingsDialog();

        _dependenciesButton = CreateActionButton("Dependencies", Color.FromArgb(56, 58, 64));
        _dependenciesButton.Click += (_, _) => OpenDependencyPrompt(showStartupOption: false);

        _checkUpdatesButton = CreateActionButton("Check Updates", Color.FromArgb(56, 58, 64));
        _checkUpdatesButton.Click += async (_, _) => await HandleCheckUpdatesAsync(silentIfUpToDate: false);

        buttonFlow.Controls.AddRange(new Control[]
        {
            _masterMenuButton,
            _backupNowButton,
            _restoreLatestButton,
            _restoreMasterButton,
            _quickScanLaunchButton,
            _scanAllButton,
            _settingsButton,
            _dependenciesButton,
            _checkUpdatesButton
        });

        actionsContainer.Controls.Add(_selectedInfoLabel, 0, 0);
        actionsContainer.Controls.Add(buttonFlow, 0, 1);

        // 4. Activity log header
        var logHeader = new Label
        {
            Text = "Activity Log",
            Font = new Font("Segoe UI", 9F, FontStyle.Bold),
            ForeColor = TextMuted,
            AutoSize = true,
            Margin = new Padding(0, 2, 0, 4)
        };

        // 5. Activity log box
        _logBox = new TextBox
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            BorderStyle = BorderStyle.FixedSingle,
            BackColor = Color.FromArgb(24, 25, 28),
            ForeColor = Color.FromArgb(212, 215, 221),
            Font = new Font("Consolas", 9F, FontStyle.Regular)
        };

        root.Controls.Add(headerPanel, 0, 0);
        root.Controls.Add(_profilesGrid, 0, 1);
        root.Controls.Add(actionsContainer, 0, 2);
        root.Controls.Add(logHeader, 0, 3);
        root.Controls.Add(_logBox, 0, 4);

        Controls.Add(root);
    }

    private void InitializeTrayIcon()
    {
        var trayMenu = new ContextMenuStrip();
        var openItem = new ToolStripMenuItem("Open ETS2 Save Guard");
        openItem.Click += (_, _) => RestoreFromTray();
        var scanItem = new ToolStripMenuItem("Quick Scan Now");
        scanItem.Click += (_, _) => RunQuickScan(promptUserOnFailure: true, sourceLabel: "Tray scan");
        var updateItem = new ToolStripMenuItem("Check for Updates");
        updateItem.Click += async (_, _) => await HandleCheckUpdatesAsync(silentIfUpToDate: false);
        var exitItem = new ToolStripMenuItem("Exit");
        exitItem.Click += (_, _) => ExitApplication();

        trayMenu.Items.Add(openItem);
        trayMenu.Items.Add(scanItem);
        trayMenu.Items.Add(updateItem);
        trayMenu.Items.Add(new ToolStripSeparator());
        trayMenu.Items.Add(exitItem);

        _trayIcon = new NotifyIcon
        {
            Icon = _generatedIcon ?? SystemIcons.Shield,
            Text = "ETS2 Save Guard",
            ContextMenuStrip = trayMenu,
            Visible = true
        };
        _trayIcon.DoubleClick += (_, _) => RestoreFromTray();
    }

    private void WireEvents()
    {
        Load += OnMainFormLoad;
        Shown += OnMainFormShown;
        FormClosing += OnMainFormClosing;

        _profilesGrid.SelectionChanged += (_, _) => UpdateSelectedProfileUi();
        _profilesGrid.CurrentCellDirtyStateChanged += (_, _) =>
        {
            if (_profilesGrid.IsCurrentCellDirty)
            {
                _profilesGrid.CommitEdit(DataGridViewDataErrorContexts.Commit);
            }
        };
        _profilesGrid.CellValueChanged += OnGridCellValueChanged;

        _backupManager.OnCorruptionDetected += OnBackupManagerCorruptionDetected;
        _watcherService.OnBackupProcessed += OnWatcherBackupProcessed;
        _watcherService.OnWatcherLog += (_, message) => AppendLogSafe(message);

        _gameMonitor.GameRunningStateChanged += (_, isRunning) =>
        {
            UpdateGameRunningIndicator(isRunning);
        };
        _gameMonitor.GameStarted += (_, _) =>
        {
            BeginInvoke(() => HandleGameStartedSession());
        };
        _gameMonitor.GameStopped += (_, _) =>
        {
            BeginInvoke(async () => await HandleGameStoppedSessionAsync());
        };
    }

    private void OnMainFormLoad(object? sender, EventArgs e)
    {
        string modeLabel = _settings.ContinuousFileWatch
            ? "Continuous File Watch"
            : "Two-Moment (Game Start & Stop)";
        AppendLog($"ETS2 Save Guard started ({modeLabel}).");
        RefreshProfilesAndWatchers();
        UpdateGameRunningIndicator(_gameMonitor.IsRunning);
        _gameMonitor.Start();
    }

    private async void OnMainFormShown(object? sender, EventArgs e)
    {
        if (_startMinimized)
        {
            HideToTray(showBalloon: false);
        }

        // Immediate startup Quick Scan (catches corruption after PC reboots from power loss).
        RunQuickScan(promptUserOnFailure: true, sourceLabel: "Startup scan");

        if (!_startMinimized && !_settings.DismissedDependencyPrompt)
        {
            DependencyReport depReport = _dependencyService.CheckAll(
                _settings.CustomEts2RootPath,
                _settings.CustomGameExePath);
            if (depReport.HasAnyMissing)
            {
                OpenDependencyPrompt(showStartupOption: true);
            }
        }

        if (_settings.CheckUpdatesOnStartup)
        {
            await HandleCheckUpdatesAsync(silentIfUpToDate: true);
        }
    }

    private void OnMainFormClosing(object? sender, FormClosingEventArgs e)
    {
        if (!_isExplicitExit &&
            _settings.MinimizeToTrayOnClose &&
            e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            HideToTray(showBalloon: true);
            return;
        }

        _watcherService.Dispose();
        _gameMonitor.Dispose();
        _updateService.Dispose();
        _trayIcon.Visible = false;
        _trayIcon.Dispose();

        if (_generatedIcon != null)
        {
            _generatedIcon.Dispose();
            _generatedIcon = null;
        }

        if (_generatedIconHandle != IntPtr.Zero)
        {
            DestroyIcon(_generatedIconHandle);
            _generatedIconHandle = IntPtr.Zero;
        }
    }

    private void RefreshProfilesAndWatchers()
    {
        string? selectedKey = GetSelectedRowState()?.Key;

        List<ProfileBackupState> knownStates = _backupManager.GetAllKnownStates();
        List<ProfileInfo> profiles = _discoveryService.DiscoverProfiles(
            _settings.CustomEts2RootPath,
            _settings.DisabledWatchProfiles,
            knownStates);

        _isPopulatingGrid = true;
        try
        {
            _profilesGrid.Rows.Clear();
            _rowStateByKey.Clear();

            foreach (ProfileInfo profile in profiles)
            {
                ProfileBackupState? state = _backupManager.LoadState(profile.ProfileHexId);
                IntegrityReport report = _integrityChecker.CheckProfile(profile.SourcePath, state);

                string key = BuildProfileKey(profile);
                var rowState = new ProfileRowState(key, profile, state, report);
                _rowStateByKey[key] = rowState;

                int rowIndex = _profilesGrid.Rows.Add();
                DataGridViewRow row = _profilesGrid.Rows[rowIndex];
                row.Tag = key;
                ApplyRowStateToGridRow(row, rowState);
            }

            if (selectedKey != null)
            {
                foreach (DataGridViewRow row in _profilesGrid.Rows)
                {
                    if (string.Equals(row.Tag as string, selectedKey, StringComparison.OrdinalIgnoreCase))
                    {
                        row.Selected = true;
                        break;
                    }
                }
            }
            else if (_profilesGrid.Rows.Count > 0)
            {
                _profilesGrid.Rows[0].Selected = true;
            }
        }
        finally
        {
            _isPopulatingGrid = false;
        }

        _watcherService.UpdateWatchedProfiles(
            _settings.ContinuousFileWatch ? profiles : Array.Empty<ProfileInfo>());
        UpdateSelectedProfileUi();
    }

    private void ApplyRowStateToGridRow(DataGridViewRow row, ProfileRowState rowState)
    {
        ProfileInfo profile = rowState.Profile;
        ProfileBackupState? state = rowState.BackupState;
        IntegrityReport report = rowState.Report;

        string displayName = profile.IsSteamCloud
            ? $"{profile.DecodedName} [Steam Cloud]"
            : profile.DecodedName;

        string healthText = report.Status switch
        {
            IntegrityStatus.Healthy => "Healthy",
            IntegrityStatus.Corrupted => "Corrupted",
            IntegrityStatus.ResetToZero => "Reset to Zero",
            IntegrityStatus.Missing => "Missing",
            _ => report.Status.ToString()
        };

        bool hasMaster = _backupManager.HasMasterBackup(profile.ProfileHexId);
        bool hasLatest = _backupManager.HasLatestBackup(profile.ProfileHexId);

        string masterText = hasMaster
            ? (state?.MasterCreatedUtc?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") ?? "Available")
            : "Not Set";

        string latestText = hasLatest
            ? (state?.LatestUpdatedUtc?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") ?? "Available")
            : "None";

        row.Cells["ProfileName"].Value = displayName;
        row.Cells["ProfileName"].ToolTipText = $"Folder ID: {profile.ProfileHexId}\nPath: {profile.SourcePath}";
        row.Cells["Type"].Value = profile.TypeLabel;
        row.Cells["Health"].Value = healthText;
        row.Cells["Health"].ToolTipText = report.Reason;
        row.Cells["Health"].Style.ForeColor = report.IsHealthy ? HealthyGreen : CorruptedRed;
        row.Cells["MasterCopy"].Value = masterText;
        row.Cells["LatestCopy"].Value = latestText;
        row.Cells["AutoWatch"].Value = profile.AutoWatchEnabled;
    }

    private void OnGridCellValueChanged(object? sender, DataGridViewCellEventArgs e)
    {
        if (_isPopulatingGrid || e.RowIndex < 0)
        {
            return;
        }

        if (_profilesGrid.Columns[e.ColumnIndex].Name != "AutoWatch")
        {
            return;
        }

        DataGridViewRow row = _profilesGrid.Rows[e.RowIndex];
        if (row.Tag is not string key || !_rowStateByKey.TryGetValue(key, out ProfileRowState? rowState))
        {
            return;
        }

        bool isEnabled = Convert.ToBoolean(row.Cells["AutoWatch"].Value);
        rowState.Profile.AutoWatchEnabled = isEnabled;

        if (isEnabled)
        {
            _settings.DisabledWatchProfiles.Remove(rowState.Profile.ProfileHexId);
        }
        else
        {
            _settings.DisabledWatchProfiles.Add(rowState.Profile.ProfileHexId);
        }

        _settings.Save();
        _watcherService.UpdateWatchedProfiles(_rowStateByKey.Values.Select(v => v.Profile));
        AppendLog($"Auto-Watch {(isEnabled ? "enabled" : "disabled")} for '{rowState.Profile.DecodedName}'.");
    }

    private void UpdateSelectedProfileUi()
    {
        ProfileRowState? selected = GetSelectedRowState();
        bool hasSelection = selected != null;

        _masterMenuButton.Enabled = hasSelection;
        _backupNowButton.Enabled = hasSelection;

        if (selected == null)
        {
            _selectedInfoLabel.Text = "No ETS2 profiles discovered. Check Settings if your Documents folder was moved.";
            _restoreLatestButton.Enabled = false;
            _restoreMasterButton.Enabled = false;
            return;
        }

        ProfileInfo p = selected.Profile;
        _selectedInfoLabel.Text =
            $"Selected: {p.DecodedName}   |   Folder ID: {p.ProfileHexId}   |   Path: {p.SourcePath}";

        _restoreLatestButton.Enabled = _backupManager.HasLatestBackup(p.ProfileHexId);
        _restoreMasterButton.Enabled = _backupManager.HasMasterBackup(p.ProfileHexId);
    }

    private void HandleLockCurrentAsMaster()
    {
        ProfileRowState? selected = GetSelectedRowState();
        if (selected == null)
        {
            return;
        }

        SetMasterFromFolder(selected.Profile, selected.Profile.SourcePath);
    }

    private void HandleImportFolderAsMaster()
    {
        ProfileRowState? selected = GetSelectedRowState();
        if (selected == null)
        {
            return;
        }

        using var dialog = new FolderBrowserDialog
        {
            Description = $"Select a healthy ETS2 profile folder to import as Master Copy for '{selected.Profile.DecodedName}'",
            UseDescriptionForTitle = true
        };

        if (dialog.ShowDialog(this) != DialogResult.OK || string.IsNullOrWhiteSpace(dialog.SelectedPath))
        {
            return;
        }

        SetMasterFromFolder(selected.Profile, dialog.SelectedPath);
    }

    private void SetMasterFromFolder(ProfileInfo targetProfile, string sourceFolder)
    {
        IntegrityReport validation = _backupManager.ValidateFolderForMaster(sourceFolder);
        bool allowUnhealthy = false;
        if (!validation.IsHealthy)
        {
            DialogResult warnChoice = MessageBox.Show(
                this,
                $"Warning: The selected folder failed integrity validation:\n\n{validation.Reason}\n\nDo you still want to lock it as the Master Copy?",
                "Master Copy Validation Warning",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2);

            if (warnChoice != DialogResult.Yes)
            {
                return;
            }

            allowUnhealthy = true;
        }

        bool overwrite = false;
        if (_backupManager.HasMasterBackup(targetProfile.ProfileHexId))
        {
            DialogResult confirmReplace = MessageBox.Show(
                this,
                $"A Master Copy already exists for '{targetProfile.DecodedName}'.\n\nReplacing it cannot be undone. Are you sure you want to Replace Master Copy?",
                "Replace Master Copy",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2);

            if (confirmReplace != DialogResult.Yes)
            {
                return;
            }

            overwrite = true;
        }

        try
        {
            _backupManager.SetMasterCopy(
                targetProfile.ProfileHexId,
                sourceFolder,
                targetProfile.IsSteamCloud,
                liveProfilePath: targetProfile.SourcePath,
                overwriteExistingMaster: overwrite,
                allowUnhealthy: allowUnhealthy);

            AppendLog($"Master Copy saved for '{targetProfile.DecodedName}'.");
            RefreshProfilesAndWatchers();
        }
        catch (Exception ex)
        {
            AppendLog($"Failed to set Master Copy for '{targetProfile.DecodedName}': {ex.Message}");
            MessageBox.Show(this, ex.Message, "Master Copy Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void HandleBackupNow()
    {
        ProfileRowState? selected = GetSelectedRowState();
        if (selected == null)
        {
            return;
        }

        BackupUpdateResult result = _backupManager.TryUpdateLatestCopy(
            selected.Profile.ProfileHexId,
            selected.Profile.SourcePath,
            selected.Profile.IsSteamCloud,
            force: true);

        if (result.Outcome == BackupUpdateOutcome.Updated)
        {
            AppendLog($"Manual backup succeeded for '{selected.Profile.DecodedName}'.");
            RefreshProfilesAndWatchers();
        }
        else if (result.Outcome == BackupUpdateOutcome.CorruptedDetected && result.Report != null)
        {
            AppendLog($"Backup blocked — corruption detected in '{selected.Profile.DecodedName}': {result.Report.Reason}");
            RefreshProfilesAndWatchers();
        }
        else
        {
            AppendLog($"Backup notice for '{selected.Profile.DecodedName}': {result.Message}");
            RefreshProfilesAndWatchers();
        }
    }

    private void HandleRestoreSelected(BackupTier tier)
    {
        ProfileRowState? selected = GetSelectedRowState();
        if (selected == null)
        {
            return;
        }

        bool isGameRunning = GameProcessMonitor.CheckIsGameRunning();
        string gameNote = isGameRunning
            ? "\n\nETS2 is currently running and will be closed safely before restoring."
            : string.Empty;

        DialogResult confirm = MessageBox.Show(
            this,
            $"Restore {tier} Copy for '{selected.Profile.DecodedName}'?\n\nA safety Quarantine copy of the current live profile will be saved first.{gameNote}",
            $"Confirm Restore ({tier})",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Question);

        if (confirm != DialogResult.Yes)
        {
            return;
        }

        ExecuteRestore(selected.Profile, tier);
        RefreshProfilesAndWatchers();
    }

    private void HandleQuickScanAndLaunch(LaunchPlatform platform)
    {
        bool allClearOrRestored = RunQuickScan(promptUserOnFailure: true, sourceLabel: "Pre-launch scan");
        if (!allClearOrRestored)
        {
            AppendLog("Launch cancelled because a damaged profile was not restored.");
            return;
        }

        BackupMonitoredProfilesIfNewer("Pre-launch backup");

        try
        {
            GameProcessMonitor.LaunchGame(
                platform,
                _settings.CustomGameExePath,
                _settings.CustomTruckersMpExePath);

            string targetLabel = platform switch
            {
                LaunchPlatform.TruckersMP => "TruckersMP",
                LaunchPlatform.CustomExe => _settings.CustomGameExePath ?? "Custom exe",
                _ => "Steam (ETS2)"
            };
            AppendLog($"Launched Euro Truck Simulator 2 via {targetLabel}.");
        }
        catch (Exception ex)
        {
            AppendLog($"Failed to launch ETS2: {ex.Message}");
            MessageBox.Show(this, ex.Message, "Launch Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void HandleGameStartedSession()
    {
        AppendLog("Moment 1 — ETS2 started (Steam / TruckersMP). Scanning profiles...");
        bool healthy = RunQuickScan(promptUserOnFailure: true, sourceLabel: "Game start scan");
        if (healthy)
        {
            BackupMonitoredProfilesIfNewer("Game start backup");
        }
    }

    private async Task HandleGameStoppedSessionAsync()
    {
        AppendLog("Moment 2 — ETS2 stopped. Waiting for save flush before final backup...");
        await Task.Delay(2500);
        if (IsDisposed)
        {
            return;
        }

        BackupMonitoredProfilesIfNewer("Game exit backup");
    }

    private void BackupMonitoredProfilesIfNewer(string sourceLabel)
    {
        int updatedCount = 0;
        foreach (ProfileRowState rowState in _rowStateByKey.Values.ToList())
        {
            ProfileInfo profile = rowState.Profile;
            if (!profile.AutoWatchEnabled)
            {
                continue;
            }

            BackupUpdateResult result = _backupManager.TryUpdateLatestCopy(
                profile.ProfileHexId,
                profile.SourcePath,
                profile.IsSteamCloud);

            if (result.Outcome == BackupUpdateOutcome.Updated)
            {
                updatedCount++;
                AppendLog($"[{sourceLabel}] Backed up '{profile.DecodedName}' to Latest.");
            }
            else if (result.Outcome == BackupUpdateOutcome.Failed)
            {
                AppendLog($"[{sourceLabel}] Backup warning for '{profile.DecodedName}': {result.Message}");
            }
        }

        if (updatedCount > 0)
        {
            RefreshProfilesAndWatchers();
        }
        else
        {
            AppendLog($"[{sourceLabel}] All monitored profiles already up to date.");
        }
    }

    private bool RunQuickScan(bool promptUserOnFailure, string sourceLabel)
    {
        RefreshProfilesAndWatchers();
        bool safeToProceed = true;
        int brokenCount = 0;

        foreach (ProfileRowState rowState in _rowStateByKey.Values.ToList())
        {
            ProfileInfo profile = rowState.Profile;
            if (!profile.AutoWatchEnabled)
            {
                continue;
            }

            ProfileBackupState? state = _backupManager.LoadState(profile.ProfileHexId);
            IntegrityReport report = _integrityChecker.CheckProfile(profile.SourcePath, state);

            if (report.IsHealthy)
            {
                continue;
            }

            brokenCount++;
            AppendLog($"[{sourceLabel}] {report.Status} detected in '{profile.DecodedName}': {report.Reason}");

            bool hasLatest = _backupManager.HasLatestBackup(profile.ProfileHexId);
            bool hasMaster = _backupManager.HasMasterBackup(profile.ProfileHexId);
            if (!promptUserOnFailure || (!hasLatest && !hasMaster))
            {
                safeToProceed = false;
                continue;
            }

            bool restored = ShowRestorePromptForProfile(profile, report, state, hasLatest, hasMaster);
            if (!restored)
            {
                safeToProceed = false;
            }
        }

        if (brokenCount == 0)
        {
            AppendLog($"[{sourceLabel}] All monitored profiles ({_rowStateByKey.Count}) are healthy.");
        }

        return safeToProceed;
    }

    private void OnBackupManagerCorruptionDetected(object? sender, CorruptionDetectedEventArgs e)
    {
        BeginInvoke(() =>
        {
            AppendLog($"ALERT: Live save issue in '{e.DecodedName}' ({e.Report.Status}): {e.Report.Reason}");
            RefreshProfilesAndWatchers();

            bool hasLatest = _backupManager.HasLatestBackup(e.ProfileHexId);
            bool hasMaster = _backupManager.HasMasterBackup(e.ProfileHexId);
            if (!hasLatest && !hasMaster)
            {
                return;
            }

            ProfileInfo profile = _rowStateByKey.Values
                .FirstOrDefault(r => r.Profile.ProfileHexId.Equals(e.ProfileHexId, StringComparison.OrdinalIgnoreCase))
                ?.Profile
                ?? new ProfileInfo
                {
                    ProfileHexId = e.ProfileHexId,
                    DecodedName = e.DecodedName,
                    SourcePath = e.LiveProfilePath,
                    IsSteamCloud = _backupManager.LoadState(e.ProfileHexId)?.IsSteamCloud ?? false
                };

            ShowRestorePromptForProfile(
                profile,
                e.Report,
                _backupManager.LoadState(e.ProfileHexId),
                hasLatest,
                hasMaster);
        });
    }

    private void OnWatcherBackupProcessed(object? sender, SaveBackupProcessedEventArgs e)
    {
        BeginInvoke(() =>
        {
            if (e.Result.Outcome == BackupUpdateOutcome.Updated)
            {
                AppendLog($"Auto-backed up '{e.Profile.DecodedName}' to Latest.");
                RefreshProfilesAndWatchers();
            }
            else if (e.Result.Outcome == BackupUpdateOutcome.Failed)
            {
                AppendLog($"Auto-backup warning for '{e.Profile.DecodedName}': {e.Result.Message}");
            }
        });
    }

    private bool ShowRestorePromptForProfile(
        ProfileInfo profile,
        IntegrityReport report,
        ProfileBackupState? state,
        bool hasLatest,
        bool hasMaster)
    {
        if (_isRestorePromptOpen)
        {
            return false;
        }

        _isRestorePromptOpen = true;
        try
        {
            bool isRunning = GameProcessMonitor.CheckIsGameRunning();
            using var prompt = new RestorePromptForm(profile, report, state, hasLatest, hasMaster, isRunning);
            prompt.Icon = Icon;
            prompt.ShowDialog(Visible ? this : null);

            if (prompt.Choice == RestorePromptChoice.RestoreLatest)
            {
                bool ok = ExecuteRestore(profile, BackupTier.Latest);
                RefreshProfilesAndWatchers();
                return ok;
            }

            if (prompt.Choice == RestorePromptChoice.RestoreMaster)
            {
                bool ok = ExecuteRestore(profile, BackupTier.Master);
                RefreshProfilesAndWatchers();
                return ok;
            }

            AppendLog($"User ignored restore prompt for '{profile.DecodedName}'.");
            return false;
        }
        finally
        {
            _isRestorePromptOpen = false;
        }
    }

    private bool ExecuteRestore(ProfileInfo profile, BackupTier tier)
    {
        try
        {
            if (GameProcessMonitor.CheckIsGameRunning())
            {
                AppendLog("Closing eurotrucks2.exe before restore...");
                if (!GameProcessMonitor.CloseGameSafely())
                {
                    MessageBox.Show(
                        this,
                        "Could not close eurotrucks2.exe cleanly. Please close the game manually and retry restoring.",
                        "Game Still Running",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Warning);
                    return false;
                }
            }

            IntegrityReport restored = _backupManager.RestoreFromBackup(
                profile.ProfileHexId,
                tier,
                profile.SourcePath);

            AppendLog($"Restored {tier} Copy for '{profile.DecodedName}' (Status: {restored.Status}).");

            if (profile.IsSteamCloud)
            {
                AppendLog("Steam Cloud tip: Choose Local Files if Steam asks on next launch.");
            }

            return restored.IsHealthy;
        }
        catch (Exception ex)
        {
            AppendLog($"Restore failed for '{profile.DecodedName}': {ex.Message}");
            MessageBox.Show(this, ex.Message, "Restore Failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
    }

    private void OpenSettingsDialog()
    {
        using var dialog = new SettingsDialog(_settings);
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        _settings = dialog.UpdatedSettings;
        _settings.Save();
        ApplyWindowsStartupRegistry(_settings.StartWithWindows);

        string newBackupPath = _settings.GetEffectiveBackupStoragePath();
        if (!string.Equals(_backupManager.BackupRootDirectory, newBackupPath, StringComparison.OrdinalIgnoreCase))
        {
            _backupManager.OnCorruptionDetected -= OnBackupManagerCorruptionDetected;
            _watcherService.OnBackupProcessed -= OnWatcherBackupProcessed;
            _watcherService.Dispose();

            _backupManager = new BackupManager(newBackupPath, _integrityChecker);
            _backupManager.OnCorruptionDetected += OnBackupManagerCorruptionDetected;

            _watcherService = new SaveWatcherService(_backupManager);
            _watcherService.OnBackupProcessed += OnWatcherBackupProcessed;
            _watcherService.OnWatcherLog += (_, message) => AppendLogSafe(message);
        }

        AppendLog("Settings saved.");
        RefreshProfilesAndWatchers();
    }

    private void OpenDependencyPrompt(bool showStartupOption)
    {
        using var prompt = new DependencyPromptForm(
            _dependencyService,
            () => _settings.CustomEts2RootPath,
            () => _settings.CustomGameExePath,
            pickedPath =>
            {
                _settings.CustomEts2RootPath = pickedPath;
                _settings.Save();
                AppendLog($"Updated ETS2 Save Folder path to: {pickedPath}");
                RefreshProfilesAndWatchers();
            },
            showStartupOption);

        prompt.Icon = Icon;
        prompt.ShowDialog(this);

        if (showStartupOption && prompt.DontAskAgain)
        {
            _settings.DismissedDependencyPrompt = true;
            _settings.Save();
        }
    }

    private async Task HandleCheckUpdatesAsync(bool silentIfUpToDate)
    {
        _checkUpdatesButton.Enabled = false;
        try
        {
            Version currentVersion = GetCurrentAppVersion();
            AppendLog($"Checking GitHub ({_settings.UpdateRepository}) for updates...");

            GitHubUpdateCheckResult result = await _updateService.CheckForUpdatesAsync(
                currentVersion,
                _settings.UpdateRepository);

            if (!result.Succeeded)
            {
                AppendLog($"Update check failed: {result.Message}");
                if (!silentIfUpToDate)
                {
                    MessageBox.Show(this, result.Message, "Update Check", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
                return;
            }

            if (!result.IsUpdateAvailable)
            {
                AppendLog(result.Message);
                if (!silentIfUpToDate)
                {
                    MessageBox.Show(this, result.Message, "ETS2 Save Guard Updates", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                return;
            }

            AppendLog($"Update available: {result.TagName} ({result.HtmlUrl})");

            string notesPreview = string.IsNullOrWhiteSpace(result.ReleaseNotes)
                ? string.Empty
                : $"\n\nRelease Notes:\n{(result.ReleaseNotes.Length > 400 ? result.ReleaseNotes[..400] + "..." : result.ReleaseNotes)}";

            if (result.BinaryAsset != null)
            {
                DialogResult answer = MessageBox.Show(
                    this,
                    $"A new version of ETS2 Save Guard ({result.TagName}) is available!\n\nCurrent: v{currentVersion.ToString(3)}\nLatest: {result.TagName}{notesPreview}\n\nDownload and install now?",
                    "Update Available",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Information);

                if (answer == DialogResult.Yes)
                {
                    await DownloadAndApplyUpdateAsync(result.BinaryAsset);
                }
            }
            else
            {
                DialogResult openPage = MessageBox.Show(
                    this,
                    $"A new version ({result.TagName}) is available on GitHub.{notesPreview}\n\nOpen the GitHub release page?",
                    "Update Available",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Information);

                if (openPage == DialogResult.Yes && !string.IsNullOrWhiteSpace(result.HtmlUrl))
                {
                    Process.Start(new ProcessStartInfo(result.HtmlUrl) { UseShellExecute = true });
                }
            }
        }
        catch (Exception ex)
        {
            AppendLog($"Update error: {ex.Message}");
            if (!silentIfUpToDate)
            {
                MessageBox.Show(this, ex.Message, "Update Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
        finally
        {
            if (!IsDisposed)
            {
                _checkUpdatesButton.Enabled = true;
            }
        }
    }

    private async Task DownloadAndApplyUpdateAsync(GitHubReleaseAsset asset)
    {
        AppendLog($"Downloading update '{asset.Name}'...");
        string downloadedExe = await _updateService.DownloadUpdateAssetAsync(asset);

        string targetExePath = Environment.ProcessPath ?? Application.ExecutablePath;
        int currentPid = Environment.ProcessId;

        AppendLog("Applying update and restarting ETS2 Save Guard...");
        GitHubUpdateService.LaunchSelfReplaceScript(downloadedExe, targetExePath, currentPid);
        ExitApplication();
    }

    private static Version GetCurrentAppVersion()
    {
        Version? asmVersion = Assembly.GetExecutingAssembly().GetName().Version;
        if (asmVersion == null)
        {
            return new Version(1, 0, 0);
        }

        return new Version(
            Math.Max(0, asmVersion.Major),
            Math.Max(0, asmVersion.Minor),
            Math.Max(0, asmVersion.Build));
    }

    private void ApplyWindowsStartupRegistry(bool enabled)
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(StartupRunRegistryKey, writable: true)
                ?? Registry.CurrentUser.CreateSubKey(StartupRunRegistryKey);

            if (key == null)
            {
                return;
            }

            if (enabled)
            {
                string exePath = Application.ExecutablePath;
                key.SetValue(StartupAppValueName, $"\"{exePath}\" --minimized");
            }
            else
            {
                key.DeleteValue(StartupAppValueName, throwOnMissingValue: false);
            }
        }
        catch (Exception ex)
        {
            AppendLog($"Could not update Windows startup setting: {ex.Message}");
        }
    }

    private void UpdateGameRunningIndicator(bool isRunning)
    {
        if (InvokeRequired)
        {
            BeginInvoke(() => UpdateGameRunningIndicator(isRunning));
            return;
        }

        _gameStatusLabel.Text = isRunning ? "ETS2: Running" : "ETS2: Not Running";
        _gameStatusLabel.ForeColor = isRunning ? HealthyGreen : TextMuted;
    }

    private void AppendLogSafe(string message)
    {
        if (IsDisposed)
        {
            return;
        }

        if (InvokeRequired)
        {
            BeginInvoke(() => AppendLog(message));
        }
        else
        {
            AppendLog(message);
        }
    }

    private void AppendLog(string message)
    {
        string line = $"[{DateTime.Now:HH:mm:ss}] {message}";
        _logEntries.Add(line);
        while (_logEntries.Count > MaxLogLines)
        {
            _logEntries.RemoveAt(0);
        }

        _logBox.Text = string.Join(Environment.NewLine, _logEntries);
        _logBox.SelectionStart = _logBox.TextLength;
        _logBox.ScrollToCaret();
    }

    private ProfileRowState? GetSelectedRowState()
    {
        if (_profilesGrid.SelectedRows.Count == 0)
        {
            return null;
        }

        string? key = _profilesGrid.SelectedRows[0].Tag as string;
        if (key == null)
        {
            return null;
        }

        return _rowStateByKey.TryGetValue(key, out ProfileRowState? state) ? state : null;
    }

    private void HideToTray(bool showBalloon)
    {
        Hide();
        ShowInTaskbar = false;
        if (showBalloon)
        {
            _trayIcon.ShowBalloonTip(
                2000,
                "ETS2 Save Guard",
                "Running quietly in the System Tray protecting your ETS2 saves.",
                ToolTipIcon.Info);
        }
    }

    private void RestoreFromTray()
    {
        ShowInTaskbar = true;
        Show();
        if (WindowState == FormWindowState.Minimized)
        {
            WindowState = FormWindowState.Normal;
        }

        Activate();
    }

    private void ExitApplication()
    {
        _isExplicitExit = true;
        Close();
    }

    private Button CreateActionButton(string text, Color backColor)
    {
        var button = new Button
        {
            Text = text,
            AutoSize = true,
            MinimumSize = new Size(105, 32),
            Padding = new Padding(8, 4, 8, 4),
            Margin = new Padding(0, 0, 8, 6),
            FlatStyle = FlatStyle.Flat,
            BackColor = backColor,
            ForeColor = Color.White,
            Cursor = Cursors.Hand
        };
        button.FlatAppearance.BorderColor = Color.FromArgb(82, 85, 94);
        return button;
    }

    private Icon CreateGuardIcon()
    {
        try
        {
            Assembly asm = Assembly.GetExecutingAssembly();
            string? resourceName = asm.GetManifestResourceNames()
                .FirstOrDefault(n => n.EndsWith("app.ico", StringComparison.OrdinalIgnoreCase));
            if (resourceName != null)
            {
                using Stream? stream = asm.GetManifestResourceStream(resourceName);
                if (stream != null)
                {
                    _generatedIcon = new Icon(stream);
                    return _generatedIcon;
                }
            }
        }
        catch
        {
            // Fall back to programmatically drawn icon if embedded resource cannot be loaded.
        }

        using var bmp = new Bitmap(32, 32);
        using (Graphics g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);

            using var shieldPath = new GraphicsPath();
            shieldPath.AddPolygon(new[]
            {
                new Point(16, 2),
                new Point(29, 7),
                new Point(27, 19),
                new Point(16, 30),
                new Point(5, 19),
                new Point(3, 7)
            });

            using var shieldBrush = new SolidBrush(Color.FromArgb(37, 99, 235));
            using var borderPen = new Pen(Color.FromArgb(147, 197, 253), 2F);
            g.FillPath(shieldBrush, shieldPath);
            g.DrawPath(borderPen, shieldPath);

            using var checkPen = new Pen(Color.White, 3F)
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round,
                LineJoin = LineJoin.Round
            };
            g.DrawLines(checkPen, new[]
            {
                new Point(10, 16),
                new Point(14, 21),
                new Point(22, 11)
            });
        }

        _generatedIconHandle = bmp.GetHicon();
        _generatedIcon = Icon.FromHandle(_generatedIconHandle);
        return _generatedIcon;
    }

    private static string BuildProfileKey(ProfileInfo profile)
    {
        return $"{profile.ProfileHexId}|{profile.SourcePath}";
    }

    private static void EnableDoubleBuffering(Control control)
    {
        PropertyInfo? prop = typeof(Control).GetProperty(
            "DoubleBuffered",
            BindingFlags.Instance | BindingFlags.NonPublic);
        prop?.SetValue(control, true, null);
    }

    private sealed record ProfileRowState(
        string Key,
        ProfileInfo Profile,
        ProfileBackupState? BackupState,
        IntegrityReport Report);

    private sealed class SettingsDialog : Form
    {
        private readonly TextBox _ets2RootBox;
        private readonly TextBox _gameExeBox;
        private readonly TextBox _truckersMpBox;
        private readonly TextBox _backupRootBox;
        private readonly TextBox _updateRepoBox;
        private readonly CheckBox _continuousWatchCheck;
        private readonly CheckBox _checkUpdatesOnStartupCheck;
        private readonly CheckBox _minimizeToTrayCheck;
        private readonly CheckBox _startWithWindowsCheck;

        public AppSettings UpdatedSettings { get; private set; }

        public SettingsDialog(AppSettings current)
        {
            UpdatedSettings = new AppSettings
            {
                CustomEts2RootPath = current.CustomEts2RootPath,
                CustomGameExePath = current.CustomGameExePath,
                CustomTruckersMpExePath = current.CustomTruckersMpExePath,
                PreferredLaunchPlatform = current.PreferredLaunchPlatform,
                ContinuousFileWatch = current.ContinuousFileWatch,
                BackupStoragePath = current.GetEffectiveBackupStoragePath(),
                UpdateRepository = current.UpdateRepository,
                CheckUpdatesOnStartup = current.CheckUpdatesOnStartup,
                DismissedDependencyPrompt = current.DismissedDependencyPrompt,
                MinimizeToTrayOnClose = current.MinimizeToTrayOnClose,
                StartWithWindows = current.StartWithWindows,
                DisabledWatchProfiles = new HashSet<string>(
                    current.DisabledWatchProfiles,
                    StringComparer.OrdinalIgnoreCase)
            };

            Text = "ETS2 Save Guard — Settings";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false;
            MinimizeBox = false;
            BackColor = BgDark;
            ForeColor = TextPrimary;
            Font = new Font("Segoe UI", 9.5F, FontStyle.Regular);
            ClientSize = new Size(600, 455);

            var layout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                Padding = new Padding(16),
                ColumnCount = 3,
                RowCount = 10
            };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 165));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 85));

            _ets2RootBox = AddFolderRow(
                layout,
                0,
                "ETS2 Documents Root:",
                current.CustomEts2RootPath ?? string.Empty,
                "Leave blank for default Documents\\Euro Truck Simulator 2",
                isFile: false);

            _gameExeBox = AddFolderRow(
                layout,
                1,
                "Custom eurotrucks2.exe:",
                current.CustomGameExePath ?? string.Empty,
                "Leave blank to launch via Steam (steam://rungameid/227300)",
                isFile: true);

            _truckersMpBox = AddFolderRow(
                layout,
                2,
                "TruckersMP Launcher:",
                current.CustomTruckersMpExePath ?? string.Empty,
                "Leave blank to auto-detect TruckersMP-Launcher.exe",
                isFile: true);

            _backupRootBox = AddFolderRow(
                layout,
                3,
                "Backup Storage Folder:",
                current.GetEffectiveBackupStoragePath(),
                string.Empty,
                isFile: false);

            var repoLabel = new Label
            {
                Text = "GitHub Update Repo:",
                AutoSize = true,
                ForeColor = TextPrimary,
                Anchor = AnchorStyles.Left,
                Margin = new Padding(0, 6, 8, 6)
            };
            _updateRepoBox = new TextBox
            {
                Text = string.IsNullOrWhiteSpace(current.UpdateRepository)
                    ? GitHubUpdateService.DefaultRepository
                    : current.UpdateRepository,
                PlaceholderText = GitHubUpdateService.DefaultRepository,
                Dock = DockStyle.Fill,
                BackColor = BgSurface,
                ForeColor = TextPrimary,
                BorderStyle = BorderStyle.FixedSingle,
                Margin = new Padding(0, 6, 8, 6)
            };
            layout.Controls.Add(repoLabel, 0, 4);
            layout.Controls.Add(_updateRepoBox, 1, 4);
            layout.SetColumnSpan(_updateRepoBox, 2);

            _continuousWatchCheck = new CheckBox
            {
                Text = "Continuous real-time file watcher (off = scan/backup only at game start & stop)",
                Checked = current.ContinuousFileWatch,
                AutoSize = true,
                ForeColor = TextPrimary,
                Margin = new Padding(0, 8, 0, 4)
            };
            layout.Controls.Add(_continuousWatchCheck, 1, 5);
            layout.SetColumnSpan(_continuousWatchCheck, 2);

            _checkUpdatesOnStartupCheck = new CheckBox
            {
                Text = "Check GitHub for updates on startup",
                Checked = current.CheckUpdatesOnStartup,
                AutoSize = true,
                ForeColor = TextPrimary,
                Margin = new Padding(0, 4, 0, 4)
            };
            layout.Controls.Add(_checkUpdatesOnStartupCheck, 1, 6);
            layout.SetColumnSpan(_checkUpdatesOnStartupCheck, 2);

            _minimizeToTrayCheck = new CheckBox
            {
                Text = "Minimize to System Tray when closing window (X)",
                Checked = current.MinimizeToTrayOnClose,
                AutoSize = true,
                ForeColor = TextPrimary,
                Margin = new Padding(0, 4, 0, 4)
            };
            layout.Controls.Add(_minimizeToTrayCheck, 1, 7);
            layout.SetColumnSpan(_minimizeToTrayCheck, 2);

            _startWithWindowsCheck = new CheckBox
            {
                Text = "Start ETS2 Save Guard with Windows (minimized to tray)",
                Checked = current.StartWithWindows,
                AutoSize = true,
                ForeColor = TextPrimary,
                Margin = new Padding(0, 4, 0, 12)
            };
            layout.Controls.Add(_startWithWindowsCheck, 1, 8);
            layout.SetColumnSpan(_startWithWindowsCheck, 2);

            var buttons = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.RightToLeft,
                Dock = DockStyle.Fill,
                AutoSize = true
            };

            var cancelBtn = new Button
            {
                Text = "Cancel",
                Width = 90,
                Height = 32,
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(56, 58, 64),
                ForeColor = Color.White,
                DialogResult = DialogResult.Cancel
            };

            var saveBtn = new Button
            {
                Text = "Save",
                Width = 90,
                Height = 32,
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(37, 99, 235),
                ForeColor = Color.White,
                Margin = new Padding(0, 0, 8, 0)
            };
            saveBtn.Click += OnSaveClick;

            buttons.Controls.Add(cancelBtn);
            buttons.Controls.Add(saveBtn);
            layout.Controls.Add(buttons, 1, 9);
            layout.SetColumnSpan(buttons, 2);

            Controls.Add(layout);
            AcceptButton = saveBtn;
            CancelButton = cancelBtn;
        }

        private TextBox AddFolderRow(
            TableLayoutPanel layout,
            int row,
            string labelText,
            string initialValue,
            string placeholder,
            bool isFile)
        {
            var label = new Label
            {
                Text = labelText,
                AutoSize = true,
                ForeColor = TextPrimary,
                Anchor = AnchorStyles.Left,
                Margin = new Padding(0, 6, 8, 6)
            };

            var textBox = new TextBox
            {
                Text = initialValue,
                PlaceholderText = placeholder,
                Dock = DockStyle.Fill,
                BackColor = BgSurface,
                ForeColor = TextPrimary,
                BorderStyle = BorderStyle.FixedSingle,
                Margin = new Padding(0, 6, 8, 6)
            };

            var browseBtn = new Button
            {
                Text = "Browse...",
                Dock = DockStyle.Fill,
                Height = 26,
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(56, 58, 64),
                ForeColor = Color.White,
                Margin = new Padding(0, 4, 0, 4)
            };

            browseBtn.Click += (_, _) =>
            {
                if (isFile)
                {
                    using var ofd = new OpenFileDialog
                    {
                        Filter = "Executable (*.exe)|*.exe",
                        Title = "Select Executable"
                    };
                    if (ofd.ShowDialog(this) == DialogResult.OK)
                    {
                        textBox.Text = ofd.FileName;
                    }
                }
                else
                {
                    using var fbd = new FolderBrowserDialog();
                    if (!string.IsNullOrWhiteSpace(textBox.Text) && Directory.Exists(textBox.Text))
                    {
                        fbd.SelectedPath = textBox.Text;
                    }

                    if (fbd.ShowDialog(this) == DialogResult.OK)
                    {
                        textBox.Text = fbd.SelectedPath;
                    }
                }
            };

            layout.Controls.Add(label, 0, row);
            layout.Controls.Add(textBox, 1, row);
            layout.Controls.Add(browseBtn, 2, row);
            return textBox;
        }

        private void OnSaveClick(object? sender, EventArgs e)
        {
            string backupPath = string.IsNullOrWhiteSpace(_backupRootBox.Text)
                ? AppSettings.GetDefaultBackupStoragePath()
                : _backupRootBox.Text.Trim();

            UpdatedSettings.CustomEts2RootPath = string.IsNullOrWhiteSpace(_ets2RootBox.Text)
                ? null
                : _ets2RootBox.Text.Trim();

            UpdatedSettings.CustomGameExePath = string.IsNullOrWhiteSpace(_gameExeBox.Text)
                ? null
                : _gameExeBox.Text.Trim();

            UpdatedSettings.CustomTruckersMpExePath = string.IsNullOrWhiteSpace(_truckersMpBox.Text)
                ? null
                : _truckersMpBox.Text.Trim();

            UpdatedSettings.BackupStoragePath = backupPath;
            UpdatedSettings.ContinuousFileWatch = _continuousWatchCheck.Checked;
            UpdatedSettings.UpdateRepository = string.IsNullOrWhiteSpace(_updateRepoBox.Text)
                ? GitHubUpdateService.DefaultRepository
                : _updateRepoBox.Text.Trim();
            UpdatedSettings.CheckUpdatesOnStartup = _checkUpdatesOnStartupCheck.Checked;
            UpdatedSettings.MinimizeToTrayOnClose = _minimizeToTrayCheck.Checked;
            UpdatedSettings.StartWithWindows = _startWithWindowsCheck.Checked;

            DialogResult = DialogResult.OK;
            Close();
        }
    }
}
