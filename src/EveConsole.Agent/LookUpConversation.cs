using System.Text;
using EveConsole.Agent.Tools;
using EveConsole.Agent.Tools.Data;
using EveConsole.Api;
using EveConsole.Localization;
using EveConsole.Services;

namespace EveConsole.Agent;

/// <summary>
/// A conversation with the agent from away from the PC: a phone's. It looks things up and says what it found. It opens
/// no windows, sets no alarms and does nothing in the game, because nobody is at the screen to see it done.
///
/// <para>Its own, beside the one on the PC, and kept only as long as the app runs.</para>
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA1001", Justification = "App-lifetime singleton from DI: its token source lives until the turn it belongs to is over.")]
public sealed class LookUpConversation(AgentService agent, EsiClient esi, AppErrorLogger errors)
{
    /// <summary>So much of what was said goes with the next question: a phone's questions are short, and seldom about long ago.</summary>
    private const int MostSaid = 20;

    private const string OnThePhone = """

        ## You are on the capsuleer's phone
        They are away from their PC and read this on a small screen, in a list of plain text. Answer in a few short sentences or
        short lines. No headings, tables, bold or other Markdown: the signs would show. You can only look things up here: the
        database and ESI. You cannot open windows, show tables or documents, set alarms, set a destination, change your standing
        instructions or do anything else these instructions mention. When asked to, say it can be done in EVE Console on the PC.
        """;

    /// <param name="Writing">What it has written of the answer it is working on.</param>
    /// <param name="Doing">What it is at, while it is.</param>
    public sealed record State(IReadOnlyList<AgentMessage> Said, string Writing, string? Doing)
    {
        public bool IsAnswering => Doing is not null;
    }

    private readonly Lock _gate = new();
    private readonly List<AgentMessage> _said = [];
    private readonly StringBuilder _writing = new();
    private string? _doing;
    private string  _id = NewId();
    private CancellationTokenSource? _turn;

    private static string NewId() => "phone-" + Guid.NewGuid().ToString("N");

    /// <summary>Whether there is a model to ask, and the agent is switched on.</summary>
    public bool IsSetUp => agent.Settings.Enabled && agent.Roles.Analyst is { CanAnswer: true };
    public string Name  => string.IsNullOrWhiteSpace(agent.Settings.AgentName) ? AgentSettings.DefaultAgentName : agent.Settings.AgentName.Trim();

    public State Now { get { lock (_gate) return new([.. _said], _writing.ToString(), _doing); } }

    /// <summary>Asks it something. False while it is still answering, or when there is nobody to ask.</summary>
    public bool Ask(string text)
    {
        CancellationTokenSource turn;
        lock (_gate)
        {
            if (_doing is not null || !IsSetUp || string.IsNullOrWhiteSpace(text)) return false;
            _said.Add(new(MessageRole.User, text.Trim()));
            _doing = AgentText.StatusThinking;
            _turn  = turn = new();
        }
        _ = Task.Run(() => AnswerAsync(text.Length, turn));
        return true;
    }

    public void Stop() { lock (_gate) _turn?.Cancel(); }

    /// <summary>Forgets what was said.</summary>
    public void StartAgain()
    {
        lock (_gate)
        {
            _turn?.Cancel();
            _turn = null;
            _doing = null;
            _said.Clear();
            _writing.Clear();
            _id = NewId();
        }
    }

    private async Task AnswerAsync(int asked, CancellationTokenSource turn)
    {
        AgentMessage? reply = null;
        try
        {
            await agent.RefreshSharedAsync().ConfigureAwait(false);
            foreach (var change in await agent.Roles.ApplyPendingReturnsAsync(turn.Token).ConfigureAwait(false)) Announce(change, turn);

            var seat = agent.Roles.Analyst ?? throw new InvalidOperationException(AgentText.TurnEmpty);
            try { reply = await TryAsync(seat, asked, turn).ConfigureAwait(false); }
            // Nothing written yet, and the model is not there: its fallback is asked instead, as on the PC.
            catch (Exception ex) when (ModelFailure.IsUnavailable(ex, turn.Token) && NothingWritten && agent.Roles.FailOver(seat) is { } change)
            {
                Announce(change, turn);
                reply = await TryAsync(seat, asked, turn).ConfigureAwait(false);
            }
            reply ??= new(MessageRole.Assistant, AgentText.TurnEmpty);
        }
        catch (OperationCanceledException) when (turn.IsCancellationRequested)
        {
            // Stopped: what it had written by then stays.
            string written;
            lock (_gate) written = _writing.ToString();
            if (written.Length > 0) reply = new(MessageRole.Assistant, written);
        }
        catch (Exception ex)
        {
            errors.Log("LookUpConversation", "Answering a phone", ex);
            reply = new(MessageRole.Assistant, string.Format(AgentText.TurnFailed, ex.Message));
        }
        finally
        {
            lock (_gate)
            {
                // ⚠️ Not when it was started over meanwhile: this answer belongs to what was forgotten.
                if (_turn == turn)
                {
                    if (reply is not null) _said.Add(reply);
                    _writing.Clear();
                    _doing = null;
                    _turn  = null;
                }
            }
            turn.Dispose();
        }
    }

    private bool NothingWritten { get { lock (_gate) return _writing.Length == 0; } }

    private void Announce(ModelChange change, CancellationTokenSource turn)
    {
        if (change.Announcement.Length == 0) return;
        lock (_gate)
            if (_turn == turn) _said.Add(new(MessageRole.Assistant, change.Announcement) { ToolsUsed = "model change" });
    }

    private void Doing(string what, CancellationTokenSource turn) { lock (_gate) if (_turn == turn) _doing = what; }

    /// <summary>One model's attempt. Null when it said nothing.</summary>
    private async Task<AgentMessage?> TryAsync(ModelRoles.Seat seat, int asked, CancellationTokenSource turn)
    {
        var model = seat.Model;
        if (seat.Provider is not { IsConfigured: true } provider)
            throw new HttpRequestException(string.Format(AgentText.ModelNotSetUp, model.Label, SettingsText.TabAiAgent), null, System.Net.HttpStatusCode.Unauthorized);

        List<AgentMessage> said;
        string id;
        lock (_gate)
        {
            (said, id) = ([.. _said.TakeLast(MostSaid)], _id);
            _doing = AgentText.StatusThinking;
        }
        // A conversation begins with a question.
        said.RemoveRange(0, Math.Max(0, said.FindIndex(m => m.Role == MessageRole.User)));

        var called    = new Dictionary<string, int>(StringComparer.Ordinal);
        var telemetry = agent.Telemetry;
        telemetry?.Begin(id, provider.ProviderName, model.ModelName, asked);
        var failure = "";
        try
        {
            await foreach (var chunk in provider.StreamAsync(
                AgentService.BuildSystemPrompt(agent.Settings, agent.Schema?.Prompt) + "\n" + OnThePhone, said,
                Tools(tool =>
                {
                    Doing(ToolUseSummary.Doing(tool), turn);
                    lock (called) called[tool] = called.GetValueOrDefault(tool) + 1;
                }),
                onUsage: u => telemetry?.Usage(u), ct: turn.Token).ConfigureAwait(false))
            {
                turn.Token.ThrowIfCancellationRequested();   // what was on its way when it was stopped is not said any more
                lock (_gate)
                    if (_turn == turn) _writing.Append(chunk);
            }

            turn.Token.ThrowIfCancellationRequested();   // a model that was stopped may just end, having said nothing
            string text;
            lock (_gate) text = _turn == turn ? _writing.ToString().Trim() : "";
            lock (called)
                return text.Length == 0 ? null : new(MessageRole.Assistant, text) { ToolsUsed = ToolUseSummary.Encode(called), AnsweredBy = model.Label };
        }
        catch (Exception ex)
        {
            failure = turn.IsCancellationRequested ? "cancelled" : ex.Message;
            throw;
        }
        finally
        {
            int written;
            lock (_gate) written = _writing.Length;
            telemetry?.Complete(written, failure);
        }
    }

    /// <summary>⚠️ What only reads, named one by one: a tool the agent is given one day is not given to a phone by that.</summary>
    internal IReadOnlyList<IAgentTool> Tools(Action<string>? used = null)
    {
        List<IAgentTool> tools = [new QueryDatabaseTool(agent.Schema), new GetPilotStatusTool(), new EsiCallTool(esi)];
        if (agent.Schema is { } schema) tools.Add(new DescribeTablesTool(schema));
        if (agent.Telemetry is { } telemetry) tools = [.. tools.Select(t => (IAgentTool)new TelemetryToolDecorator(t, telemetry, used))];
        return [.. tools.Select(t => new OthersTextTool(t))];
    }
}
