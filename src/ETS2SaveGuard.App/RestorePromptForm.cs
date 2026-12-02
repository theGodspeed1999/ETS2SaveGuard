using ETS2SaveGuard.Core.Models;

namespace ETS2SaveGuard.App;

public enum RestorePromptChoice
{
    Ignore,
    RestoreLatest,
    RestoreMaster
}

/// <summary>
/// TopMost modal alert dialog shown when save corruption or reset-to-zero is detected.
/// </summary>
public sealed class RestorePromptForm : Form
{
    public RestorePromptChoice Choice { get; private set; } = RestorePromptChoice.Ignore;

    public RestorePromptForm(
        ProfileInfo profile,
        IntegrityReport report,
        ProfileBackupState? backupState,
        bool hasLatestBackup,
        bool hasMasterBackup,
        bool isGameRunning)
    {
        Text = "ETS2 Save Guard — Save Corruption Detected";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterScreen;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = true;
        TopMost = true;
        BackColor = Color.FromArgb(30, 31, 34);
        ForeColor = Color.FromArgb(242, 243, 245);
        Font = new Font("Segoe UI", 9.5F, FontStyle.Regular);
        ClientSize = new Size(560, isGameRunning || profile.IsSteamCloud ? 385 : 335);

        var rootPanel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(16),
            ColumnCount = 1,
            RowCount = 6,
            BackColor = BackColor
        };
        rootPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        rootPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        rootPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        rootPanel.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        rootPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        rootPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        // Header banner
        string steamTag = profile.IsSteamCloud ? " [Steam Cloud]" : string.Empty;
        var titleLabel = new Label
        {
            Text = $"Problem detected in profile: {profile.DecodedName}{steamTag}",
            Font = new Font("Segoe UI", 12F, FontStyle.Bold),
            ForeColor = Color.FromArgb(248, 113, 113),
            AutoSize = true,
            Margin = new Padding(0, 0, 0, 4)
        };

        var folderIdLabel = new Label
        {
            Text = $"Folder ID: {profile.ProfileHexId}  |  Status: {report.Status}",
            Font = new Font("Segoe UI", 8.5F, FontStyle.Regular),
            ForeColor = Color.FromArgb(181, 186, 193),
            AutoSize = true,
            Margin = new Padding(0, 0, 0, 10)
        };

        // Issue details box
        string affectedLine = string.IsNullOrWhiteSpace(report.AffectedFile)
            ? string.Empty
            : $"{Environment.NewLine}Affected File: {report.AffectedFile}";

        var issueBox = new TextBox
        {
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            BorderStyle = BorderStyle.FixedSingle,
            BackColor = Color.FromArgb(43, 45, 49),
            ForeColor = Color.FromArgb(242, 243, 245),
            Text = $"Issue: {report.Reason}{affectedLine}",
            Dock = DockStyle.Fill,
            MinimumSize = new Size(0, 72),
            Margin = new Padding(0, 0, 0, 10)
        };

        // Backup timestamps
        string latestTime = hasLatestBackup && backupState?.LatestUpdatedUtc != null
            ? backupState.LatestUpdatedUtc.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss")
            : (hasLatestBackup ? "Available" : "None");

        string masterTime = hasMasterBackup && backupState?.MasterCreatedUtc != null
            ? backupState.MasterCreatedUtc.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss")
            : (hasMasterBackup ? "Available" : "Not Set");

        var timestampsLabel = new Label
        {
            Text = $"Latest Copy: {latestTime}     |     Master Copy: {masterTime}",
            Font = new Font("Segoe UI", 9.5F, FontStyle.Bold),
            ForeColor = Color.FromArgb(224, 226, 230),
            AutoSize = true,
            Margin = new Padding(0, 0, 0, 8)
        };

        // Notices panel (game running + steam cloud)
        var noticesPanel = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 0, 0, 10)
        };

        if (isGameRunning)
        {
            noticesPanel.Controls.Add(new Label
            {
                Text = "Notice: ETS2 is running. Restoring will safely close eurotrucks2.exe first so the game does not overwrite the restored save.",
                ForeColor = Color.FromArgb(251, 191, 36),
                MaximumSize = new Size(515, 0),
                AutoSize = true,
                Margin = new Padding(0, 0, 0, 6)
            });
        }

        if (profile.IsSteamCloud)
        {
            noticesPanel.Controls.Add(new Label
            {
                Text = "Steam Cloud Tip: Choose Local Files over Cloud Files if Steam prompts you on next launch.",
                ForeColor = Color.FromArgb(147, 197, 253),
                MaximumSize = new Size(515, 0),
                AutoSize = true,
                Margin = new Padding(0, 0, 0, 4)
            });
        }

        // Action buttons
        var buttonsPanel = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.RightToLeft,
            Dock = DockStyle.Fill,
            AutoSize = true,
            Margin = new Padding(0, 6, 0, 0)
        };

        var ignoreButton = new Button
        {
            Text = "Ignore for Now",
            Width = 125,
            Height = 34,
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(56, 58, 64),
            ForeColor = Color.White,
            DialogResult = DialogResult.Cancel,
            Margin = new Padding(8, 0, 0, 0)
        };
        ignoreButton.FlatAppearance.BorderColor = Color.FromArgb(78, 80, 88);
        ignoreButton.Click += (_, _) =>
        {
            Choice = RestorePromptChoice.Ignore;
            Close();
        };

        var restoreMasterButton = new Button
        {
            Text = "Restore Master Copy",
            Width = 155,
            Height = 34,
            FlatStyle = FlatStyle.Flat,
            Enabled = hasMasterBackup,
            BackColor = hasMasterBackup ? Color.FromArgb(71, 85, 105) : Color.FromArgb(45, 47, 52),
            ForeColor = hasMasterBackup ? Color.White : Color.FromArgb(120, 124, 132),
            Margin = new Padding(8, 0, 0, 0)
        };
        restoreMasterButton.FlatAppearance.BorderColor = Color.FromArgb(100, 116, 139);
        restoreMasterButton.Click += (_, _) =>
        {
            Choice = RestorePromptChoice.RestoreMaster;
            DialogResult = DialogResult.OK;
            Close();
        };

        var restoreLatestButton = new Button
        {
            Text = "Restore Latest Copy",
            Width = 160,
            Height = 34,
            FlatStyle = FlatStyle.Flat,
            Enabled = hasLatestBackup,
            BackColor = hasLatestBackup ? Color.FromArgb(37, 99, 235) : Color.FromArgb(45, 47, 52),
            ForeColor = hasLatestBackup ? Color.White : Color.FromArgb(120, 124, 132),
            Font = new Font("Segoe UI", 9.5F, FontStyle.Bold),
            Margin = new Padding(0)
        };
        restoreLatestButton.FlatAppearance.BorderColor = Color.FromArgb(59, 130, 246);
        restoreLatestButton.Click += (_, _) =>
        {
            Choice = RestorePromptChoice.RestoreLatest;
            DialogResult = DialogResult.OK;
            Close();
        };

        buttonsPanel.Controls.Add(ignoreButton);
        buttonsPanel.Controls.Add(restoreMasterButton);
        buttonsPanel.Controls.Add(restoreLatestButton);

        rootPanel.Controls.Add(titleLabel, 0, 0);
        rootPanel.Controls.Add(folderIdLabel, 0, 1);
        rootPanel.Controls.Add(issueBox, 0, 2);
        rootPanel.Controls.Add(timestampsLabel, 0, 3);
        rootPanel.Controls.Add(noticesPanel, 0, 4);
        rootPanel.Controls.Add(buttonsPanel, 0, 5);

        Controls.Add(rootPanel);
        CancelButton = ignoreButton;
        AcceptButton = hasLatestBackup ? restoreLatestButton : (hasMasterBackup ? restoreMasterButton : ignoreButton);
    }
}
