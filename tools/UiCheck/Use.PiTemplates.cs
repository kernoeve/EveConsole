using System.Reactive.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input.Platform;
using EveConsole.Localization;
using EveConsole.Services.Pi;
using EveConsole.Tools.FakeEsi;
using EveConsole.ViewModels;

static partial class Use
{
    // Real structures of two planet types, as the game's templates name them: see OnData.
    internal const int TemperatePad = 2256, TemperateBasic = 2481, TemperateAdvanced = 2480, TemperateExtractor = 3068, TemperateStore = 2562,
                       LavaPad = 2555, LavaBasic = 2469, LavaAdvanced = 2470, LavaExtractor = 3062, LavaStore = 2558;

    // ── Planetary industry: Templates ────────────────────────────────────────
    // The factory planet kept as a template, one built up from nothing on the picture, and texts pasted:
    // each change seen in what it comes to, and still there when the library is read again.
    private static async Task PiTemplatesAsync(PlanetaryIndustryViewModel vm, Control view)
    {
        var v = vm.Templates;
        if (TopLevel.GetTopLevel(view) is not { } window || window.Clipboard is not { } clipboard) { Check.Fail("no window for the templates"); return; }
        string Wrong() => string.Join(" | ", v.Editor?.Problems.Select(p => p.Text) ?? []);
        async Task Done() { if (v.Editor is { } e) { await Ui.Until(() => e.Settled.IsCompleted, 20); } await Ui.Settle(80); }

        // ── A colony, copied and kept ──
        await Ui.Click(Ui.ButtonWithText(view, PiText.TemplateColonyCopy), "copying the colony as a template");
        await Ui.Settle(300);
        var text = await clipboard.TryGetTextAsync() ?? "";
        Check.That(text.StartsWith("{\"CmdCtrLv\": 1, \"Cmt\": \"Test Alloy", StringComparison.Ordinal) && !text.Contains($"{FakeWorld.CommandCenter}", StringComparison.Ordinal), $"the colony as text: {text}");
        await Ui.Click(Ui.ButtonWithText(view, PiText.TemplateColonyKeep), "keeping the colony as a template");
        if (!await Ui.Expect(() => v.Rows.Count == 1 && v.Editor is not null && vm.SelectedTabIndex == PlanetaryIndustryViewModel.TabTemplates, $"the colony in the library: {v.Rows.Count}; {v.Status}", 30)) return;
        await Done();
        Check.That(v.Selected is { } kept && kept.MakesText.Contains("Test Alloy", StringComparison.Ordinal) && kept.TakesText.Contains("Test Biocells", StringComparison.Ordinal)
                   && kept.CcLevel == 1 && kept.Cpu > 0 && kept.Problems > 0, $"the colony's row: {v.Selected?.MakesText} / {v.Selected?.TakesText} / {v.Selected?.CpuText} / {v.Selected?.ProblemsTip}");

        // ── One from nothing ──
        await Ui.Wait(v.NewCommand.Execute().ToTask(), "a new template");
        if (!await Ui.Expect(() => v.Rows.Count == 2 && v.Editor?.Template.Pins.Count == 1, $"a new template: {v.Rows.Count} in the list, {v.Editor?.Template.Pins.Count} structure(s)", 20)) return;
        var e = v.Editor!;
        e.PlanetType = e.PlanetTypes.First(p => p.Value == 11);
        e.Name = "Algae \"farm\"";
        await Done();
        Check.Equal("Algae 'farm'", e.Name, "the name, without what the game cannot read");
        Check.That(e.Kinds.Select(k => k.TypeId).SequenceEqual([TemperateExtractor, TemperateBasic, TemperateAdvanced, TemperateStore, TemperatePad]), $"what can be built: {string.Join(", ", e.Kinds.Select(k => k.TypeId))}");

        await Ui.Settle(200);
        var kinds = Ui.Named<ItemsControl>(view, "TemplateKinds");
        var buttons = kinds is null ? [] : Ui.All<Button>(kinds).ToList();
        if (!Check.That(buttons.Count == 5, $"{buttons.Count} buttons to build with, not five")) return;
        await Ui.Click(buttons[0], "building an extractor");
        await Done();
        Check.That(e.Template.Pins.Count == 2 && e.HasHeads && e.Template.Links.Count == 1, $"the extractor: {e.Template.Pins.Count} structures, {e.SelectedName}");
        Check.That(Wrong().Contains(string.Format(PiText.ProblemNoRecipe, e.SelectedName), StringComparison.Ordinal), $"an extractor told nothing yet: {Wrong()}");
        e.Product = e.Products.Single();
        e.Heads = 10;
        e.Press(0);
        e.Build(e.Kinds[1]);
        e.Product = e.Products.First(p => p.Value == PiInput);
        await Done();
        Check.That(e.NoProblems && e.Template.Routes.Count == 3, $"algae into biocells: {Wrong()}; {e.Template.Routes.Count} routes");
        Check.That(e.IsEstimate && e.MakesText.Contains("Test Biocells", StringComparison.Ordinal) && e.AloneText.Contains("3d", StringComparison.Ordinal), $"what it comes to: {e.MakesText}; {e.AloneText}");
        Check.That(v.Selected is { Name: "Algae 'farm'", Problems: 0 } row && row.MakesText == e.MakesText, $"its row: {v.Selected?.Name}, {v.Selected?.MakesText}");

        // A better planet and a longer program.
        var before = e.MakesText;
        e.Units = 100;
        await Done();
        Check.That(e.MakesText != before && e.CanUndo, $"with fewer units a head: {e.MakesText}");
        await Ui.Wait(e.UndoCommand.Execute().ToTask(), "undoing it");
        await Done();
        Check.That(e.MakesText == before && e.Units is null, $"undone: {e.MakesText}, {e.Units}");

        // ── The picture ──
        var discs = Ui.All<Border>(view).Where(b => b.DataContext is PiTemplateMapPin && b.Cursor is not null).ToList();
        if (Check.That(discs.Count == 3, $"{discs.Count} structures drawn, not three"))
        {
            await Ui.PointerClick(discs.First(d => ((PiTemplateMapPin)d.DataContext!).Index == 1), "clicking the extractor");
            Check.That(e.HasHeads && e.Pins[1].IsSelected && e.Heads == 10, $"the extractor clicked: {e.SelectedName}");
        }
        var stood = e.Template.Pins[1];
        e.Drag(1, new Point(60, 60));
        Check.That(e.Template.Pins[1] == stood && e.Links.Any(l => l.From == new Point(60, 60) || l.To == new Point(60, 60)), "held, its link does not follow, or it has moved already");
        e.Drop(1);
        await Done();
        Check.That(e.Template.Pins[1] != stood && e.Template.Routes.Count == 3, "let go, it has not moved");

        // Linked to the factory as well, then that link's level, and gone again.
        e.Linking = true;
        e.Press(2);
        Check.Equal(3, e.Template.Links.Count, "links after linking the extractor to the factory");
        e.Linking = false;
        e.PressLink(e.Links[^1]);
        e.LinkLevel = 2;
        await Done();
        Check.That(e.HasLink && e.LinkLevel == 2 && e.LinkLoadText.Length > 0 && e.Template.Links[^1].Level == 2, $"the link: {e.SelectedName}, {e.LinkLevel}, {e.LinkLoadText}");
        await Ui.Settle(200);
        Ui.Shot(window, "pi-templates");
        await Ui.Wait(e.RemoveCommand.Execute().ToTask(), "removing the link");
        Check.That(e.Template.Links.Count == 2 && e.HasNeither, $"the link removed: {e.Template.Links.Count} left");

        // A route taken away is missed, and put back by hand.
        e.Press(2);
        var inward = e.Routes.FirstOrDefault(r => r.Route.To == 2);
        if (Check.That(inward is not null && e.Routes.Count == 2, $"the factory's routes: {string.Join(" | ", e.Routes.Select(r => r.Text))}")) e.RemoveRoute(inward!);
        await Done();
        Check.That(!e.NoProblems && e.Pins[2].Wrong == false, $"a factory nothing is brought to: {Wrong()}");
        e.Press(0);
        e.SendItem = e.SendItems.First(i => i.Value == PiAlgae);
        e.SendTo = e.SendTargets.First(s => s.Value == 2);
        await Ui.Wait(e.AddRouteCommand.Execute().ToTask(), "a route by hand");
        await Done();
        Check.That(e.NoProblems, $"with the route back: {Wrong()}");

        // Another planet type: its own structures, and no algae in its ground.
        e.PlanetType = e.PlanetTypes.First(p => p.Value == 2015);
        await Done();
        Check.That(e.Template.Pins.Select(p => p.TypeId).SequenceEqual([LavaPad, LavaExtractor, LavaBasic]) && Wrong().Contains("Test Algae", StringComparison.Ordinal), $"on a lava planet: {string.Join(", ", e.Template.Pins.Select(p => p.TypeId))}; {Wrong()}");
        await Ui.Wait(e.UndoCommand.Execute().ToTask(), "back on the temperate one");
        await Done();

        // ── The game's text ──
        await Ui.Click(Ui.ButtonWithText(view, PiText.TemplateCopy), "copying for the game");
        await Ui.Settle(200);
        text = await clipboard.TryGetTextAsync() ?? "";
        Check.That(v.Status == PiText.TemplateCopied && text == PiTemplateText.Write(e.Template), $"copied: {v.Status}");
        await Ui.Click(Ui.ButtonWithText(view, PiText.TemplatePaste), "pasting it again");
        await Ui.Expect(() => v.Rows.Count == 3 && v.Editor != e, $"pasted: {v.Rows.Count} in the list; {v.Status}", 20);
        await clipboard.SetTextAsync("not a template at all");
        await Ui.Click(Ui.ButtonWithText(view, PiText.TemplatePaste), "pasting something else");
        await Ui.Expect(() => v.Status == PiText.TemplateErrNot && v.Rows.Count == 3, $"something else pasted: {v.Status}", 20);
        await v.AddAsync([(text, "one"), ("{}", "two")]);
        Check.That(v.Rows.Count == 4 && v.Status.StartsWith("two", StringComparison.Ordinal), $"two files, one of them none: {v.Rows.Count}; {v.Status}");

        await Ui.Wait(v.DuplicateCommand.Execute().ToTask(), "a duplicate");
        Check.That(v.Rows.Count == 5 && v.Selected?.Name == string.Format(PiText.TemplateDuplicateName, "Algae 'farm'"), $"duplicated: {v.Selected?.Name}");
        var (asked, answer) = ("", false);
        v.ShowConfirm = q => { asked = q; return Task.FromResult(answer); };
        await Ui.Wait(v.DeleteCommand.Execute().ToTask(), "deleting, then not");
        Check.That(v.Rows.Count == 5 && asked.Contains("Algae", StringComparison.Ordinal), $"not deleted after all: {v.Rows.Count}; asked '{asked}'");
        answer = true;
        while (v.Rows.Count > 2 && await Ui.Wait(v.DeleteCommand.Execute().ToTask(), "deleting one")) { }

        // Read again, as when the tool is opened the next time.
        await Ui.Wait(v.ShownAsync(), "reading the library again");
        Check.That(v.Rows.Count == 2 && v.Rows.All(r => r.MakesText.Length > 0), $"the library read again: {string.Join(" | ", v.Rows.Select(r => $"{r.Name}: {r.MakesText}"))}");
        while (v.Rows.Count > 0)
        {
            v.Selected ??= v.Rows[0];
            if (!await Ui.Wait(v.DeleteCommand.Execute().ToTask(), "deleting the last")) break;
        }
        Check.That(v.Editor is null && !v.HasSelection, "with none left, one is still shown");
    }
}
