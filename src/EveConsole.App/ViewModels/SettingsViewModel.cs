using EveConsole.Agent;
using EveConsole.Services;
using ReactiveUI.Reactive;

namespace EveConsole.ViewModels;

public class SettingsViewModel : ReactiveObject
{
    public CharacterViewModel             CharacterVm     { get; }
    public SdeViewModel                   SdeVm           { get; }
    public MarketSettingsViewModel        MarketVm        { get; }
    public TimerSettingsViewModel         TimerVm         { get; }
    public AgentSettingsViewModel         AgentVm         { get; }
    public PriceHistorySettingsViewModel  PriceHistoryVm  { get; }
    public AlertSettingsViewModel         AlertsVm        { get; }
    public PollingSettingsViewModel       PollingVm       { get; }
    public CorpTop10SettingsViewModel     CorpTop10Vm     { get; }
    public DatabaseSettingsViewModel      DatabaseVm      { get; }
    public UpdateViewModel                UpdateVm        { get; }
    public SlackSettingsViewModel         SlackVm         { get; }
    public DiscordSettingsViewModel       DiscordVm       { get; }
    public NtfySettingsViewModel          NtfyVm          { get; }
    public OnlineServicesSettingsViewModel OnlineVm       { get; }
    public ConnectorSettingsViewModel?    ConnectorVm    { get; }
    public McpSettingsViewModel?          McpVm          { get; }
    public CompanionSettingsViewModel?    CompanionVm    { get; }
    public GameLogSettingsViewModel       GameLogVm       { get; }
    public ChatLogSettingsViewModel       ChatLogVm       { get; }
    public ZkillboardSettingsViewModel    ZkbVm           { get; }
    public IntelSettingsViewModel         IntelVm         { get; }
    public MapStatsSettingsViewModel      MapStatsVm      { get; }
    public OtherSettingsViewModel         OtherVm         { get; }
    public DataRetentionSettingsViewModel RetentionVm     { get; }
    public PiSettingsViewModel            PiVm            { get; }
    public ReprocessingSettingsViewModel  ReprocessingVm  { get; }

    /// <summary>
    /// Shared with the Worklist tool rather than a second instance of its own.
    ///
    /// <para>The Characters tab here edits which characters may be given jobs; the Worklist tool
    /// reads that same list to plan against. Two view models over one table would each hold their
    /// own copy of the grid and neither would see the other's edits until a reload.</para>
    /// </summary>
    public WorklistIndustryViewModel      IndustryVm      { get; }

    /// <summary>The app's own, not copies: they hold the live connections.</summary>
    public JabberViewModel JabberVm { get; }
    public MumbleViewModel MumbleVm { get; }
    public IrcViewModel? IrcVm { get; }

    public SettingsViewModel(
        WorklistIndustryViewModel     industryVm,
        CharacterViewModel            characterVm,
        SdeViewModel                  sdeVm,
        UpdateViewModel               updateVm,
        MarketSettingsViewModel       marketVm,
        TimerSettingsViewModel        timerVm,
        AgentService                  agentService,
        PriceHistorySettingsViewModel priceHistoryVm,
        AlertSettingsViewModel        alertsVm,
        PollingSettingsViewModel      pollingVm,
        CorpTop10SettingsViewModel    corpTop10Vm,
        DatabaseSettingsViewModel     databaseVm,
        SlackSettingsViewModel        slackVm,
        DiscordSettingsViewModel      discordVm,
        NtfySettingsViewModel         ntfyVm,
        OnlineServicesSettingsViewModel onlineVm,
        GameLogSettingsViewModel      gameLogVm,
        ChatLogSettingsViewModel      chatLogVm,
        ZkillboardSettingsViewModel   zkbVm,
        IntelSettingsViewModel        intelVm,
        MapStatsSettingsViewModel     mapStatsVm,
        OtherSettingsViewModel        otherVm,
        DataRetentionSettingsViewModel retentionVm,
        PiSettingsViewModel           piVm,
        ReprocessingSettingsViewModel reprocessingVm,
        JabberViewModel               jabberVm,
        MumbleViewModel               mumbleVm,
        TtsService?                   tts     = null,
        SpeechInputService?           speech  = null,
        GlobalHotkeyService?          hotkey  = null,
        IrcViewModel?                 ircVm   = null,
        ConnectorSettingsViewModel?   connectorVm = null,
        McpSettingsViewModel?         mcpVm   = null,
        CompanionSettingsViewModel?   companionVm = null)
    {
        CompanionVm    = companionVm;
        McpVm          = mcpVm;
        ConnectorVm    = connectorVm;
        IrcVm          = ircVm;
        JabberVm       = jabberVm;
        MumbleVm       = mumbleVm;
        SlackVm        = slackVm;
        DiscordVm      = discordVm;
        NtfyVm         = ntfyVm;
        OnlineVm       = onlineVm;
        GameLogVm      = gameLogVm;
        ChatLogVm      = chatLogVm;
        ZkbVm          = zkbVm;
        IntelVm        = intelVm;
        MapStatsVm     = mapStatsVm;
        CharacterVm    = characterVm;
        SdeVm          = sdeVm;
        UpdateVm       = updateVm;
        MarketVm       = marketVm;
        TimerVm        = timerVm;
        AgentVm        = new AgentSettingsViewModel(agentService, tts, speech, hotkey);
        PriceHistoryVm = priceHistoryVm;
        AlertsVm       = alertsVm;
        PollingVm      = pollingVm;
        CorpTop10Vm    = corpTop10Vm;
        DatabaseVm     = databaseVm;
        OtherVm        = otherVm;
        RetentionVm    = retentionVm;
        PiVm           = piVm;
        ReprocessingVm = reprocessingVm;
        IndustryVm     = industryVm;
    }

    /// <summary>
    /// Saves every change still waiting on the tabs that save once typing pauses. Called when a
    /// text box loses focus, so moving on from a box saves it there and then.
    /// </summary>
    public Task FlushPendingSavesAsync() => Task.WhenAll(
        MarketVm.FlushAsync(), TimerVm.FlushAsync(), CorpTop10Vm.FlushAsync(),
        AgentVm.FlushAsync(), AlertsVm.FlushAsync(), SlackVm.FlushAsync(), ChatLogVm.FlushAsync(),
        PiVm.FlushAsync(), ReprocessingVm.FlushAsync(), MumbleVm.FlushAsync());

    /// <summary>The window closed: nothing typed is lost to the pause.</summary>
    public Task CloseAsync() => Task.WhenAll(FlushPendingSavesAsync(), AgentVm.CloseAsync());
}
