namespace EveConsole.Models;

/// <summary>A cosmic signature somebody scanned, as the game's probe scanner listed it, with what was added by hand.</summary>
public class SystemSignature
{
    public long            Id           { get; set; }
    public int             SystemId     { get; set; }
    /// <summary>The id the scanner shows: three letters and three digits.</summary>
    public string          Code         { get; set; } = "";
    /// <summary>What kind of site, in the words and language of the game client it was copied from; "" until scanned that far.</summary>
    public string          Group        { get; set; } = "";
    /// <summary>The site's name, in that same language; "" until scanned that far.</summary>
    public string          Name         { get; set; } = "";
    public bool            IsWormhole   { get; set; }
    /// <summary>By hand: the wormhole's type, such as K162.</summary>
    public string          WormholeType { get; set; } = "";
    /// <summary>By hand: where it leads.</summary>
    public string          LeadsTo      { get; set; } = "";
    public DateTimeOffset  FirstSeen    { get; set; }
    public DateTimeOffset  LastSeen     { get; set; }
    /// <summary>The first paste without it; null while it is still listed.</summary>
    public DateTimeOffset? GoneAt       { get; set; }
}
