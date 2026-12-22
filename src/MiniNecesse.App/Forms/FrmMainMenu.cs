using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using MiniNecesse.App.Audio;
using MiniNecesse.App.Settings;
using MiniNecesse.App.UI;
using MiniNecesse.Core.Enums;
using MiniNecesse.Core.Interfaces;
using MiniNecesse.Core.World;
using MiniNecesse.Data;

namespace MiniNecesse.App.Forms;

/// <summary>
/// Main Menu presentation screen providing independent World Mode (Campaign / Endless),
/// 4-level Difficulty (Tutorial / Easy / Normal / Hard), 5-map selection in both modes,
/// Continue (Slot 1), 40-bucket High Scores, Settings, and Exit via Constructor DI.
/// </summary>
public sealed class FrmMainMenu : Form
{
    private readonly ILevelLoader _levelLoader;
    private readonly ISaveStorage _saveStorage;
    private readonly IHighScoreRepository _highScoreRepository;
    private readonly AudioManager _audioManager;
    private readonly AppSettings _settings;
    private readonly Func<GameMode, Difficulty, string, int, bool, Form>? _gameplayLauncher;
    private readonly WindowFullscreenController _fullscreenController;

    private readonly Panel _menuContainer;
    private readonly ComboBox _cmbGameMode;
    private readonly ComboBox _cmbDifficulty;
    private readonly Label _lblWorldOption;
    private readonly ComboBox _cmbIslandSelector;
    private readonly ComboBox _cmbEndlessBiome;
    private readonly Label _lblEndlessSeed;
    private readonly TextBox _txtEndlessSeed;
    private readonly Button _btnRandomSeed;
    private readonly Label _lblModeHint;
    private readonly Button _btnNewGame;
    private readonly Button _btnContinue;
    private readonly Button _btnHighScores;
    private readonly Button _btnSettings;
    private readonly Button _btnExit;
    private readonly Label _lblStatus;
    private readonly List<Font> _ownedFonts = new();

    /// <summary>Initializes a new instance of the <see cref="FrmMainMenu"/> class via Constructor DI.</summary>
    public FrmMainMenu(
        ILevelLoader levelLoader,
        ISaveStorage saveStorage,
        IHighScoreRepository highScoreRepository,
        AudioManager audioManager,
        AppSettings settings,
        Func<GameMode, Difficulty, string, int, bool, Form>? gameplayLauncher = null)
    {
        ArgumentNullException.ThrowIfNull(levelLoader);
        ArgumentNullException.ThrowIfNull(saveStorage);
        ArgumentNullException.ThrowIfNull(highScoreRepository);
        ArgumentNullException.ThrowIfNull(audioManager);
        ArgumentNullException.ThrowIfNull(settings);

        _levelLoader = levelLoader;
        _saveStorage = saveStorage;
        _highScoreRepository = highScoreRepository;
        _audioManager = audioManager;
        _settings = settings;
        _gameplayLauncher = gameplayLauncher;

        SuspendLayout();
        Text = "MiniNecesse — 2D Top-Down Survival Crafting";
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(560, 650);
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        KeyPreview = true;
        BackColor = UiTheme.BackgroundPrimary;
        ForeColor = UiTheme.TextPrimary;
        Font = CreateOwnedFont(UiTheme.FontFamily, 10f);

        _menuContainer = new Panel
        {
            Size = new Size(560, 650),
            Location = Point.Empty,
            BackColor = UiTheme.BackgroundPrimary
        };
        Controls.Add(_menuContainer);

        _menuContainer.Controls.Add(new Label
        {
            Text = "MININECESSE",
            Location = new Point(16, 18),
            Size = new Size(528, 48),
            TextAlign = ContentAlignment.MiddleCenter,
            Font = CreateOwnedFont(UiTheme.FontFamily, 24f, FontStyle.Bold),
            ForeColor = UiTheme.AccentGold
        });

        _menuContainer.Controls.Add(new Label
        {
            Text = "2D Survival  •  Campaign & Endless (5 Maps)  •  Bosses",
            UseMnemonic = false,
            Location = new Point(16, 68),
            Size = new Size(528, 24),
            TextAlign = ContentAlignment.MiddleCenter,
            Font = CreateOwnedFont(UiTheme.FontFamily, 9.0f, FontStyle.Italic),
            ForeColor = UiTheme.TextMuted
        });

        _menuContainer.Controls.Add(new Label
        {
            Text = "World Mode:",
            Location = new Point(96, 108),
            Size = new Size(176, 22),
            Font = CreateOwnedFont(UiTheme.FontFamily, 9.5f, FontStyle.Bold),
            ForeColor = UiTheme.TextSecondary
        });

        _menuContainer.Controls.Add(new Label
        {
            Text = "Difficulty:",
            Location = new Point(288, 108),
            Size = new Size(176, 22),
            Font = CreateOwnedFont(UiTheme.FontFamily, 9.5f, FontStyle.Bold),
            ForeColor = UiTheme.TextSecondary
        });

        _cmbGameMode = new ComboBox
        {
            Location = new Point(96, 132),
            Size = new Size(176, 30),
            DropDownStyle = ComboBoxStyle.DropDownList,
            BackColor = UiTheme.SurfaceInput,
            ForeColor = UiTheme.TextPrimary
        };
        _cmbGameMode.Items.AddRange(new object[] { GameMode.Campaign, GameMode.Endless });
        _cmbGameMode.SelectedItem = _settings.GameMode;
        _menuContainer.Controls.Add(_cmbGameMode);

        _cmbDifficulty = new ComboBox
        {
            Location = new Point(288, 132),
            Size = new Size(176, 30),
            DropDownStyle = ComboBoxStyle.DropDownList,
            BackColor = UiTheme.SurfaceInput,
            ForeColor = UiTheme.TextPrimary
        };
        _cmbDifficulty.Items.AddRange(new object[] { Difficulty.Tutorial, Difficulty.Easy, Difficulty.Normal, Difficulty.Hard });
        _cmbDifficulty.SelectedItem = _cmbDifficulty.Items.Contains(_settings.Difficulty)
            ? _settings.Difficulty
            : Difficulty.Normal;
        _menuContainer.Controls.Add(_cmbDifficulty);

        _lblWorldOption = new Label
        {
            Text = "Starting Island (Campaign):",
            Location = new Point(96, 174),
            Size = new Size(368, 22),
            Font = CreateOwnedFont(UiTheme.FontFamily, 9.5f, FontStyle.Bold),
            ForeColor = UiTheme.TextSecondary
        };
        _menuContainer.Controls.Add(_lblWorldOption);

        _cmbIslandSelector = new ComboBox
        {
            Location = new Point(96, 198),
            Size = new Size(368, 30),
            DropDownStyle = ComboBoxStyle.DropDownList,
            BackColor = UiTheme.SurfaceInput,
            ForeColor = UiTheme.TextPrimary
        };
        _menuContainer.Controls.Add(_cmbIslandSelector);

        _cmbEndlessBiome = new ComboBox
        {
            Location = new Point(96, 198),
            Size = new Size(368, 30),
            DropDownStyle = ComboBoxStyle.DropDownList,
            BackColor = UiTheme.SurfaceInput,
            ForeColor = UiTheme.TextPrimary,
            Visible = false
        };
        _menuContainer.Controls.Add(_cmbEndlessBiome);

        _lblModeHint = new Label
        {
            Text = "5 Campaign Islands (3–5 days each) with unique Waves & Auto-Boss.",
            UseMnemonic = false,
            Location = new Point(96, 234),
            Size = new Size(368, 62),
            Font = CreateOwnedFont(UiTheme.FontFamily, 8.4f, FontStyle.Italic),
            ForeColor = UiTheme.TextMuted
        };
        _menuContainer.Controls.Add(_lblModeHint);

        _lblEndlessSeed = new Label
        {
            Text = "World Seed:",
            Location = new Point(96, 236),
            Size = new Size(368, 22),
            Font = CreateOwnedFont(UiTheme.FontFamily, 9.0f, FontStyle.Bold),
            ForeColor = UiTheme.TextSecondary,
            Visible = false
        };
        _menuContainer.Controls.Add(_lblEndlessSeed);

        _txtEndlessSeed = new TextBox
        {
            Location = new Point(96, 258),
            Size = new Size(272, 30),
            BackColor = UiTheme.SurfaceInput,
            ForeColor = UiTheme.TextPrimary,
            Text = _settings.EndlessSeed.ToString(),
            Visible = false
        };
        _menuContainer.Controls.Add(_txtEndlessSeed);

        _btnRandomSeed = new Button
        {
            Text = "Random",
            Location = new Point(374, 257),
            Size = new Size(90, 30),
            FlatStyle = FlatStyle.Flat,
            BackColor = UiTheme.ButtonNeutral,
            ForeColor = UiTheme.TextPrimary,
            Font = CreateOwnedFont(UiTheme.FontFamily, 9f, FontStyle.Bold),
            Cursor = Cursors.Hand,
            Visible = false
        };
        _menuContainer.Controls.Add(_btnRandomSeed);

        _btnNewGame = CreateMenuButton("Play New Game", 306, UiTheme.AccentGreen);
        _btnContinue = CreateMenuButton("Continue (Load Save Slot 1)", 360, UiTheme.AccentBlue);
        _btnHighScores = CreateMenuButton("High Scores (Top 10)", 414, UiTheme.AccentGoldDark);
        _btnSettings = CreateMenuButton("Settings (Audio, Difficulty & Chunks)", 468, UiTheme.ButtonNeutral);
        _btnExit = CreateMenuButton("Exit", 522, UiTheme.ButtonDanger);

        _lblStatus = new Label
        {
            UseMnemonic = false,
            Location = new Point(12, 574),
            Size = new Size(536, 64),
            TextAlign = ContentAlignment.MiddleCenter,
            Font = CreateOwnedFont(UiTheme.FontFamily, 8.2f),
            ForeColor = UiTheme.TextMuted
        };

        _menuContainer.Controls.AddRange(new Control[]
        {
            _btnNewGame, _btnContinue, _btnHighScores, _btnSettings, _btnExit, _lblStatus
        });

        ResumeLayout(false);
        _fullscreenController = new WindowFullscreenController(this, onAfterTransition: CenterMenuContainer);

        LoadAvailableIslands();
        LoadAvailableEndlessBiomes();
        ApplyModeVisibility();
        RefreshContinueButtonState();
        CenterMenuContainer();
        SubscribeEvents();
    }

    /// <inheritdoc />
    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        if (_settings.IsFullscreen)
        {
            _fullscreenController.Apply(true);
        }

        CenterMenuContainer();
    }

    /// <inheritdoc />
    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        CenterMenuContainer();
    }

    /// <inheritdoc />
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (WindowFullscreenController.IsFullscreenHotkey(this, ref msg, keyData, _settings.KeyBindings.ToggleFullscreen))
        {
            _fullscreenController.Toggle();
            _settings.IsFullscreen = _fullscreenController.IsFullscreen;
            _settings.Save();
            RefreshContinueButtonState();
            return true;
        }

        return base.ProcessCmdKey(ref msg, keyData);
    }

    /// <inheritdoc />
    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        UnsubscribeEvents();
        base.OnFormClosing(e);
    }

    private void SubscribeEvents()
    {
        _cmbGameMode.SelectedIndexChanged += HandleModeOrDifficultyChanged;
        _cmbDifficulty.SelectedIndexChanged += HandleModeOrDifficultyChanged;
        _cmbIslandSelector.SelectedIndexChanged += HandleMapChanged;
        _cmbEndlessBiome.SelectedIndexChanged += HandleMapChanged;
        _btnRandomSeed.Click += HandleRandomSeedClick;
        _btnNewGame.Click += HandleNewGameClick;
        _btnContinue.Click += HandleContinueClick;
        _btnHighScores.Click += HandleHighScoresClick;
        _btnSettings.Click += HandleSettingsClick;
        _btnExit.Click += HandleExitClick;
    }

    private void UnsubscribeEvents()
    {
        _cmbGameMode.SelectedIndexChanged -= HandleModeOrDifficultyChanged;
        _cmbDifficulty.SelectedIndexChanged -= HandleModeOrDifficultyChanged;
        _cmbIslandSelector.SelectedIndexChanged -= HandleMapChanged;
        _cmbEndlessBiome.SelectedIndexChanged -= HandleMapChanged;
        _btnRandomSeed.Click -= HandleRandomSeedClick;
        _btnNewGame.Click -= HandleNewGameClick;
        _btnContinue.Click -= HandleContinueClick;
        _btnHighScores.Click -= HandleHighScoresClick;
        _btnSettings.Click -= HandleSettingsClick;
        _btnExit.Click -= HandleExitClick;
    }

    private void LoadAvailableIslands()
    {
        IReadOnlyList<string> islandIds = _levelLoader.GetAvailableIslandIds();
        _cmbIslandSelector.Items.Clear();
        for (int i = 0; i < islandIds.Count; i++)
        {
            string id = islandIds[i];
            string label = id.ToUpperInvariant() switch
            {
                "ISLAND_01" => "ISLAND_01 — Greenwood Isle (Forest)",
                "ISLAND_02" => "ISLAND_02 — Copper Hills (Rocky)",
                "ISLAND_03" => "ISLAND_03 — Murkwood Mire (Swamp)",
                "ISLAND_04" => "ISLAND_04 — Frostpeak (Snowlands)",
                "ISLAND_05" => "ISLAND_05 — Shadow Citadel (Dark)",
                _ => id
            };
            _cmbIslandSelector.Items.Add(new MapOption(id, label));
        }

        if (_cmbIslandSelector.Items.Count > 0)
        {
            _cmbIslandSelector.SelectedIndex = 0;
        }
    }

    private void LoadAvailableEndlessBiomes()
    {
        EndlessBiomeCatalog catalog = _levelLoader is JsonLevelLoader jsonLoader
            ? jsonLoader.LoadEndlessBiomeCatalog()
            : EndlessBiomeCatalog.CreateDefault();

        _cmbEndlessBiome.Items.Clear();
        int selectedIdx = 0;
        for (int i = 0; i < catalog.Biomes.Count; i++)
        {
            EndlessBiomeProfile b = catalog.Biomes[i];
            _cmbEndlessBiome.Items.Add(new MapOption(b.BiomeId, $"{b.BiomeId} — {b.DisplayName} (Boss: {b.BossType})"));
            if (string.Equals(b.BiomeId, _settings.EndlessBiomeId, StringComparison.OrdinalIgnoreCase))
            {
                selectedIdx = i;
            }
        }

        if (_cmbEndlessBiome.Items.Count > 0)
        {
            _cmbEndlessBiome.SelectedIndex = selectedIdx;
        }
    }

    private GameMode SelectedMode =>
        _cmbGameMode.SelectedItem is GameMode mode ? mode : GameMode.Campaign;

    private Difficulty SelectedDifficulty =>
        _cmbDifficulty.SelectedItem is Difficulty diff ? diff : Difficulty.Normal;

    private string SelectedCampaignIslandId =>
        _cmbIslandSelector.SelectedItem is MapOption opt ? opt.Id : "ISLAND_01";

    private string SelectedEndlessBiomeId =>
        _cmbEndlessBiome.SelectedItem is MapOption opt ? opt.Id : "Forest";

    private string SelectedMapId =>
        SelectedMode == GameMode.Endless
            ? $"ENDLESS_{SelectedEndlessBiomeId.ToUpperInvariant()}"
            : SelectedCampaignIslandId;

    private int ParseSelectedSeed()
    {
        string raw = _txtEndlessSeed.Text.Trim();
        if (int.TryParse(raw, out int numeric))
        {
            return numeric;
        }

        if (string.IsNullOrEmpty(raw))
        {
            return _settings.EndlessSeed;
        }

        // Deterministic stable string seed FNV-1a 32-bit hash for text seeds
        unchecked
        {
            uint hash = 2166136261u;
            for (int i = 0; i < raw.Length; i++)
            {
                hash ^= raw[i];
                hash *= 16777619u;
            }

            return (int)hash;
        }
    }

    private void ApplyModeVisibility()
    {
        bool endless = SelectedMode == GameMode.Endless;
        _lblWorldOption.Text = endless ? "Starting Endless Map / Biome (5 Maps):" : "Starting Island (Campaign — 5 Maps):";
        _cmbIslandSelector.Visible = !endless;
        _cmbEndlessBiome.Visible = endless;
        _lblModeHint.Visible = !endless;
        _lblEndlessSeed.Visible = endless;
        _txtEndlessSeed.Visible = endless;
        _btnRandomSeed.Visible = endless;
    }

    private void HandleModeOrDifficultyChanged(object? sender, EventArgs e)
    {
        _settings.GameMode = SelectedMode;
        _settings.Difficulty = SelectedDifficulty;
        ApplyModeVisibility();
        RefreshContinueButtonState();
    }

    private void HandleMapChanged(object? sender, EventArgs e)
    {
        if (SelectedMode == GameMode.Endless)
        {
            _settings.EndlessBiomeId = SelectedEndlessBiomeId;
        }

        RefreshContinueButtonState();
    }

    private void HandleRandomSeedClick(object? sender, EventArgs e)
    {
        int seed = Random.Shared.Next(100000, 999999);
        _settings.EndlessSeed = seed;
        _txtEndlessSeed.Text = seed.ToString();
    }

    private void RefreshContinueButtonState()
    {
        bool hasSave = _saveStorage.Exists(1);
        _btnContinue.Enabled = hasSave;
        string mapLabel = SelectedMode == GameMode.Endless ? SelectedEndlessBiomeId : SelectedCampaignIslandId;
        string lbMode = _highScoreRepository is IOnlineHighScoreRepository online && online.IsOnlineConfigured
            ? "Global Online"
            : "Local Only";
        _lblStatus.Text = $"Mode: {SelectedMode} ({mapLabel}) | Difficulty: {SelectedDifficulty} | View: {_settings.ViewDistanceChunks} ch\nLeaderboard: {lbMode} | Save Slot 1: {(hasSave ? "Available" : "Empty")} | [{_settings.KeyBindings.ToggleFullscreen}] Full";
    }

    private void HandleNewGameClick(object? sender, EventArgs e)
    {
        GameMode mode = SelectedMode;
        Difficulty difficulty = SelectedDifficulty;
        int seed = ParseSelectedSeed();
        _settings.GameMode = mode;
        _settings.Difficulty = difficulty;
        _settings.EndlessSeed = seed;
        _settings.EndlessBiomeId = SelectedEndlessBiomeId;
        _settings.Save();

        LaunchGameplay(mode, difficulty, SelectedMapId, seed, loadSavedSlot: false);
    }

    private void HandleContinueClick(object? sender, EventArgs e)
    {
        LaunchGameplay(SelectedMode, SelectedDifficulty, SelectedMapId, _settings.EndlessSeed, loadSavedSlot: true);
    }

    private void LaunchGameplay(GameMode mode, Difficulty difficulty, string islandId, int worldSeed, bool loadSavedSlot)
    {
        if (_gameplayLauncher is null)
        {
            MessageBox.Show(this, "Gameplay view is not configured yet.", "Info", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        Hide();
        try
        {
            using Form gameForm = _gameplayLauncher(mode, difficulty, islandId, worldSeed, loadSavedSlot);
            gameForm.ShowDialog(this);
        }
        finally
        {
            if (_cmbDifficulty.Items.Contains(_settings.Difficulty))
            {
                _cmbDifficulty.SelectedItem = _settings.Difficulty;
            }

            RefreshContinueButtonState();
            Show();
            _fullscreenController.Apply(_settings.IsFullscreen);
            CenterMenuContainer();
        }
    }

    private void HandleHighScoresClick(object? sender, EventArgs e)
    {
        using var dialog = new FrmHighScoresDialog(
            _highScoreRepository,
            SelectedMode,
            SelectedDifficulty,
            initialMapId: SelectedMapId,
            initialFullscreen: _fullscreenController.IsFullscreen,
            onFullscreenChanged: ApplyFullscreenFromChild,
            fullscreenKey: _settings.KeyBindings.ToggleFullscreen);
        dialog.ShowDialog(this);
    }

    private void HandleSettingsClick(object? sender, EventArgs e)
    {
        using var dialog = new FrmSettingsDialog(_settings, _audioManager, _highScoreRepository as IOnlineHighScoreRepository);
        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            if (_cmbDifficulty.Items.Contains(_settings.Difficulty))
            {
                _cmbDifficulty.SelectedItem = _settings.Difficulty;
            }

            _fullscreenController.Apply(_settings.IsFullscreen);
            CenterMenuContainer();
            RefreshContinueButtonState();
        }
    }

    private void ApplyFullscreenFromChild(bool isFullscreen)
    {
        _settings.IsFullscreen = isFullscreen;
        _settings.Save();
        _fullscreenController.Apply(isFullscreen);
        CenterMenuContainer();
        RefreshContinueButtonState();
    }

    private void CenterMenuContainer()
    {
        if (_menuContainer is null)
        {
            return;
        }

        _menuContainer.Location = new Point(
            Math.Max(0, (ClientSize.Width - _menuContainer.Width) / 2),
            Math.Max(0, (ClientSize.Height - _menuContainer.Height) / 2));
    }

    private void HandleExitClick(object? sender, EventArgs e) => Close();

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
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

    private Button CreateMenuButton(string text, int topY, Color backColor)
    {
        return new Button
        {
            Text = text,
            UseMnemonic = false,
            Location = new Point(96, topY),
            Size = new Size(368, 42),
            FlatStyle = FlatStyle.Flat,
            BackColor = backColor,
            ForeColor = Color.White,
            Font = CreateOwnedFont("Segoe UI", 9.2f, FontStyle.Bold),
            Cursor = Cursors.Hand
        };
    }

    private sealed record MapOption(string Id, string DisplayLabel)
    {
        public override string ToString() => DisplayLabel;
    }
}
