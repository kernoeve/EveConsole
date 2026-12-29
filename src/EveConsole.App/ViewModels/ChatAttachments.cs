using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Media.Imaging;
using EveConsole.Localization;
using EveConsole.Services.Online;
using ReactiveUI.Reactive;

namespace EveConsole.ViewModels;

/// <summary>A file put with a message being written, sent when the message is.</summary>
/// <param name="open">Its content, from the start. Asked for when it is sent, as it may be large.</param>
public sealed class ChatAttachment(string name, long size, Func<Task<Stream>> open, Bitmap? picture = null)
{
    public string Name => name;
    public long Size => size;
    public Task<Stream> OpenAsync() => open();

    /// <summary>What it looks like, small. Null for what is no picture.</summary>
    public Bitmap? Picture => picture;
    public bool HasPicture => picture is not null;
    public string SizeText => JabberViewModel.SizeText(size);
}

/// <summary>What is put with a message being written.</summary>
public sealed class ChatAttachments : ReactiveObject
{
    public ChatAttachments() => Files.CollectionChanged += (_, _) => { this.RaisePropertyChanged(nameof(Any)); this.RaisePropertyChanged(nameof(Count)); };

    public ObservableCollection<ChatAttachment> Files { get; } = [];
    public bool Any => Files.Count > 0;
    public int Count => Files.Count;

    /// <summary>Says why a file cannot go along, by its own size or beside what is here already. Null when it can.</summary>
    public Func<ChatAttachment, int, string?>? Refuse { get; init; }

    /// <summary>Why a file is too large for a server that takes them up to a size. Null when it is not, or when nobody said.</summary>
    public static string? TooBig(ChatAttachment file, long most) => most > 0 && file.Size > most
        ? string.Format(CultureInfo.CurrentCulture, JabberText.FileTooBig, file.Name, JabberViewModel.SizeText(file.Size), JabberViewModel.SizeText(most)) : null;

    /// <summary>What an EVEChat server takes: a few pictures, of the kinds it shows.</summary>
    public static string? RefusedBy(EveChatSession? session, ChatAttachment file, int count)
    {
        if (session?.State?.Limits is not { } limits) return null;
        if (count >= limits.MaxImages) return string.Format(CultureInfo.CurrentCulture, EveChatText.TooManyPictures, limits.MaxImages);
        return Path.GetExtension(file.Name).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" ? TooBig(file, limits.MaxImageBytes) : EveChatText.ErrNotAnImage;
    }

    /// <summary>Puts a file with the message. What it answers is why not, or null.</summary>
    public string? Add(ChatAttachment file)
    {
        if (Refuse?.Invoke(file, Files.Count) is { } why) return why;
        Files.Add(file);
        return null;
    }

    /// <summary>All of it, which are then no longer here.</summary>
    public IReadOnlyList<ChatAttachment> Take()
    {
        var all = Files.ToList();
        Files.Clear();
        return all;
    }

    /// <summary>Back again, before any added since: what was not sent is not lost.</summary>
    public void PutBack(IReadOnlyList<ChatAttachment> files)
    {
        for (var i = 0; i < files.Count; i++) Files.Insert(i, files[i]);
    }
}
