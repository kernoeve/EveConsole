using System.Reactive.Linq;
using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;
using EveConsole.Localization;
using EveConsole.Services;
using EveConsole.ViewModels;
using EveConsole.Views;

// ─────────────────────────────────────────────────────────────────────────────
//  Scenarios: the theme editor. Themes of the user's own made blank and copied, renamed and
//  recoloured with the saving done as it goes, worn while edited, undone, filled from three
//  colours and deleted; the built-in ones shown and never changed.
// ─────────────────────────────────────────────────────────────────────────────

static partial class Scenarios
{
    // Guards the theme editor: a built-in theme is shown, not edited; a new theme of the user's
    // own saves its name and colours after the pause without a Save button; the theme being worn
    // repaints when its ground changes; Undo changes puts back the theme as it was opened; and
    // deleting the theme worn puts its ground back on, and asks first.
    private static async Task ThemeEditor()
    {
        ThemeService.Apply("dark");
        ThemeEditorWindow.Open(Ui.Main);
        if (!await Ui.Expect(() => Ui.Windows.OfType<ThemeEditorWindow>().Any(w => w.IsVisible), "the theme editor did not open")) return;
        var window = Ui.Windows.OfType<ThemeEditorWindow>().Single();
        var vm = (ThemeEditorViewModel)window.DataContext!;
        ThemeEditorWindow.Open(Ui.Main);
        await Ui.Settle();
        Check.Equal(1, Ui.Windows.OfType<ThemeEditorWindow>().Count(), "theme editors open after asking twice");

        var asked = new List<string>();
        var answer = false;
        vm.Confirm = q => { asked.Add(q); return Task.FromResult(answer); };
        var previews = 0;
        vm.PreviewChanged += (_, _) => previews++;
        TokenVm Token(string key) => vm.Groups.SelectMany(g => g.Tokens).Single(t => t.Key == key);
        static async Task<bool> Can(ReactiveUI.Reactive.ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> c) => await c.CanExecute.FirstAsync();

        // The theme worn, built in: shown, not edited.
        Check.That(vm.Selected is { Key: "dark", IsOwn: false } && vm.IsBuiltIn && vm.IsWorn, $"the editor opened on {vm.Selected?.Key}, not the dark theme worn");
        Check.That(vm.Groups.Count > 0 && vm.Groups.All(g => g.Tokens.All(t => !t.IsEditable)), "a built-in theme's colours can be edited");
        Check.That(vm.Groups.Any(g => g.HasNote), "no group says what the status colours are for");
        Check.That(!await Can(vm.RevertCommand) && !await Can(vm.FillCommand) && !await Can(vm.DeleteCommand) && !await Can(vm.WearCommand),
                   "a built-in theme worn offers undo, fill, delete or wear");
        Check.Equal(CustomThemes.ColoursOf("dark")["Accent"], Token("Accent").Colour, "the dark theme's accent");

        var before = ThemeService.All.Count;
        try
        {
            // A new dark theme: grey on the dark ground, the ground's own status colours.
            await vm.NewDarkCommand.Execute();
            var dark = vm.Selected!;
            Check.That(dark.IsOwn && vm.IsOwn && !vm.IsLight && vm.Name == SettingsText.ThemeEdNewName, $"a new dark theme is '{vm.Name}', own {vm.IsOwn}, light {vm.IsLight}");
            Check.Equal("#18181c", Colours.Hex(Token("SurfaceBase").Colour), "a new dark theme's ground");
            Check.Equal(CustomThemes.ColoursOf("dark")["Bad"], Token("Bad").Colour, "a new dark theme's status colour");
            Check.That(vm.Themes.Contains(dark) && Token("Accent").IsEditable, "the new theme is not listed, or not editable");

            await vm.NewLightCommand.Execute();
            var light = vm.Selected!;
            Check.Equal($"{SettingsText.ThemeEdNewName} 2", vm.Name, "a second new theme's name");
            Check.That(vm.IsLight && CustomThemes.IsLightTheme(light.Key), "a new light theme is not light");

            // Renamed and recoloured: saved after the pause, with no Save button.
            vm.Name = "Harness Theme";
            var accent = Token("Accent");
            accent.Hex = "#c8a";
            Check.That(Colours.Hex(accent.Colour) != "#cc88aa", "a short colour half typed was taken");
            var seen = previews;
            accent.Hex = "#c8a84b";
            Check.Equal("#c8a84b", Colours.Hex(accent.Colour), "the accent typed");
            Check.That(previews > seen, "the preview did not follow the colour typed");
            await Ui.Expect(() => CustomThemes.Find(light.Key) is { Name: "Harness Theme" } t && t.Colours["Accent"] == "#c8a84b",
                            "the renamed, recoloured theme was not saved after the pause");
            Check.That(ThemeService.All.Any(t => t.Key == light.Key && t.Name == "Harness Theme"), "the theme list does not show the new name");
            await Ui.Expect(() => vm.Status == SettingsText.ThemeEdSaved || vm.Status == "", "the editor said something other than saved");

            // Worn, and turned dark while worn: the application follows.
            Check.That(await Can(vm.WearCommand), "a theme not worn cannot be worn");
            await vm.WearCommand.Execute();
            Check.That(ThemeService.Current == light.Key && vm.IsWorn, "wearing the theme did not put it on");
            Check.That(IsLight(Application.Current!.ActualThemeVariant), "a light theme worn left the application dark");
            vm.IsDark = true;
            await Ui.Expect(() => CustomThemes.Find(light.Key) is { IsLight: false }, "the theme turned dark was not saved");
            await Ui.Settle(200);
            Check.That(!IsLight(Application.Current!.ActualThemeVariant), "the theme worn turned dark, the application stayed light");

            // Undo changes: as it was opened.
            await vm.RevertCommand.Execute();
            Check.That(vm.Name == $"{SettingsText.ThemeEdNewName} 2" && vm.IsLight && Colours.Hex(Token("Accent").Colour) != "#c8a84b",
                       $"undo left '{vm.Name}', light {vm.IsLight}, accent {Colours.Hex(Token("Accent").Colour)}");
            Check.That(CustomThemes.Find(light.Key) is { Name: var n, IsLight: true } && n == $"{SettingsText.ThemeEdNewName} 2", "the undone theme was not saved");

            // Three colours, everything else worked out.
            vm.StartGround = Color.Parse("#f0eee8");
            vm.StartText = Color.Parse("#202020");
            vm.StartAccent = Color.Parse("#3060a0");
            await vm.FillCommand.Execute();
            Check.Equal("#f0eee8", Colours.Hex(Token("SurfaceBase").Colour), "the ground filled from three");
            Check.Equal("#3060a0", Colours.Hex(Token("Accent").Colour), "the accent filled from three");
            await Ui.Expect(() => CustomThemes.Find(light.Key)?.Colours["SurfaceBase"] == "#f0eee8", "the filled theme was not saved");

            // Copied: the copy is the one on screen.
            await vm.CopyCommand.Execute();
            var copy = vm.Selected!;
            Check.Equal(string.Format(SettingsText.ThemeEdCopyName, $"{SettingsText.ThemeEdNewName} 2"), vm.Name, "a copy's name");
            Check.That(copy.Key != light.Key && vm.IsLight && Colours.Hex(Token("SurfaceBase").Colour) == "#f0eee8", "the copy is not the theme copied");

            // A built-in theme chosen: nothing typed into it is kept.
            vm.Selected = vm.Themes.First(t => t.Key == "blue-light");
            vm.Name = "Not kept";
            await Ui.Settle(1000);
            Check.That(vm.IsBuiltIn && ThemeService.All.All(t => t.Name != "Not kept"), "a name typed on a built-in theme was kept");

            // Deleting asks; the theme worn goes back to its ground.
            vm.Selected = light;
            await vm.DeleteCommand.Execute();
            Check.That(asked.Count == 1 && asked[0] == string.Format(SettingsText.ThemeEdDeleteConfirm, light.Name) && CustomThemes.Find(light.Key) is not null,
                       "deleting did not ask first, or deleted when told no");
            answer = true;
            await vm.DeleteCommand.Execute();
            Check.That(CustomThemes.Find(light.Key) is null && !vm.Themes.Contains(light), "the theme was not deleted");
            Check.Equal("light", ThemeService.Current, "the theme worn after it was deleted");
            Check.That(vm.Selected is not null && vm.Selected != light, "nothing chosen after the delete");
        }
        finally
        {
            foreach (var own in ThemeService.All.Where(t => t.IsOwn).ToList()) ThemeService.DeleteOwn(own.Key);
            ThemeService.Apply("dark");
        }
        Check.Equal(before, ThemeService.All.Count, "themes listed once the editor's were deleted");

        window.Close();
        await Ui.Expect(() => !window.IsVisible, "the theme editor did not close");
        ThemeEditorWindow.Open(Ui.Main);
        Check.That(await Ui.Expect(() => Ui.Windows.OfType<ThemeEditorWindow>().Any(w => w.IsVisible && w != window), "the theme editor did not open again once closed"),
                   "the theme editor did not open again");
        foreach (var w in Ui.Windows.OfType<ThemeEditorWindow>().ToList()) w.Close();
        await Ui.Settle();
    }
}
