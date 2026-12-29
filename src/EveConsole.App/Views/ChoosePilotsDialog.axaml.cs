using Avalonia.Controls;
using Avalonia.Interactivity;
using EveConsole.Services;
using ReactiveUI.Reactive;

namespace EveConsole.Views;

/// <summary>One character to tick.</summary>
public sealed class PilotTick(CharacterPlace character, bool picked) : ReactiveObject
{
    private bool _picked = picked;
    public CharacterPlace Character { get; } = character;
    public string Name => Character.Name;
    public bool IsPicked { get => _picked; set => this.RaiseAndSetIfChanged(ref _picked, value); }
}

/// <summary>Asks which of the characters logged in to send a destination to. Null if cancelled.</summary>
public partial class ChoosePilotsDialog : Window
{
    private readonly List<PilotTick> _ticks;

    public ChoosePilotsDialog() : this([], new HashSet<long>()) { }

    public ChoosePilotsDialog(IReadOnlyList<CharacterPlace> online, IReadOnlySet<long> picked)
    {
        InitializeComponent();
        _ticks = [.. online.Select(c => new PilotTick(c, picked.Contains(c.Id)))];
        foreach (var t in _ticks) t.PropertyChanged += (_, _) => Refresh();
        Pilots.ItemsSource = _ticks;
        Refresh();
    }

    private void Refresh() => SetButton.IsEnabled = _ticks.Any(t => t.IsPicked);

    private void OnSet(object? sender, RoutedEventArgs e) => Close((IReadOnlyList<CharacterPlace>)[.. _ticks.Where(t => t.IsPicked).Select(t => t.Character)]);
    private void OnCancel(object? sender, RoutedEventArgs e) => Close(null);
}
