using System.Collections.ObjectModel;
using System.Globalization;
using System.Reactive;
using EveConsole.Localization;
using EveConsole.Services;
using EveConsole.Services.Online;
using ReactiveUI.Reactive;

namespace EveConsole.ViewModels;

/// <summary>Somebody in a group, or a corporation or alliance whose members all are.</summary>
public sealed class GroupMemberVm(GroupMember member, string name, Action<GroupMember> remove)
{
    public GroupMember Member { get; } = member;
    public string Name { get; } = name;
    public string Kind { get; } = GroupsViewModel.Kinds.FirstOrDefault(k => k.Value == member.Kind)?.Label ?? member.Kind;
    public ReactiveCommand<Unit, Unit> RemoveCommand { get; } = ReactiveCommand.Create(() => remove(member));
}

/// <summary>One of a server's groups, in the list of them.</summary>
public sealed class GroupVm(OnlineGroup group)
{
    public OnlineGroup Group { get; } = group;
    public string Name { get; } = NameOf(new GroupName(group.Id, group.Name));
    public bool MayRename => !Group.BuiltIn;

    /// <summary>What a group is called here: the two that are always there are named in the interface's language.</summary>
    public static string NameOf(GroupName group) => group.Id switch
    {
        OnlineGroup.MembersId => CommunityText.GroupMembers,
        OnlineGroup.AdminsId  => CommunityText.GroupAdmins,
        _                     => group.Name,
    };
}

/// <summary>
/// The groups of a server, for whoever runs it: who may sign in, who its admins are, and lists of its
/// own such as a corporation's leadership, which folders can be left to.
///
/// <para>Each change is saved as it is made.</para>
/// </summary>
public sealed class GroupsViewModel : ReactiveObject
{
    private readonly ServerConnection _on;
    private readonly GroupDirectory _directory;
    private int _shown;   // Goes up with each group shown: names that come for an earlier one are dropped.

    public GroupsViewModel(ServerConnection on, GroupDirectory directory)
    {
        _on        = on;
        _directory = directory;
        Heading    = string.Format(CultureInfo.CurrentCulture, CommunityText.GroupsOn, ServerChoices.Label(on.Server));
        _kind      = Kinds[0];

        var custom = this.WhenAnyValue(x => x.Selected, g => g?.MayRename == true);
        AddMemberCommand   = ReactiveCommand.CreateFromTask(AddMemberAsync, this.WhenAnyValue(x => x.MemberName, x => x.Selected, (name, group) => name.Trim().Length > 0 && group is not null));
        NewGroupCommand    = ReactiveCommand.CreateFromTask(NewGroupAsync, this.WhenAnyValue(x => x.NewName, name => name.Trim().Length > 0));
        DeleteGroupCommand = ReactiveCommand.CreateFromTask(DeleteGroupAsync, custom);
    }

    public ReactiveCommand<Unit, Unit> AddMemberCommand   { get; }
    public ReactiveCommand<Unit, Unit> NewGroupCommand    { get; }
    public ReactiveCommand<Unit, Unit> DeleteGroupCommand { get; }

    /// <summary>Asks a yes or no. Set by the window.</summary>
    public Func<string, Task<bool>>? Confirm { get; set; }

    public static IReadOnlyList<Choice<string>> Kinds { get; } =
    [
        new(GroupMemberKind.Character,   CommunityText.KindCharacter),
        new(GroupMemberKind.Corporation, CommunityText.KindCorporation),
        new(GroupMemberKind.Alliance,    CommunityText.KindAlliance),
    ];

    public string Heading { get; }
    public ObservableCollection<GroupVm> Groups { get; } = [];
    public ObservableCollection<GroupMemberVm> Members { get; } = [];

    private GroupVm? _selected;
    public GroupVm? Selected
    {
        get => _selected;
        set
        {
            this.RaiseAndSetIfChanged(ref _selected, value);
            this.RaisePropertyChanged(nameof(About));
            _ = ShowMembersAsync();
        }
    }

    /// <summary>What being in the group means.</summary>
    public string About => Selected?.Group.Id switch
    {
        null                  => "",
        OnlineGroup.MembersId => _on.Server.Open ? CommunityText.AboutMembersOpen : CommunityText.AboutMembers,
        OnlineGroup.AdminsId  => CommunityText.AboutAdmins,
        _                     => CommunityText.AboutGroup,
    };

    private Choice<string> _kind;
    public Choice<string> Kind
    {
        get => _kind;
        set { if (value is null) { this.RaisePropertyChanged(); return; } this.RaiseAndSetIfChanged(ref _kind, value); }
    }

    private string _memberName = "";
    public string MemberName { get => _memberName; set => this.RaiseAndSetIfChanged(ref _memberName, value ?? ""); }

    private string _newName = "";
    public string NewName { get => _newName; set => this.RaiseAndSetIfChanged(ref _newName, value ?? ""); }

    private string _status = "";
    public string Status { get => _status; private set => this.RaiseAndSetIfChanged(ref _status, value); }

    public Task LoadAsync() => LoadAsync(Selected?.Group.Id);

    private async Task LoadAsync(string? choose)
    {
        var answer = await _on.Community.GroupsAsync();
        if (answer.Value is not { } list) { Status = answer.Error ?? ""; return; }
        Groups.Clear();
        foreach (var g in list.Groups.OrderBy(g => g.BuiltIn ? 0 : 1).ThenBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase)) Groups.Add(new GroupVm(g));
        Selected = Groups.FirstOrDefault(g => g.Group.Id == choose) ?? Groups.FirstOrDefault();
    }

    private async Task ShowMembersAsync()
    {
        var mine = ++_shown;
        Members.Clear();
        if (Selected is not { Group.Members: { Count: > 0 } members }) return;
        var names = await _directory.NamesAsync([.. members.Select(m => m.Id)]);
        if (mine != _shown) return;
        foreach (var m in members.OrderBy(m => m.Kind, StringComparer.Ordinal).ThenBy(m => names.GetValueOrDefault(m.Id), StringComparer.CurrentCultureIgnoreCase))
            Members.Add(new GroupMemberVm(m, names.GetValueOrDefault(m.Id) ?? m.Id.ToString(CultureInfo.InvariantCulture), who => _ = RemoveMemberAsync(who)));
    }

    private async Task AddMemberAsync()
    {
        if (Selected is not { Group: { } group }) return;
        var kind = Kind.Value;
        if (await _directory.FindAsync(MemberName, kind) is not var (id, _)) { Status = string.Format(CultureInfo.CurrentCulture, CommunityText.MemberNotFound, MemberName.Trim()); return; }
        var member = new GroupMember(kind, id);
        if (group.Members.Contains(member) || await SaveAsync(group, [.. group.Members, member])) MemberName = "";
    }

    private async Task RemoveMemberAsync(GroupMember who)
    {
        if (Selected is { Group: { } group }) await SaveAsync(group, [.. group.Members.Where(m => m != who)]);
    }

    private async Task<bool> SaveAsync(OnlineGroup group, IReadOnlyList<GroupMember> members)
    {
        var saved = await _on.Community.SaveGroupAsync(group.Id, new GroupSet(group.Name, members));
        Status = saved.Error ?? "";
        if (saved.Ok) await LoadAsync(group.Id);
        return saved.Ok;
    }

    private async Task NewGroupAsync()
    {
        var made = await _on.Community.SaveGroupAsync(null, new GroupSet(NewName.Trim(), []));
        Status = made.Error ?? "";
        if (made.Value is not { } group) return;
        NewName = "";
        await LoadAsync(group.Id);
    }

    private async Task DeleteGroupAsync()
    {
        if (Selected is not { MayRename: true } chosen || Confirm is null) return;
        if (!await Confirm(string.Format(CultureInfo.CurrentCulture, CommunityText.ConfirmDeleteGroup, chosen.Name))) return;
        var gone = await _on.Community.RemoveGroupAsync(chosen.Group.Id);
        Status = gone.Error ?? "";
        if (gone.Ok) await LoadAsync(null);
    }
}
