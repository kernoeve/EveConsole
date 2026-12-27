using EveConsole.Data;
using EveConsole.Hosting;
using EveConsole.Models;
using EveConsole.Services;
using EveConsole.Services.Worklist;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace EveConsole.Tools.CompanionCheck;

/// <summary>The app's own services, none of its jobs running, on a small database of invented people.</summary>
internal sealed class World : IAsyncDisposable
{
    public const long Pilot = 90_000_001;

    public required ServiceProvider Services { get; init; }
    public T Get<T>() where T : notnull => Services.GetRequiredService<T>();

    public static async Task<World> StartAsync()
    {
        var services = new ServiceCollection();
        services.AddEveConsole();
        services.AddSingleton<IWorklistGenerator, MadeUpTasks>();
        var world = new World { Services = services.BuildServiceProvider() };

        await using var db = await world.OpenAsync();
        DatabaseUpgrade.Run(db);
        DatabaseSeeds.Apply(db);

        var now = AppClock.UtcNow;
        db.Characters.Add(new Character { Id = Pilot, Name = "Example Pilot", CorporationId = 98_000_001, RefreshToken = "example", LastUpdated = now });
        db.AlarmAlerts.Add(new AlarmAlert { Title = "Example alarm", Body = "it went off", CreatedAt = now });
        for (var i = 0; i < 3; i++)
            db.EsiWalletTransactions.Add(new WalletTransaction
            {
                OwnerType = "character", OwnerId = Pilot, TransactionId = i + 1, Date = now.AddHours(i == 2 ? -100 : -2), Quantity = 10, UnitPrice = 1_000, IsBuy = i == 1,
            });
        MadeUp.Fill(db, now);
        await db.SaveChangesAsync();
        return world;
    }

    public Task<AppDbContext> OpenAsync() => Get<IDbContextFactory<AppDbContext>>().CreateDbContextAsync();
    public ValueTask DisposeAsync() => Services.DisposeAsync();
}
