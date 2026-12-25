using System.Globalization;
using System.Runtime.CompilerServices;
using EveConsole.Services;
using Xunit.Sdk;
using Xunit.v3;

// The app keeps some state in statics (the language, the database engine), so tests run one at a time.
[assembly: Parallelization(Mode = ParallelMode.None)]

namespace EveConsole.Tests;

internal static class Setup
{
    /// <summary>Before any test: English whatever this machine speaks, and never the user's own database settings or folder.</summary>
    [ModuleInitializer]
    internal static void Run()
    {
        DbEngine.Pin(DbBackend.Sqlite);
        AppConfig.UseProfile(Path.Combine(Path.GetTempPath(), "eveconsole-tests"));
        var english = CultureInfo.GetCultureInfo("en-US");
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.DefaultThreadCurrentUICulture = english;
        CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = english;
        ReactiveStart.Ensure();
    }
}
