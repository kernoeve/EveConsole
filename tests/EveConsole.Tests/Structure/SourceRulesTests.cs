namespace EveConsole.Tests.Structure;

/// <summary>The structure rules find what they should, and nothing else.</summary>
public class SourceRulesTests
{
    [Theory]
    [InlineData("catch { }", 1)]
    [InlineData("catch (Exception) { }", 1)]
    [InlineData("catch (Exception ex) when (ex is IOException)\n{\n}", 1)]
    [InlineData("catch { /* the file is already gone */ }", 0)]
    [InlineData("catch\n{\n    // the file is already gone\n}", 0)]
    [InlineData("catch { } // the file is already gone", 0)]
    [InlineData("catch { }\n// about the next line", 1)]
    [InlineData("catch { Log(); }", 0)]
    [InlineData("catch { return; }", 0)]
    public void An_empty_catch_needs_a_reason(string clause, int expected) =>
        Assert.Equal(expected, Count(SourceRules.EmptyCatch, "Services/A.cs", "try { Work(); }\n" + clause + "\nNext();"));

    [Theory]
    [InlineData("ViewModels/A.cs", "using var db = _factory.CreateDbContext();", 1)]
    [InlineData("ViewModels/A.cs", "await using var db = await _factory.CreateDbContextAsync(token);", 1)]
    [InlineData("ViewModels/Sub/A.cs", "using var db = _factory.CreateDbContext();", 1)]
    [InlineData("src/EveConsole.App/Views/A.cs", "using var db = _factory.CreateDbContext();", 1)]
    [InlineData("ViewModels/A.cs", "using var conn = AppDb.Connect();", 1)]
    [InlineData("ViewModels/A.cs", "IDbContextFactory<AppDbContext> factory = null;", 2)]
    [InlineData("Controls/A.cs", "var open = _factory.CreateDbContext;", 1)]
    [InlineData("ViewModels/A.cs", "// _factory.CreateDbContext() was here", 0)]
    [InlineData("ViewModels/A.cs", "var s = \"CreateDbContext()\";", 0)]
    [InlineData("Services/A.cs", "using var db = _factory.CreateDbContext();", 0)]
    [InlineData("Services/ViewModels.cs", "using var db = _factory.CreateDbContext();", 0)]
    public void Only_screens_may_not_open_the_database(string path, string code, int expected) =>
        Assert.Equal(expected, Count(SourceRules.DatabaseInScreen, path, code));

    [Theory]
    [InlineData("var now = DateTime.UtcNow;", 1)]
    [InlineData("var now = System.DateTimeOffset.Now;", 1)]
    [InlineData("var day = DateTime.Today.AddDays(1);", 1)]
    [InlineData("var now = AppClock.UtcNow;", 0)]
    [InlineData("var day = DateTime.Parse(text);", 0)]
    public void The_time_is_read_in_one_place(string code, int expected) =>
        Assert.Equal(expected, Count(SourceRules.OwnClock, "Services/A.cs", code));

    [Theory]
    [InlineData("Dispatcher.UIThread.Post(Work);", 1)]
    [InlineData("await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(Work);", 1)]
    [InlineData("OnUi.Post(Work);", 0)]
    [InlineData("var here = Dispatcher.UIThread.CheckAccess();", 0)]
    public void Work_is_posted_to_the_UI_thread_in_one_place(string code, int expected) =>
        Assert.Equal(expected, Count(SourceRules.OwnPost, "Views/A.cs", code));

    [Fact]
    public void The_line_is_the_one_an_editor_shows() =>
        Assert.Equal([3], SourceRules.Find(SourceRules.EmptyCatch, "A.cs", SourceRules.Parse("class A { void B() {\ntry { }\ncatch { }\n} }")));

    private static int Count(string rule, string path, string code) =>
        SourceRules.Find(rule, path, SourceRules.Parse("class A { async Task B() {\n" + code + "\n} }")).Count;
}
