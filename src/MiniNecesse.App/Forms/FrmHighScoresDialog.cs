using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;
using MiniNecesse.App.UI;
using MiniNecesse.App.Views;
using MiniNecesse.Core.Enums;
using MiniNecesse.Core.Exceptions;
using MiniNecesse.Core.Interfaces;
using MiniNecesse.Core.Rules;
using MiniNecesse.Data;

namespace MiniNecesse.App.Forms;

/// <summary>
/// Modern, dark-minimalist GDI+ leaderboard dialog presenting 40 isolated Top-10 high-score leaderboards:
/// 2 World Modes (Campaign / Endless) × 4 Difficulties (Tutorial / Easy / Normal / Hard) × 5 Maps.
/// Features DPI-responsive layout, vector Top-3 medals, hover &amp; record highlights,
/// smooth entrance transition, and full keyboard navigation (←/→, ↑/↓/Tab, 1–5, Esc).
/// </summary>
public sealed class FrmHighScoresDialog : Form
{
    private const float OPEN_ANIMATION_MS = 140f;

    private static readonly GameMode[] MODES = { GameMode.Campaign, GameMode.Endless };
    private static readonly Difficulty[] DIFFICULTIES = { Difficulty.Tutorial, Difficulty.Easy, Difficulty.Normal, Difficulty.Hard };
    private static readonly string[] CAMPAIGN_MAP_IDS = { "ISLAND_01", "ISLAND_02", "ISLAND_03", "ISLAND_04", "ISLAND_05" };
    private static readonly string[] CAMPAIGN_MAP_LABELS = { "1. Forest", "2. Copper", "3. Swamp", "4. Snow", "5. Citadel" };
    private static readonly string[] ENDLESS_MAP_IDS = { "ENDLESS_FOREST", "ENDLESS_DESERT", "ENDLESS_SWAMP", "ENDLESS_TUNDRA", "ENDLESS_VOLCANO" };
    private static readonly string[] ENDLESS_MAP_LABELS = { "1. Forest", "2. Desert", "3. Swamp", "4. Tundra", "5. Volcano" };

    private readonly IHighScoreRepository _repository;
    private readonly HighScoreEntry? _highlightedEntry;
    private readonly WindowFullscreenController _fullscreenController;
    private readonly Action<bool>? _onFullscreenChanged;
    private readonly Keys _fullscreenKey;
    private readonly bool _initialFullscreen;
    private readonly List<Font> _ownedFonts = new();

    private readonly Label _lblTitle;
    private readonly Label _lblSyncStatus;
    private readonly Label _lblSubtitle;
    private readonly Label _lblModeCaption;
    private readonly Label _lblDiffCaption;
    private readonly Label _lblMapCaption;
    private readonly SegmentedTabControl _modeTabs;
    private readonly SegmentedTabControl _diffTabs;
    private readonly SegmentedTabControl _mapTabs;
    private readonly LeaderboardCanvasControl _leaderboardCanvas;
    private readonly Label _lblKeyboardHint;
    private readonly Button _btnRefresh;
    private readonly Button _btnClose;
    private readonly System.Windows.Forms.Timer _animTimer;

    private readonly Stopwatch _animStopwatch = new();
    private CancellationTokenSource? _loadCts;
    private bool _layoutReady;
    private bool _suppressFilterReload;
    private bool _disposed;

    /// <summary>Initializes a new instance of the <see cref="FrmHighScoresDialog"/> class.</summary>
    public FrmHighScoresDialog(
        IHighScoreRepository highScoreRepository,
        GameMode initialMode = GameMode.Campaign,
        Difficulty initialDifficulty = Difficulty.Normal,
        HighScoreEntry? highlightedEntry = null,
        string? initialMapId = null,
        bool initialFullscreen = false,
        Action<bool>? onFullscreenChanged = null,
        Keys fullscreenKey = Keys.F11)
    {
        ArgumentNullException.ThrowIfNull(highScoreRepository);
        _repository = highScoreRepository;
        _highlightedEntry = highlightedEntry;
        _initialFullscreen = initialFullscreen;
        _onFullscreenChanged = onFullscreenChanged;
        _fullscreenKey = fullscreenKey;

        SuspendLayout();
        Text = "MiniNecesse — Leaderboard (40 Buckets)";
        AutoScaleMode = AutoScaleMode.Dpi;
        FormBorderStyle = FormBorderStyle.Sizable;
        StartPosition = FormStartPosition.CenterParent;
        KeyPreview = true;
        DoubleBuffered = true;
        BackColor = UiTheme.BackgroundPrimary;
        ForeColor = UiTheme.TextPrimary;
        Font = CreateOwnedFont(UiTheme.FontFamily, 10f);

        _lblTitle = new Label
        {
            Text = "TOP 10 SURVIVOR LEADERBOARD",
            AutoSize = false,
            UseMnemonic = false,
            Height = 36,
            Font = CreateOwnedFont(UiTheme.FontFamily, 15.5f, FontStyle.Bold),
            ForeColor = UiTheme.AccentGold,
            BackColor = UiTheme.BackgroundPrimary,
            TextAlign = ContentAlignment.MiddleLeft
        };

        _lblSyncStatus = new Label
        {
            Text = "● Local Leaderboard",
            AutoSize = false,
            UseMnemonic = false,
            Height = 24,
            Font = CreateOwnedFont(UiTheme.FontFamily, 8.75f, FontStyle.Bold),
            ForeColor = UiTheme.TextMuted,
            BackColor = UiTheme.BackgroundPrimary,
            TextAlign = ContentAlignment.MiddleRight
        };

        _lblSubtitle = new Label
        {
            Text = "40 independent Top-10 rankings (2 Modes × 4 Difficulties × 5 Maps).",
            AutoSize = false,
            UseMnemonic = false,
            Height = 24,
            Font = CreateOwnedFont(UiTheme.FontFamily, 9.25f),
            ForeColor = UiTheme.TextMuted,
            BackColor = UiTheme.BackgroundPrimary,
            TextAlign = ContentAlignment.MiddleLeft
        };

        _lblModeCaption = new Label
        {
            Text = "WORLD MODE",
            AutoSize = false,
            Height = 18,
            Font = CreateOwnedFont(UiTheme.FontFamily, 8f, FontStyle.Bold),
            ForeColor = UiTheme.TextMuted,
            BackColor = UiTheme.BackgroundPrimary
        };

        _lblDiffCaption = new Label
        {
            Text = "DIFFICULTY (4 LEVELS)",
            AutoSize = false,
            Height = 18,
            Font = CreateOwnedFont(UiTheme.FontFamily, 8f, FontStyle.Bold),
            ForeColor = UiTheme.TextMuted,
            BackColor = UiTheme.BackgroundPrimary
        };

        _lblMapCaption = new Label
        {
            Text = "MAP / ISLAND (5 MAPS)",
            AutoSize = false,
            Height = 18,
            Font = CreateOwnedFont(UiTheme.FontFamily, 8f, FontStyle.Bold),
            ForeColor = UiTheme.TextMuted,
            BackColor = UiTheme.BackgroundPrimary
        };

        _modeTabs = new SegmentedTabControl();
        _modeTabs.SetOptions("Campaign", "Endless");
        _modeTabs.SelectedIndex = initialMode == GameMode.Endless ? 1 : 0;

        _diffTabs = new SegmentedTabControl();
        _diffTabs.SetOptions("Tutorial", "Easy", "Normal", "Hard");
        _diffTabs.SelectedIndex = ResolveDifficultyTabIndex(initialDifficulty);

        _mapTabs = new SegmentedTabControl();
        _mapTabs.SetOptions(initialMode == GameMode.Endless ? ENDLESS_MAP_LABELS : CAMPAIGN_MAP_LABELS);
        string? resolvedMapId = !string.IsNullOrWhiteSpace(initialMapId) ? initialMapId : highlightedEntry?.IslandId;
        _mapTabs.SelectedIndex = ResolveMapTabIndex(initialMode, resolvedMapId);

        _leaderboardCanvas = new LeaderboardCanvasControl
        {
            AnimationProgress = 0f
        };

        _lblKeyboardHint = new Label
        {
            Text = $"[← / →] Difficulty   •   [↑ / ↓ / Tab] Mode   •   [1–5] Map   •   [F5] Refresh   •   [{_fullscreenKey}] Full   •   [Esc] Close",
            AutoSize = false,
            Height = 24,
            Font = CreateOwnedFont(UiTheme.FontFamily, 8.75f),
            ForeColor = UiTheme.TextMuted,
            BackColor = UiTheme.BackgroundPrimary,
            TextAlign = ContentAlignment.MiddleLeft
        };

        _btnRefresh = new Button
        {
            Text = "Refresh",
            Size = new Size(104, 34),
            FlatStyle = FlatStyle.Flat,
            BackColor = UiTheme.AccentBlue,
            ForeColor = Color.White,
            Font = CreateOwnedFont(UiTheme.FontFamily, 9.5f, FontStyle.Bold),
            Cursor = Cursors.Hand
        };
        _btnRefresh.FlatAppearance.BorderColor = UiTheme.BorderSubtle;
        _btnRefresh.FlatAppearance.BorderSize = 1;

        _btnClose = new Button
        {
            Text = "Close",
            Size = new Size(108, 34),
            FlatStyle = FlatStyle.Flat,
            BackColor = UiTheme.ButtonNeutral,
            ForeColor = UiTheme.TextPrimary,
            Font = CreateOwnedFont(UiTheme.FontFamily, 9.5f, FontStyle.Bold),
            Cursor = Cursors.Hand
        };
        _btnClose.FlatAppearance.BorderColor = UiTheme.BorderSubtle;
        _btnClose.FlatAppearance.BorderSize = 1;

        Controls.AddRange(new Control[]
        {
            _lblTitle,
            _lblSyncStatus,
            _lblSubtitle,
            _lblModeCaption,
            _lblDiffCaption,
            _lblMapCaption,
            _modeTabs,
            _diffTabs,
            _mapTabs,
            _leaderboardCanvas,
            _lblKeyboardHint,
            _btnRefresh,
            _btnClose
        });

        _animTimer = new System.Windows.Forms.Timer { Interval = 16 };
        SubscribeEvents();
        ClientSize = new Size(880, 700);
        MinimumSize = new Size(740, 620);
        _layoutReady = true;
        LayoutControls();
        ResumeLayout(false);

        _fullscreenController = new WindowFullscreenController(this, onAfterTransition: LayoutControls);
        InitializePreviewBeforeShow();
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        if (_initialFullscreen)
        {
            _fullscreenController.Apply(true);
            LayoutControls();
        }
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        _leaderboardCanvas.AnimationProgress = 0f;
        _animStopwatch.Restart();
        _animTimer.Start();
        ReloadActiveBucket();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        LayoutControls();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (WindowFullscreenController.IsFullscreenHotkey(this, ref msg, keyData, _fullscreenKey))
        {
            bool isFull = _fullscreenController.Toggle();
            _onFullscreenChanged?.Invoke(isFull);
            return true;
        }

        switch (keyData)
        {
            case Keys.Left:
                _diffTabs.SelectPrevious();
                return true;
            case Keys.Right:
                _diffTabs.SelectNext();
                return true;
            case Keys.Up:
            case Keys.Down:
            case Keys.Tab:
                _modeTabs.SelectNext();
                return true;
            case Keys.D1:
            case Keys.NumPad1:
                _mapTabs.SelectedIndex = 0;
                return true;
            case Keys.D2:
            case Keys.NumPad2:
                _mapTabs.SelectedIndex = 1;
                return true;
            case Keys.D3:
            case Keys.NumPad3:
                _mapTabs.SelectedIndex = 2;
                return true;
            case Keys.D4:
            case Keys.NumPad4:
                _mapTabs.SelectedIndex = 3;
                return true;
            case Keys.D5:
            case Keys.NumPad5:
                _mapTabs.SelectedIndex = 4;
                return true;
            case Keys.F5:
            case Keys.R:
                ReloadActiveBucket();
                return true;
            case Keys.Escape:
                Close();
                return true;
        }

        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        CancelPendingLoad();
        _animTimer.Stop();
        _animStopwatch.Stop();
        UnsubscribeEvents();
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            CancelPendingLoad();
            _animTimer.Dispose();
            for (int i = 0; i < _ownedFonts.Count; i++)
            {
                _ownedFonts[i].Dispose();
            }

            _ownedFonts.Clear();
        }

        base.Dispose(disposing);
    }

    private void SubscribeEvents()
    {
        _modeTabs.SelectedIndexChanged += HandleModeChanged;
        _diffTabs.SelectedIndexChanged += HandleFilterChanged;
        _mapTabs.SelectedIndexChanged += HandleFilterChanged;
        _btnRefresh.Click += HandleRefreshClick;
        _btnClose.Click += HandleCloseClick;
        _animTimer.Tick += HandleAnimTick;
    }

    private void UnsubscribeEvents()
    {
        _modeTabs.SelectedIndexChanged -= HandleModeChanged;
        _diffTabs.SelectedIndexChanged -= HandleFilterChanged;
        _mapTabs.SelectedIndexChanged -= HandleFilterChanged;
        _btnRefresh.Click -= HandleRefreshClick;
        _btnClose.Click -= HandleCloseClick;
        _animTimer.Tick -= HandleAnimTick;
    }

    private void HandleModeChanged(object? sender, EventArgs e)
    {
        GameMode mode = MODES[Math.Clamp(_modeTabs.SelectedIndex, 0, MODES.Length - 1)];
        _suppressFilterReload = true;
        try
        {
            int preservedMapIdx = Math.Clamp(_mapTabs.SelectedIndex, 0, 4);
            _mapTabs.SetOptions(mode == GameMode.Endless ? ENDLESS_MAP_LABELS : CAMPAIGN_MAP_LABELS);
            _mapTabs.SelectedIndex = preservedMapIdx;
        }
        finally
        {
            _suppressFilterReload = false;
        }

        ReloadActiveBucket();
    }

    private void HandleFilterChanged(object? sender, EventArgs e)
    {
        if (!_suppressFilterReload)
        {
            ReloadActiveBucket();
        }
    }

    private void HandleRefreshClick(object? sender, EventArgs e) => ReloadActiveBucket();

    private void HandleCloseClick(object? sender, EventArgs e) => Close();

    private void HandleAnimTick(object? sender, EventArgs e)
    {
        float progress = Math.Clamp(_animStopwatch.ElapsedMilliseconds / OPEN_ANIMATION_MS, 0f, 1f);
        _leaderboardCanvas.AnimationProgress = progress;

        if (progress >= 1f)
        {
            _animTimer.Stop();
            _animStopwatch.Stop();
        }
    }

    private void LayoutControls()
    {
        if (!_layoutReady)
        {
            return;
        }

        int pad = UiTheme.PagePadding;
        int contentW = Math.Max(320, ClientSize.Width - (pad * 2));
        int contentH = Math.Max(320, ClientSize.Height - (pad * 2));

        _lblTitle.SetBounds(pad, pad, Math.Max(220, contentW - 310), 36);
        _lblSyncStatus.SetBounds(pad + contentW - 300, pad + 6, 300, 24);
        _lblSubtitle.SetBounds(pad, _lblTitle.Bottom + 2, contentW, 24);

        int filtersTop = _lblSubtitle.Bottom + UiTheme.SectionGap;
        int modeWidth = Math.Max(180, (int)(contentW * 0.28f));
        int gap = 16;
        int diffWidth = Math.Max(260, contentW - modeWidth - gap);

        _lblModeCaption.SetBounds(pad, filtersTop, modeWidth, 18);
        _lblDiffCaption.SetBounds(pad + modeWidth + gap, filtersTop, diffWidth, 18);

        _modeTabs.SetBounds(pad, _lblModeCaption.Bottom + 4, modeWidth, 36);
        _diffTabs.SetBounds(pad + modeWidth + gap, _lblDiffCaption.Bottom + 4, diffWidth, 36);

        int mapFiltersTop = _modeTabs.Bottom + 10;
        _lblMapCaption.SetBounds(pad, mapFiltersTop, contentW, 18);
        _mapTabs.SetBounds(pad, _lblMapCaption.Bottom + 4, contentW, 36);

        int footerTop = pad + contentH - 36;
        _btnClose.SetBounds(pad + contentW - _btnClose.Width, footerTop, _btnClose.Width, 34);
        _btnRefresh.SetBounds(_btnClose.Left - 10 - _btnRefresh.Width, footerTop, _btnRefresh.Width, 34);
        _lblKeyboardHint.SetBounds(pad, footerTop + 5, Math.Max(120, _btnRefresh.Left - pad - 12), 24);

        int canvasTop = _mapTabs.Bottom + UiTheme.SectionGap;
        int canvasHeight = Math.Max(180, footerTop - canvasTop - UiTheme.SectionGap);
        _leaderboardCanvas.SetBounds(pad, canvasTop, contentW, canvasHeight);
    }

    private void InitializePreviewBeforeShow()
    {
        (GameMode mode, Difficulty diff, string activeMapId, string activeMapLabel, string emptyMsg) = UpdateHeaderLabels();
        if (_repository is IOnlineHighScoreRepository onlineRepo && onlineRepo.IsOnlineConfigured)
        {
            _lblSyncStatus.Text = "● Syncing Global Leaderboard...";
            _lblSyncStatus.ForeColor = UiTheme.AccentGold;
            _leaderboardCanvas.SetEntries(Array.Empty<HighScoreEntry>(), null, "Loading global rankings...");
            return;
        }

        LoadLocalSynchronously(mode, diff, activeMapId, emptyMsg, isLocalOnlyOnlineRepo: _repository is IOnlineHighScoreRepository);
    }

    private void ReloadActiveBucket()
    {
        if (!IsHandleCreated)
        {
            InitializePreviewBeforeShow();
            return;
        }

        ReloadActiveBucketAsync();
    }

    private async void ReloadActiveBucketAsync()
    {
        (GameMode mode, Difficulty diff, string activeMapId, _, string emptyMsg) = UpdateHeaderLabels();

        if (_repository is not IOnlineHighScoreRepository onlineRepo)
        {
            LoadLocalSynchronously(mode, diff, activeMapId, emptyMsg, isLocalOnlyOnlineRepo: false);
            return;
        }

        if (!onlineRepo.IsOnlineConfigured)
        {
            LoadLocalSynchronously(mode, diff, activeMapId, emptyMsg, isLocalOnlyOnlineRepo: true);
            return;
        }

        CancelPendingLoad();
        var cts = new CancellationTokenSource();
        _loadCts = cts;
        CancellationToken token = cts.Token;

        _lblSyncStatus.Text = "● Syncing Global Leaderboard...";
        _lblSyncStatus.ForeColor = UiTheme.AccentGold;
        _btnRefresh.Enabled = false;

        try
        {
            LeaderboardFetchResult result = await onlineRepo.LoadTopScoresAsync(mode, diff, activeMapId, token);
            if (IsDisposed || Disposing || token.IsCancellationRequested)
            {
                return;
            }

            _leaderboardCanvas.SetEntries(result.Entries, _highlightedEntry, emptyMsg);
            ApplySyncStatusVisual(result);
        }
        catch (OperationCanceledException)
        {
            // Tab switched or dialog closed before fetch completed.
        }
        catch (SaveCorruptedException)
        {
            if (!IsDisposed && !Disposing && !token.IsCancellationRequested)
            {
                _leaderboardCanvas.SetEntries(Array.Empty<HighScoreEntry>(), null, "High score data unavailable.");
                _lblSyncStatus.Text = "● Cache Error";
                _lblSyncStatus.ForeColor = UiTheme.ButtonDanger;
            }
        }
        finally
        {
            if (!IsDisposed && !Disposing && ReferenceEquals(_loadCts, cts))
            {
                _btnRefresh.Enabled = true;
            }
        }
    }

    private void LoadLocalSynchronously(
        GameMode mode,
        Difficulty diff,
        string activeMapId,
        string emptyMsg,
        bool isLocalOnlyOnlineRepo)
    {
        _lblSyncStatus.Text = isLocalOnlyOnlineRepo
            ? "● Local Only (Set URL in Settings)"
            : "● Local Leaderboard";
        _lblSyncStatus.ForeColor = UiTheme.TextMuted;

        try
        {
            IReadOnlyList<HighScoreEntry> entries = _repository.LoadTopScores(mode, diff, activeMapId);
            _leaderboardCanvas.SetEntries(entries, _highlightedEntry, emptyMsg);
        }
        catch (SaveCorruptedException)
        {
            _leaderboardCanvas.SetEntries(Array.Empty<HighScoreEntry>(), null, "High score data unavailable.");
        }
    }

    private (GameMode Mode, Difficulty Diff, string MapId, string MapLabel, string EmptyMsg) UpdateHeaderLabels()
    {
        GameMode mode = MODES[Math.Clamp(_modeTabs.SelectedIndex, 0, MODES.Length - 1)];
        Difficulty diff = DIFFICULTIES[Math.Clamp(_diffTabs.SelectedIndex, 0, DIFFICULTIES.Length - 1)];
        int mapIdx = Math.Clamp(_mapTabs.SelectedIndex, 0, 4);
        string activeMapId = mode == GameMode.Endless ? ENDLESS_MAP_IDS[mapIdx] : CAMPAIGN_MAP_IDS[mapIdx];
        string activeMapLabel = mode == GameMode.Endless ? ENDLESS_MAP_LABELS[mapIdx] : CAMPAIGN_MAP_LABELS[mapIdx];

        _lblMapCaption.Text = mode == GameMode.Endless
            ? "ENDLESS BIOME MAP (5 MAPS — 40 TOTAL LEADERBOARDS)"
            : "CAMPAIGN ISLAND (5 MAPS — 40 TOTAL LEADERBOARDS)";

        _lblSubtitle.Text = diff == Difficulty.Tutorial
            ? $"Bucket [{mode} • {diff} • {activeMapLabel}] — Tutorial runs tracked separately."
            : $"Showing Top 10 survivors for [{mode} • {diff} • {activeMapLabel}].";

        string emptyMsg = diff == Difficulty.Tutorial
            ? $"Complete a Tutorial run on {activeMapLabel} ({mode}) to record a score."
            : $"Complete a {mode} ({diff}) run on {activeMapLabel} to claim rank #1!";

        return (mode, diff, activeMapId, activeMapLabel, emptyMsg);
    }

    private void ApplySyncStatusVisual(LeaderboardFetchResult result)
    {
        switch (result.Status)
        {
            case LeaderboardSyncStatus.OnlineSynced:
                string syncedClock = result.LastSyncedUtc.HasValue
                    ? result.LastSyncedUtc.Value.ToLocalTime().ToString("HH:mm:ss")
                    : "now";
                _lblSyncStatus.Text = result.PendingUploadCount > 0
                    ? $"● Global Live ({syncedClock}) • {result.PendingUploadCount} queued"
                    : $"● Global Live ({syncedClock})";
                _lblSyncStatus.ForeColor = Color.FromArgb(118, 230, 146);
                break;

            case LeaderboardSyncStatus.OfflineFallback:
                _lblSyncStatus.Text = result.PendingUploadCount > 0
                    ? $"● Offline Cache ({result.PendingUploadCount} pending sync)"
                    : "● Offline Cache (Reconnecting...)";
                _lblSyncStatus.ForeColor = UiTheme.AccentGold;
                break;

            default:
                _lblSyncStatus.Text = "● Local Only (Set URL in Settings)";
                _lblSyncStatus.ForeColor = UiTheme.TextMuted;
                break;
        }
    }

    private void CancelPendingLoad()
    {
        if (_loadCts is null)
        {
            return;
        }

        try
        {
            _loadCts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Already disposed during teardown.
        }

        _loadCts.Dispose();
        _loadCts = null;
    }

    private Font CreateOwnedFont(string family, float size, FontStyle style = FontStyle.Regular)
    {
        var font = new Font(family, size, style);
        _ownedFonts.Add(font);
        return font;
    }

    private static int ResolveDifficultyTabIndex(Difficulty difficulty)
    {
        return difficulty switch
        {
            Difficulty.Tutorial => 0,
            Difficulty.Easy => 1,
            Difficulty.Hard => 3,
            _ => 2
        };
    }

    private static int ResolveMapTabIndex(GameMode mode, string? mapId)
    {
        if (string.IsNullOrWhiteSpace(mapId))
        {
            return 0;
        }

        string normalized = JsonHighScoreRepository.NormalizeMapKey(mode.ToString(), mapId);
        string[] list = mode == GameMode.Endless ? ENDLESS_MAP_IDS : CAMPAIGN_MAP_IDS;
        for (int i = 0; i < list.Length; i++)
        {
            if (string.Equals(list[i], normalized, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return 0;
    }
}
