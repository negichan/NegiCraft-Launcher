using System.Runtime.InteropServices;

namespace NegiCraftLauncher.App.Media;

/// <summary>
/// Minimal <c>winmm.dll</c> <c>waveOut</c> PCM audio sink shared by the Media Foundation and ffmpeg
/// fallback video backends. Volume is scaled directly on 16-bit PCM samples so it never modifies
/// the global process or system mixer.
/// </summary>
internal sealed class WaveOutPlayer : IDisposable
{
    private const int WaveMapper = -1;
    private const int WaveFormatPcm = 1;
    private const int WhdrDone = 0x00000001;
    private const int WhdrPrepared = 0x00000002;
    private const int BufferCount = 16;

    private readonly object _sync = new();
    private IntPtr _handle;
    private readonly Slot[] _slots = new Slot[BufferCount];
    private int _nextSlot;
    private int _volume;
    private bool _paused;
    private bool _disposed;

    public int SampleRate { get; }
    public int Channels { get; }

    public WaveOutPlayer(int sampleRate, int channels)
    {
        SampleRate = sampleRate;
        Channels = channels;
        for (var i = 0; i < _slots.Length; i++)
            _slots[i] = new Slot();

        var blockAlign = (ushort)(channels * 2);
        var format = new WaveFormatEx
        {
            FormatTag = WaveFormatPcm,
            Channels = (ushort)channels,
            SamplesPerSec = (uint)sampleRate,
            AvgBytesPerSec = (uint)(sampleRate * blockAlign),
            BlockAlign = blockAlign,
            BitsPerSample = 16,
            Size = 0,
        };

        var result = waveOutOpen(out _handle, WaveMapper, ref format, IntPtr.Zero, IntPtr.Zero, 0);
        if (result != 0 || _handle == IntPtr.Zero)
            throw new InvalidOperationException($"waveOutOpen failed ({result}).");
    }

    public int Volume
    {
        get => Volatile.Read(ref _volume);
        set => Volatile.Write(ref _volume, Math.Clamp(value, 0, 100));
    }

    public void SetPaused(bool paused)
    {
        lock (_sync)
        {
            if (_disposed || _handle == IntPtr.Zero || _paused == paused) return;
            _paused = paused;
            if (paused) waveOutPause(_handle);
            else waveOutRestart(_handle);
        }
    }

    public void Reset()
    {
        lock (_sync)
        {
            if (_disposed || _handle == IntPtr.Zero) return;
            waveOutReset(_handle);
            foreach (var slot in _slots)
                ReleaseSlot(slot);
            if (_paused) waveOutPause(_handle);
        }
    }

    /// <summary>Submits a chunk of signed 16-bit interleaved PCM samples, waiting briefly if all buffers are busy.</summary>
    public unsafe void Write(ReadOnlySpan<byte> pcm, CancellationToken cancellationToken)
    {
        if (pcm.IsEmpty) return;

        var volume = Volume;
        // Scale into a fresh buffer owned by the slot so caller buffers can be reused immediately.
        var copy = pcm.ToArray();
        if (volume <= 0)
        {
            Array.Clear(copy);
        }
        else if (volume < 100)
        {
            var gain = volume / 100.0f;
            fixed (byte* p = copy)
            {
                var samples = (short*)p;
                var count = copy.Length / 2;
                for (var i = 0; i < count; i++)
                    samples[i] = (short)Math.Clamp((int)(samples[i] * gain), short.MinValue, short.MaxValue);
            }
        }

        while (!cancellationToken.IsCancellationRequested)
        {
            lock (_sync)
            {
                if (_disposed || _handle == IntPtr.Zero) return;

                var slot = _slots[_nextSlot];
                if (slot.InUse)
                {
                    if ((slot.Header.Flags & WhdrDone) != 0)
                    {
                        ReleaseSlot(slot);
                    }
                    else if (_paused)
                    {
                        // Avoid blocking a paused worker forever.
                        return;
                    }
                }

                if (!slot.InUse)
                {
                    slot.Pin = GCHandle.Alloc(copy, GCHandleType.Pinned);
                    slot.Header = new WaveHdr
                    {
                        Data = slot.Pin.AddrOfPinnedObject(),
                        BufferLength = (uint)copy.Length,
                    };
                    var prep = waveOutPrepareHeader(_handle, ref slot.Header, (uint)Marshal.SizeOf<WaveHdr>());
                    if (prep != 0)
                    {
                        slot.Pin.Free();
                        slot.Pin = default;
                        return;
                    }
                    slot.InUse = true;
                    var write = waveOutWrite(_handle, ref slot.Header, (uint)Marshal.SizeOf<WaveHdr>());
                    if (write != 0)
                    {
                        ReleaseSlot(slot);
                        return;
                    }
                    _nextSlot = (_nextSlot + 1) % _slots.Length;
                    return;
                }
            }

            if (cancellationToken.WaitHandle.WaitOne(5))
                return;
        }
    }

    private void ReleaseSlot(Slot slot)
    {
        if (!slot.InUse) return;
        if ((slot.Header.Flags & WhdrPrepared) != 0 && _handle != IntPtr.Zero)
            waveOutUnprepareHeader(_handle, ref slot.Header, (uint)Marshal.SizeOf<WaveHdr>());
        if (slot.Pin.IsAllocated)
            slot.Pin.Free();
        slot.Header = default;
        slot.InUse = false;
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            if (_handle != IntPtr.Zero)
            {
                waveOutReset(_handle);
                foreach (var slot in _slots)
                    ReleaseSlot(slot);
                waveOutClose(_handle);
                _handle = IntPtr.Zero;
            }
        }
    }

    private sealed class Slot
    {
        public WaveHdr Header;
        public GCHandle Pin;
        public bool InUse;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    private struct WaveFormatEx
    {
        public ushort FormatTag;
        public ushort Channels;
        public uint SamplesPerSec;
        public uint AvgBytesPerSec;
        public ushort BlockAlign;
        public ushort BitsPerSample;
        public ushort Size;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WaveHdr
    {
        public IntPtr Data;
        public uint BufferLength;
        public uint BytesRecorded;
        public IntPtr User;
        public uint Flags;
        public uint Loops;
        public IntPtr Next;
        public IntPtr Reserved;
    }

    [DllImport("winmm.dll")]
    private static extern int waveOutOpen(out IntPtr phwo, int deviceId, ref WaveFormatEx pwfx,
        IntPtr dwCallback, IntPtr dwInstance, uint fdwOpen);

    [DllImport("winmm.dll")]
    private static extern int waveOutPrepareHeader(IntPtr hwo, ref WaveHdr pwh, uint cbwh);

    [DllImport("winmm.dll")]
    private static extern int waveOutUnprepareHeader(IntPtr hwo, ref WaveHdr pwh, uint cbwh);

    [DllImport("winmm.dll")]
    private static extern int waveOutWrite(IntPtr hwo, ref WaveHdr pwh, uint cbwh);

    [DllImport("winmm.dll")]
    private static extern int waveOutPause(IntPtr hwo);

    [DllImport("winmm.dll")]
    private static extern int waveOutRestart(IntPtr hwo);

    [DllImport("winmm.dll")]
    private static extern int waveOutReset(IntPtr hwo);

    [DllImport("winmm.dll")]
    private static extern int waveOutClose(IntPtr hwo);
}
