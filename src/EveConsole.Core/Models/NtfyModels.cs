namespace EveConsole.Models;

/// <summary>
/// An ntfy topic the user has named: where an alarm can be sent so a phone or a browser shows it.
///
/// <para>⚠️ The topic is a secret. On a public server anyone who knows it can read what is sent there and send to it, so it is
/// kept as a webhook's link is: never in a log line, an error or a status line, and on screen only when asked for.</para>
/// </summary>
public class NtfyTopic
{
    public int    Id     { get; set; }
    public string Name   { get; set; } = "";
    /// <summary>The server's address, without a slash at its end.</summary>
    public string Server { get; set; } = "";
    public string Topic  { get; set; } = "";
    /// <summary>For a server or a topic that needs a login; "" for none.</summary>
    public string Token  { get; set; } = "";
}
