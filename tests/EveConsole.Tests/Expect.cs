namespace EveConsole.Tests;

/// <summary>Assertions that carry a sentence saying what should have been true, and what came instead.</summary>
internal static class Expect
{
    public static void Check(bool ok, string what) => Assert.True(ok, what);

    public static void Check(string what, bool ok, string got = "") =>
        Assert.True(ok, got.Length > 0 ? $"{what}: got {got}" : what);

    public static void Same<T>(T actual, T wanted, string what) =>
        Assert.True(Equals(actual, wanted), $"{what}: got {actual}, wanted {wanted}");

    public static void Near(double? actual, double wanted, string what) =>
        Assert.True(actual is double a && Math.Abs(a - wanted) < 1e-9, $"{what}: got {actual}, wanted {wanted}");
}
