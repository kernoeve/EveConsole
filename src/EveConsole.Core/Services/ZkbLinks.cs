namespace EveConsole.Services;

/// <summary>The addresses of zKillboard's pages.</summary>
public static class ZkbLinks
{
    public static string Page(EntityKind kind, long id) => kind switch
    {
        EntityKind.Pilot                            => $"https://zkillboard.com/character/{id}/",
        EntityKind.PlayerCorp or EntityKind.NpcCorp => $"https://zkillboard.com/corporation/{id}/",
        _                                           => $"https://zkillboard.com/alliance/{id}/",
    };
}
