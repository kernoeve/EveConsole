namespace EveConsole.Tools.FakeVoice;

/// <summary>Measures of recorded sound, for a check to say what was heard.</summary>
public static class Sound
{
    /// <summary>Root mean square, in sample units (0 to 32767).</summary>
    public static double Rms(ReadOnlySpan<short> samples)
    {
        if (samples.IsEmpty) return 0;
        double sum = 0;
        foreach (var s in samples) sum += (double)s * s;
        return Math.Sqrt(sum / samples.Length);
    }

    /// <summary>Level in dB below full scale; -120 for silence.</summary>
    public static double Db(ReadOnlySpan<short> samples)
    {
        var rms = Rms(samples);
        return rms < 1e-3 ? -120 : 20 * Math.Log10(rms / 32768.0);
    }

    /// <summary>
    /// The amplitude of one frequency in the samples (Goertzel), in sample units: a sine of amplitude A at exactly that
    /// frequency gives about A, and anything far from it about nothing.
    /// </summary>
    public static double Amplitude(ReadOnlySpan<short> samples, double hz, int rate)
    {
        if (samples.IsEmpty) return 0;
        var w = 2 * Math.PI * hz / rate;
        var coefficient = 2 * Math.Cos(w);
        double s1 = 0, s2 = 0;
        for (var i = 0; i < samples.Length; i++)
        {
            // A Hann window, so a tone not exactly on the bin doesn't leak everywhere.
            var window = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (samples.Length - 1));
            var s0 = samples[i] * window + coefficient * s1 - s2;
            s2 = s1;
            s1 = s0;
        }
        var power = s1 * s1 + s2 * s2 - coefficient * s1 * s2;
        return 2 * Math.Sqrt(Math.Max(0, power)) / (samples.Length * 0.5);
    }

    /// <summary>The loudest frequency, searched from <paramref name="from"/> to <paramref name="to"/> Hz in steps.</summary>
    public static double LoudestHz(ReadOnlySpan<short> samples, int rate, double from = 100, double to = 2000, double step = 5)
    {
        double best = 0, bestHz = 0;
        for (var hz = from; hz <= to; hz += step)
        {
            var a = Amplitude(samples, hz, rate);
            if (a > best) { best = a; bestHz = hz; }
        }
        return bestHz;
    }

    /// <summary>The frequency from how often the signal crosses zero: right for one clean tone, rough for anything else.</summary>
    public static double ZeroCrossingHz(ReadOnlySpan<short> samples, int rate)
    {
        var crossings = 0;
        for (var i = 1; i < samples.Length; i++)
            if (samples[i - 1] < 0 != samples[i] < 0) crossings++;
        return samples.Length < 2 ? 0 : crossings * rate / (2.0 * samples.Length);
    }

    /// <summary>The part of the samples that is not near-silent, trimmed at both ends: where a voice was heard.</summary>
    public static short[] Heard(short[] samples, double belowDb = -50, int window = 480)
    {
        int first = -1, last = -1;
        for (var at = 0; at + window <= samples.Length; at += window)
        {
            if (Db(samples.AsSpan(at, window)) <= belowDb) continue;
            if (first < 0) first = at;
            last = at + window;
        }
        return first < 0 ? [] : samples[first..last];
    }

    /// <summary>How long the sound in <paramref name="samples"/> stays above <paramref name="belowDb"/>, in ms.</summary>
    public static int AudibleMs(short[] samples, int rate, double belowDb = -50, int window = 480)
    {
        var count = 0;
        for (var at = 0; at + window <= samples.Length; at += window)
            if (Db(samples.AsSpan(at, window)) > belowDb) count++;
        return count * window * 1000 / rate;
    }
}
