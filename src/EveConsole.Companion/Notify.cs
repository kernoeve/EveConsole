namespace EveConsole.Companion;

/// <summary>What the owner of this phone wants to be told of.</summary>
/// <param name="Alarms">Those with an action for the phones.</param>
/// <param name="AllAlarms">Every one that goes off, whatever its actions.</param>
public sealed record NotifyWishes(bool Alarms = false, bool Messages = false, bool AllAlarms = false)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Any => Alarms || Messages || AllAlarms;
}

/// <summary>How far this phone has been told.</summary>
public sealed record NewsPlace(string Next);
