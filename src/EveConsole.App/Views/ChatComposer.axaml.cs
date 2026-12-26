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

    private Flyout? _emojis, _link;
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
        Writing.LooksChanged += ShowLooks;
        Writing.LinkWanted   += AskLink;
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
        ShowLooks();
    }

    private void ShowLooks()
    {
        if (!Formatting.IsVisible) return;
        var (style, kind) = (Writing.StyleHere, Writing.KindHere);
        foreach (var (button, on) in new[]
        {
            (BoldButton, style.HasFlag(ChatStyle.Bold)), (ItalicButton, style.HasFlag(ChatStyle.Italic)), (UnderlineButton, style.HasFlag(ChatStyle.Underline)), (StrikeButton, style.HasFlag(ChatStyle.Strike)),
            (CodeButton, style.HasFlag(ChatStyle.Code)), (BlockButton, style.HasFlag(ChatStyle.Block)), (LinkButton, Writing.LinkHere.Url.Length > 0),
            (NumbersButton, kind == ChatLineKind.Numbers), (BulletsButton, kind == ChatLineKind.Bullets), (QuoteButton, kind == ChatLineKind.Quote),
        }) button.Classes.Set("on", on);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        FormattingToggled += Lay;
        // ⚠️ A flyout is a topmost window of its own: left open, it would sit over the next program.
        _window = TopLevel.GetTopLevel(this) as Window;
        if (_window is not null) _window.Deactivated += OnWindowDeactivated;
        Lay();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        FormattingToggled -= Lay;
        if (_window is not null) _window.Deactivated -= OnWindowDeactivated;
        _window = null;
        OnWindowDeactivated(null, EventArgs.Empty);
    }

    private void OnWindowDeactivated(object? sender, EventArgs e) { _emojis?.Hide(); _link?.Hide(); }

    private void OnKeyFirst(object? sender, KeyEventArgs e)
    {
        // Choosing from a list comes first: Enter there picks one.
        if (Suggestions.HandleKey(e) || EmoteOpener.HandleKey(e)) return;
        KeyFirst?.Invoke(this, e);
    }

    private void OnSend(object? sender, RoutedEventArgs e) => Submit();

    private void Submit()
    {
        Say("");
        Submitted?.Invoke();
        if (Send is { } send && send.CanExecute(null)) send.Execute(null);
    }

    // ── Formatting ────────────────────────────────────────────────────────────

    private void OnBold(object? sender, RoutedEventArgs e) => Writing.Toggle(ChatStyle.Bold);
    private void OnItalic(object? sender, RoutedEventArgs e) => Writing.Toggle(ChatStyle.Italic);
    private void OnUnderline(object? sender, RoutedEventArgs e) => Writing.Toggle(ChatStyle.Underline);
    private void OnStrike(object? sender, RoutedEventArgs e) => Writing.Toggle(ChatStyle.Strike);
    private void OnCode(object? sender, RoutedEventArgs e) => Writing.Toggle(ChatStyle.Code);
    private void OnBlock(object? sender, RoutedEventArgs e) => Writing.Toggle(ChatStyle.Block);
    private void OnNumbers(object? sender, RoutedEventArgs e) => Writing.Toggle(ChatLineKind.Numbers);
    private void OnBullets(object? sender, RoutedEventArgs e) => Writing.Toggle(ChatLineKind.Bullets);
    private void OnQuote(object? sender, RoutedEventArgs e) => Writing.Toggle(ChatLineKind.Quote);
    private void OnLink(object? sender, RoutedEventArgs e) => AskLink();

    private void OnShowFormatting(object? sender, RoutedEventArgs e)
    {
        _showsFormatting = !_showsFormatting;
        FormattingToggled?.Invoke();
        Writing.Focus();
    }

    private void AskLink()
    {
        var (from, to, url) = Writing.LinkHere;
        var words   = new TextBox { Text = (Writing.Text ?? "")[from..to], Width = 280 };
        var address = new TextBox { Text = url, Width = 280, PlaceholderText = "https://" };
        var save    = new Button { Content = EveChatText.LinkSave, IsDefault = true };
        var buttons = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right };
        var content = new StackPanel { Spacing = 4, Children = { new TextBlock { Text = EveChatText.LinkWords, FontSize = 11 }, words, new TextBlock { Text = EveChatText.LinkAddress, FontSize = 11, Margin = new Thickness(0, 4, 0, 0) }, address, buttons } };
        var asking  = _link = new Flyout { Content = content, Placement = PlacementMode.TopEdgeAlignedLeft };
        if (url.Length > 0)
        {
            var remove = new Button { Content = EveChatText.LinkRemove };
            remove.Click += (_, _) => { asking.Hide(); Writing.SetLink(from, to, words.Text ?? "", ""); };
            buttons.Children.Add(remove);
        }
        buttons.Children.Add(save);

        void Save()
        {
            if (AddressOf(address.Text) is not { } good) { address.Focus(); return; }
            asking.Hide();
            Writing.SetLink(from, to, words.Text?.Trim() ?? "", good);
        }
        save.Click += (_, _) => Save();
        content.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Save(); } };
        asking.Opened += (_, _) => (from == to ? words : address).Focus();
        asking.ShowAt(Frame);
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
            _picker.Picked += emoji => { _emojis.Hide(); Writing.Insert(emoji); };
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
            if (await clipboard.TryGetTextAsync() is { Length: > 0 } text) PutText(text);
        }
        catch (Exception ex) when (IsFileTrouble(ex))
        {
            Say(ex.Message);
        }
    }

    /// <summary>An address pasted over words makes a link of them, as people expect it to.</summary>
    private void PutText(string text)
    {
        var (from, to) = (Math.Min(Writing.SelectionStart, Writing.SelectionEnd), Math.Max(Writing.SelectionStart, Writing.SelectionEnd));
        if (Formats && from < to && text.Trim() is var url && url.StartsWith("http", StringComparison.OrdinalIgnoreCase) && AddressOf(url) is { } address
            && (Writing.Text ?? "")[from..to] is var words && !words.Contains('\n')) Writing.SetLink(from, to, words, address);
        else Writing.Insert(text);
    }
}
