using System.Collections.ObjectModel;
using Avalonia.Media.Imaging;
using EveConsole.Companion;
using EveConsole.Localization;

namespace EveConsole.Mobile;

/// <summary>Told when it is looked at and when not: nothing is asked for a screen nobody sees.</summary>
public interface IShown
{
    void InFront(bool yes);
}

/// <summary>What every screen made of the PC's rows has: a name, a list, and perhaps something to choose, find or write.</summary>
public abstract class PageViewModel : Observable, IShown
{
    protected PageViewModel(PhoneViewModel app)
    {
        App     = app;
        Back    = new(() => { app.Back(); });
        Refresh = new(() => RefreshAsync(true));
        Finding = new(() => IsFinding = !IsFinding);
        Send    = new(SendAsync);
        StartOver = new(() => app.Forget(""));
    }

    protected PhoneViewModel App { get; }
    public Tap Back      { get; }
    public Tap Refresh   { get; }
    public Tap Finding   { get; }
    public Tap Send      { get; }
    public Tap StartOver { get; }

    private string _title = "";
    public string Title { get => _title; protected set => Set(ref _title, value); }

    /// <summary>It was opened from another screen, and there is a way back on it.</summary>
    public bool HasBack { get; init; }
    public virtual bool CanRefresh => true;

    private string _status = "";
    public string Status { get => _status; protected set { if (Set(ref _status, value)) Changed(nameof(HasStatus)); } }
    public bool HasStatus => _status.Length > 0;

    private string _warning = "";
    /// <summary>What is in the way of anything newer. ⚠️ What is on screen stays there, and says how old it is.</summary>
    public string Warning { get => _warning; protected set => Set(ref _warning, value); }

    private bool _isRemoved;
    public bool IsRemoved { get => _isRemoved; protected set => Set(ref _isRemoved, value); }

    private bool _isLoading;
    public bool IsLoading { get => _isLoading; protected set => Set(ref _isLoading, value); }

    private string _note = "";
    public string Note { get => _note; protected set => Set(ref _note, value); }

    private string _empty = "";
    /// <summary>In place of the list.</summary>
    public string Empty { get => _empty; protected set => Set(ref _empty, value); }

    public ObservableCollection<IItem> Items { get; } = [];
    public ObservableCollection<ChoiceVm> Choices { get; } = [];
    /// <summary>As buttons side by side. ⚠️ More than fit on a phone are picked from a list instead: see <see cref="Picks"/>.</summary>
    public bool HasChoices => Choices.Count is > 0 and <= MostChoices;
    protected const int MostChoices = 7;
    public ObservableCollection<PickVm> Picks { get; } = [];
    public bool HasPicks => Picks.Count > 0;

    /// <summary>How far down it was, for when it is come back to. The view's.</summary>
    internal double Offset { get; set; }
    private bool _fromEnd;
    public bool FromEnd { get => _fromEnd; protected set => Set(ref _fromEnd, value); }
    /// <summary>Of a conversation: its end is what is looked at, and stays so as more is said. The view's.</summary>
    internal bool IsAtEnd { get; set; } = true;

    // ── Finding ──────────────────────────────────────────────────────────────

    private bool _canFind;
    public bool CanFind { get => _canFind; protected set => Set(ref _canFind, value); }

    private bool _isFinding;
    public bool IsFinding { get => _isFinding; set { if (Set(ref _isFinding, value) && !value) FindText = ""; } }

    private string _findText = "";
    public string FindText { get => _findText; set { if (Set(ref _findText, value ?? "")) Found(); } }
    protected virtual void Found() { }

    // ── Writing ──────────────────────────────────────────────────────────────

    private ScreenWrite? _write;
    public ScreenWrite? Write { get => _write; protected set { if (Set(ref _write, value)) Changed(nameof(CanWrite)); } }
    public bool CanWrite => _write is not null;

    private string _written = "";
    public string Written { get => _written; set => Set(ref _written, value ?? ""); }

    protected virtual Task SendAsync() => Task.CompletedTask;

    // ── What the rest do ─────────────────────────────────────────────────────

    /// <param name="fresh">Asked for by hand.</param>
    public virtual Task RefreshAsync(bool fresh = false) => Task.CompletedTask;
    public virtual void InFront(bool yes) { }
    internal virtual void Open(ScreenRow row) { }
    internal virtual Task<Bitmap?> PictureAsync(ScreenImage image, bool whole) => Task.FromResult<Bitmap?>(null);
    internal void Look(ScreenImage image, Bitmap? small) => App.Push(new PictureViewModel(App, small, () => PictureAsync(image, whole: true)));
    internal abstract Task<bool> ActAsync(string on, RowAction action);

    protected void Fail(CompanionException ex)
    {
        IsRemoved = ex.Problem == CompanionProblem.Removed;
        Warning   = App.ProblemNow(ex.Problem);
    }

    /// <summary>Makes the list these sections, leaving alone what has not changed: the screen does not jump under the reader's thumb.</summary>
    protected void Show(IEnumerable<ScreenSection> sections)
    {
        var made = ItemMaker.Of(sections, this);
        for (var i = 0; i < made.Count; i++)
        {
            if (i >= Items.Count) Items.Add(made[i].Make());
            else if (Items[i].Signature != made[i].Signature) Items[i] = made[i].Make();
        }
        while (Items.Count > made.Count) Items.RemoveAt(Items.Count - 1);
    }

    /// <summary>What counts down, a moment later.</summary>
    protected void CountDown()
    {
        foreach (var item in Items) (item as RowVm)?.CountDown();
    }
}

/// <summary>What is picked, on a button that opens the list of what there is.</summary>
/// <param name="name">What it is that is picked, or "" where that goes without saying.</param>
public sealed class PickVm(string name, string? picked, Action open)
{
    public string Name    { get; } = name;
    public bool   HasName => Name.Length > 0;
    public string Picked  { get; } = picked ?? MobileText.PickOne;
    public Tap    Open    { get; } = new(open);
}

/// <summary>A list to pick one from, with something to find it by.</summary>
public sealed class PickViewModel : PageViewModel
{
    private const string Tick = "✓";
    private readonly IReadOnlyList<ScreenSection> _all;
    private readonly Action<ScreenChoice> _pick;

    public PickViewModel(PhoneViewModel app, string title, IReadOnlyList<ScreenChoice> options, string? picked, Action<ScreenChoice> pick) : base(app)
    {
        (Title, HasBack, _pick) = (title, true, pick);
        _all = [.. options.GroupBy(o => o.Group ?? "").Select(g => new ScreenSection(g.Key, [.. g.Select(o => new ScreenRow(o.Name, Value: o.Id == picked ? Tick : null, Id: o.Id, Opens: o.Id))]))];
        IsFinding = options.Count > MostChoices;
        List();
    }

    public override bool CanRefresh => false;
    protected override void Found() => List();

    private void List()
    {
        List<ScreenSection> found = [.. ItemMaker.With(_all, FindText)];
        Show(found);
        Empty = found.Count > 0 ? "" : MobileText.NothingFound;
    }

    internal override void Open(ScreenRow row)
    {
        _pick(new(row.Opens!, row.Title));
        App.Back();
    }

    internal override Task<bool> ActAsync(string on, RowAction action) => Task.FromResult(false);
}

public sealed class ChoiceVm : Observable
{
    public ChoiceVm(string id, string name, Func<ChoiceVm, Task> choose)
    {
        Id     = id;
        _name  = name;
        Choose = new(() => choose(this));
    }

    public string Id     { get; }
    public Tap    Choose { get; }

    private string _name;
    public string Name { get => _name; set => Set(ref _name, value); }

    private bool _isChosen;
    public bool IsChosen { get => _isChosen; set => Set(ref _isChosen, value); }
}
