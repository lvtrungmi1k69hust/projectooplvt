using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;
using MiniNecesse.App.Audio;
using MiniNecesse.App.Settings;
using MiniNecesse.App.UI;
using MiniNecesse.Core.Enums;
using MiniNecesse.Core.Interfaces;
using MiniNecesse.Core.Rules;
using MiniNecesse.Core.World;
using MiniNecesse.Data;

namespace MiniNecesse.App.Forms;

/// <summary>
/// Settings dialog allowing configuration of audio volume, mute state, gameplay difficulty,
/// chunk view distance, shared online leaderboard endpoint URL, and displaying key bindings.
/// </summary>
public sealed class FrmSettingsDialog : Form
{
    private readonly AppSettings _settings;
    private readonly AudioManager _audioManager;
    private readonly IOnlineHighScoreRepository? _onlineHighScoreRepository;
    private readonly CheckBox _chkMute;
    private readonly CheckBox _chkFullscreen;
    private readonly TrackBar _trkVolume;
    private readonly Label _lblVolumeValue;
    private readonly TrackBar _trkViewDistance;
    private readonly Label _lblViewDistanceValue;
    private readonly ComboBox _cmbDifficulty;
    private readonly TextBox _txtPlayerName;
    private readonly TextBox _txtLeaderboardUrl;
    private readonly Button _btnTestLeaderboard;
    private readonly Label _lblLeaderboardStatus;
    private readonly Button _btnSave;
    private readonly Button _btnCancel;
    private readonly List<Font> _ownedFonts = new();
    private CancellationTokenSource? _testCts;

    /// <summary>Initializes a new instance of the <see cref="FrmSettingsDialog"/> class.</summary>
    public FrmSettingsDialog(
        AppSettings settings,
        AudioManager audioManager,
        IOnlineHighScoreRepository? onlineHighScoreRepository = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(audioManager);

        _settings = settings;
        _audioManager = audioManager;
        _onlineHighScoreRepository = onlineHighScoreRepository;

        Text = "Settings — MiniNecesse";
        ClientSize = new Size(564, 536);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = false;
        MinimizeBox = false;
        BackColor = UiTheme.BackgroundPrimary;
        ForeColor = UiTheme.TextPrimary;
        Font = CreateOwnedFont(UiTheme.FontFamily, 10f);

        var lblTitle = CreateLabel("GAME SETTINGS", 20, 16, 14f, FontStyle.Bold, UiTheme.AccentGold);
        Controls.Add(lblTitle);

        Controls.Add(CreateLabel("Player Name:", 24, 64));
        _txtPlayerName = new TextBox
        {
            Location = new Point(218, 60),
            Size = new Size(322, 28),
            BackColor = UiTheme.SurfaceInput,
            ForeColor = UiTheme.TextPrimary,
            MaxLength = 32,
            Text = _settings.PlayerName
        };
        Controls.Add(_txtPlayerName);

        Controls.Add(CreateLabel("Difficulty:", 24, 104));
        _cmbDifficulty = new ComboBox
        {
            Location = new Point(218, 100),
            Size = new Size(322, 28),
            DropDownStyle = ComboBoxStyle.DropDownList,
            BackColor = UiTheme.SurfaceInput,
            ForeColor = UiTheme.TextPrimary
        };
        _cmbDifficulty.Items.AddRange(new object[] { Difficulty.Tutorial, Difficulty.Easy, Difficulty.Normal, Difficulty.Hard });
        _cmbDifficulty.SelectedItem = _cmbDifficulty.Items.Contains(_settings.Difficulty)
            ? _settings.Difficulty
            : Difficulty.Normal;
        Controls.Add(_cmbDifficulty);

        _chkMute = new CheckBox
        {
            Text = "Mute Audio",
            Location = new Point(24, 144),
            AutoSize = true,
            Checked = _settings.IsMuted
        };
        Controls.Add(_chkMute);

        _chkFullscreen = new CheckBox
        {
            Text = $"Fullscreen ({_settings.KeyBindings.ToggleFullscreen})",
            Location = new Point(218, 144),
            AutoSize = true,
            Checked = _settings.IsFullscreen
        };
        Controls.Add(_chkFullscreen);

        Controls.Add(CreateLabel("Volume:", 24, 184));
        _trkVolume = new TrackBar
        {
            Location = new Point(214, 178),
            Size = new Size(256, 42),
            Minimum = 0,
            Maximum = 100,
            TickFrequency = 10,
            Value = Math.Clamp(_settings.Volume, 0, 100)
        };
        _lblVolumeValue = CreateLabel($"{_trkVolume.Value}%", 478, 184);
        Controls.Add(_trkVolume);
        Controls.Add(_lblVolumeValue);

        Controls.Add(CreateLabel("View Distance:", 24, 234));
        _trkViewDistance = new TrackBar
        {
            Location = new Point(214, 228),
            Size = new Size(210, 42),
            Minimum = ChunkManager.DEFAULT_MIN_VIEW_DISTANCE,
            Maximum = ChunkManager.DEFAULT_MAX_VIEW_DISTANCE,
            TickFrequency = 1,
            Value = Math.Clamp(
                _settings.ViewDistanceChunks,
                ChunkManager.DEFAULT_MIN_VIEW_DISTANCE,
                ChunkManager.DEFAULT_MAX_VIEW_DISTANCE)
        };
        _lblViewDistanceValue = CreateLabel(FormatViewDistanceLabel(_trkViewDistance.Value), 430, 234, 9.2f, FontStyle.Bold, Color.FromArgb(118, 230, 146));
        Controls.Add(_trkViewDistance);
        Controls.Add(_lblViewDistanceValue);

        var lblViewHint = new Label
        {
            Text = "Chunk view radius: lower = higher FPS, higher = wider loaded area",
            UseMnemonic = false,
            Location = new Point(24, 274),
            Size = new Size(516, 26),
            ForeColor = Color.FromArgb(156, 174, 198),
            Font = CreateOwnedFont("Segoe UI", 8.2f, FontStyle.Italic)
        };
        Controls.Add(lblViewHint);

        Controls.Add(CreateLabel("Online Leaderboard:", 24, 310));
        _txtLeaderboardUrl = new TextBox
        {
            Location = new Point(218, 306),
            Size = new Size(248, 28),
            BackColor = UiTheme.SurfaceInput,
            ForeColor = UiTheme.TextPrimary,
            PlaceholderText = "https://your-project-default-rtdb.firebasedatabase.app",
            Text = _settings.LeaderboardServerUrl
        };
        Controls.Add(_txtLeaderboardUrl);

        _btnTestLeaderboard = new Button
        {
            Text = "Test",
            Location = new Point(474, 305),
            Size = new Size(66, 29),
            FlatStyle = FlatStyle.Flat,
            BackColor = UiTheme.AccentBlue,
            ForeColor = Color.White,
            Font = CreateOwnedFont("Segoe UI", 9f, FontStyle.Bold),
            Cursor = Cursors.Hand
        };
        _btnTestLeaderboard.FlatAppearance.BorderColor = UiTheme.BorderSubtle;
        _btnTestLeaderboard.FlatAppearance.BorderSize = 1;
        Controls.Add(_btnTestLeaderboard);

        _lblLeaderboardStatus = new Label
        {
            Text = ResolveInitialLeaderboardStatusText(),
            UseMnemonic = false,
            Location = new Point(24, 344),
            Size = new Size(516, 48),
            ForeColor = ResolveInitialLeaderboardStatusColor(),
            Font = CreateOwnedFont("Segoe UI", 8.4f)
        };
        Controls.Add(_lblLeaderboardStatus);

        string keysText = $"Controls: Move [{_settings.KeyBindings.MoveUp}{_settings.KeyBindings.MoveLeft}{_settings.KeyBindings.MoveDown}{_settings.KeyBindings.MoveRight}] | " +
                          $"Craft [{_settings.KeyBindings.ToggleCrafting}] | Colony [{_settings.KeyBindings.ToggleSettlement}] | " +
                          $"Open/Boss [{_settings.KeyBindings.Interact}] | Full [{_settings.KeyBindings.ToggleFullscreen}] | Pause [{_settings.KeyBindings.Pause}] | Hotbar [1-9 / Wheel]";
        var lblControls = new Label
        {
            Text = keysText,
            UseMnemonic = false,
            Location = new Point(24, 400),
            Size = new Size(516, 56),
            ForeColor = Color.FromArgb(170, 182, 200),
            Font = CreateOwnedFont("Segoe UI", 8.4f)
        };
        Controls.Add(lblControls);

        _btnSave = CreateButton("Save", new Point(346, 476), UiTheme.AccentGreen);
        _btnCancel = CreateButton("Cancel", new Point(448, 476), UiTheme.ButtonNeutral);
        Controls.Add(_btnSave);
        Controls.Add(_btnCancel);

        _trkVolume.Scroll += HandleVolumeScroll;
        _trkViewDistance.Scroll += HandleViewDistanceScroll;
        _btnTestLeaderboard.Click += HandleTestLeaderboardClick;
        _btnSave.Click += HandleSaveClick;
        _btnCancel.Click += HandleCancelClick;
    }

    /// <inheritdoc />
    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        CancelPendingTest();
        _trkVolume.Scroll -= HandleVolumeScroll;
        _trkViewDistance.Scroll -= HandleViewDistanceScroll;
        _btnTestLeaderboard.Click -= HandleTestLeaderboardClick;
        _btnSave.Click -= HandleSaveClick;
        _btnCancel.Click -= HandleCancelClick;
        base.OnFormClosing(e);
    }

    private void HandleVolumeScroll(object? sender, EventArgs e) => _lblVolumeValue.Text = $"{_trkVolume.Value}%";

    private void HandleViewDistanceScroll(object? sender, EventArgs e) => _lblViewDistanceValue.Text = FormatViewDistanceLabel(_trkViewDistance.Value);

    private async void HandleTestLeaderboardClick(object? sender, EventArgs e)
    {
        CancelPendingTest();
        var cts = new CancellationTokenSource();
        _testCts = cts;
        CancellationToken token = cts.Token;

        _btnTestLeaderboard.Enabled = false;
        _lblLeaderboardStatus.ForeColor = UiTheme.AccentGold;
        _lblLeaderboardStatus.Text = "Testing connection to Firebase Realtime Database...";

        try
        {
            string candidate = _txtLeaderboardUrl.Text.Trim();
            string? targetUrl = string.IsNullOrWhiteSpace(candidate) ? null : candidate;

            LeaderboardConnectionTestResult result;
            if (_onlineHighScoreRepository is not null)
            {
                result = await _onlineHighScoreRepository.TestConnectionAsync(targetUrl, token);
            }
            else
            {
                using var tempRepo = new FirebaseHighScoreRepository(new JsonHighScoreRepository());
                result = await tempRepo.TestConnectionAsync(targetUrl, token);
            }

            if (IsDisposed || Disposing || token.IsCancellationRequested)
            {
                return;
            }

            _lblLeaderboardStatus.ForeColor = result.IsConnected
                ? Color.FromArgb(118, 230, 146)
                : Color.FromArgb(244, 118, 118);
            _lblLeaderboardStatus.Text = result.Message;
        }
        catch (OperationCanceledException)
        {
            // Dialog closed before connectivity check finished.
        }
        finally
        {
            if (!IsDisposed && !Disposing && ReferenceEquals(_testCts, cts))
            {
                _btnTestLeaderboard.Enabled = true;
            }
        }
    }

    private void HandleSaveClick(object? sender, EventArgs e)
    {
        string rawUrl = _txtLeaderboardUrl.Text.Trim();
        string resolvedUrl = string.Empty;
        if (!string.IsNullOrEmpty(rawUrl))
        {
            if (!LeaderboardConfig.TryNormalizeFirebaseUrl(rawUrl, out string normalizedUrl, out string? error))
            {
                MessageBox.Show(
                    this,
                    error ?? "Invalid Firebase Realtime Database URL.",
                    "Invalid Leaderboard URL",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
                _txtLeaderboardUrl.Focus();
                return;
            }

            resolvedUrl = normalizedUrl;
        }

        string rawName = string.IsNullOrWhiteSpace(_txtPlayerName.Text) ? "Survivor" : _txtPlayerName.Text.Trim();
        string cleanName = rawName.Length > 32 ? rawName[..32].Trim() : rawName;
        _settings.PlayerName = string.IsNullOrEmpty(cleanName) ? "Survivor" : cleanName;
        _settings.Difficulty = _cmbDifficulty.SelectedItem is Difficulty diff ? diff : Difficulty.Normal;
        _settings.IsMuted = _chkMute.Checked;
        _settings.IsFullscreen = _chkFullscreen.Checked;
        _settings.Volume = _trkVolume.Value;
        _settings.ViewDistanceChunks = _trkViewDistance.Value;
        _settings.LeaderboardServerUrl = resolvedUrl;
        _settings.Save();

        _onlineHighScoreRepository?.UpdateEndpointUrl(_settings.LeaderboardServerUrl);

        _audioManager.IsMuted = _settings.IsMuted;
        _audioManager.Volume = _settings.Volume;

        DialogResult = DialogResult.OK;
        Close();
    }

    private void HandleCancelClick(object? sender, EventArgs e)
    {
        DialogResult = DialogResult.Cancel;
        Close();
    }

    private string ResolveInitialLeaderboardStatusText()
    {
        if (!string.IsNullOrWhiteSpace(_settings.LeaderboardServerUrl))
        {
            return "Custom Firebase URL active. Click Test to verify connectivity.";
        }

        if (_onlineHighScoreRepository is not null && !string.IsNullOrWhiteSpace(_onlineHighScoreRepository.BundledEndpointUrl))
        {
            return $"Using bundled shared URL ({_onlineHighScoreRepository.BundledEndpointUrl}). Leave blank to keep default.";
        }

        return "Leave blank for Local Only, or paste a Firebase Realtime Database URL to share rankings.";
    }

    private Color ResolveInitialLeaderboardStatusColor()
    {
        if (_onlineHighScoreRepository is not null &&
            string.IsNullOrWhiteSpace(_settings.LeaderboardServerUrl) &&
            !string.IsNullOrWhiteSpace(_onlineHighScoreRepository.BundledEndpointUrl))
        {
            return Color.FromArgb(118, 230, 146);
        }

        return Color.FromArgb(156, 174, 198);
    }

    private void CancelPendingTest()
    {
        if (_testCts is null)
        {
            return;
        }

        try
        {
            _testCts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Already disposed during teardown.
        }

        _testCts.Dispose();
        _testCts = null;
    }

    private static string FormatViewDistanceLabel(int radiusChunks)
    {
        int gridSide = (radiusChunks * 2) + 1;
        return $"{radiusChunks} ch ({gridSide}x{gridSide})";
    }

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            CancelPendingTest();
            for (int i = 0; i < _ownedFonts.Count; i++)
            {
                _ownedFonts[i].Dispose();
            }

            _ownedFonts.Clear();
        }
    }

    private Font CreateOwnedFont(string family, float size, FontStyle style = FontStyle.Regular)
    {
        var font = new Font(family, size, style);
        _ownedFonts.Add(font);
        return font;
    }

    private Label CreateLabel(string text, int x, int y, float size = 10f, FontStyle style = FontStyle.Regular, Color? color = null)
    {
        return new Label
        {
            Text = text,
            UseMnemonic = false,
            Location = new Point(x, y),
            AutoSize = true,
            Font = CreateOwnedFont("Segoe UI", size, style),
            ForeColor = color ?? Color.FromArgb(236, 240, 246)
        };
    }

    private static Button CreateButton(string text, Point location, Color backColor)
    {
        return new Button
        {
            Text = text,
            UseMnemonic = false,
            Location = location,
            Size = new Size(92, 34),
            FlatStyle = FlatStyle.Flat,
            BackColor = backColor,
            ForeColor = Color.White,
            Cursor = Cursors.Hand
        };
    }
}
