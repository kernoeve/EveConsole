using EveConsole.Agent;
using EveConsole.Data;
using EveConsole.Hosting;
using EveConsole.Models;
using EveConsole.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace EveConsole.Tools.McpCheck;

/// <summary>The app's own services, none of its jobs running, on a small database of invented people. Everything that must
/// never come out has "hush" in it.</summary>
internal sealed class World : IAsyncDisposable
{
    public const string Secret = "hush";
    public const int Errors = 1_500;

    public required ServiceProvider Services { get; init; }
    public T Get<T>() where T : notnull => Services.GetRequiredService<T>();
    public AgentSchema Schema => Get<AgentSchema>();

    public static async Task<World> StartAsync()
    {
        var services = new ServiceCollection();
        services.AddEveConsole();
        var world = new World { Services = services.BuildServiceProvider() };

        await using var db = await world.OpenAsync();
        DatabaseUpgrade.Run(db);
        DatabaseSeeds.Apply(db);

        db.Characters.AddRange(
            new Character { Id = 90_000_001, Name = "Example Pilot", CorporationId = 98_000_001, TotalSp = 5_000_000, RefreshToken = $"{Secret}-character", LastUpdated = AppClock.UtcNow },
            new Character { Id = 90_000_002, Name = "Example Alt",   CorporationId = 98_000_001, TotalSp = 1_000_000, RefreshToken = $"{Secret}-character", LastUpdated = AppClock.UtcNow });
        db.Corporations.Add(new Corporation { Id = 98_000_001, Name = "Example Corp", Ticker = "EXMPL", RefreshToken = $"{Secret}-corporation", LastUpdated = AppClock.UtcNow });
        db.SlackWebhooks.Add(new SlackWebhook { Name = "Example channel", Url = $"https://example.invalid/{Secret}-webhook" });
        db.NtfyTopics.Add(new NtfyTopic { Name = "Example phone", Server = "https://ntfy.example.invalid", Topic = $"{Secret}-topic", Token = $"{Secret}-token" });
        db.AppPreferences.Add(new AppPreference { Key = "example.key", Value = $"{Secret}-preference" });
        for (var i = 0; i < Errors; i++) db.AppErrors.Add(new AppErrorEntry { Source = "example", Context = $"row {i}", Message = "x", OccurredAt = AppClock.UtcNow });
        await db.SaveChangesAsync();
        return world;
    }

    public Task<AppDbContext> OpenAsync() => Get<IDbContextFactory<AppDbContext>>().CreateDbContextAsync();

    public async Task<int> CharactersAsync()
    {
        await using var db = await OpenAsync();
        return await db.Characters.CountAsync();
    }

    public ValueTask DisposeAsync() => Services.DisposeAsync();
}
