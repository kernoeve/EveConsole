using System.Globalization;
using EveConsole.Localization;
using EveConsole.Services;
using EveConsole.Services.Jabber;
using EveConsole.Services.Online;
using ReactiveUI.Reactive;

namespace EveConsole.ViewModels;

/// <summary>A message showing in a chat tool, and what can be done with it.</summary>
public interface IChatLine
{
    long Id { get; }
    bool IsDeleted { get; }
    bool CanReact { get; }

    /// <summary>It can be answered where it is, naming it.</summary>
    bool CanReply { get; }

    /// <summary>It can be answered in a thread of its own.</summary>
    bool CanThread { get; }
    bool CanEdit { get; }
    bool CanDelete { get; }

    /// <summary>There is more to do with it, in a menu.</summary>
    bool HasSaid { get; }

    /// <summary>It is being changed, where it stands. Null while it is not.</summary>
    ChatLineEdit? Edit { get; set; }
    bool IsEditing { get; }
}

/// <summary>A message being changed, where it stands.</summary>
public sealed class ChatLineEdit : ReactiveObject
{
    private readonly Func<string, Task<string?>> _save;
    private readonly string _was;
    private string _text, _problem = "";
    private bool _saving;

    /// <param name="save">Saves the text. Null when it went well, else why not.</param>
    public ChatLineEdit(string text, bool formats, EmoteSet emotes, Func<string, Task<string?>> save)
    {
        (_was, _text, _save) = (text, text, save);
        Formats = formats;
        Emotes  = emotes;
    }

    public bool Formats { get; }
    public EmoteSet Emotes { get; }

    /// <summary>Finds people to name in it. Null where nobody can be.</summary>
    public Func<string, Task<IReadOnlyList<OnlineCharacter>>>? FindPeople { get; init; }
    public Action<OnlineCharacter>? PersonChosen { get; init; }

    /// <summary>Nobody has written in it yet, so the box for it asks for the keyboard as it comes up.</summary>
    public bool IsNew { get; set; } = true;

    public string Text { get => _text; set => this.RaiseAndSetIfChanged(ref _text, value); }
    public string Problem { get => _problem; private set { this.RaiseAndSetIfChanged(ref _problem, value); this.RaisePropertyChanged(nameof(HasProblem)); } }
    public bool HasProblem => Problem.Length > 0;
    public bool IsSaving { get => _saving; private set => this.RaiseAndSetIfChanged(ref _saving, value); }

    /// <summary>It is over, whether saved or not.</summary>
    public event Action? Closed;

    public void Cancel() => Closed?.Invoke();

    public async Task SaveAsync()
    {
        if (IsSaving || string.IsNullOrWhiteSpace(Text)) return;
        if (Text == _was) { Cancel(); return; }
        IsSaving = true;
        Problem  = "";
        try
        {
            if (await _save(Text) is { } problem) Problem = problem;
            else Closed?.Invoke();
        }
        catch (Exception e) when (e is not OperationCanceledException) { Problem = e.Message; }
        finally { IsSaving = false; }
    }
}

/// <summary>
/// Which of a conversation's messages is being changed: one at a time. ⚠️ By its number, as a line is another object
/// whenever somebody reacts to it or the conversation is read again, and what is being written must outlive that.
/// </summary>
public sealed class ChatLineEditing(IEnumerable<IChatLine> lines)
{
    private long _id;
    private ChatLineEdit? _edit;

    public void Begin(IChatLine line, ChatLineEdit edit)
    {
        Stop();
        (_id, _edit) = (line.Id, edit);
        edit.Closed += () => { if (ReferenceEquals(_edit, edit)) Stop(); };
        line.Edit = edit;
    }

    public void Stop()
    {
        _edit = null;
        foreach (var line in lines) line.Edit = null;
    }

    /// <summary>After lines were replaced: the one being changed still is, unless it is gone.</summary>
    public void Keep()
    {
        if (_edit is null) return;
        foreach (var line in lines)
            if (line.Id == _id && line.Edit is null && !line.IsDeleted) line.Edit = _edit;
    }
}

/// <summary>
/// A message on its way: its words, then its files where a service takes those one by one. What has gone is taken off,
/// so what is left when something fails is what to put back.
/// </summary>
public sealed class ChatOutgoing(string text, IReadOnlyList<ChatAttachment> files)
{
    public string Text { get; private set; } = text;
    public List<ChatAttachment> Files { get; } = [.. files];

    /// <summary>For a service that takes words and files apart.</summary>
    public async Task ApartAsync(Func<string, Task> say, Func<ChatAttachment, Stream, Task> send, Action<string> sending)
    {
        if (!string.IsNullOrWhiteSpace(Text)) await say(Text);
        Text = "";
        while (Files.Count > 0)
        {
            await WithAsync(Files[0], send, sending);
            Files.RemoveAt(0);
        }
    }

    /// <summary>For EVEChat, where the pictures are in the message.</summary>
    /// <param name="say">Sends the words, with the pictures put on the server for it.</param>
    public async Task TogetherAsync(EveChatSession session, Func<string, IReadOnlyList<string>, Task> say, Action<string> sending)
    {
        var ids = new List<string>();
        foreach (var file in Files) await WithAsync(file, async (_, content) => ids.Add((await EveChatSaid.UploadAsync(session, content)).Id), sending);
        await say(Text, ids);
        Text = "";
        Files.Clear();
    }

    private static async Task WithAsync(ChatAttachment file, Func<ChatAttachment, Stream, Task> send, Action<string> sending)
    {
        sending(string.Format(CultureInfo.CurrentCulture, JabberText.SendingFile, file.Name));
        try
        {
            await using var content = await file.OpenAsync();
            await Task.Run(() => send(file, content));
        }
        // ⚠️ A web request that ran out of time says it was cancelled.
        catch (Exception e) when (e is not OperationCanceledException || e is TaskCanceledException)
        {
            throw new InvalidOperationException(string.Format(CultureInfo.CurrentCulture, JabberText.SendFileFailed, file.Name, e.Message), e);
        }
        finally { sending(""); }
    }
}
