using System.Runtime.InteropServices;
using System.Text;

namespace EveConsole.Services;

/// <summary>What the microphone, the dictation and Mumble share about sound: device names, and a recording as a WAV file.</summary>
internal static class SoundFormat
{
    private static class NativePa
    {
        // The library PortAudioSharp has already loaded, by the name it imports itself.
        private const string Lib = "portaudio";

        [StructLayout(LayoutKind.Sequential)]
        internal struct HostApiInfo
        {
            public int    structVersion;
            public int    type;
            public IntPtr name;
            public int    deviceCount;
            public int    defaultInputDevice;
            public int    defaultOutputDevice;
        }

        [DllImport(Lib, EntryPoint = "Pa_GetHostApiInfo")]
        internal static extern IntPtr GetHostApiInfo(int hostApi);
    }

    /// <remarks>⚠️ Read under PortAudio's lock, through <see cref="PortAudioHost.Read"/>: the name is a pointer into
    /// PortAudio's own table, which a refresh frees. Read outside it, opening the sound popup during a device change
    /// read freed memory.</remarks>
    internal static string HostApiName(int hostApi)
    {
        if (PortAudioHost.ForChecks is { } fake) return PortAudioHost.Read(() => fake.HostApiName(hostApi), "");
        try
        {
            return PortAudioHost.Read(() =>
            {
                var p = NativePa.GetHostApiInfo(hostApi);
                if (p == IntPtr.Zero) return "";
                return Marshal.PtrToStringAnsi(Marshal.PtrToStructure<NativePa.HostApiInfo>(p).name) ?? "";
            }, "");
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { return ""; }
    }

    internal static byte[] BuildWav(byte[] pcmBytes)
    {
        const int SampleRate = 16000;
        int dataLen = pcmBytes.Length;
        using var ms = new MemoryStream(44 + dataLen);
        using var bw = new BinaryWriter(ms, Encoding.Latin1, leaveOpen: true);

        bw.Write(Encoding.ASCII.GetBytes("RIFF"));
        bw.Write(36 + dataLen);
        bw.Write(Encoding.ASCII.GetBytes("WAVE"));
        bw.Write(Encoding.ASCII.GetBytes("fmt "));
        bw.Write(16);
        bw.Write((short)1);        // PCM
        bw.Write((short)1);        // mono
        bw.Write(SampleRate);
        bw.Write(SampleRate * 2);  // byte rate
        bw.Write((short)2);        // block align
        bw.Write((short)16);       // bits per sample
        bw.Write(Encoding.ASCII.GetBytes("data"));
        bw.Write(dataLen);
        bw.Write(pcmBytes);

        return ms.ToArray();
    }
}
