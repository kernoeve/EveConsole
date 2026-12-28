using EveConsole.Alarms;
using EveConsole.Companion;
using EveConsole.Mcp;
using EveConsole.Monitoring;
using EveConsole.Services;
using EveConsole.Services.Online;
using EveConsole.Services.Connector;
using EveConsole.Services.Intel;
using EveConsole.Services.Irc;
using EveConsole.Services.Jabber;
using EveConsole.Services.WebStore;
using Microsoft.Extensions.DependencyInjection;

namespace EveConsole.Hosting;

/// <summary>
/// The background work, by who ought to be running it. Anything that writes to the database without a user asking
/// belongs to the ONE client holding the worker lease; anything that serves this client's window, or reads this
/// machine, belongs to every client.
/// </summary>
public static class BackgroundWork
{
    public static IServiceCollection AddBackgroundWork(this IServiceCollection services)
    {
        services.AddSingleton<JobRunner>();
        AddForEveryClient(services);
        AddForLeader(services);

        // The chat services show what the lease's holder has when they are not the holder, so they start once it is
        // settled which. Stopping, this comes before the lease goes: see JobServices.
        services.AddJob<JabberService>(JobGroup.AfterLease, "Jabber", s => _ = s.StartAsync(), s => s.StopAsync());
        services.AddJob<IrcService>(JobGroup.AfterLease, "IRC", s => _ = s.StartAsync(), s => s.StopAsync());

        services.AddHostedService<ClientJobs>();
        services.AddHostedService<LeaderJobs>();
        services.AddHostedService<AfterLeaseJobs>();
        return services;
    }

    private static void AddForEveryClient(IServiceCollection services)
    {
        const JobGroup every = JobGroup.EveryClient;

        // Started early and independently: everything else consults its verdict, and each client needs its own answer
        // for its own header.
        services.AddJob<EveServerStatusService>(every, "server status", s => s.Start());

        // ⚠️ Every client listens, the worker's own included. Three of the four alarm actions have to happen at a
        // person's machine — a sound, a dialog, the agent speaking — so the worker resolves the wording and pushes;
        // each client then performs the ones it is willing to.
        services.AddJob<SignalRouter>(every, "client signals", s => s.Start(), s => { s.Stop(); return Task.CompletedTask; });

        // ⚠️ Host-bound rather than leader-only. These read EVE's log directories on THIS machine, which a worker on
        // another host cannot see — a headless worker in a container would import nothing, and nobody would be told
        // why. MonitoringSettings does accept a UNC path, so aiming a worker at a share is possible, but local is the
        // default and the common case.
        services.AddJob<GameLogImportService>(every, "game logs", s => s.Start(), s => s.StopAsync());
        services.AddJob<ChatLogImportService>(every, "chat logs", s => s.Start(), s => s.StopAsync());

        // ⚠️ Force Now on the Timers tab only reset the polling loop's schedule, which does nothing for any of these —
        // each runs on its own timer and never consults it. So each says here how to run itself now, against the same
        // key its row uses.
        //
        // Registered in every client rather than only the worker: this is a button a person presses, and what the
        // lease governs is work nobody asked for.
        services.AddSingleton(new HostedJob("force-now hooks", every, sp =>
        {
            var force     = sp.GetRequiredService<TimerForceService>();
            var pricing   = sp.GetRequiredService<MarketPricingService>();
            var history   = sp.GetRequiredService<MarketHistoryService>();
            var contracts = sp.GetRequiredService<ContractsService>();
            var lpStore   = sp.GetRequiredService<LpStoreService>();

            force.Register("market.refresh",   ct => pricing.RefreshAllAsync(ct));
            force.Register("market.history",   ct => history.SweepAsync(ct));
            force.Register("contract.public",  ct => contracts.SweepPublicContractsAsync(ct));
            force.Register("contract.items",   ct => contracts.SweepContractItemsAsync(ct));
            force.Register("contract.pricing", ct => contracts.RecomputePricingAsync(ct));
            force.Register("lpstore.offers",   ct => lpStore.SweepAsync(ct));
        }));

        // Helps SQLite's own automatic checkpoint keep the write-ahead log small, and reports when it stops draining.
        // Never blocks: see WalCheckpointService for why that matters. Belongs to whichever process holds the file,
        // which is this one or none.
        services.AddJob<WalCheckpointService>(every, "WAL checkpoint", s => s.Start());

        // For AI programs on this PC, so every kind of process on it may be the one that answers. Listens on nothing
        // until it is turned on in Settings.
        services.AddJob<McpServerService>(every, "MCP server", s => s.Start(), s => s.StopAsync());

        // For the phone app, in the same way: whichever process of this PC has the port is the one that answers.
        services.AddJob<CompanionServer>(every, "phone app server", s => s.Start(), s => s.StopAsync());

        // Tells the online services this client is open, once signed in to them. Each open window says so for itself.
        services.AddJob<OnlinePresence>(every, "online presence", s => s.Start(), s => s.StopAsync());

        // Chat on those servers, for each open window. A worker with none does not connect.
        services.AddJob<EveChatService>(every, "EVEChat", s => s.Start(), s => s.StopAsync());
    }

    private static void AddForLeader(IServiceCollection services)
    {
        const JobGroup leader = JobGroup.Leader;

        services.AddJob<JabberService>(leader, "Jabber", s => _ = s.BecomeWorkerAsync(), s => s.StandDownAsync(), stopsAtExit: false);
        services.AddJob<IrcService>(leader, "IRC", s => _ = s.BecomeWorkerAsync(), s => s.StandDownAsync(), stopsAtExit: false);
        services.AddJob<EsiPollingService>(leader, "ESI polling", s => s.Start(), s => s.StopAsync());
        services.AddJob<MarketPricingService>(leader, "market pricing", s => s.Start(), s => s.StopAsync());
        services.AddJob<MarketHistoryService>(leader, "market history", s => s.Start(), s => s.StopAsync());
        services.AddJob<ContractsService>(leader, "contracts", s => s.Start(), s => s.StopAsync());
        services.AddJob<LpStoreService>(leader, "LP store", s => s.Start(), s => s.StopAsync());
        services.AddJob<DatabaseBackupService>(leader, "database backup", s => s.Start(), s => s.StopAsync());
        services.AddJob<ZkillboardPollingService>(leader, "zKillboard polling", s => s.Start(), s => s.StopAsync());
        services.AddJob<ZkillboardFirehoseService>(leader, "zKillboard firehose", s => s.Start(), s => s.StopAsync());
        services.AddJob<ZkillboardBackfillService>(leader, "zKillboard backfill", s => s.Start(), s => s.StopAsync());
        services.AddJob<ZkillboardPostService>(leader, "zKillboard posting", s => s.Start(), s => s.StopAsync());
        services.AddJob<EntityNameBackfillService>(leader, "name backfill", s => s.Start(), s => s.StopAsync());

        // Map statistics for the Universe tool. Both loops write rows keyed by CCP's hour bucket, so the archive
        // catch-up and the live poller cannot collide even when they run over the same hour at the same time.
        services.AddJob<MapStatsBackfillService>(leader, "map stats backfill", s => s.Start(), s => { s.Stop(); return Task.CompletedTask; });
        services.AddJob<MapStatsPollingService>(leader, "map stats polling", s => s.Start(), s => s.StopAsync());
        services.AddJob<EveScoutService>(leader, "EVE-Scout", s => s.Start(), s => s.StopAsync());

        // Linked characters from the connectors the user set up, if any. Reads the connector list every half hour and
        // does nothing more until one is connected.
        services.AddJob<ConnectorService>(leader, "connector", s => s.Start(), s => s.StopAsync());

        // A new SDE applied without asking, when Settings says so; and the refill after an upgrade that added SDE
        // columns, where no main window is there to run it.
        services.AddSingleton(new HostedJob("SDE updates", leader, sp =>
        {
            var upgrade = sp.GetRequiredService<DatabaseStartup>();
            sp.GetRequiredService<SdeAutoUpdateService>().Start(
                AppRuntime.IsHeadless && upgrade.SdeSchemaGrew, AppRuntime.IsHeadless && upgrade.HoboSchemaGrew);
        }, sp => sp.GetRequiredService<SdeAutoUpdateService>().StopAsync()));

        // Links pending orders to stock, jobs and the contracts that deliver them.
        services.AddJob<OrderFulfilmentService>(leader, "order fulfilment", s => s.Start(), s => s.StopAsync());

        // Phones that are not at home, where that is turned on: one EVE Console of the database answers them, whichever this is.
        services.AddJob<CompanionRelay>(leader, "phones elsewhere", s => s.Start(), s => s.StopAsync());

        // Answers mail sent to a store's character. Does nothing at all until a store exists and has been switched on,
        // and never replies to mail older than that moment.
        services.AddJob<StoreMailService>(leader, "store mail", s => s.Start(), s => s.StopAsync());

        // Pushes each store's posting and order book to its web site and pulls what buyers did there. Does nothing
        // until a store has the web channel switched on.
        services.AddJob<WebStoreSyncService>(leader, "web stores", s => s.Start(), s => s.StopAsync());

        // Cheap when idle: the loop only touches the database for alarms whose interval is up.
        //
        // ⚠️ Leader-only even though alarms are user-facing. Both readers show alerts from their own rows without
        // joining to an alarm, so a client that is not the worker still displays everything the worker raises — while
        // each condition is evaluated once, in one place, instead of once per open window.
        services.AddJob<AlarmService>(leader, "alarms", s => s.Start(), s => s.StopAsync());

        // Intel parsing belongs to the worker, and a PC that has just become it has whatever the others stored while
        // nobody was: one pass now catches up, from the shared watermark.
        services.AddSingleton(new HostedJob("intel catch-up", leader, sp => Once(sp, nameof(IntelService),
            "catching up as the new worker", () => sp.GetRequiredService<IntelService>().ProcessNewAsync(waitForTurn: true))));

        // Where each pilot was last seen starts from what the database already holds: once, in the shared database, on
        // whichever PC is the worker first. In the background; it reads history.
        services.AddSingleton(new HostedJob("intel last seen", leader, sp => Once(sp, nameof(IntelLastSeenFeed),
            "seeding last seen", () => sp.GetRequiredService<IntelLastSeenFeed>().SeedOnceAsync())));

        // Anything scheduled that came due while no client was the worker fires on this first pass, which is why it
        // starts here rather than waiting for the tool to be opened.
        services.AddJob<SchedulerService>(leader, "scheduler", s => s.Start(), s => { s.Stop(); return Task.CompletedTask; });

        // Each rule tracks its own last run in preferences, so one that came due while nothing held the lease goes
        // almost immediately, and one whose day is not up waits.
        services.AddJob<DataRetentionService>(leader, "retention sweep", s => s.Start(), s => s.StopAsync());

        // Keeps a shared database cleaning up after itself, and gives back the space when something stopped it. Does
        // nothing on SQLite.
        services.AddJob<DatabaseHealthService>(leader, "database health", s => s.Start(), s => s.StopAsync());

        // ⚠️ Last, so the first snapshot describes loops that have already started rather than a set of them that all
        // look stopped. It relays what the loops above say about themselves to the monitoring windows on every other
        // client.
        services.AddJob<WorkerActivityService>(leader, "activity board", s => s.Start(), s => s.StopAsync());
    }

    /// <summary>Something done once, in the background, as this client becomes the leader.</summary>
    private static void Once(IServiceProvider sp, string source, string what, Func<Task> work) => _ = Task.Run(async () =>
    {
        try { await work(); }
        catch (Exception ex) { sp.GetRequiredService<AppErrorLogger>().Log(source, what, ex); }
    });
}
