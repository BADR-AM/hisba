using System.IO;
using System.Runtime.InteropServices;

namespace BuffetManager.App.Helpers;

/// <summary>
/// مسجل صوت ويندوز خفيف بصيغة PCM 16kHz Mono 16-bit متوافق مباشرة مع Whisper.net بدون مكتبات صوتية ثقيلة.
/// </summary>
public sealed class WinMmAudioRecorder : IDisposable
{
    private const int SampleRate = 16000;
    private const int Channels = 1;
    private const int BitsPerSample = 16;
    private const int BufferCount = 4;
    private const int BufferBytes = SampleRate * 2 / 4; // 250ms per buffer
    private const int MM_WIM_DATA = 0x3C0;

    private delegate void WaveInProc(IntPtr hwi, int uMsg, IntPtr dwInstance, IntPtr dwParam1, IntPtr dwParam2);

    [StructLayout(LayoutKind.Sequential)]
    private struct WAVEFORMATEX
    {
        public ushort wFormatTag;
        public ushort nChannels;
        public uint nSamplesPerSec;
        public uint nAvgBytesPerSec;
        public ushort nBlockAlign;
        public ushort wBitsPerSample;
        public ushort cbSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WAVEHDR
    {
        public IntPtr lpData;
        public uint dwBufferLength;
        public uint dwBytesRecorded;
        public IntPtr dwUser;
        public uint dwFlags;
        public uint dwLoops;
        public IntPtr lpNext;
        public IntPtr reserved;
    }

    [DllImport("winmm.dll")]
    private static extern int waveInOpen(out IntPtr phwi, uint uDeviceID, ref WAVEFORMATEX pwfx, WaveInProc dwCallback, IntPtr dwInstance, uint fdwOpen);
    [DllImport("winmm.dll")]
    private static extern int waveInPrepareHeader(IntPtr hwi, IntPtr pwh, uint cbwh);
    [DllImport("winmm.dll")]
    private static extern int waveInUnprepareHeader(IntPtr hwi, IntPtr pwh, uint cbwh);
    [DllImport("winmm.dll")]
    private static extern int waveInAddBuffer(IntPtr hwi, IntPtr pwh, uint cbwh);
    [DllImport("winmm.dll")]
    private static extern int waveInStart(IntPtr hwi);
    [DllImport("winmm.dll")]
    private static extern int waveInStop(IntPtr hwi);
    [DllImport("winmm.dll")]
    private static extern int waveInReset(IntPtr hwi);
    [DllImport("winmm.dll")]
    private static extern int waveInClose(IntPtr hwi);

    private IntPtr _hWaveIn;
    private WaveInProc? _callback;
    private readonly List<byte> _recordedPcm = new();
    private readonly object _sync = new();
    private readonly IntPtr[] _hdrPtrs = new IntPtr[BufferCount];
    private readonly GCHandle[] _bufHandles = new GCHandle[BufferCount];
    private readonly object _lifecycleLock = new();
    private volatile bool _isRecording;
    private bool _disposed;

    public bool IsRecording => _isRecording;

    public void Start()
    {
        lock (_lifecycleLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_isRecording) return;
            lock (_sync) _recordedPcm.Clear();

            var fmt = new WAVEFORMATEX
            {
                wFormatTag = 1, // PCM
                nChannels = Channels,
                nSamplesPerSec = SampleRate,
                wBitsPerSample = BitsPerSample,
                nBlockAlign = Channels * (BitsPerSample / 8),
                nAvgBytesPerSec = SampleRate * Channels * (BitsPerSample / 8),
                cbSize = 0
            };

            _callback = OnWaveInCallback;
            const uint CALLBACK_FUNCTION = 0x00030000;
            const uint WAVE_MAPPER = 0xFFFFFFFF;

            int res = waveInOpen(out _hWaveIn, WAVE_MAPPER, ref fmt, _callback, IntPtr.Zero, CALLBACK_FUNCTION);
            if (res != 0 || _hWaveIn == IntPtr.Zero)
                throw new InvalidOperationException("تعذر فتح الميكروفون أو لا يوجد ميكروفون متصل.");

            try
            {
                uint hdrSize = (uint)Marshal.SizeOf<WAVEHDR>();
                for (int i = 0; i < BufferCount; i++)
                {
                    var data = new byte[BufferBytes];
                    _bufHandles[i] = GCHandle.Alloc(data, GCHandleType.Pinned);
                    var hdr = new WAVEHDR
                    {
                        lpData = _bufHandles[i].AddrOfPinnedObject(),
                        dwBufferLength = (uint)BufferBytes
                    };
                    _hdrPtrs[i] = Marshal.AllocHGlobal((int)hdrSize);
                    Marshal.StructureToPtr(hdr, _hdrPtrs[i], false);

                    int prepRes = waveInPrepareHeader(_hWaveIn, _hdrPtrs[i], hdrSize);
                    if (prepRes != 0)
                        throw new InvalidOperationException($"تعذر تهيئة ذاكرة الصوت (WinMM={prepRes}).");

                    int addRes = waveInAddBuffer(_hWaveIn, _hdrPtrs[i], hdrSize);
                    if (addRes != 0)
                        throw new InvalidOperationException($"تعذر إضافة مخزن الصوت (WinMM={addRes}).");
                }

                _isRecording = true;
                int startRes = waveInStart(_hWaveIn);
                if (startRes != 0)
                {
                    _isRecording = false;
                    throw new InvalidOperationException($"تعذر بدء التسجيل من الميكروفون (WinMM={startRes}).");
                }
            }
            catch
            {
                _isRecording = false;
                CleanupDevice();
                throw;
            }
        }
    }

    private void OnWaveInCallback(IntPtr hwi, int uMsg, IntPtr dwInstance, IntPtr dwParam1, IntPtr dwParam2)
    {
        if (uMsg != MM_WIM_DATA || !_isRecording || dwParam1 == IntPtr.Zero)
            return;

        try
        {
            var hdr = Marshal.PtrToStructure<WAVEHDR>(dwParam1);
            if (hdr.dwBytesRecorded > 0 && hdr.lpData != IntPtr.Zero)
            {
                var chunk = new byte[hdr.dwBytesRecorded];
                Marshal.Copy(hdr.lpData, chunk, 0, chunk.Length);
                lock (_sync) _recordedPcm.AddRange(chunk);
            }

            if (_isRecording && _hWaveIn != IntPtr.Zero)
            {
                _ = waveInAddBuffer(_hWaveIn, dwParam1, (uint)Marshal.SizeOf<WAVEHDR>());
            }
        }
        catch
        {
            // Swallow transient callback errors during teardown
        }
    }

    public short[] StopAndGetPcm16Samples()
    {
        lock (_lifecycleLock)
        {
            if (!_isRecording)
                return Array.Empty<short>();

            _isRecording = false;
            CleanupDevice();

            byte[] raw;
            lock (_sync)
                raw = _recordedPcm.ToArray();

            int count = raw.Length / 2;
            var samples = new short[count];
            Buffer.BlockCopy(raw, 0, samples, 0, count * 2);
            return samples;
        }
    }

    private void CleanupDevice()
    {
        if (_hWaveIn != IntPtr.Zero)
        {
            try { waveInStop(_hWaveIn); } catch { }
            try { waveInReset(_hWaveIn); } catch { }

            uint hdrSize = (uint)Marshal.SizeOf<WAVEHDR>();
            for (int i = 0; i < BufferCount; i++)
            {
                if (_hdrPtrs[i] != IntPtr.Zero)
                {
                    try { waveInUnprepareHeader(_hWaveIn, _hdrPtrs[i], hdrSize); } catch { }
                    Marshal.FreeHGlobal(_hdrPtrs[i]);
                    _hdrPtrs[i] = IntPtr.Zero;
                }
                if (_bufHandles[i].IsAllocated)
                    _bufHandles[i].Free();
            }

            try { waveInClose(_hWaveIn); } catch { }
            _hWaveIn = IntPtr.Zero;
        }
    }

    ~WinMmAudioRecorder() => Dispose(false);

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    private void Dispose(bool disposing)
    {
        lock (_lifecycleLock)
        {
            if (_disposed) return;
            _disposed = true;
            _isRecording = false;
            CleanupDevice();
            if (disposing)
            {
                lock (_sync) _recordedPcm.Clear();
            }
        }
    }
}
