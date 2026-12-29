using System.Reactive;
using EveConsole.Localization;
using EveConsole.Services;
using ReactiveUI.Reactive;

namespace EveConsole.ViewModels;

/// <summary>
/// Miscellaneous UI preferences that do not belong to any of the data-source tabs: appearance,
/// language, and the destination for clicking the EVE clock.
/// </summary>
public class OtherSettingsViewModel : ReactiveObject
{
    /// <summary>Sentinel entry in the dropdown; anything not matching a preset selects it
    /// and reveals the free-text box. Only ever compared within one run, so it can be in the
    /// interface language: the choice is stored as the address it comes to, never as this.</summary>
    public static string CustomOption => SettingsText.CustomUrlOption;

    private readonly UiLinkSettings _settings;
    private bool _loading = true;

    // ── Language ──────────────────────────────────────────────────────────────

    /// <summary>"System default", then every language the app has text for, by its own name.</summary>
    public IReadOnlyList<LanguageChoice> LanguageChoices { get; } = Languages.Choices();

    private LanguageChoice? _selectedLanguage;

    /// <summary>
    /// The language chosen for this machine. Stored the moment it is picked, and shown from the
    /// next start — see Languages for why not at once — so a change offers a restart.
    /// </summary>
    public LanguageChoice? SelectedLanguage
    {
        get => _selectedLanguage;
        set
        {
            this.RaiseAndSetIfChanged(ref _selectedLanguage, value);
            if (_loading || value is null) return;
            try   { Languages.Choose(value.Code); RestartError = null; }
            catch (Exception ex) { RestartError = ex.Message; }
            this.RaisePropertyChanged(nameof(LanguageNeedsRestart));
        }
    }

    /// <summary>A language is chosen that this run is not showing.</summary>
    public bool LanguageNeedsRestart => Languages.RestartNeeded;

    /// <summary>The language on screen is still being translated, so parts of it are English.</summary>
    public bool LanguageIsPreview => Languages.Active.Preview;

    private string? _restartError;
    /// <summary>Why the restart or the choice did not go through, in words; null when nothing failed.</summary>
    public string? RestartError
    {
        get => _restartError;
        private set => this.RaiseAndSetIfChanged(ref _restartError, value);
    }

    /// <summary>Restarts into the chosen language. Returns only when the restart failed.</summary>
    public ReactiveCommand<Unit, Unit> RestartCommand { get; }

    // ── Graphics ──────────────────────────────────────────────────────────────

    /// <summary>The Graphics list is Windows' alone: elsewhere there is nothing to choose.</summary>
    public bool ShowGraphicsMode { get; } = OperatingSystem.IsWindows();

    /// <summary>Automatic, then the modes to try when a PC crashes or draws badly in it.</summary>
    public IReadOnlyList<GraphicsModeChoice> GraphicsModes { get; } = GraphicsMode.Choices();

    private GraphicsModeChoice? _selectedGraphicsMode;

    /// <summary>
    /// How this machine's frames reach Windows. Stored the moment it is picked and used from the
    /// next start — Avalonia reads it once, while setting up — so a change offers a restart.
    /// </summary>
    public GraphicsModeChoice? SelectedGraphicsMode
    {
        get => _selectedGraphicsMode;
        set
        {
            this.RaiseAndSetIfChanged(ref _selectedGraphicsMode, value);
            if (_loading || value is null) return;
            try   { GraphicsMode.Choose(value.Key); RestartError = null; }
            catch (Exception ex) { RestartError = ex.Message; }
            this.RaisePropertyChanged(nameof(GraphicsModeNeedsRestart));
        }
    }

    /// <summary>A mode is chosen that this run did not start with.</summary>
    public bool GraphicsModeNeedsRestart => GraphicsMode.RestartNeeded;

    /// <summary>"In use now: …", the mode this run really got; empty off Windows or when it
    /// cannot be told.</summary>
    public string GraphicsModeInUse { get; } =
        OperatingSystem.IsWindows() && GraphicsMode.InUse() is { Length: > 0 } inUse
            ? string.Format(SettingsText.GraphicsModeInUse, inUse) : "";

    // ── UI scale ──────────────────────────────────────────────────────────────

    /// <summary>The scales on offer, 50% to 200%.</summary>
    public IReadOnlyList<UiScaleChoice> UiScales { get; } = UiScaleChoice.All;

    private UiScaleChoice? _selectedUiScale = UiScaleChoice.Current();

    /// <summary>
    /// The scale in force. Picking one applies it to every open window at once and remembers it
    /// for this machine; like the theme, its effect is its own preview.
    /// </summary>
    public UiScaleChoice? SelectedUiScale
    {
        get => _selectedUiScale;
        set
        {
            this.RaiseAndSetIfChanged(ref _selectedUiScale, value);
            if (value is not null) UiScaleService.Apply(value.Scale);
        }
    }

    /// <summary>Follows the scale when the status bar changes it: the guard in Apply makes
    /// arriving at the scale already on a no-op, so the setter re-applying is harmless.</summary>
    private void OnUiScaleChanged() => SelectedUiScale = UiScaleChoice.Current();

    // ── The search box's keys ─────────────────────────────────────────────────

    public string ShortcutText        => SearchShortcut.Text;
    public bool   ShortcutIsOn        => SearchShortcut.Current is not null;
    public bool   ShortcutIsDefault   => SearchShortcut.Default.Equals(SearchShortcut.Current);
    public string ShortcutDefaultText { get; } = string.Format(SettingsText.ShortcutDefault, SearchShortcut.TextOf(SearchShortcut.Default));

    private string? _shortcutError;
    /// <summary>Why the keys pressed can't be it.</summary>
    public string? ShortcutError { get => _shortcutError; private set => this.RaiseAndSetIfChanged(ref _shortcutError, value); }

    private Avalonia.Input.KeyGesture? _shortcutPressed;
    /// <summary>The keys pressed in the box: they are it from then on, unless they can't be.</summary>
    public Avalonia.Input.KeyGesture? ShortcutPressed
    {
        get => _shortcutPressed;
        set
        {
            _shortcutPressed = value;
            if (value is null) return;
            ShortcutError = SearchShortcut.Refuse(value);
            if (ShortcutError is null) SetShortcut(value);
        }
    }

    public ReactiveCommand<Unit, Unit> ShortcutDefaultCommand { get; }
    public ReactiveCommand<Unit, Unit> ShortcutOffCommand     { get; }

    private void SetShortcut(Avalonia.Input.KeyGesture? keys)
    {
        ShortcutError = null;
        SearchShortcut.Set(keys);
        this.RaisePropertyChanged(nameof(ShortcutText));
        this.RaisePropertyChanged(nameof(ShortcutIsOn));
        this.RaisePropertyChanged(nameof(ShortcutIsDefault));
    }

    // ── Appearance ────────────────────────────────────────────────────────────

    /// <summary>The built-in themes and the user's own. ⚠️ Kept in line with <see cref="ListSync"/>,
    /// never refilled: a theme added in the editor must not blank the combo's selection.</summary>
    public System.Collections.ObjectModel.ObservableCollection<ThemeChoice> Themes { get; } = new(ThemeService.All);

    /// <summary>Opens the theme editor, where the user's own themes are made.</summary>
    public ReactiveCommand<Unit, Unit> EditThemesCommand { get; } =
        ReactiveCommand.Create(() => Views.ThemeEditorWindow.Open());

    private void OnThemeListChanged() => ListSync.Sync(Themes, ThemeService.All, t => t.Key);

    private ThemeChoice? _selectedTheme =
        ThemeService.All.FirstOrDefault(t => t.Key == ThemeService.Current);

    /// <summary>
    /// The theme, applied the moment it is chosen.
    ///
    /// <para>⚠️ No Apply button and no restart. A theme is the one setting whose effect IS its own
    /// preview, so making somebody confirm a colour scheme they cannot see yet gets the choice
    /// wrong in both directions. Everything bound through the palette repaints live.</para>
    /// </summary>
    public ThemeChoice? SelectedTheme
    {
        get => _selectedTheme;
        set
        {
            this.RaiseAndSetIfChanged(ref _selectedTheme, value);
            if (value is not null && value.Key != ThemeService.Current) ThemeService.Apply(value.Key);
        }
    }

    /// <summary>
    /// Follows the theme when it is changed somewhere else — the label on the title bar picks the
    /// same themes, and a combo still naming the old one is just wrong.
    ///
    /// <para>⚠️ Assigning the property is what updates it, and the setter re-applies. The guard
    /// above is on the KEY rather than a flag, so arriving at the theme already on is a no-op
    /// however it got here.</para>
    /// </summary>
    private void OnThemeChanged() =>
        SelectedTheme = ThemeService.All.FirstOrDefault(t => t.Key == ThemeService.Current);

    public string[] EveTimeSiteOptions { get; } =
    [
        UiLinkSettings.EveOnlineTimeUrl,
        UiLinkSettings.NakamuraLabsUrl,
        CustomOption,
    ];

    public OtherSettingsViewModel(UiLinkSettings settings)
    {
        _settings = settings;

        _selectedLanguage = LanguageChoices.FirstOrDefault(c => c.Code == Languages.Chosen)
                         ?? LanguageChoices[0];
        _selectedGraphicsMode = GraphicsModes.FirstOrDefault(c => c.Key == GraphicsMode.Chosen)
                             ?? GraphicsModes[0];
        RestartCommand = ReactiveCommand.Create(() =>
        {
            if (AppLauncher.Restart() is { } error)
                RestartError = string.Format(SettingsText.RestartFailed, error);
        });

        ThemeService.Changed   += OnThemeChanged;
        ShortcutDefaultCommand = ReactiveCommand.Create(() => SetShortcut(SearchShortcut.Default));
        ShortcutOffCommand     = ReactiveCommand.Create(() => SetShortcut(null));
        UiScaleService.Changed += OnUiScaleChanged;
        ThemeService.ListChanged += OnThemeListChanged;

        var stored = settings.EveTimeUrl;
        var isPreset = stored == UiLinkSettings.EveOnlineTimeUrl
                    || stored == UiLinkSettings.NakamuraLabsUrl;

        _selectedEveTimeSite = isPreset ? stored : CustomOption;
        _customEveTimeUrl    = isPreset ? "" : stored;

        _loading = false;
    }

    private string _selectedEveTimeSite;
    public string SelectedEveTimeSite
    {
        get => _selectedEveTimeSite;
        set
        {
            this.RaiseAndSetIfChanged(ref _selectedEveTimeSite, value);
            this.RaisePropertyChanged(nameof(IsCustomSelected));
            Apply();
        }
    }

    public bool IsCustomSelected => SelectedEveTimeSite == CustomOption;

    private string _customEveTimeUrl;
    public string CustomEveTimeUrl
    {
        get => _customEveTimeUrl;
        set { this.RaiseAndSetIfChanged(ref _customEveTimeUrl, value); Apply(); }
    }

    /// <summary>What clicking the clock will actually open, so the tab can show it back
    /// rather than leaving the user to infer it from two controls.</summary>
    public string EffectiveUrl => IsCustomSelected
        ? (string.IsNullOrWhiteSpace(CustomEveTimeUrl) ? UiLinkSettings.EveOnlineTimeUrl : CustomEveTimeUrl.Trim())
        : SelectedEveTimeSite;

    /// <summary>The same, as the sentence under the controls.</summary>
    public string EffectiveUrlText => string.Format(SettingsText.EveTimeLinkEffective, EffectiveUrl);

    private void Apply()
    {
        if (_loading) return;
        _settings.EveTimeUrl = EffectiveUrl;
        this.RaisePropertyChanged(nameof(EffectiveUrl));
        this.RaisePropertyChanged(nameof(EffectiveUrlText));
    }
}
