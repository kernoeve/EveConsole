using System.Collections.ObjectModel;
using EveConsole.Localization;
using EveConsole.Services;
using EveConsole.Services.Online;
using ReactiveUI.Reactive;

namespace EveConsole.ViewModels;

/// <summary>A group that may add to a folder, or may not.</summary>
public sealed class FolderGroupVm(OnlineGroup group, bool chosen, Action changed) : ReactiveObject
{
    public string Id   { get; } = group.Id;
    public string Name { get; } = GroupVm.NameOf(new GroupName(group.Id, group.Name));

    private bool _isChosen = chosen;
    public bool IsChosen { get => _isChosen; set { this.RaiseAndSetIfChanged(ref _isChosen, value); changed(); } }
}

/// <summary>
/// A folder being made or changed: its name, what it is inside, and who may add to it.
///
/// <para>A folder that says nothing about who may add goes by the one above, and one at the top by the
/// root, where only admins may.</para>
/// </summary>
public sealed class FolderEditViewModel : ReactiveObject
{
    private const string Above = "";

    private readonly OnlineFolder? _was;

    public FolderEditViewModel(OnlineFolder? was, string? parentId, IReadOnlyList<OnlineFolder> folders, IReadOnlyList<OnlineGroup> groups)
    {
        _was  = was;
        _name = was?.Name ?? "";
        Heading = was is null ? CommunityText.NewFolder : CommunityText.EditFolder;

        // Not inside itself, nor inside anything in it.
        var paths  = FolderPaths.Of(folders);
        Parents = [new FolderChoice(null, CommunityText.TopLevel),
                   .. paths.Where(p => p.Folder.Id != was?.Id && (was is null || !IsInside(p.Folder, was.Id, folders))).Select(p => new FolderChoice(p.Folder.Id, p.Path))];
        _parent = Parents.FirstOrDefault(p => p.Id == parentId) ?? Parents[0];

        // Admins may add everywhere, so they are not a choice.
        Groups = [.. groups.Where(g => g.Id != OnlineGroup.AdminsId)
                           .Select(g => new FolderGroupVm(g, was?.Own.Groups.Contains(g.Id) == true, () => this.RaisePropertyChanged(nameof(CanSave))))];
        _add        = Adds.First(a => a.Value == (was?.Own.Add ?? Above));
        _sharedEdit = SharedEdits.First(s => s.Value == was?.Own.SharedEdit);
    }

    private static bool IsInside(OnlineFolder folder, string id, IReadOnlyList<OnlineFolder> folders)
    {
        var steps = 0;
        for (var at = folder; at?.ParentId is { } above && steps++ < folders.Count; at = folders.FirstOrDefault(f => f.Id == above))
            if (above == id) return true;
        return false;
    }

    public string Heading { get; }

    private string _name;
    public string Name { get => _name; set { this.RaiseAndSetIfChanged(ref _name, value ?? ""); this.RaisePropertyChanged(nameof(CanSave)); } }

    public IReadOnlyList<FolderChoice> Parents { get; }
    private FolderChoice _parent;
    public FolderChoice Parent
    {
        get => _parent;
        set { if (value is null) { this.RaisePropertyChanged(); return; } this.RaiseAndSetIfChanged(ref _parent, value); }
    }

    public IReadOnlyList<Choice<string>> Adds { get; } =
    [
        new(Above,              CommunityText.AddAsAbove),
        new(FolderAdd.Everyone, CommunityText.AddEveryone),
        new(FolderAdd.Groups,   CommunityText.AddGroups),
        new(FolderAdd.Admins,   CommunityText.AddAdmins),
    ];
    private Choice<string> _add;
    public Choice<string> Add
    {
        get => _add;
        set
        {
            if (value is null) { this.RaisePropertyChanged(); return; }
            this.RaiseAndSetIfChanged(ref _add, value);
            this.RaisePropertyChanged(nameof(IsByGroup));
            this.RaisePropertyChanged(nameof(CanSave));
        }
    }

    public bool IsByGroup => Add.Value == FolderAdd.Groups;
    public ObservableCollection<FolderGroupVm> Groups { get; }

    public IReadOnlyList<Choice<bool?>> SharedEdits { get; } =
    [
        new(null,  CommunityText.EditAsAbove),
        new(false, CommunityText.EditAuthor),
        new(true,  CommunityText.EditShared),
    ];
    private Choice<bool?> _sharedEdit;
    public Choice<bool?> SharedEdit
    {
        get => _sharedEdit;
        set { if (value is null) { this.RaisePropertyChanged(); return; } this.RaiseAndSetIfChanged(ref _sharedEdit, value); }
    }

    public bool CanSave => Name.Trim().Length > 0 && (!IsByGroup || Groups.Any(g => g.IsChosen));

    public FolderSet Result => new(Name.Trim(), Parent.Id, _was?.Position ?? 0, Add.Value.Length == 0 ? null : Add.Value,
        IsByGroup ? [.. Groups.Where(g => g.IsChosen).Select(g => g.Id)] : [], SharedEdit.Value);
}
