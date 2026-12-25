using EveConsole.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace EveConsole.Hosting;

/// <summary>
/// Builds the host the app runs in: the services, and the background work as hosted services. One in the desktop app's
/// process, one in a worker's.
///
/// <para>⚠️ Built empty. The host's usual defaults read settings files, environment variables and the command line, and
/// log to the console, the debugger and the Windows event log; this app has its own of each.</para>
/// </summary>
public static class AppHost
{
    /// <summary>
    /// The running host's services, for the few places nothing can hand them to. Null until it is built.
    /// </summary>
    public static IServiceProvider? Services { get; private set; }

    /// <param name="add">What this process has beyond the services and the background work.</param>
    public static IHost Build(Action<HostApplicationBuilder> add)
    {
        ErrorFile.On = true;

        var builder = new HostApplicationBuilder(new HostApplicationBuilderSettings
        {
            DisableDefaults = true,
            ApplicationName = "EveConsole",
            ContentRootPath = AppContext.BaseDirectory,   // not the current directory: a service's is Windows' own
        });

        // Its own trouble only, which is a start or a stop that failed. Everything else that logs this way is a
        // library counting its requests, and a Windows service's log is the event log of the whole computer.
        builder.Logging.SetMinimumLevel(LogLevel.None);
        builder.Logging.AddFilter("Microsoft.Extensions.Hosting", LogLevel.Error);

        builder.Services.Configure<HostOptions>(o =>
        {
            // ⚠️ The default ends the whole process when one background service throws. A feature that stopped is not
            // worth the other thirty.
            o.BackgroundServiceExceptionBehavior = BackgroundServiceExceptionBehavior.Ignore;

            // More than the groups of jobs take between them (JobRunner), which each give up on their own.
            o.ShutdownTimeout = TimeSpan.FromSeconds(AppRuntime.IsHeadless ? 25 : 60);
        });

        builder.Services.AddEveConsole();
        add(builder);

        var host = builder.Build();
        Services = host.Services;
        return host;
    }
}
