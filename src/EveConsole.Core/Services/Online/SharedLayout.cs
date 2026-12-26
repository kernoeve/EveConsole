using System.Text;
using EveConsole.Services.ClientLayouts;

namespace EveConsole.Services.Online;

/// <summary>
/// A client layout as it is shared with everybody: its file, less what names its owner's own places.
///
/// <para>⚠️ A file a person hands to a friend names the Mumble servers and chat rooms its controls
/// show, by address, and the web pages in its containers. Shared with everybody, that would publish where
/// somebody's corporation talks and what it reads. So each goes, and whoever takes the layout picks their own. The names given to panels stay, as part of
/// the layout: the person sharing is told so.</para>
/// </summary>
public static class SharedLayout
{
    public static async Task<string> WriteAsync(string name, LayoutArea root, CancellationToken ct = default)
    {
        // A copy: the layout on screen keeps what it has.
        var shared = ClientLayoutJson.Read(ClientLayoutJson.Write(root));
        foreach (var (_, _, _, options) in ClientLayoutEditing.Controls(shared))
        {
            if (options is null) continue;
            options.MumbleServerId = null;
            options.GroupChatRoom  = null;
            foreach (var tool in options.ContainerTools ?? []) tool.Layout = null;
            options.ContainerTools?.RemoveAll(t => t.ToolId == PanelControls.WebPageTool);
        }

        using var stream = new MemoryStream();
        await ClientLayoutFile.WriteAsync(stream, name, shared, [], ct).ConfigureAwait(false);
        return Encoding.UTF8.GetString(stream.ToArray());
    }
}
