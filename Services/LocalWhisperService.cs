using System.Text;
using Whisper.net;
using Whisper.net.Ggml;
using Whisper.net.LibraryLoader;
using EveConsole.Localization;

namespace EveConsole.Services;

public sealed class LocalWhisperService : IDisposable
{
    private static readonly string ModelDir = Path.Combine(
        AppConfig.AppDataDir, "whisper-models");

    // ── The loaded model, kept between utterances ────────────────────────────
    //
    // ⚠️ WhisperFactory.FromPath reads the whole model off disk — 75 MB for tiny, 1.5 GB for
    // medium — and it was being done, and thrown away, on EVERY push-to-talk. Every dictated
    // sentence paid a full model load before a word of it was transcribed.
    //
    // Only the FACTORY is kept. A processor is still built per utterance: that is cheap next to
    // the model load, and it carries per-run state that is not worth reasoning about sharing.
    private readonly SemaphoreSlim _gate = new(1, 1);
    private WhisperFactory? _factory;
    private string?         _loadedPath;
    private DateTime        _loadedStamp;

    public static readonly IReadOnlyList<(string Id, string Label)> Models =
    [
        ("tiny",   SettingsText.WhisperModelTiny),
        ("base",   SettingsText.WhisperModelBase),
        ("small",  SettingsText.WhisperModelSmall),
        ("medium", SettingsText.WhisperModelMedium),
    ];

    private static string ModelPath(string modelId) =>
        Path.Combine(ModelDir, $"ggml-{modelId}.bin");

    public bool IsModelDownloaded(string modelId) =>
        File.Exists(ModelPath(modelId));

    public async Task DownloadModelAsync(string modelId, IProgress<double>? progress, CancellationToken ct)
    {
        Directory.CreateDirectory(ModelDir);
        var dest = ModelPath(modelId);
        var temp = dest + ".tmp";

        var ggmlType = modelId switch
        {
            "tiny"   => GgmlType.Tiny,
            "base"   => GgmlType.Base,
            "small"  => GgmlType.Small,
            "medium" => GgmlType.Medium,
            _        => GgmlType.Tiny,
        };

        using var http  = new HttpClient();
        var downloader  = new WhisperGgmlDownloader(http);
        var modelStream = await downloader.GetGgmlModelAsync(ggmlType, cancellationToken: ct);
        await using (modelStream)
        await using (var dst = File.Create(temp))
        {
            var buf  = new byte[81920];
            long got = 0;
            int  n;
            while ((n = await modelStream.ReadAsync(buf, ct)) > 0)
            {
                await dst.WriteAsync(buf.AsMemory(0, n), ct);
                got += n;
                // WhisperGgmlDownloader stream length not always available; report bytes
                progress?.Report(got);
            }
        }

        File.Move(temp, dest, overwrite: true);
    }

    /// <summary>Where the model runs, once it has loaded: Vulkan for a GPU, else the CPU.</summary>
    public string LoadedRuntime => RuntimeOptions.LoadedLibrary?.ToString() ?? SettingsText.WhisperNotLoadedYet;

    /// <summary>
    /// ⚠️ Whisper.net's default is four threads, whatever the machine has. On the CPU that is
    /// the whole speed of transcription; on the GPU it still runs the parts that stay on the CPU.
    /// Half the cores, so a game in the other window keeps the rest.
    /// </summary>
    private static readonly int Threads = Math.Clamp(Environment.ProcessorCount / 2, 4, 16);

    static LocalWhisperService()
    {
        // The GPU first, through Vulkan, which every current GPU driver on Windows and Linux
        // provides; the CPU when there is none. Measured on the CPU alone: six to eleven seconds
        // for a two-second utterance, because Whisper pads every clip to a thirty-second window
        // and the small model's encoder pays for the whole window each time.
        RuntimeOptions.RuntimeLibraryOrder = [RuntimeLibrary.Vulkan, RuntimeLibrary.Cpu];
    }

    /// <summary>"en" as the owner spelt it, or "auto" for the model's own guess.</summary>
    private static string LanguageOrAuto(string? language)
    {
        var l = (language ?? "").Trim().ToLowerInvariant();
        return l.Length == 0 ? "auto" : l;
    }

    /// <summary>The factory for this model file, loaded once and kept until the file changes.</summary>
    private WhisperFactory EnsureFactory(string modelId)
    {
        var path = ModelPath(modelId);

        // ⚠️ Thrown, not returned as null. A null here reached the panel as "No speech
        // detected — try speaking a bit longer", so a capsuleer who had simply never
        // downloaded the model was told, every single time, that their microphone had not
        // heard them — the one thing that message could not do was mention the model.
        if (!File.Exists(path))
            throw new InvalidOperationException(
                string.Format(SettingsText.WhisperModelNotDownloaded, modelId));

        // Reloaded only when the model actually changed. The timestamp matters as well as
        // the path: re-downloading the SAME model writes a new file at the same location,
        // and keying on the path alone would go on using the old one for the session.
        var stamp = File.GetLastWriteTimeUtc(path);
        if (_factory is null || _loadedPath != path || _loadedStamp != stamp)
        {
            _factory?.Dispose();
            _factory     = WhisperFactory.FromPath(path);
            _loadedPath  = path;
            _loadedStamp = stamp;
        }
        return _factory;
    }

    /// <summary>
    /// Transcribes recorded audio locally.
    ///
    /// <para>⚠️ The whole body runs on the thread pool, and the Task.Run is load-bearing rather
    /// than decorative. Only the enumeration at the end is actually asynchronous —
    /// <c>WhisperFactory.FromPath</c> reads the model off disk and <c>Build</c> prepares the
    /// processor, both synchronously and both BEFORE the first await, so they ran on whatever
    /// thread called this. That caller is the push-to-talk handler on the UI thread, so releasing
    /// the key froze the window for a model load plus the length of the inference.</para>
    ///
    /// <para>An async method only leaves the caller's thread at its first suspension; work placed
    /// ahead of that runs inline however the method is named.</para>
    /// </summary>
    public Task<string?> TranscribeAsync(byte[] wavBytes, string modelId, string? language, CancellationToken ct = default)
        => Task.Run<string?>(async () =>
        {
            // ⚠️ Serialised. Two transcriptions at once would contend for the same native context,
            // and push-to-talk is inherently one at a time anyway — so the second waits rather
            // than racing. Held across the inference, not just the load, for that reason.
            await _gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var factory = EnsureFactory(modelId);
                await using var processor = factory.CreateBuilder()
                    .WithLanguage(LanguageOrAuto(language))
                    .WithThreads(Threads)
                    .Build();

                using var ms = new MemoryStream(wavBytes);
                var sb = new StringBuilder();
                await foreach (var segment in processor.ProcessAsync(ms, ct).ConfigureAwait(false))
                    sb.Append(segment.Text);

                return sb.ToString().Trim();
            }
            finally
            {
                _gate.Release();
            }
        }, ct);

    /// <summary>
    /// Loads the model and runs one second of silence through it, so the first real utterance
    /// does not pay for the load, or for the GPU's first-use setup, which is the larger of the
    /// two. Best-effort: a model not yet downloaded is simply not warmed.
    /// </summary>
    public async Task WarmUpAsync(string modelId, string? language, CancellationToken ct = default)
    {
        if (!IsModelDownloaded(modelId)) return;
        var silence = SpeechInputService.BuildWav(new byte[16000 * 2]);
        try { await TranscribeAsync(silence, modelId, language, ct).ConfigureAwait(false); }
        catch (OperationCanceledException) { }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[LocalWhisper] warm-up: {ex.Message}"); }
    }

    /// <summary>
    /// Releases the loaded model.
    ///
    /// <para>⚠️ Needed now that the factory outlives a call. It holds native memory measured in
    /// hundreds of megabytes, and before caching there was nothing to release because every
    /// factory was disposed at the end of the utterance that made it.</para>
    /// </summary>
    public void Dispose()
    {
        _factory?.Dispose();
        _factory = null;
        _gate.Dispose();
    }
}
