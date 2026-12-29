using EveConsole.Localization;

namespace EveConsole.Services.Pi;

/// <summary>Templates in words: why one was refused, and what is wrong with one.</summary>
public static class PiTemplateWords
{
    public static string TooLong      => PiText.TemplateErrTooLong;
    public static string NotATemplate => PiText.TemplateErrNot;
    public static string Missing(string field)               => string.Format(PiText.TemplateErrMissing, field);
    public static string BadValue(string field, string says) => string.Format(PiText.TemplateErrValue, field, says);
    public static string UnknownPlanet(string type)          => string.Format(PiText.TemplateErrPlanet, type);
    public static string UnknownStructure(string type)       => string.Format(PiText.TemplateErrStructure, type);
    public static string UnknownItem(string type)            => string.Format(PiText.TemplateErrItem, type);
    public static string NoSuchStructure(string number)      => string.Format(PiText.TemplateErrPin, number);

    /// <summary>A structure as the lists and the picture call it: its name, and which of them it is.</summary>
    public static string Pin(PiTemplate t, int pin, Func<int, string> name)
        => string.Format(PiText.TemplatePin, name(t.Pins[pin].TypeId), pin + 1);

    public static string Problem(PiTemplateProblem p, PiTemplate t, Func<int, string> name)
    {
        string At(int? pin) => pin is { } i ? Pin(t, i, name) : "";
        var item = p.TypeId is { } type ? name(type) : "";
        return p.Kind switch
        {
            PiTemplateProblemKind.TooMuchCpu    => string.Format(PiText.ProblemCpu, Math.Ceiling(p.Amount), t.CommandCenterLevel),
            PiTemplateProblemKind.TooMuchPower  => string.Format(PiText.ProblemPower, Math.Ceiling(p.Amount), t.CommandCenterLevel),
            PiTemplateProblemKind.NotOnPlanet   => string.Format(PiText.ProblemNotOnPlanet, At(p.Pin)),
            PiTemplateProblemKind.NotInGround   => string.Format(PiText.ProblemNotInGround, At(p.Pin), item),
            PiTemplateProblemKind.RouteTooLong  => string.Format(PiText.ProblemRouteTooLong, At(p.Pin), At(p.Other), item, p.Amount, PiTemplates.MostOnRoute),
            PiTemplateProblemKind.RouteOffLinks => string.Format(PiText.ProblemRouteOffLinks, At(p.Pin), At(p.Other), item),
            PiTemplateProblemKind.LinkTooSmall  => string.Format(PiText.ProblemLink, At(p.Pin), At(p.Other), Math.Ceiling(p.Amount * 100).ToString("N0")),
            PiTemplateProblemKind.NoRecipe      => string.Format(PiText.ProblemNoRecipe, At(p.Pin)),
            PiTemplateProblemKind.NoHeads       => string.Format(PiText.ProblemNoHeads, At(p.Pin)),
            PiTemplateProblemKind.NoInputRoute  => string.Format(PiText.ProblemNoInput, At(p.Pin), item),
            PiTemplateProblemKind.NoOutputRoute => string.Format(PiText.ProblemNoOutput, At(p.Pin), item),
            PiTemplateProblemKind.NotLinked     => string.Format(PiText.ProblemNotLinked, At(p.Pin)),
            _                                   => PiText.ProblemNoLaunchpad,
        };
    }
}
