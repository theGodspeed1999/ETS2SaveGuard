using ETS2SaveGuard.Core.Services;

namespace ETS2SaveGuard.App;

/// <summary>
/// Displays system dependency status and provides one-click download and install for missing prerequisites.
/// </summary>
public sealed class DependencyPromptForm : Form
{
    private readonly DependencyCheckService _dependencyService;
    private readonly Func<string?> _getEts2Root;
    private readonly Func<string?> _getGameExe;
    private readonly Action<string> _onEts2FolderPicked;

    private readonly ListView _listView;
    private readonly ProgressBar _progressBar;
    private readonly Label _statusLabel;
    private readonly Button _installButton;
    private readonly Button _browseEts2Button;
    private readonly Button _closeButton;
    private readonly CheckBox _dontAskCheck;

    public bool DontAskAgain => _dontAskCheck.Checked;

    public DependencyPromptForm(
        DependencyCheckService dependencyService,
        Func<string?> getEts2Root,
        Func<string?> getGameExe,
        Action<string> onEts2FolderPicked,
        bool showStartupOption)
    {
        _dependencyService = dependencyService;
        _getEts2Root = getEts2Root;
        _getGameExe = getGameExe;
        _onEts2FolderPicked = onEts2FolderPicked;

        Text = "ETS2 Save Guard — Dependency Check";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = false;
        MinimizeBox = false;
        BackColor = Color.FromArgb(30, 31, 34);
        ForeColor = Color.FromArgb(242, 243, 245);
        Font = new Font("Segoe UI", 9.5F, FontStyle.Regular);
        ClientSize = new Size(640, 370);

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(16),
            ColumnCount = 1,
            RowCount = 5
        };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var headerLabel = new Label
        {
            Text = "System Dependency Check",
            Font = new Font("Segoe UI", 11.5F, FontStyle.Bold),
            ForeColor = Color.FromArgb(242, 243, 245),
            AutoSize = true,
            Margin = new Padding(0, 0, 0, 8)
        };

        _listView = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            GridLines = true,
            BackColor = Color.FromArgb(43, 45, 49),
            ForeColor = Color.FromArgb(242, 243, 245),
            BorderStyle = BorderStyle.FixedSingle
        };
        _listView.Columns.Add("Dependency", 190);
        _listView.Columns.Add("Status", 95);
        _listView.Columns.Add("Details", 315);

        _progressBar = new ProgressBar
        {
            Dock = DockStyle.Fill,
            Height = 18,
            Minimum = 0,
            Maximum = 100,
            Visible = false,
            Margin = new Padding(0, 10, 0, 4)
        };

        _statusLabel = new Label
        {
            Text = "Review prerequisite status below.",
            ForeColor = Color.FromArgb(181, 186, 193),
            AutoSize = true,
            Margin = new Padding(0, 6, 0, 8)
        };

        var footerPanel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            AutoSize = true
        };
        footerPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        footerPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        _dontAskCheck = new CheckBox
        {
            Text = "Don't prompt again at startup",
            Visible = showStartupOption,
            AutoSize = true,
            ForeColor = Color.FromArgb(181, 186, 193),
            Anchor = AnchorStyles.Left
        };

        var buttonsFlow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.RightToLeft,
            AutoSize = true,
            WrapContents = false
        };

        _closeButton = new Button
        {
            Text = "Continue",
            Width = 95,
            Height = 32,
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(56, 58, 64),
            ForeColor = Color.White,
            DialogResult = DialogResult.OK
        };

        _browseEts2Button = new Button
        {
            Text = "Locate ETS2 Folder...",
            Width = 145,
            Height = 32,
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(71, 85, 105),
            ForeColor = Color.White,
            Margin = new Padding(0, 0, 8, 0)
        };
        _browseEts2Button.Click += OnBrowseEts2Click;

        _installButton = new Button
        {
            Text = "Download & Install Missing",
            Width = 185,
            Height = 32,
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(37, 99, 235),
            ForeColor = Color.White,
            Font = new Font("Segoe UI", 9F, FontStyle.Bold),
            Margin = new Padding(0, 0, 8, 0)
        };
        _installButton.Click += async (_, _) => await OnDownloadAndInstallAsync();

        buttonsFlow.Controls.Add(_closeButton);
        buttonsFlow.Controls.Add(_browseEts2Button);
        buttonsFlow.Controls.Add(_installButton);

        footerPanel.Controls.Add(_dontAskCheck, 0, 0);
        footerPanel.Controls.Add(buttonsFlow, 1, 0);

        layout.Controls.Add(headerLabel, 0, 0);
        layout.Controls.Add(_listView, 0, 1);
        layout.Controls.Add(_progressBar, 0, 2);
        layout.Controls.Add(_statusLabel, 0, 3);
        layout.Controls.Add(footerPanel, 0, 4);

        Controls.Add(layout);
        AcceptButton = _closeButton;
        CancelButton = _closeButton;

        RefreshStatus();
    }

    private void RefreshStatus()
    {
        DependencyReport report = _dependencyService.CheckAll(_getEts2Root(), _getGameExe());

        _listView.Items.Clear();
        foreach (DependencyItem item in report.Items)
        {
            var lvi = new ListViewItem(item.Name);
            lvi.SubItems.Add(item.IsInstalled ? "Installed" : (item.IsRequired ? "Missing" : "Optional"));
            lvi.SubItems.Add(item.StatusDetails);
            lvi.ForeColor = item.IsInstalled
                ? Color.FromArgb(74, 222, 128)
                : (item.IsRequired ? Color.FromArgb(251, 191, 36) : Color.FromArgb(181, 186, 193));
            _listView.Items.Add(lvi);
        }

        _installButton.Enabled = report.HasMissingAutoInstallable;
        _browseEts2Button.Visible = report.Items.Any(i => i.Id == "ets2-saves" && !i.IsInstalled);

        if (report.HasMissingAutoInstallable)
        {
            _statusLabel.Text = "One or more dependencies are missing. Click 'Download & Install Missing' to install automatically.";
        }
        else if (report.HasAnyMissing)
        {
            _statusLabel.Text = "ETS2 Save Folder was not found in Documents. You can locate it manually or launch ETS2 once.";
        }
        else
        {
            _statusLabel.Text = "All dependencies are installed and ready.";
        }
    }

    private void OnBrowseEts2Click(object? sender, EventArgs e)
    {
        using var fbd = new FolderBrowserDialog
        {
            Description = "Select your 'Euro Truck Simulator 2' folder containing profiles / steam_profiles",
            UseDescriptionForTitle = true
        };

        if (fbd.ShowDialog(this) == DialogResult.OK && !string.IsNullOrWhiteSpace(fbd.SelectedPath))
        {
            _onEts2FolderPicked(fbd.SelectedPath);
            RefreshStatus();
        }
    }

    private async Task OnDownloadAndInstallAsync()
    {
        _installButton.Enabled = false;
        _closeButton.Enabled = false;
        _browseEts2Button.Enabled = false;
        _progressBar.Value = 0;
        _progressBar.Visible = true;

        try
        {
            var progress = new Progress<int>(pct => _progressBar.Value = pct);
            bool installed = await _dependencyService.DownloadAndInstallDotNet8RuntimeAsync(
                progress,
                status => BeginInvoke(() => _statusLabel.Text = status));

            RefreshStatus();
            _statusLabel.Text = installed
                ? ".NET 8 Desktop Runtime installed successfully!"
                : "Installer finished. Please check status above.";
        }
        catch (Exception ex)
        {
            _statusLabel.Text = $"Installation failed: {ex.Message}";
            MessageBox.Show(this, ex.Message, "Dependency Install Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            _progressBar.Visible = false;
            _closeButton.Enabled = true;
            _browseEts2Button.Enabled = true;
            RefreshStatus();
        }
    }
}
