using System.Collections.ObjectModel;
using System.Globalization;
using System.Reactive;
using EveConsole.Localization;
using EveConsole.Services;
using EveConsole.Services.Messages;
using EveConsole.Services.Online;
using ReactiveUI;

namespace EveConsole.ViewModels;

/// <summary>One of the threads this character is in, for the list of them.</summary>
public sealed class EveChatThreadRowVm(ChatThread thread, string channel)
{
    public ChatMessage Root { get; } = thread.Root;
    public string Text  { get; } = ChatWords.Line(thread.Root, EveChatText.Picture);
    public string Where { get; } = $"#{channel} · {thread.Root.Author.Name} · {GroupChatViewModel.RepliesText(thread.Root.Replies)}";
    public string When  { get; } = ChatTime.Of(thread.Root.LastReplyAt ?? thread.Root.CreatedAt);
    public string NewText { get; } = thread.Unread > 0 ? string.Format(CultureInfo.CurrentCulture, EveChatText.NewReplies, thread.Unread) : "";
    public bool HasNew => NewText.Length > 0;
}

/// <summary>
/// A message and its answers, beside the channel it is in.
///
/// <para>What is written here goes into the thread, and into the channel too only when asked: that way
/// a long back and forth does not push everything else away.</para>
/// </summary>
public sealed class EveChatThreadVm : ReactiveObject
{
    private const int PageSize = 100;

    private readonly EveChatSession _session;
    private readonly string _channel;
    private readonly Func<string, string> _keep;
    private GroupLineVm? _editing;

    /// <param name="keep">A typed text as it is kept, with who was chosen by name in it.</param>
    public EveChatThreadVm(EveChatSession session, ChatChannel channel, ChatMessage root, Func<string, string> keep)
    {
        _session = session;
        _channel = channel.Id;
        _keep    = keep;
        Id       = root.Id;
        CanAlso  = channel.MayPost;
        CanSend  = root.RemovedBy is null && (channel.MayPost || channel.OpenThreads);
        AlsoText = string.Format(CultureInfo.CurrentCulture, EveChatText.AlsoInChannel, channel.Name);
        Lines.Add(GroupChatViewModel.ToEveChatLine(new EveChatSaid(session, root), inThread: true));

        SendCommand        = ReactiveCommand.CreateFromTask(SendAsync, this.WhenAnyValue(x => x.Draft, d => CanSend && !string.IsNullOrWhiteSpace(d)));
        LoadEarlierCommand = ReactiveCommand.CreateFromTask(LoadEarlierAsync);
        foreach (var command in new[] { SendCommand, LoadEarlierCommand }) command.ThrownExceptions.Subscribe(e => StatusText = e.Message);
    }

    public long Id { get; }
    public bool CanSend { get; }
    public bool CanAlso { get; }
    public string AlsoText { get; }
    public ObservableCollection<GroupLineVm> Lines { get; } = [];
    public ReactiveCommand<Unit, Unit> SendCommand { get; }
    public ReactiveCommand<Unit, Unit> LoadEarlierCommand { get; }

    /// <summary>Asks the view to bring the newest answer into sight.</summary>
    public event Action? ScrollToEndRequested;

    private string _draft = "", _status = "", _bar = "";
    private bool _also, _hasEarlier, _sending;

    public string Draft
    {
        get => _draft;
        set
        {
            if (_draft == (value ?? "")) return;
            this.RaiseAndSetIfChanged(ref _draft, value ?? "");
            if (_draft.Length > 0) _ = _session.TypingAsync(_channel, Id);
        }
    }

    public bool AlsoInChannel { get => _also; set => this.RaiseAndSetIfChanged(ref _also, value); }
    public bool HasEarlier { get => _hasEarlier; private set => this.RaiseAndSetIfChanged(ref _hasEarlier, value); }
    public bool IsSending { get => _sending; private set => this.RaiseAndSetIfChanged(ref _sending, value); }
    public string StatusText { get => _status; set { this.RaiseAndSetIfChanged(ref _status, value); this.RaisePropertyChanged(nameof(HasStatus)); } }
    public bool HasStatus => StatusText.Length > 0;
    public string DraftBarText { get => _bar; private set { this.RaiseAndSetIfChanged(ref _bar, value); this.RaisePropertyChanged(nameof(HasDraftBar)); } }
    public bool HasDraftBar => DraftBarText.Length > 0;

    public async Task LoadAsync()
    {
        var page = await _session.PageAsync(_channel, Id, null, PageSize);
        if (page.Value is not { } p) { StatusText = page.Error ?? ""; return; }
        // ⚠️ What arrived while it was being read stays: it is newer than what was read.
        foreach (var m in p.Messages) Take(m);
        HasEarlier = p.More;
        ScrollToEndRequested?.Invoke();
        await MarkReadAsync();
    }

    private async Task LoadEarlierAsync()
    {
        if (Lines.Count < 2) return;
        var page = await _session.PageAsync(_channel, Id, Lines[1].Id, PageSize);
        if (page.Value is not { } p) { StatusText = page.Error ?? ""; return; }
        foreach (var m in p.Messages) Take(m);
        HasEarlier = p.More;
    }

    /// <summary>Puts a message where it goes in the thread, or in place of what it was. False when it is not of this thread.</summary>
    public bool Take(ChatMessage m)
    {
        if (m.Id != Id && m.ThreadId != Id) return false;
        var line = GroupChatViewModel.ToEveChatLine(new EveChatSaid(_session, m), inThread: true);
        var at   = 0;
        while (at < Lines.Count && Lines[at].Id < m.Id) at++;
        if (at < Lines.Count && Lines[at].Id == m.Id) Lines[at] = line;
        else
        {
            Lines.Insert(at, line);
            if (at == Lines.Count - 1) ScrollToEndRequested?.Invoke();
        }
        return true;
    }

    public Task MarkReadAsync() => _session.MarkThreadReadAsync(Id, Lines[^1].Id);

    public void BeginEdit(GroupLineVm line)
    {
        if (!line.CanEdit) return;
        _editing     = line;
        DraftBarText = JabberText.EditingMessage;
        Draft        = line.Body;
    }

    public bool BeginEditLast()
    {
        if (Lines.LastOrDefault(l => l.CanEdit) is not { } last) return false;
        BeginEdit(last);
        return true;
    }

    public void CancelEdit()
    {
        if (_editing is not null) Draft = "";
        _editing     = null;
        DraftBarText = "";
    }

    private async Task SendAsync()
    {
        var (text, editing) = (Draft, _editing);
        StatusText   = "";
        _editing     = null;
        DraftBarText = "";
        Draft        = "";
        var body   = _keep(text);
        var answer = editing is null
            ? await _session.SendAsync(_channel, body, [], Id, CanAlso && AlsoInChannel)
            : await _session.EditAsync(editing.Id, body);
        if (answer.Ok) { AlsoInChannel = false; return; }   // ⚠️ Not left on: the next answer should not reach the whole channel because this one did.
        Draft = text;
        if (editing is not null) { _editing = editing; DraftBarText = JabberText.EditingMessage; }
        StatusText = answer.Error ?? "";
    }

    public async Task SendPictureAsync(Stream content, string fileName)
    {
        StatusText = "";
        IsSending  = true;
        try
        {
            var picture = await EveChatSaid.UploadAsync(_session, content);
            var sent    = await _session.SendAsync(_channel, "", [picture.Id], Id, CanAlso && AlsoInChannel);
            if (!sent.Ok) StatusText = sent.Error ?? "";
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            StatusText = string.Format(CultureInfo.CurrentCulture, JabberText.SendFileFailed, fileName, e.Message);
        }
        finally { IsSending = false; }
    }
}
