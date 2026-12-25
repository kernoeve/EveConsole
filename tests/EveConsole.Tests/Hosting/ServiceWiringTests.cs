using EveConsole.Hosting;
using EveConsole.Services;
using Microsoft.Extensions.DependencyInjection;

namespace EveConsole.Tests.Hosting;

/// <summary>What only shows as something quietly not happening when it is left out.</summary>
public class ServiceWiringTests
{
    /// <summary>Lost twice so far: a haul ticked off then reached the assets only at the worker's next poll, in every
    /// client but the one with the lease.</summary>
    [Fact]
    public void AHaulTickedOffReachesTheAssetsInEveryClient()
    {
        var services = new ServiceCollection();
        services.AddEveConsole();
        var made = services.BuildServiceProvider();
        made.GetRequiredService<ServiceWiring>().Connect();
        Expect.Same(AssetActivity.ForNudges, made.GetRequiredService<AssetActivity>(), "what a nudge wakes");
    }
}
