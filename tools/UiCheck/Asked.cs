using System.Diagnostics;

/// <summary>How many times something asks the database, counting only its own flow and not what else is running.</summary>
sealed class Asked : IObserver<DiagnosticListener>, IObserver<KeyValuePair<string, object?>>
{
    private static readonly AsyncLocal<int[]?> _count = new();
    private static readonly IDisposable _listening = DiagnosticListener.AllListeners.Subscribe(new Asked());

    public static async Task<int> CountAsync(Func<Task> work)
    {
        _ = _listening;
        var count = new int[1];
        _count.Value = count;
        await work();
        _count.Value = null;
        return count[0];
    }

    public void OnNext(DiagnosticListener source) { if (source.Name == "Microsoft.EntityFrameworkCore") source.Subscribe(this); }
    public void OnNext(KeyValuePair<string, object?> said)
    {
        if (said.Key == "Microsoft.EntityFrameworkCore.Database.Command.CommandExecuting" && _count.Value is { } count) Interlocked.Increment(ref count[0]);
    }
    public void OnError(Exception error) { }
    public void OnCompleted() { }
}
