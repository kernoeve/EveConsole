using EveConsole.Localization;

namespace EveConsole.Services;

public static class IncursionWords
{
    /// <summary>How far an incursion has come, by ESI's word for it.</summary>
    public static string State(string state) => state switch
    {
        "established" => MapText.IncursionEstablished,
        "mobilizing"  => MapText.IncursionMobilizing,
        "withdrawing" => MapText.IncursionWithdrawing,
        _             => state,
    };
}
