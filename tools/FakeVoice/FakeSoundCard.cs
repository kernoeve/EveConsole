using System.Diagnostics;
using System.Runtime.InteropServices;
using EveConsole.Services;
using PortAudioSharp;

namespace EveConsole.Tools.FakeVoice;

/// <summary>What a made-up microphone hears, one sample at a time: -1 to 1, at <paramref name="rate"/> samples a second.</summary>
/// <param name="sample">Samples since the microphone's stream started.</param>
public delegate double Signal(long sample, int rate);

/// <summary>Signals for a made-up microphone.</summary>
public static class Signals
{
    public static readonly Signal Silence = static (_, _) => 0;

    /// <summary>A steady tone. 0.3 is about -13 dBFS.</summary>
    public static Signal Tone(double hz, double level = 0.3) => (n, rate) => level * Math.Sin(2 * Math.PI * hz * n / rate);

    /// <summary>Steady hiss, the same every run: white noise from a fixed seed.</summary>
    public static Signal Hiss(double level, int seed = 7)
    {
        // Worked out ahead, a minute of it, so a sample's value never depends on which thread asks or when.
        var random = new Random(seed);
        var noise = new float[48_000 * 60];
        for (var i = 0; i < noise.Length; i++) noise[i] = (float)(random.NextDouble() * 2 - 1);
        return (n, _) => level * noise[n % noise.Length];
    }

    /// <summary>Two signals at once.</summary>
    public static Signal Mix(Signal a, Signal b) => (n, rate) => a(n, rate) + b(n, rate);

    /// <summary>A tone that comes and goes, as speech does: <paramref name="onMs"/> on, <paramref name="offMs"/> off.</summary>
    public static Signal Bursts(double hz, double level, int onMs, int offMs) => (n, rate) =>
    {
        var period = (long)rate * (onMs + offMs) / 1000;
        var on = (long)rate * onMs / 1000;
        var at = n % period;
        if (at >= on) return 0;
        var edge = Math.Min(1.0, Math.Min(at, on - at) / (rate * 0.005));   // 5 ms ramps, no clicks
        return level * edge * Math.Sin(2 * Math.PI * hz * n / rate);
    };
}

/// <summary>
/// Made-up sound hardware behind <see cref="PortAudioHost.ForChecks"/>: microphones that play a known <see cref="Signal"/>
/// and speakers that record what the app plays, each stream calling the app's own callback at the device's real pace
/// with native buffers, as PortAudio does. Devices can be unplugged and plugged back in, as the system would tell it,
/// and a stream can be made to stop calling back without a word, as an unplugged USB headset's does.
/// </summary>
/// <remarks>⚠️ Like PortAudio, the device list is read when it starts and kept until it is started again: a device
/// plugged in meanwhile is not listed until <see cref="PortAudioHost.Refresh"/>, which the device watch starts when
/// <see cref="SystemDeviceCount"/> changes.</remarks>
public sealed class FakeSoundCard : IAudioDeviceLayer
{
    /// <summary>The host APIs by index, as Windows has them: the app ranks devices by these names.</summary>
    public static readonly string[] HostApis = ["Windows DirectSound", "MME", "Windows WASAPI", "Windows WDM-KS"];
    public const int DirectSound = 0, Mme = 1, Wasapi = 2, WdmKs = 3;

    private readonly object _gate = new();
    private readonly List<FakeDevice> _devices = [];
    private readonly List<FakeStream> _streams = [];
    private List<FakeDevice>? _listed;
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    /// <summary>How many times the device list has been read: each refresh reads it again.</summary>
    public int Starts { get; private set; }

    /// <summary>False to be a machine with no sound system at all.</summary>
    public bool Works { get; set; } = true;

    internal double Seconds => _clock.Elapsed.TotalSeconds;

    public FakeDevice AddInput(string name, Signal? signal = null, int hostApi = DirectSound, bool isDefault = false)
    {
        var device = new FakeDevice(this, name, input: true, hostApi) { Signal = signal ?? Signals.Silence, IsDefault = isDefault };
        lock (_gate) _devices.Add(device);
        return device;
    }

    public FakeDevice AddOutput(string name, int hostApi = DirectSound, bool isDefault = false)
    {
        var device = new FakeDevice(this, name, input: false, hostApi) { IsDefault = isDefault };
        lock (_gate) _devices.Add(device);
        return device;
    }

    /// <summary>Streams open now, on any device.</summary>
    public int OpenStreams { get { lock (_gate) return _streams.Count(s => !s.Closed); } }

    /// <summary>Streams open now on this device.</summary>
    public int OpenOn(FakeDevice device) { lock (_gate) return _streams.Count(s => !s.Closed && s.Device == device); }

    internal void Forget(FakeStream stream) { lock (_gate) _streams.Remove(stream); }

    internal void SetPlugged(FakeDevice device, bool plugged)
    {
        lock (_gate)
            foreach (var d in _devices.Where(d => d.SameHardware(device))) d.SetPlugged(plugged);
    }

    internal int StallOn(FakeDevice device)
    {
        lock (_gate)
        {
            var open = _streams.Where(s => !s.Closed && s.Device == device).ToList();
            foreach (var s in open) s.Stall();
            return open.Count;
        }
    }

    // ── What PortAudio would say ────────────────────────────────────────────────────

    public bool Initialize()
    {
        lock (_gate)
        {
            if (!Works) return false;
            _listed = [.. _devices.Where(d => d.Plugged)];
            Starts++;
            return true;
        }
    }

    public void Terminate()
    {
        List<FakeStream> open;
        lock (_gate)
        {
            _listed = null;
            open = [.. _streams];
        }
        // As Pa_Terminate does: whatever was still open is closed under its owner.
        foreach (var s in open) s.Kill();
    }

    public int DeviceCount { get { lock (_gate) return _listed?.Count ?? 0; } }

    public bool TryDeviceInfo(int device, out DeviceInfo info)
    {
        lock (_gate)
        {
            if (_listed is null || device < 0 || device >= _listed.Count) { info = default; return false; }
            info = _listed[device].Info;
            return true;
        }
    }

    public int DefaultInputDevice => DefaultOf(input: true);
    public int DefaultOutputDevice => DefaultOf(input: false);

    private int DefaultOf(bool input)
    {
        lock (_gate)
        {
            if (_listed is null) return -1;
            var index = _listed.FindIndex(d => d.IsInput == input && d.IsDefault);
            return index >= 0 ? index : _listed.FindIndex(d => d.IsInput == input);
        }
    }

    public string HostApiName(int hostApi) => hostApi >= 0 && hostApi < HostApis.Length ? HostApis[hostApi] : "";

    public bool IsFormatSupported(StreamParameters input, double sampleRate)
    {
        lock (_gate)
            return _listed is not null && input.device >= 0 && input.device < _listed.Count && _listed[input.device].Rates.Contains((int)sampleRate);
    }

    public long SystemDeviceCount { get { lock (_gate) return _devices.Count(d => d.Plugged); } }

    public IAudioStream Open(StreamParameters? input, StreamParameters? output, double sampleRate, uint framesPerBuffer, PortAudioSharp.Stream.Callback callback)
    {
        if (input is not null == output is not null) throw new InvalidOperationException("The fake sound card opens one direction at a time.");
        var parameters = input ?? output!.Value;
        if (parameters.sampleFormat != SampleFormat.Int16 || parameters.channelCount != 1)
            throw new InvalidOperationException("The fake sound card plays 16-bit mono only, as the app asks for.");

        lock (_gate)
        {
            if (_listed is null) throw new InvalidOperationException("PortAudio is not running.");
            if (parameters.device < 0 || parameters.device >= _listed.Count) throw new InvalidOperationException("Invalid device.");
            var device = _listed[parameters.device];
            if (device.IsInput != input is not null) throw new InvalidOperationException("That device does not go that way.");
            if (!device.Plugged) throw new InvalidOperationException("Device unavailable.");

            var stream = new FakeStream(this, device, (int)sampleRate, (int)framesPerBuffer, callback);
            _streams.Add(stream);
            device.Opened++;
            return stream;
        }
    }

    /// <summary>Waits until <paramref name="done"/> holds, checking every 20 ms. False if it never did.</summary>
    public static bool WaitFor(Func<bool> done, TimeSpan within)
    {
        var until = Stopwatch.StartNew();
        while (!done())
        {
            if (until.Elapsed > within) return false;
            Thread.Sleep(20);
        }
        return true;
    }
}

/// <summary>One made-up device: a microphone playing its <see cref="Signal"/>, or speakers recording what they play.</summary>
public sealed class FakeDevice
{
    private readonly FakeSoundCard _card;
    private readonly object _gate = new();
    private readonly List<short> _recorded = [];

    // What the speakers played lately, by when, for a microphone that hears them.
    private const int EchoKept = 48_000 * 4;
    private readonly short[] _echoRing = new short[EchoKept];
    private readonly long[] _echoAt = new long[EchoKept];

    internal FakeDevice(FakeSoundCard card, string name, bool input, int hostApi)
    {
        _card = card;
        Name = name;
        IsInput = input;
        HostApi = hostApi;
        Rates = hostApi == FakeSoundCard.Wasapi ? [48_000] : [8_000, 16_000, 44_100, 48_000];
    }

    public string Name { get; }
    public bool IsInput { get; }
    public int HostApi { get; }
    public bool IsDefault { get; set; }

    /// <summary>The rates a stream may open at. WASAPI in shared mode takes only its own, as on a real machine.</summary>
    public HashSet<int> Rates { get; }

    /// <summary>Whether the system has it: false is unplugged.</summary>
    public bool Plugged { get; private set; } = true;

    /// <summary>What a microphone hears. Swapped at any time; the next buffer uses the new one.</summary>
    public volatile Signal Signal = Signals.Silence;

    /// <summary>Speakers this microphone also hears, as in a room, so late and so much quieter.</summary>
    public (FakeDevice Speakers, int DelayMs, double Gain)? Hears { get; set; }

    /// <summary>Streams opened on it, ever.</summary>
    public int Opened { get; internal set; }

    /// <summary>Buffers handed to the app, ever.</summary>
    public long Callbacks => Interlocked.Read(ref _callbacks);
    private long _callbacks;

    internal DeviceInfo Info => new()
    {
        structVersion = 2, name = Name, hostApi = HostApi,
        maxInputChannels = IsInput ? 1 : 0, maxOutputChannels = IsInput ? 0 : 2,
        defaultLowInputLatency = 0.01, defaultLowOutputLatency = 0.01, defaultHighInputLatency = 0.1, defaultHighOutputLatency = 0.1,
        defaultSampleRate = 48_000,
    };

    /// <summary>Taken out: its streams stop calling back at once, and the system's count goes down, which the
    /// device watch sees. Still listed by PortAudio until it is started again, as a real unplugged device is. ⚠️ The
    /// same hardware under every host API goes with it, MME's cut-off name included.</summary>
    public void Unplug() => _card.SetPlugged(this, false);

    public void PlugIn() => _card.SetPlugged(this, true);

    internal void SetPlugged(bool plugged) => Plugged = plugged;

    /// <summary>Whether this is the same hardware as another, reached by another host API.</summary>
    internal bool SameHardware(FakeDevice other) => other.IsInput == IsInput
        && (other.Name == Name || other.Name.Length >= 30 && Name.StartsWith(other.Name, StringComparison.Ordinal)
                               || Name.Length >= 30 && other.Name.StartsWith(Name, StringComparison.Ordinal));

    /// <summary>Its open streams stop calling back without a word, as an unplugged USB headset's stream does while the
    /// system still lists it. A stream opened after this works.</summary>
    public int StallOpenStreams() => _card.StallOn(this);

    // ── What the speakers played ──────────────────────────────────────────────────────

    /// <summary>How many samples the speakers have played: a mark to read from later.</summary>
    public int Played { get { lock (_gate) return _recorded.Count; } }

    /// <summary>What the speakers played since <paramref name="mark"/>.</summary>
    public short[] PlayedSince(int mark)
    {
        lock (_gate) return mark >= _recorded.Count ? [] : [.. _recorded.GetRange(mark, _recorded.Count - mark)];
    }

    /// <summary>The rate the speakers were last played at: a microphone hears them only at the same rate.</summary>
    internal int PlayRate { get; private set; }

    internal void Record(ReadOnlySpan<short> samples, long cardSample, int rate)
    {
        lock (_gate)
        {
            PlayRate = rate;
            // Hours of sound would be a gigabyte; the checks never need more than a minute or two of it.
            if (_recorded.Count < 48_000 * 600) _recorded.AddRange(samples);
            for (var i = 0; i < samples.Length; i++)
            {
                var at = cardSample + i;
                var slot = (int)(at % EchoKept);
                _echoRing[slot] = samples[i];
                _echoAt[slot] = at;
            }
        }
        Interlocked.Increment(ref _callbacks);
    }

    /// <summary>What the speakers played at this moment, or silence if nothing was.</summary>
    internal short EchoAt(long cardSample)
    {
        if (cardSample < 0) return 0;
        lock (_gate)
        {
            var slot = (int)(cardSample % EchoKept);
            return _echoAt[slot] == cardSample ? _echoRing[slot] : (short)0;
        }
    }

    internal void Heard() => Interlocked.Increment(ref _callbacks);

    public override string ToString() => Name;
}

/// <summary>A stream on a made-up device: a thread calling the app's callback a buffer at a time, at the device's pace.</summary>
internal sealed class FakeStream : IAudioStream
{
    private readonly FakeSoundCard _card;
    private readonly int _rate, _frames;
    private readonly PortAudioSharp.Stream.Callback _callback;
    private readonly IntPtr _buffer;
    private readonly short[] _samples;
    private readonly object _gate = new();
    private Thread? _thread;
    private volatile bool _stop, _stalled, _dead;
    private bool _freed;

    public FakeStream(FakeSoundCard card, FakeDevice device, int rate, int frames, PortAudioSharp.Stream.Callback callback)
    {
        _card = card;
        Device = device;
        _rate = rate;
        _frames = frames;
        _callback = callback;
        _samples = new short[frames];
        _buffer = Marshal.AllocHGlobal(frames * sizeof(short));
    }

    public FakeDevice Device { get; }
    public bool Closed { get; private set; }

    public void Stall() => _stalled = true;

    /// <summary>PortAudio stopped under it: nothing calls back again, though its owner may still close it.</summary>
    public void Kill() { _dead = true; StopThread(); }

    public void Start()
    {
        lock (_gate)
        {
            if (Closed || _dead) throw new InvalidOperationException("The stream is closed.");
            if (_thread is not null) return;
            _stop = false;
            _thread = new Thread(Run) { IsBackground = true, Name = $"Fake sound: {Device.Name}" };
            _thread.Start();
        }
    }

    public void Stop() => StopThread();
    public void Abort() => StopThread();

    private void StopThread()
    {
        Thread? thread;
        lock (_gate) { _stop = true; thread = _thread; _thread = null; }
        if (thread is not null && thread != Thread.CurrentThread) thread.Join(TimeSpan.FromSeconds(5));
    }

    public void Dispose()
    {
        StopThread();
        lock (_gate)
        {
            Closed = true;
            if (_freed) return;
            _freed = true;
            Marshal.FreeHGlobal(_buffer);
        }
        _card.Forget(this);
    }

    private void Run()
    {
        var period = (double)_frames / _rate;
        var started = _card.Seconds;
        var startSample = (long)Math.Round(started * _rate);
        var micSample = 0L;
        long k = 0;

        while (!_stop)
        {
            var due = started + k * period;
            var now = _card.Seconds;
            if (now < due)
            {
                Thread.Sleep(Math.Max(1, (int)((due - now) * 1000)));
                continue;
            }

            // Far behind, as after the machine paused: a real device drops what it missed rather than rushing it.
            if (now - due > 0.25) { k = (long)((now - started) / period); continue; }

            var cardSample = startSample + k * _frames;
            k++;
            if (_stalled || _dead || !Device.Plugged) continue;

            lock (_gate)
            {
                if (_freed || _stop) break;
                if (Device.IsInput) Hear(cardSample, ref micSample);
                else Marshal.Copy(new short[_frames], 0, _buffer, _frames);

                var time = new StreamCallbackTimeInfo();
                var result = _callback(Device.IsInput ? _buffer : IntPtr.Zero, Device.IsInput ? IntPtr.Zero : _buffer, (uint)_frames, ref time, 0, IntPtr.Zero);

                if (Device.IsInput) Device.Heard();
                else
                {
                    Marshal.Copy(_buffer, _samples, 0, _frames);
                    Device.Record(_samples, cardSample, _rate);
                }
                if (result != StreamCallbackResult.Continue) break;
            }
        }
    }

    private void Hear(long cardSample, ref long micSample)
    {
        var signal = Device.Signal;
        var room = Device.Hears;
        for (var i = 0; i < _frames; i++)
        {
            var value = signal(micSample++, _rate) * 32767;
            if (room is { } r && r.Speakers.PlayRate == _rate)
                value += r.Speakers.EchoAt(cardSample + i - (long)r.DelayMs * _rate / 1000) * r.Gain;
            _samples[i] = (short)Math.Clamp(Math.Round(value), short.MinValue, short.MaxValue);
        }
        Marshal.Copy(_samples, 0, _buffer, _frames);
    }
}
