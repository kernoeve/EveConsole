using System.Text.Json;
using EveConsole.Agent.Tools;
using EveConsole.Data;
using EveConsole.Models;
using EveConsole.Services;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Mcp;

/// <summary>
/// Every call made over MCP, in the tables the in-app agent's calls go to: one interaction from provider "mcp" with one
/// tool call under it. The same retention applies, and AI Usage, which counts what a model cost, leaves them out.
/// </summary>
public sealed class McpCallLog(IDbContextFactory<AppDbContext> dbFactory, AppErrorLogger errors)
{
    public const string Provider = AgentInteraction.OutsideProvider;

    public IAgentToolSink For(McpClient client) => new Sink(this, client);

    /// <summary>When each program last called a tool, by its id.</summary>
    public async Task<Dictionary<string, DateTimeOffset>> LastUsedAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var ids = await db.AgentInteractions.AsNoTracking().Where(i => i.Provider == Provider)
            .GroupBy(i => i.ConversationId).Select(g => g.Max(i => i.Id)).ToListAsync(ct).ConfigureAwait(false);
        return await db.AgentInteractions.AsNoTracking().Where(i => ids.Contains(i.Id))
            .ToDictionaryAsync(i => i.ConversationId, i => i.StartedAt, ct).ConfigureAwait(false);
    }

    private sealed class Sink(McpCallLog log, McpClient client) : IAgentToolSink
    {
        // Not waited for: the answer does not hang on the database taking a note of it.
        public void ToolCalled(string toolName, string inputJson, int durationMs, int resultChars, int rowCount, string error) =>
            _ = Task.Run(() => log.WriteAsync(client, new AgentToolCall
            {
                OccurredAt = AppClock.UtcNow, Sequence = 1, ToolName = toolName, InputJson = inputJson,
                DurationMs = durationMs, ResultChars = resultChars, RowCount = rowCount, Error = error,
            }));
    }

    private async Task WriteAsync(McpClient client, AgentToolCall call)
    {
        try
        {
            await using var db = await dbFactory.CreateDbContextAsync().ConfigureAwait(false);
            var interaction = new AgentInteraction
            {
                ConversationId = client.Id,
                StartedAt      = call.OccurredAt.AddMilliseconds(-call.DurationMs),
                DurationMs     = call.DurationMs,
                Provider       = Provider,
                Model          = client.Name,
                ToolCallCount  = 1,
                QueryCount     = call.ToolName == "query_database" ? 1 : 0,
                ToolsUsed      = JsonSerializer.Serialize(new Dictionary<string, int> { [call.ToolName] = 1 }),
                StopReason     = "",
                Error          = call.Error,
                ResponseChars  = call.ResultChars,
            };
            db.AgentInteractions.Add(interaction);
            await db.SaveChangesAsync().ConfigureAwait(false);
            call.InteractionId = interaction.Id;
            db.AgentToolCalls.Add(call);
            await db.SaveChangesAsync().ConfigureAwait(false);
        }
        catch (Exception ex) { errors.Log(nameof(McpCallLog), "recording a call", ex); }
    }
}
