using System.Collections.Specialized;
using System.Globalization;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using EveConsole.Localization;
using EveConsole.Services;
using EveConsole.Services.Jabber;
using EveConsole.Services.Online;
using EveConsole.ViewModels;

namespace EveConsole.Views;

/// <summary>
/// Where a message is written, in every chat tool: the box with its formatting over it, and under it the icons for
/// files, emojis and sending. What is attached waits here with the words until they are sent together.
/// </summary>
public partial class ChatComposer : UserControl
{
    public static readonly StyledProperty<string> ValueProperty = AvaloniaProperty.Register<ChatComposer, string>(nameof(Value), "", defaultBindingMode: BindingMode.TwoWay, coerce: (_, v) => v ?? "");
    public static readonly StyledProperty<bool> FormatsProperty = AvaloniaProperty.Register<ChatComposer, bool>(nameof(Formats));
    public static readonly StyledProperty<bool> CanAttachProperty = AvaloniaProperty.Register<ChatComposer, bool>(nameof(CanAttach));
    public static readonly StyledProperty<bool> IsCompactProperty = AvaloniaProperty.Register<ChatComposer, bool>(nameof(IsCompact));
    public static readonly StyledProperty<bool> ShowsSendProperty = AvaloniaProperty.Register<ChatComposer, bool>(nameof(ShowsSend), true);
    public static readonly StyledProperty<string?> HintProperty = AvaloniaProperty.Register<ChatComposer, string?>(nameof(Hint));
    public static readonly StyledProperty<ChatAttachments?> AttachmentsProperty = AvaloniaProperty.Register<ChatComposer, ChatAttachments?>(nameof(Attachments));
    public static readonly StyledProperty<EmoteSet?> EmotesProperty = AvaloniaProperty.Register<ChatComposer, EmoteSet?>(nameof(Emotes));
    public static readonly StyledProperty<ICommand?> SendProperty = AvaloniaProperty.Register<ChatComposer, ICommand?>(nameof(Send));
    public static readonly StyledProperty<Func<string, Task<IReadOnlyList<OnlineCharacter>>>?> FindPeopleProperty =
        AvaloniaProperty.Register<ChatComposer, Func<string, Task<IReadOnlyList<OnlineCharacter>>>?>(nameof(FindPeople));

    /// <summary>Whether the row of formatting shows, the same for every box and kept for as long as the app runs.</summary>
    private static bool _showsFormatting = true;
    private static event Action? FormattingToggled;

    private Flyout? _emojis;
    private ReactionPicker? _picker;
    private Window? _window;

    public ChatComposer()
    {
        InitializeComponent();
        Bind(ChatBox.ValueProperty, Writing, ValueProperty);
        Suggestions.Target = Writing;
        EmoteOpener.Target = Writing;
        Writing.Submitted    += Submit;
        Writing.TextChanged  += (_, _) => Say("");
        Formatting.Anchor     = Frame;
        Formatting.Box        = Writing;
        Table.Box             = Writing;
        Table.Submitted      += Submit;
        Table.Writing        += OnTable;
        Writing.PastingFromClipboard += OnPasting;
        AddHandler(KeyDownEvent, OnKeyFirst, RoutingStrategies.Tunnel);
        Lay();
    }

    private void Bind(AvaloniaProperty to, Control on, AvaloniaProperty from) => on.Bind(to, new Binding(from.Name) { Source = this, Mode = BindingMode.TwoWay });

    /// <summary>The box itself.</summary>
    public ChatBox Box => Writing;

    /// <summary>What is written, as it is sent.</summary>
    public string Value { get => GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public bool Formats { get => GetValue(FormatsProperty); set => SetValue(FormatsProperty, value); }
    public bool CanAttach { get => GetValue(CanAttachProperty); set => SetValue(CanAttachProperty, value); }

    /// <summary>With the icons beside the box, for a panel.</summary>
    public bool IsCompact { get => GetValue(IsCompactProperty); set => SetValue(IsCompactProperty, value); }
    public bool ShowsSend { get => GetValue(ShowsSendProperty); set => SetValue(ShowsSendProperty, value); }
    public string? Hint { get => GetValue(HintProperty); set => SetValue(HintProperty, value); }
    public ChatAttachments? Attachments { get => GetValue(AttachmentsProperty); set => SetValue(AttachmentsProperty, value); }
    public EmoteSet? Emotes { get => GetValue(EmotesProperty); set => SetValue(EmotesProperty, value); }
    public ICommand? Send { get => GetValue(SendProperty); set => SetValue(SendProperty, value); }

    /// <summary>Finds people by the part of a name typed after an @. Null where nobody can be named.</summary>
    public Func<string, Task<IReadOnlyList<OnlineCharacter>>>? FindPeople { get => GetValue(FindPeopleProperty); set => SetValue(FindPeopleProperty, value); }

    /// <summary>Told who was chosen by name.</summary>
    public Action<OnlineCharacter>? PersonChosen { get => Suggestions.Chosen; set => Suggestions.Chosen = value; }

    /// <summary>A key before the box has it, unless choosing from a list used it.</summary>
    public event EventHandler<KeyEventArgs>? KeyFirst;

    /// <summary>Enter was pressed, or Send.</summary>
    public event Action? Submitted;

    public void Write()
    {
        Writing.Focus();
        Writing.CaretIndex = Writing.Text?.Length ?? 0;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (Writing is null) return;   // While it is being made.
        if (change.Property == AttachmentsProperty)
        {
            if (change.GetOldValue<ChatAttachments?>() is { } was) was.Files.CollectionChanged -= OnFilesChanged;
            if (Attachments is { } now) now.Files.CollectionChanged += OnFilesChanged;
            Files.ItemsSource = Attachments?.Files;
            Say("");
            Lay();
        }
        else if (change.Property == SendProperty)
        {
            if (change.GetOldValue<ICommand?>() is { } was) was.CanExecuteChanged -= OnCanSend;
            if (Send is { } now) now.CanExecuteChanged += OnCanSend;
            OnCanSend(null, EventArgs.Empty);
        }
        else if (change.Property == FormatsProperty || change.Property == CanAttachProperty || change.Property == IsCompactProperty || change.Property == ShowsSendProperty
            || change.Property == HintProperty || change.Property == EmotesProperty || change.Property == FindPeopleProperty) Lay();
    }

    private void OnCanSend(object? sender, EventArgs e) => SendButton.IsEnabled = Send?.CanExecute(null) ?? true;

    private void Lay()
    {
        var emotes = Emotes is { IsEmpty: false };
        Writing.Formats          = Formats;
        Writing.WritesEmojis     = !emotes;   // Its own codes are written with colons too.
        Writing.PlaceholderText  = Hint;
        EmoteOpener.Emotes       = Emotes;
        Suggestions.Find         = FindPeople;
        Formatting.IsVisible     = Formats && !IsCompact && _showsFormatting;
        FormattingButton.IsVisible = Formats && !IsCompact;
        FormattingButton.Classes.Set("on", _showsFormatting);
        AttachButton.IsVisible   = CanAttach && Attachments is not null;
        SendButton.IsVisible     = ShowsSend;
        Files.IsVisible          = Attachments is { Any: true };
        DockPanel.SetDock(Icons, IsCompact ? Dock.Right : Dock.Bottom);
        Icons.VerticalAlignment  = Avalonia.Layout.VerticalAlignment.Bottom;
        Writing.Padding          = IsCompact ? new Thickness(8, 7) : new Thickness(10, 6);
        Formatting.ShowLooks();
        EnterChoice.IsVisible    = !IsCompact && !Formatting.IsVisible;   // In the row of formatting where there is one.
        ShowSendTip();
    }

    private void ShowSendTip() => ToolTip.SetTip(SendButton, EnterKey.Breaks ? EveChatText.SendTipBreaks : EveChatText.SendTip);

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        FormattingToggled += Lay;
        EnterKey.Changed  += ShowSendTip;
        // ⚠️ A flyout is a topmost window of its own: left open, it would sit over the next program.
        _window = TopLevel.GetTopLevel(this) as Window;
        if (_window is not null) _window.Deactivated += OnWindowDeactivated;
        Lay();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        FormattingToggled -= Lay;
        EnterKey.Changed  -= ShowSendTip;
        if (_window is not null) _window.Deactivated -= OnWindowDeactivated;
        _window = null;
        OnWindowDeactivated(null, EventArgs.Empty);
    }

    private void OnWindowDeactivated(object? sender, EventArgs e) => _emojis?.Hide();

    private void OnKeyFirst(object? sender, KeyEventArgs e)
    {
        // Choosing from a list comes first: Enter there picks one.
        if (Suggestions.HandleKey(e) || EmoteOpener.HandleKey(e) || Table.HandleKey(e)) return;
        KeyFirst?.Invoke(this, e);
    }

    /// <summary>The cell of a table that is written in, which everything around the box is for then, or the box again.</summary>
    private void OnTable(ChatBox? cell)
    {
        var now = cell ?? Writing;
        if (Suggestions.Target == now) return;
        Formatting.Box     = Suggestions.Target = now;
        EmoteOpener.Target = now;
        // Where there is little room a table takes the place of the words around it.
        Writing.IsVisible = cell is null;
    }

    private void OnSend(object? sender, RoutedEventArgs e) => Submit();

    private void Submit()
    {
        Say("");
        if (Table.IsOpen) Table.Close();   // Without one nothing was written into.
        Submitted?.Invoke();
        if (Send is { } send && send.CanExecute(null)) send.Execute(null);
    }

    // ── Formatting ────────────────────────────────────────────────────────────

    private void OnShowFormatting(object? sender, RoutedEventArgs e)
    {
        _showsFormatting = !_showsFormatting;
        FormattingToggled?.Invoke();
        Writing.Focus();
    }

    /// <summary>A web address as it was meant: example.com is one too. Null for anything else.</summary>
    internal static string? AddressOf(string? typed)
    {
        typed = typed?.Trim() ?? "";
        if (typed.Length == 0 || typed.Any(char.IsWhiteSpace)) return null;
        if (!typed.Contains("://", StringComparison.Ordinal)) typed = "https://" + typed;
        return Uri.TryCreate(typed, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && uri.Host.Contains('.') ? typed : null;
    }

    // ── Emojis ────────────────────────────────────────────────────────────────

    private void OnEmoji(object? sender, RoutedEventArgs e)
    {
        if (_emojis is null)
        {
            _picker = new ReactionPicker();
            _emojis = new Flyout { Content = _picker, Placement = PlacementMode.TopEdgeAlignedLeft };
            _picker.Picked += emoji => { _emojis.Hide(); Suggestions.Target!.Insert(emoji); };
        }
        _picker!.Reset();
        _emojis.ShowAt(EmojiButton);
    }

    // ── Files ─────────────────────────────────────────────────────────────────

    private void OnFilesChanged(object? sender, NotifyCollectionChangedEventArgs e) => Files.IsVisible = Attachments is { Any: true };

    private void Say(string problem) { Problem.Text = problem; Problem.IsVisible = problem.Length > 0; }

    private void OnRemoveFile(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: ChatAttachment file }) Attachments?.Files.Remove(file);
        Say("");
        Writing.Focus();
    }

    private async void OnAttach(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is not { } top) return;
        try { await AddAsync(await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { AllowMultiple = true })); }
        catch (Exception ex) when (IsFileTrouble(ex)) { Say(ex.Message); }
        Writing.Focus();
    }

    /// <summary>A file that has gone, may not be read, or is on a drive that does not answer.</summary>
    internal static bool IsFileTrouble(Exception e) => e is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException;

    private async Task AddAsync(IEnumerable<IStorageFile> files)
    {
        Say("");
        foreach (var file in files)
        {
            var size = (long)((await file.GetBasicPropertiesAsync()).Size ?? 0);
            Add(new ChatAttachment(file.Name, size, file.OpenReadAsync, await LookAsync(file, size)));
        }
    }

    /// <summary>Puts a file with the message, if the conversation takes it.</summary>
    public void Add(ChatAttachment file)
    {
        if (Attachments?.Add(file) is { Length: > 0 } refused) Say(refused);
    }

    private const long MostLookedAt = 40 * 1024 * 1024;

    private static async Task<Bitmap?> LookAsync(IStorageFile file, long size)
    {
        if (size > MostLookedAt || Path.GetExtension(file.Name).ToLowerInvariant() is not (".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".bmp")) return null;
        try
        {
            await using var content = await file.OpenReadAsync();
            return await Task.Run(() => Bitmap.DecodeToHeight(content, 128));
        }
        catch (Exception e) when (IsFileTrouble(e) || e is ArgumentException)
        {
            return null;   // Named like a picture, but none.
        }
    }

    private async void OnPasting(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
        e.Handled = true;   // ⚠️ Decided before looking, as the looking waits: text goes in below.
        try
        {
            if (AttachButton.IsVisible)
            {
                if (await clipboard.TryGetFilesAsync() is { Length: > 0 } items) { await AddAsync(items.OfType<IStorageFile>()); return; }

                // ⚠️ Text first when there is any: a spreadsheet's copied cells come with a picture of them too, and
                // are meant as text. A screenshot, or a browser's Copy image, has none.
                if (string.IsNullOrEmpty(await clipboard.TryGetTextAsync()) && await clipboard.TryGetBitmapAsync() is { } copied)
                {
                    using var bitmap = copied;
                    using var png = new MemoryStream();
                    bitmap.Save(png, PngBitmapEncoderOptions.Default);
                    var bytes = png.ToArray();
                    var name  = string.Format(CultureInfo.InvariantCulture, EveChatText.PastedPicture, AppClock.LocalDateTime.ToString("yyyy-MM-dd HHmmss", CultureInfo.InvariantCulture)) + ".png";
                    png.Position = 0;
                    Say("");
                    Add(new ChatAttachment(name, bytes.Length, () => Task.FromResult<Stream>(new MemoryStream(bytes)), Bitmap.DecodeToHeight(png, 128)));
                    return;
                }
            }
            if (await clipboard.TryGetTextAsync() is { Length: > 0 } text) Writing.PutCopied(text);
        }
        catch (Exception ex) when (IsFileTrouble(ex))
        {
            Say(ex.Message);
        }
    }
}
