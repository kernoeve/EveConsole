using System.Globalization;
using EveConsole.Agent;
using EveConsole.Localization;

namespace EveConsole.Companion;

/// <summary>Asking the AI agent about what the app knows. See <see cref="LookUpConversation"/> for what it may do from here.</summary>
public sealed class AgentScreen(LookUpConversation agent) : ICompanionScreen
{
    private const string Ask = "ask", Stop = "stop", Again = "again", Conversation = "conversation";

    public string Id   => "agent";
    public string Name => SettingsText.TabAiAgent;
    public string Icon => "agent";
    public string Heading => ShellText.NavGroupCommunication;

    public Task<ScreenReply> ShowAsync(ScreenAsk ask, CancellationToken ct)
    {
        if (!agent.IsSetUp) return Task.FromResult(new ScreenReply(AppClock.UtcNow, [], Empty: PhoneText.AgentOff));

        var now  = agent.Now;
        var said = now.Said.Where(m => m.ShowInChat).Select(m => m.Role == MessageRole.User
            ? new ScreenRow("", m.Content, Under: Say.When(m.Timestamp), Tone: "mine")
            : new ScreenRow(agent.Name, m.Content, Under: Say.When(m.Timestamp))).ToList();
        if (now.IsAnswering) said.Add(new(agent.Name, now.Writing.Length > 0 ? now.Writing : now.Doing, Under: now.Writing.Length > 0 ? now.Doing : null));

        List<ScreenSection> sections = said.Count == 0 ? [] : [new("", said, "talk"),
            new("", [], Id: Conversation, Actions: [now.IsAnswering ? new RowAction(Stop, SettingsText.Stop) : new RowAction(Again, PhoneText.AgentAgain, PhoneText.AgentAgainAsk)])];
        return Task.FromResult(new ScreenReply(AppClock.UtcNow, sections, Empty: PhoneText.AgentHello, FromEnd: true, MoreSoon: now.IsAnswering, AskAgain: 30,
            Write: new(string.Format(CultureInfo.CurrentCulture, AgentText.AskWatermark, agent.Name), CommsText.Send, Ask)));
    }

    public Task<ActReply> ActAsync(ActRequest act, CancellationToken ct)
    {
        switch (act.Action)
        {
            case Ask when act.Text is { } text:
                return Task.FromResult(agent.Ask(text) ? new ActReply() : new ActReply(agent.IsSetUp ? PhoneText.AgentBusy : PhoneText.AgentOff, Failed: true));
            case Stop:  agent.Stop();       break;
            case Again: agent.StartAgain(); break;
            default: throw new GoneException();
        }
        return Task.FromResult(new ActReply());
    }
}
