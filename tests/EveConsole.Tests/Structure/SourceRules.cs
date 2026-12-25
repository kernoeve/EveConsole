using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace EveConsole.Tests.Structure;

/// <summary>What each structure rule in CONTRIBUTING.md looks for in a source file. Gives line numbers, from 1.</summary>
internal static class SourceRules
{
    public const string DatabaseInScreen = "database-in-screen";
    public const string EmptyCatch       = "empty-catch";
    public const string OwnClock         = "own-clock";
    public const string OwnPost          = "own-post";

    public static readonly string[] All = [DatabaseInScreen, EmptyCatch, OwnClock, OwnPost];

    private static readonly string[] ScreenFolders = ["ViewModels", "Views", "Controls"];

    public static IReadOnlyList<int> Find(string rule, string path, SyntaxNode root) => rule switch
    {
        DatabaseInScreen => IsScreen(path) ? Lines(root.DescendantNodes().OfType<SimpleNameSyntax>().Where(OpensDatabase)) : [],
        EmptyCatch       => Lines(root.DescendantNodes().OfType<CatchClauseSyntax>().Where(IsSilent)),
        OwnClock         => path.EndsWith("/AppClock.cs", StringComparison.Ordinal) ? [] : Lines(root.DescendantNodes().OfType<MemberAccessExpressionSyntax>().Where(ReadsTheClock)),
        OwnPost          => path.EndsWith("/OnUi.cs", StringComparison.Ordinal) ? [] : Lines(root.DescendantNodes().OfType<MemberAccessExpressionSyntax>().Where(PostsToTheDispatcher)),
        _                => throw new ArgumentOutOfRangeException(nameof(rule), rule, "no such rule"),
    };

    public static SyntaxNode Parse(string text) => CSharpSyntaxTree.ParseText(text).GetRoot();

    /// <summary>By folder name anywhere in the path, so the rule still holds once the code moves under src/.</summary>
    private static bool IsScreen(string path) => path.Split('/')[..^1].Any(ScreenFolders.Contains);

    /// <summary>Holding the means to is enough: a screen has no use for a context or a factory but to open one.</summary>
    private static bool OpensDatabase(SimpleNameSyntax name) =>
        name.Identifier.ValueText is "CreateDbContext" or "CreateDbContextAsync" or "AppDbContext" or "IDbContextFactory" or "AppDb";

    private static bool ReadsTheClock(MemberAccessExpressionSyntax read) =>
        read.Name.Identifier.ValueText is "UtcNow" or "Now" or "Today"
        && read.Expression is IdentifierNameSyntax { Identifier.ValueText: "DateTime" or "DateTimeOffset" }
                           or MemberAccessExpressionSyntax { Name.Identifier.ValueText: "DateTime" or "DateTimeOffset" };

    private static bool PostsToTheDispatcher(MemberAccessExpressionSyntax post) =>
        post.Name.Identifier.ValueText is "Post" or "InvokeAsync"
        && post.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "UIThread" };

    /// <summary>Nothing is done and nothing is said: a comment in the block, or after it on the same line, gives the reason.</summary>
    private static bool IsSilent(CatchClauseSyntax c) =>
        c.Block.Statements.Count == 0
        && !HasComment(c.Block.OpenBraceToken.TrailingTrivia)
        && !HasComment(c.Block.CloseBraceToken.LeadingTrivia)
        && !HasComment(c.Block.CloseBraceToken.TrailingTrivia);

    private static bool HasComment(SyntaxTriviaList trivia) =>
        trivia.Any(t => t.IsKind(SyntaxKind.SingleLineCommentTrivia) || t.IsKind(SyntaxKind.MultiLineCommentTrivia));

    private static List<int> Lines(IEnumerable<SyntaxNode> nodes) =>
        [.. nodes.Select(n => n.GetLocation().GetLineSpan().StartLinePosition.Line + 1)];
}
