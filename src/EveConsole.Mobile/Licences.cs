using Avalonia.Platform;
using EveConsole.Localization;

namespace EveConsole.Mobile;

/// <summary>What the app is made with, and under which licenses.</summary>
public sealed class LicencesViewModel : Observable
{
    public LicencesViewModel(PhoneViewModel app)
    {
        Back = new(() => { app.Back(); });
        TabVm Of(string title, string file) => new(file, title, Icons.Of("contract"), () => app.Push(new DocumentViewModel(app, title, file)));
        // The names of things, the same in every language.
        Documents = [Of(MobileText.Licences, "notices.txt"), Of("GNU General Public License 3", "gpl.txt"), Of(".NET: further notices", "dotnet.txt"), Of("SkiaSharp: further notices", "skiasharp.txt")];
    }

    public Tap Back { get; }
    public IReadOnlyList<TabVm> Documents { get; }
}

/// <summary>A long text that came with the app, paragraph by paragraph: only those on screen are laid out.</summary>
public sealed class DocumentViewModel(PhoneViewModel app, string title, string file) : Observable
{
    public string Title => title;
    public Tap Back { get; } = new(() => { app.Back(); });
    public IReadOnlyList<string> Lines { get; } = Read(file);

    private static List<string> Read(string file)
    {
        using var reader = new StreamReader(AssetLoader.Open(new Uri($"avares://EveConsole.Mobile/Assets/{file}")));
        var lines = new List<string>();
        while (reader.ReadLine() is { } line) lines.Add(line.TrimEnd());
        return lines;
    }
}
