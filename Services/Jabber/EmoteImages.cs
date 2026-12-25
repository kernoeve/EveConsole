namespace EveConsole.Services.Jabber;

/// <summary>Emotes decoded for drawing, each once, and kept while there is room.</summary>
public static class EmoteImages
{
    private const long MostDecodedBytes = 160L * 1024 * 1024;

    private static readonly Lock Gate = new();
    private static readonly Dictionary<string, (EmoteFrames Frames, long Used)> Kept = [];
    private static readonly Dictionary<string, Task<EmoteFrames?>> Decoding = [];
    private static long _decodedBytes, _use;

    /// <summary>
    /// A picture ready to draw: every frame, or with <paramref name="still"/> only the first, as the picker shows them.
    /// Null when it cannot be had.
    /// </summary>
    public static Task<EmoteFrames?> FramesAsync(EmoteService service, string hash, bool still = false)
    {
        var key = still ? hash + "#still" : hash;
        lock (Gate)
        {
            if (Kept.TryGetValue(key, out var kept))
            {
                Kept[key] = (kept.Frames, ++_use);
                return Task.FromResult<EmoteFrames?>(kept.Frames);
            }
            if (Decoding.TryGetValue(key, out var running)) return running;

            var task = Task.Run(async () =>
            {
                try
                {
                    var bytes = await service.PictureAsync(hash);
                    var frames = bytes is null ? null : EmoteFrames.Decode(bytes, still);
                    if (frames is not null) Keep(key, frames);
                    return frames;
                }
                catch (Exception e)
                {
                    service.ShowFailed(e);
                    return null;
                }
                finally
                {
                    lock (Gate) Decoding.Remove(key);
                }
            });
            Decoding[key] = task;
            return task;
        }
    }

    private static void Keep(string key, EmoteFrames frames)
    {
        lock (Gate)
        {
            Kept[key] = (frames, ++_use);
            _decodedBytes += frames.Bytes;

            // The ones shown longest ago go first. Anything still on screen holds its own and carries on.
            while (_decodedBytes > MostDecodedBytes && Kept.Count > 1)
            {
                var oldest = Kept.MinBy(f => f.Value.Used);
                Kept.Remove(oldest.Key);
                _decodedBytes -= oldest.Value.Frames.Bytes;
            }
        }
    }
}
