using System.Collections.ObjectModel;
using System.Globalization;
using EveConsole.Localization;
using EveConsole.Services;
using EveConsole.Services.Online;

namespace EveConsole.ViewModels;

/// <summary>The servers signed in to, as a screen offers them.</summary>
internal static class ServerChoices
{
    /// <summary>
    /// A server's name with its address.
    ///
    /// <para>⚠️ Always both, except for eveconsole.com's: a server says its own name, and could say
    /// anybody's.</para>
    /// </summary>
    public static string Label(OnlineServer server) => server.IsEveConsole ? server.Name : $"{server.Name} ({server.Host})";

    /// <summary>Who can read what is posted there.</summary>
    public static string ReadersOf(OnlineServer? server) => server is null or { IsEveConsole: true }
        ? CommunityText.EverybodyNote
        : string.Format(CultureInfo.CurrentCulture, CommunityText.ServerReadersNote, Label(server));

    /// <summary>Lists them, and leaves the list alone when they are the ones in it: a choice made in it stays. Whether it changed.</summary>
    public static bool Fill(ObservableCollection<Choice<ServerConnection>> list, IReadOnlyList<ServerConnection> servers)
    {
        if (list.Select(c => c.Value).SequenceEqual(servers)) return false;
        list.Clear();
        foreach (var s in servers) list.Add(new Choice<ServerConnection>(s, Label(s.Server)));
        return true;
    }
}

/// <summary>Folders in the order a tree shows them, each with its path.</summary>
internal static class FolderPaths
{
    public static IReadOnlyList<(OnlineFolder Folder, string Path)> Of(IReadOnlyList<OnlineFolder> folders)
    {
        var inside = folders.ToLookup(f => f.ParentId ?? "");
        var paths  = new List<(OnlineFolder, string)>();
        void Walk(string parent, string path)
        {
            foreach (var f in Sorted(inside[parent]))
            {
                var here = path + f.Name;
                paths.Add((f, here));
                Walk(f.Id, here + " / ");
            }
        }
        Walk("", "");
        return paths;
    }

    public static IEnumerable<OnlineFolder> Sorted(IEnumerable<OnlineFolder> folders) =>
        folders.OrderBy(f => f.Position).ThenBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase);
}
