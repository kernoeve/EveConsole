using EveConsole.Data;
using EveConsole.Localization;
using EveConsole.Monitoring;
using EveConsole.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace EveConsole.Hosting;

/// <summary>
/// What follows what: one service's event starting another's work. Connected once, before anything runs, and the
/// same for a worker and for the desktop app.
/// </summary>
public sealed class ServiceWiring(IServiceProvider services)
{
    public void Connect()
    {
        ConnectReports();
        services.GetRequiredService<EsiTokenStore>().Connect();
        AssetActivity.UseForNudges(services.GetRequiredService<AssetActivity>());   // ⚠️ in every client, not only the one with the lease
        ConnectIntelAndAlarms();
        ConnectPrices();
    }

    /// <summary>What goes wrong where there is no log to write to, handed to the log once there is one.</summary>
    private void ConnectReports()
    {
        var errors = services.GetRequiredService<AppErrorLogger>();

        // A setting that did not stick, said out loud. AppConfig refuses to write when it
        // could not read the file first — the alternative is writing one field and a great
        // many nulls over somebody's settings — and this is where that refusal becomes
        // visible rather than being a change that quietly did not happen.
        AppConfig.WriteRefused = reason =>
            errors.Log("AppConfig", "settings not saved", reason);

        // Names in the interface language that could not be read, said out loud for the same
        // reason: the screens quietly staying in English is otherwise all anybody would see.
        SdeNames.LoadFailed = reason =>
            errors.Log("SdeNames", "names not loaded", reason);
        SdeTexts.LoadFailed = reason =>
            errors.Log("SdeTexts", "description not read", reason);

        // The move out of the install folder runs before there is a log to write to; what it
        // could not do is said here, once per start until it succeeds.
        if (AppConfig.DataMoveProblem is { } moveProblem)
        {
            errors.Log("AppConfig", "data not moved out of the install folder", moveProblem);   // NOSONAR - Log on purpose: it starts the write and does not hold start-up for it.
        }
    }

    private void ConnectIntelAndAlarms()
    {
        var polling  = services.GetRequiredService<EsiPollingService>();
        var chatLogs = services.GetRequiredService<ChatLogImportService>();

        // Intel is parsed straight after each chat tail, so a sighting reaches the map on
        // the same pass that stored the message rather than on a timer of its own — and any
        // intel alarm is then evaluated immediately rather than at its next interval, which
        // is the difference between hearing about a hostile in a second and in a minute.
        //
        // ⚠️ Only the worker parses (see IntelSignals). Every PC tails its own logs; on the worker
        // the pass runs right here, and anywhere else the worker is told there is something new.
        var intel = services.GetRequiredService<IntelService>();
        chatLogs.AfterTail = async (stored, ct) =>
        {
            if (intel.IsWorker) await intel.ProcessNewAsync(ct);
            else if (stored > 0) intel.LinesStored();
        };

        // A history import, from a Settings button, on the UI thread: told, never awaited. LinesStored
        // runs the pass on a background thread here on the worker, and anywhere else tells the worker.
        chatLogs.AfterHistoryImport = _ => intel.LinesStored();

        // ⚠️ The alarms follow "intel was written", never the pass itself. The pass publishes it,
        // every PC hears it (the worker its own too), and only the worker evaluates: one pass, one
        // evaluation, on whichever PC the intel was written.
        intel.IntelChanged += () =>
        {
            if (intel.IsWorker) _ = services.GetRequiredService<AlarmService>().TriggerAsync("intel");
        };

        // And after what a Jabber room marked Intel brings, which has nothing to do with the chat logs being on.
        // One pass for a burst, and it waits its turn: a pass already running may have read before this arrived.
        var jabberRooms = services.GetRequiredService<EveConsole.Services.Jabber.JabberService>();
        jabberRooms.IntelLinesSaved += intel.LinesStored;
        jabberRooms.IntelRoomsChanged += () => _ = intel.RefreshRoomChannelsAsync();

        // An IRC channel marked Intel, the same way.
        var ircChannels = services.GetRequiredService<EveConsole.Services.Irc.IrcService>();
        ircChannels.IntelLinesSaved += intel.LinesStored;
        ircChannels.IntelRoomsChanged += () => _ = intel.RefreshRoomChannelsAsync();

        // The intel views name a room by its server: a room marked Intel, or a login saved (renamed), reads right at
        // once rather than within the minute. A session change is how a saved login is heard, here or from another PC.
        var intelLabels = services.GetRequiredService<EveConsole.Services.Intel.IntelSnapshotService>();
        jabberRooms.IntelRoomsChanged += () => intelLabels.LabelsChanged(pass: true);
        ircChannels.IntelRoomsChanged += () => intelLabels.LabelsChanged(pass: true);
        jabberRooms.SessionChanged += _ => intelLabels.LabelsChanged(pass: false);
        ircChannels.SessionChanged += _ => intelLabels.LabelsChanged(pass: false);

        // An undock, likewise: the location poll is what knows, and it says so the moment
        // the character's pass is done, so the undock alarms are evaluated then — seconds
        // after the fact, not up to a poll interval later. The wake-up call needs no nudge:
        // its stages are minutes out.
        polling.CharacterUndocked += characterId =>
            _ = services.GetRequiredService<AlarmService>().TriggerAsync("ship_undock");

        // An intel alarm around characters watches wherever they are, so an undock or a jump
        // changes what it watches: evaluated then, so a hostile already reported next door
        // is heard on arrival rather than at the alarm's next interval.
        polling.CharacterMoved += characterId =>
        {
            // A route sent from the Route Planner follows the character: the step they are on, and cleared on
            // arrival, so what is ahead is right even while no intel alarm is reading it. Then the alarms.
            var factory = services.GetRequiredService<IDbContextFactory<AppDbContext>>();
            _ = Task.Run(async () =>
            {
                try { await EveConsole.Services.Intel.CharacterRouteStore.FollowStatusAsync(factory, characterId); }
                catch (Exception ex) { services.GetRequiredService<AppErrorLogger>().Log("CharacterRoutes", "follow", ex); }
                await services.GetRequiredService<AlarmService>().TriggerAsync("intel");
            });
        };

        // A route just sent from the Route Planner is watched ahead from now: evaluated at once.
        EveConsole.Services.Intel.CharacterRouteStore.Saved += () =>
            _ = services.GetRequiredService<AlarmService>().TriggerAsync("intel");

        // And when the chat log moves one first ("Channel changed to Local", seconds before ESI's
        // location does), as the intel snapshot sees it. On the worker only: every PC reads its
        // own snapshot, and one nudge is enough.
        services.GetRequiredService<EveConsole.Services.Intel.IntelSnapshotService>().OwnMoved += () =>
        {
            if (intel.IsWorker) _ = services.GetRequiredService<AlarmService>().TriggerAsync("intel");
        };

        // And a store order's state is worked out by the fulfilment pass — which the store
        // mail runs the moment it books an order — so the store-order alarms follow the pass.
        // The web sites do NOT follow the pass: it runs every half minute and after every
        // poll of jobs, contracts and assets, and nudging the site sync from here had every
        // site called every few seconds whatever interval its store was set to. What the
        // pass works out goes out with the store's next call, within its interval; only an
        // owner's own action (a setting, an approval, Sync now, a deploy) calls at once.
        services.GetRequiredService<OrderFulfilmentService>().AfterPass = async ct =>
            await services.GetRequiredService<AlarmService>().TriggerAsync("store_order", ct);

        // And the pass is worth running the moment ESI has brought in what it reads, rather
        // than at its own next interval: a contract or a job shows against its order seconds
        // after the poll that saw it.
        polling.EndpointPolled += key =>
        {
            if (key is "char.industry.jobs" or "corp.industry.jobs"
                    or "char.contracts"     or "corp.contracts"
                    or "char.assets"        or "corp.assets")
                services.GetRequiredService<OrderFulfilmentService>().Nudge();
            // A skill trained or an implant changed alters what a character reprocesses at. Read every few minutes, so
            // a rig fitted or a structure moved to another system is noticed here too.
            if (key is "char.skills" or "char.implants")
                _ = Task.Run(() => services.GetRequiredService<ReprocessingValueService>().FollowYieldsAsync());
        };
    }

    private void ConnectPrices()
    {
        var marketPricing = services.GetRequiredService<MarketPricingService>();
        var contracts     = services.GetRequiredService<ContractsService>();
        var buildCostService = services.GetRequiredService<BuildCostService>();
        var reprService      = services.GetRequiredService<ReprocessingValueService>();
        var typePriceHistory = services.GetRequiredService<TypePriceHistoryService>();
        marketPricing.AfterRefresh        = ct => buildCostService.RunAfterMarketRefreshAsync(ct);
        // Fill price gaps first, work out what everything reprocesses to at those prices, then
        // snapshot today's per-type prices (market, build and reprocessing now final). One
        // handler, so a failure in one step stops those that build on it.
        buildCostService.AfterRecalculate += async ct =>
        {
            await marketPricing.FillAllGapsAsync(ct);
            await reprService.RecalculateAllAsync(ct);
            await typePriceHistory.RecalculateAsync(ct);
        };

        // LP values are priced off the market, so they follow the same trigger as build
        // costs — and run after the gap fill above (FollowUps runs subscribers in turn), so
        // they see final prices rather than the holes it just closed.
        var lpValues = services.GetRequiredService<LpValueService>();
        buildCostService.AfterRecalculate += ct => lpValues.RecalculateAsync(ct);

        // Contract prices refresh on their own loop — re-snapshot when they do. LP
        // valuation falls back to contract prices where an item has no market price, so
        // it has the same reason to re-run.
        contracts.AfterPricing += ct => typePriceHistory.RecalculateAsync(ct);
        contracts.AfterPricing += ct => lpValues.RecalculateAsync(ct);
    }
}
