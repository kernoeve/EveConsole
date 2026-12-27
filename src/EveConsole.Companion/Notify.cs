namespace EveConsole.Companion;

/// <summary>What the owner of this phone wants to be told of.</summary>
public sealed record NotifyWishes(bool Alarms = false, bool Messages = false)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Any => Alarms || Messages;
}

/// <summary>How far this phone has been told.</summary>
public sealed record NewsPlace(string Next);
