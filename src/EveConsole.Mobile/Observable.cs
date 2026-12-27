using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;

namespace EveConsole.Mobile;

/// <summary>What a screen shows, saying so when it changes.</summary>
public abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string name = "")
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Changed(name);
        return true;
    }

    protected void Changed(string name) => PropertyChanged?.Invoke(this, new(name));
}

/// <summary>What a tap does. One at a time: a second tap while the first is at work does nothing.</summary>
public sealed class Tap(Func<object?, Task> what) : ICommand
{
    private bool _busy;

    public Tap(Func<Task> what) : this(_ => what()) { }
    public Tap(Action what) : this(_ => { what(); return Task.CompletedTask; }) { }

    public event EventHandler? CanExecuteChanged;
    public bool CanExecute(object? parameter) => !_busy;

    public async void Execute(object? parameter) => await RunAsync(parameter);

    public async Task RunAsync(object? parameter = null)
    {
        if (_busy) return;
        _busy = true;
        CanExecuteChanged?.Invoke(this, EventArgs.Empty);
        try { await what(parameter); }
        finally
        {
            _busy = false;
            CanExecuteChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}
