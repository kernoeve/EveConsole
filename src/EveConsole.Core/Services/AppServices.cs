namespace EveConsole.Services;

/// <summary>The running host's services, for the few places nothing can hand them to. Null until it is built.</summary>
public static class AppServices
{
    public static IServiceProvider? Current { get; set; }
}
