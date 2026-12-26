using System.Text.Json;
using System.Text.RegularExpressions;
using EveConsole.Agent.Tools;

namespace EveConsole.Agent;

/// <summary>
/// Marks what a model is given that other people may have written: mail, chat, intel, names, a contract's title.
///
/// <para>⚠️ A model reads its instructions, the capsuleer's words and a stranger's mail as one run of text, and can take
/// any of it for a request. The marks and the rule about them (AgentService.BuildSystemPrompt) make that less likely, never
/// impossible: what must not happen without the capsuleer is held by the app instead (AgentConfirmation).</para>
/// </summary>
public static partial class OthersText
{
    public const string Open  = "<from_others>";
    public const string Close = "</from_others>";

    /// <summary>The text between the marks. ⚠️ Whatever in it is spelled like one is not one any more, or a mail could end the marked part and go on.</summary>
    public static string Mark(string text) =>
        string.IsNullOrWhiteSpace(text) ? text : $"{Open}\n{MarkName.Replace(text.Trim(), "from-others")}\n{Close}";

    // The name alone, so no way of writing the brackets gets past it.
    [GeneratedRegex("from_others", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MarkName { get; }
}

/// <summary>A tool whose answers may hold what other people wrote, with every answer marked so.</summary>
public sealed class OthersTextTool(IAgentTool inner) : IAgentTool
{
    public string Name        => inner.Name;
    public string Description => inner.Description;
    public object InputSchema => inner.InputSchema;

    public async Task<string> ExecuteAsync(JsonElement input, CancellationToken ct = default) =>
        OthersText.Mark(await inner.ExecuteAsync(input, ct));

    // ⚠️ The tool's own, not the interface's default, which would lose a picture.
    public async Task<AgentToolResult> ExecuteWithResultAsync(JsonElement input, CancellationToken ct = default)
    {
        var result = await inner.ExecuteWithResultAsync(input, ct);
        return result with { Text = OthersText.Mark(result.Text) };
    }
}
