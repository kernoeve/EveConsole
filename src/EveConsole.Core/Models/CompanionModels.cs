namespace EveConsole.Models;

/// <summary>A phone let in to this EVE Console. On the database, so it is let in by whichever PC answers it.</summary>
public class CompanionDevice
{
    public string Id        { get; set; } = "";
    /// <summary>What the phone calls itself.</summary>
    public string Name      { get; set; } = "";
    public string Platform  { get; set; } = "";
    /// <summary>What its signature is checked with: SubjectPublicKeyInfo in base 64. The other half never leaves the phone.</summary>
    public string PublicKey { get; set; } = "";
    public DateTimeOffset  CreatedAt  { get; set; }
    public DateTimeOffset? LastSeenAt { get; set; }
}

/// <summary>
/// A code shown on a PC's screen for a phone to be let in by: good for one phone, and for a few minutes. On the database
/// because the process that shows it need not be the one that answers the phone.
/// </summary>
public class CompanionOffer
{
    /// <summary>⚠️ The secret's hash; the secret itself is on the screen and nowhere else.</summary>
    public string  Hash      { get; set; } = "";
    public DateTimeOffset ExpiresAt { get; set; }
    /// <summary>The phone it let in, or null while it is unused.</summary>
    public string? DeviceId  { get; set; }
}
