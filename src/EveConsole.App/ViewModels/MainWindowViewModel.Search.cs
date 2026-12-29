using EveConsole.Localization;
using EveConsole.Services;
using ReactiveUI.Reactive;

namespace EveConsole.ViewModels;

/// <summary>The search box: what of the app itself it finds, and how each thing found is opened.</summary>
public partial class MainWindowViewModel
{
    /// <summary>The Settings window's tabs, by their headers, which is what opens one. ⚠️ A tab added there is added here: the UI check compares them.</summary>
    public static IReadOnlyList<string> SettingsPages { get; } =
    [
        SettingsText.TabEsiTokens, SettingsText.TabCharacters, SettingsText.TabCorporations, SettingsText.TabSde, SettingsText.TabMarket,
        SettingsText.TabPriceHistory, SettingsText.TabIndustry, SettingsText.TabTimers, SettingsText.TabPolling, SettingsText.TabGameLogs,
        SettingsText.TabChatLogs, SettingsText.TabMapData, SettingsText.TabKillMails, IntelText.SettingsTab, SettingsText.TabCorpTop10,
        SettingsText.TabAiAgent, SettingsText.TabSlack, SettingsText.TabDiscord, SettingsText.TabNtfy, ShellText.NavJabber, ShellText.NavMumble,
        ShellText.NavIrc, SettingsText.TabOnlineServices, SettingsText.TabConnector, SettingsText.TabMcp, SettingsText.TabCompanion, SettingsText.TabAlerts,
        SettingsText.TabDatabase, SettingsText.TabDataRetention, SettingsText.TabUpdates, SettingsText.TabOther,
    ];

    /// <summary>Puts items in the Production Calculator's queue and says what came of it.</summary>
    public Action<IReadOnlyList<int>>? AddToProductionQueue { get; set; }

    public GlobalSearchViewModel SearchVm => Screen(() => Make<GlobalSearchViewModel>(PagesFound(), (Action<Found>)OpenFound));

    public string SearchTip => SearchShortcut.Text is { Length: > 0 } keys ? string.Format(ShellText.SearchTip, keys) : ShellText.SearchTipNoKey;
    public string SearchKeys => SearchShortcut.Text;

    private void OnSearchShortcutChanged()
    {
        this.RaisePropertyChanged(nameof(SearchTip));
        this.RaisePropertyChanged(nameof(SearchKeys));
    }

    private IReadOnlyList<Found> PagesFound() =>
    [
        .. _allNavItems.DistinctBy(i => i.ToolId).Select(i => new Found(FoundKind.Tool, 0, i.Title, Key: i.ToolId)),
        .. SettingsPages.Select(p => new Found(FoundKind.SettingsPage, 0, p, Key: p)),
    ];

    private void OpenFound(Found found)
    {
        var go = EntityNavigator.Instance;
        switch (found.Kind)
        {
            case FoundKind.Tool:           OpenTool(found.Key); break;
            case FoundKind.SettingsPage:   OpenSettingsTab?.Invoke(found.Key); break;
            case FoundKind.MyCharacter:    OpenTool("characters"); CharacterViewerVm.ShowDetailFor(found.Id); break;
            case FoundKind.MyCorporation:  OpenMyCorporation(found.Id); break;
            case FoundKind.Item:           go.Item((int)found.Id); break;
            case FoundKind.SolarSystem:    go.System((int)found.Id); break;
            case FoundKind.Constellation:  go.Constellation(found.Key); break;
            case FoundKind.Region:         go.Region((int)found.Id); break;
            // A station has no page of its own: its system's lists what is there.
            case FoundKind.Station:        go.System(found.SystemId); break;
            case FoundKind.Structure:      go.Structure(found.Id); break;
            case FoundKind.Contract:       go.Contract((int)found.Id); break;
            case FoundKind.PublicContract: go.PublicContract((int)found.Id); break;
            case FoundKind.Plan:           OpenTool("prod_calc"); _ = ProductionCalcVm.OpenPlanAsync(found.Id); break;
            default:                       go.Entity(EntityOf(found), found.Id); break;
        }
    }

    private void ShowOnUniverseMap(int systemId)
    {
        ShowTool("universe");
        MapVm.ShowUniverseTab().Map.FocusSystems([systemId]);
    }

    private void OpenMyCorporation(long id)
    {
        if (CorpActivityVm.Corps.FirstOrDefault(c => c.Id == id) is not { } corp) { EntityNavigator.Instance.Entity(EntityKind.PlayerCorp, id); return; }
        OpenTool("corp_activity");
        CorpActivityVm.SelectedCorp = corp;
    }

    private static EntityKind EntityOf(Found found) => found.Kind switch
    {
        FoundKind.Alliance                               => EntityKind.Alliance,
        FoundKind.MyCorporation                          => EntityKind.PlayerCorp,
        // The game's own corporations are found by name too.
        FoundKind.Corporation when EntityLinks.KindOf(found.Id) == EntityKind.NpcCorp => EntityKind.NpcCorp,
        FoundKind.Corporation                            => EntityKind.PlayerCorp,
        _                                                => EntityKind.Pilot,
    };

    /// <summary>What else can be done with a thing found, besides opening it and setting a course for it.</summary>
    public IEnumerable<(string Text, Action Do)> OthersFor(Found found)
    {
        var go = EntityNavigator.Instance;
        switch (found.Kind)
        {
            case FoundKind.SolarSystem: yield return (IntelText.MenuShowOnMap, () => ShowOnUniverseMap((int)found.Id)); break;
            case FoundKind.Structure when found.SystemId > 0: yield return (ShellText.SearchShowSystem, () => go.System(found.SystemId)); break;
            case FoundKind.Item when AddToProductionQueue is { } queue: yield return (IndustryText.OppsMenuAddQueue, () => queue([(int)found.Id])); break;
            case FoundKind.MyCharacter or FoundKind.MyCorporation: yield return (ShellText.SearchShowEntityPage, () => go.Entity(EntityOf(found), found.Id)); break;
        }
        if (found.Kind is FoundKind.MyCharacter or FoundKind.Pilot or FoundKind.MyCorporation or FoundKind.Corporation or FoundKind.Alliance)
            yield return (ShellText.SearchZkillboard, () => ExternalLinks.Open(ZkbLinks.Page(EntityOf(found), found.Id)));
    }
}
