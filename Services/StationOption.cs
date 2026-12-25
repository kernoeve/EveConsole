using EveConsole.Localization;

namespace EveConsole.Services;

/// <summary>A place with market orders. <see cref="Name"/> is English: the sale-posting dialogs
/// store it.</summary>
public record StationOption(long LocationId, string Name)
{
    /// <summary>What a picker shows: an NPC station in the interface language, a structure as named.</summary>
    public string DisplayName => SdeNames.Location(LocationId, Name);
}
