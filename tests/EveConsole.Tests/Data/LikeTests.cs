using EveConsole.Data;
using Xunit;

namespace EveConsole.Tests.Data;

/// <summary>LIKE becomes ILIKE for PostgreSQL, and nothing else in the statement changes.</summary>
public sealed class LikeTests
{
    [Theory]
    [InlineData("""x."Name" LIKE @p""", """x."Name" ILIKE @p""")]
    [InlineData("""x."Name" not like '%a%'""", """x."Name" not ILIKE '%a%'""")]
    // EF names a parameter after the variable: a search kept in one called "like".
    [InlineData("""c."Message" LIKE @like ESCAPE '' OR c."SenderName" LIKE @like ESCAPE ''""",
                """c."Message" ILIKE @like ESCAPE '' OR c."SenderName" ILIKE @like ESCAPE ''""")]
    [InlineData("""x."Name" ILIKE @p""", """x."Name" ILIKE @p""")]
    [InlineData("""SELECT "Like", likes FROM t WHERE a = 'I like it'""", """SELECT "Like", likes FROM t WHERE a = 'I like it'""")]
    [InlineData("-- what's like this\nx LIKE @p", "-- what's like this\nx ILIKE @p")]
    public void Only_the_operator_is_rewritten(string sql, string expected) => Assert.Equal(expected, AppDb.LikeToILike(sql));
}
