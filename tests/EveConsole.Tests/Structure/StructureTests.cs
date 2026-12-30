using System.Text;

namespace EveConsole.Tests.Structure;

/// <summary>
/// Keeps the structure rules in CONTRIBUTING.md. The app broke them long before they were written down, so
/// known.txt lists how often each file still does: a file may not go over its number, and the numbers only go
/// down. After removing some, or moving code to another file, write the list again:
/// <code>dotnet test --project tests/EveConsole.Tests -c Release -e UPDATE_KNOWN=1</code>
/// It refuses when a rule's total would go up.
/// </summary>
public class StructureTests
{
    private const string KnownFile = "tests/EveConsole.Tests/Structure/known.txt";

    internal static readonly string Root = FindRoot();

    private static readonly Dictionary<(string Rule, string Path), IReadOnlyList<int>> Found = Scan();

    [Fact]
    public void Screens_do_not_open_the_database() => Hold(SourceRules.DatabaseInScreen,
        "opens the database. Queries belong in a service the screen calls");

    [Fact]
    public void No_catch_is_empty() => Hold(SourceRules.EmptyCatch,
        "has an empty catch. Log the error, or say in a comment inside it why ignoring it is safe");

    [Fact]
    public void The_time_comes_from_AppClock() => Hold(SourceRules.OwnClock,
        "reads the time from DateTime or DateTimeOffset. Read AppClock, so a test can say what time it is");

    [Fact]
    public void The_UI_thread_is_posted_to_by_OnUi() => Hold(SourceRules.OwnPost,
        "posts to Dispatcher.UIThread. Use OnUi, which says what goes wrong otherwise");

    /// <summary>What a worker runs has no screen, and neither has what a phone or another program would be built on.</summary>
    [Theory]
    [InlineData(typeof(EveConsole.Services.AppVersion))]
    [InlineData(typeof(EveConsole.Agent.AgentService))]
    [InlineData(typeof(global::EveConsole.Hosting.AppHost))]
    public void Only_the_app_itself_knows_Avalonia(Type any) =>
        Assert.DoesNotContain(any.Assembly.GetReferencedAssemblies(), a => a.Name!.Contains("Avalonia", StringComparison.Ordinal));

    private static void Hold(string rule, string what)
    {
        var known = ReadKnown();
        var found = Found.Where(f => f.Key.Rule == rule).ToDictionary(f => f.Key.Path, f => f.Value);

        if (Environment.GetEnvironmentVariable("UPDATE_KNOWN") == "1")
        {
            int before = known.Where(k => k.Key.Rule == rule).Sum(k => k.Value), now = found.Values.Sum(l => l.Count);
            Assert.True(now <= before, $"{rule}: {now} now, {before} before. The total may only go down, so {KnownFile} was left alone.");
            foreach (var old in known.Keys.Where(k => k.Rule == rule).ToList()) known.Remove(old);
            foreach (var (path, lines) in found) known[(rule, path)] = lines.Count;
            WriteKnown(known);
            return;
        }

        var problems = new StringBuilder();
        foreach (var path in found.Keys.Union(known.Keys.Where(k => k.Rule == rule).Select(k => k.Path)).Order(StringComparer.Ordinal))
        {
            var lines   = found.GetValueOrDefault(path, []);
            var allowed = known.GetValueOrDefault((rule, path));
            if (lines.Count > allowed)
                problems.AppendLine($"{path} {what}: {lines.Count} now, {allowed} allowed (lines {string.Join(", ", lines)}).");
            else if (lines.Count < allowed)
                problems.AppendLine($"{path} has {lines.Count} now, {allowed} listed. Good: write the list again so it stays that way.");
        }

        Assert.True(problems.Length == 0,
            $"{problems}See \"How the code is laid out\" in CONTRIBUTING.md. To write the list again: dotnet test --project tests/EveConsole.Tests -c Release -e UPDATE_KNOWN=1");
    }

    /// <summary>Everything that ships: all C# but the tools, the tests and build output.</summary>
    private static Dictionary<(string, string), IReadOnlyList<int>> Scan()
    {
        var found = new Dictionary<(string, string), IReadOnlyList<int>>();
        var files = 0;
        foreach (var file in SourceFiles(new DirectoryInfo(Root), top: true))
        {
            files++;
            var path = Path.GetRelativePath(Root, file.FullName).Replace('\\', '/');
            var tree = SourceRules.Parse(File.ReadAllText(file.FullName));
            foreach (var rule in SourceRules.All)
                if (SourceRules.Find(rule, path, tree) is { Count: > 0 } lines) found[(rule, path)] = lines;
        }
        // Finding nothing to read must not pass for finding nothing wrong.
        Assert.True(files > 300, $"only {files} source files found under {Root}");
        return found;
    }

    private static IEnumerable<FileInfo> SourceFiles(DirectoryInfo dir, bool top = false)
    {
        foreach (var file in dir.EnumerateFiles("*.cs")) yield return file;
        foreach (var sub in dir.EnumerateDirectories())
        {
            if (sub.Name.StartsWith('.') || sub.Name is "bin" or "obj") continue;
            if (top && sub.Name is "tools" or "tests") continue;
            foreach (var file in SourceFiles(sub)) yield return file;
        }
    }

    private static Dictionary<(string Rule, string Path), int> ReadKnown() =>
        File.ReadLines(Path.Combine(Root, KnownFile))
            .Where(l => l.Length > 0 && l[0] != '#')
            .Select(l => l.Split('\t'))
            .ToDictionary(p => (p[0], p[1]), p => int.Parse(p[2]));

    private static void WriteKnown(Dictionary<(string Rule, string Path), int> known)
    {
        var text = new StringBuilder().AppendLine("# How often each file still breaks a structure rule. Written by StructureTests; the numbers only go down.");
        foreach (var rule in SourceRules.All)
        {
            var rows = known.Where(k => k.Key.Rule == rule).OrderBy(k => k.Key.Path, StringComparer.Ordinal).ToList();
            text.AppendLine().AppendLine($"# {rule}: {rows.Sum(r => r.Value)}");
            foreach (var (key, count) in rows) text.AppendLine($"{rule}\t{key.Path}\t{count}");
        }
        File.WriteAllText(Path.Combine(Root, KnownFile), text.ToString());
    }

    private static string FindRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "EveConsole.slnx"))) return dir.FullName;
        throw new DirectoryNotFoundException($"EveConsole.slnx is in no folder above {AppContext.BaseDirectory}");
    }
}
