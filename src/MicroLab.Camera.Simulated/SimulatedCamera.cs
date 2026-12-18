using System.Diagnostics;
using MicroLab.Core;
using MicroLab.Imaging;
using Microsoft.Extensions.DependencyInjection;

namespace MicroLab.Camera.Simulated;

/// <summary>Настройки эмулятора.</summary>
public sealed class SimulatedCameraOptions
{
    public int CameraCount { get; set; } = 1;
    public double Fps { get; set; } = 25;
    public IReadOnlyList<(int Width, int Height)> Resolutions { get; set; } =
        [(1280, 720), (1920, 1080), (2592, 1944), (3840, 2160)];
}

public sealed class SimulatedCameraProvider(SimulatedCameraOptions? options = null) : ICameraProvider
{
    private readonly SimulatedCameraOptions _options = options ?? new SimulatedCameraOptions();

    public string Name => "Simulated";

    public IReadOnlyList<CameraInfo> Enumerate() =>
        Enumerable.Range(1, _options.CameraCount)
            .Select(i => new CameraInfo(Name, $"sim-{i}", $"Эмулятор камеры {i}", false,
                _options.Resolutions.Select((r, idx) => new Resolution(idx, r.Width, r.Height)).ToList()))
            .ToList();

    public ICamera Open(CameraInfo info) => new SimulatedCamera(info, _options.Fps);
}

/// <summary>
/// Эмулятор: генерирует движущийся тестовый узор Bgr32 с заданной частотой.
/// Яркость зависит от выдержки и усиления — удобно проверять элементы управления.
/// </summary>
public sealed class SimulatedCamera : ICamera, ICameraImageControls, ICameraOrientation
{
    private readonly double _fps;
    private readonly FpsMeter _meter = new();
    private Thread? _thread;
    private volatile bool _run;
    private Frame? _latest;
    private long _total;
    private int _orientationBits;
    private byte[] _pattern = [];

    public SimulatedCamera(CameraInfo info, double fps)
    {
        Info = info;
        _fps = fps;
    }

    public CameraInfo Info { get; }
    public Resolution? CurrentResolution { get; private set; }
    public bool IsRunning => _run;
    public FrameLease? AcquireLatestFrame()
    {
        while (true)
        {
            Frame? frame = Volatile.Read(ref _latest);
            if (frame is null) return null;
            try { return frame.AcquireLease(); }
            catch (ObjectDisposedException) { }
        }
    }
    public double MeasuredFps => _meter.Fps;
    public long TotalFrames => Interlocked.Read(ref _total);
    public ICameraImageControls? Controls => this;
    public FrameOrientation Orientation
    {
        get => FrameOrientation.FromBits(Volatile.Read(ref _orientationBits));
        set => Volatile.Write(ref _orientationBits, value.ToBits());
    }

    public event EventHandler? FrameArrived;
    public event EventHandler<CameraFault>? Faulted;
    public event EventHandler? ExposureChanged;

    public void Start(Resolution resolution)
    {
        Stop();
        CurrentResolution = resolution;
        _pattern = BuildPattern(resolution.Width + 256, resolution.Height);
        _meter.Reset();
        Interlocked.Exchange(ref _latest, null)?.Dispose();
        _run = true;
        _thread = new Thread(Loop) { IsBackground = true, Name = "SimulatedCamera" };
        _thread.Start();
    }

    public void Stop()
    {
        _run = false;
        if (_thread is { } t && t != Thread.CurrentThread) t.Join();
        _thread = null;
        Interlocked.Exchange(ref _latest, null)?.Dispose();
    }

    public void Dispose() => Stop();

    /// <summary>Для тестов: имитировать отключение камеры.</summary>
    public void SimulateFault(CameraFaultKind kind = CameraFaultKind.Disconnected)
    {
        _run = false;
        Interlocked.Exchange(ref _latest, null)?.Dispose();
        Faulted?.Invoke(this, new CameraFault(kind, "Имитация сбоя камеры"));
    }

    private static byte[] BuildPattern(int w, int h)
    {
        var p = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
        {
            int row = y * w * 4;
            for (int x = 0; x < w; x++)
            {
                int i = row + x * 4;
                bool cell = ((x / 64) + (y / 64)) % 2 == 0;
                p[i] = (byte)(x & 255);                    // B
                p[i + 1] = (byte)(y * 255 / Math.Max(1, h - 1)); // G
                p[i + 2] = cell ? (byte)200 : (byte)40;    // R
                p[i + 3] = 255;
            }
        }
        return p;
    }

    private void Loop()
    {
        var res = CurrentResolution!.Value;
        int w = res.Width, h = res.Height, srcStride = (w + 256) * 4, dstStride = w * 4;
        var sw = Stopwatch.StartNew();
        long seq = 0;
        while (_run)
        {
            int shift = (int)(seq * 4 % 256);
            var buffer = CameraFramePool.Shared.TryRent(checked(dstStride * h));
            if (buffer is not null)
            {
                try
                {
                    byte[] data = buffer.Buffer;
                    for (int y = 0; y < h; y++)
                        Buffer.BlockCopy(_pattern, y * srcStride + shift * 4, data, y * dstStride, dstStride);
                    ApplyBrightness(data, checked(dstStride * h));
                    FrameOrientationTransform.Apply(Orientation, data, w, h, dstStride, PixelFormat.Bgr32);
                    if (!_run) continue;
                    var frame = new Frame(w, h, PixelFormat.Bgr32, data, dstStride, seq, DateTimeOffset.Now, buffer);
                    buffer = null;
                    Frame? previous = Interlocked.Exchange(ref _latest, frame);
                    Interlocked.Increment(ref _total);
                    _meter.Tick();
                    try { FrameArrived?.Invoke(this, EventArgs.Empty); }
                    finally { previous?.Dispose(); }
                }
                finally { buffer?.Dispose(); }
            }
            seq++;
            var next = TimeSpan.FromSeconds(seq / _fps) - sw.Elapsed;
            if (next > TimeSpan.Zero) Thread.Sleep(next);
        }
    }

    private void ApplyBrightness(byte[] data, int length)
    {
        // Только при ручной экспозиции; 10 мс и 100 % = исходная яркость
        if (AutoExposure) return;
        double k = ExposureTimeUs / 10000.0 * Gain / 100.0;
        if (Math.Abs(k - 1) < 0.01) return;
        Span<byte> lut = stackalloc byte[256];
        for (int i = 0; i < 256; i++) lut[i] = (byte)Math.Clamp(i * k, 0, 255);
        for (int i = 0; i < length; i += 4)
        {
            data[i] = lut[data[i]];
            data[i + 1] = lut[data[i + 1]];
            data[i + 2] = lut[data[i + 2]];
        }
    }

    // ---- ICameraImageControls ----
    private bool _auto = true;
    private uint _expo = 10000;
    private ushort _gain = 100;

    public bool AutoExposure
    {
        get => _auto;
        set { _auto = value; ExposureChanged?.Invoke(this, EventArgs.Empty); }
    }
    public uint ExposureTimeUs
    {
        get => _expo;
        set => _expo = Math.Clamp(value, ExposureTimeRange.Min, ExposureTimeRange.Max);
    }
    public (uint Min, uint Max) ExposureTimeRange => (100, 1_000_000);
    public ushort Gain
    {
        get => _gain;
        set => _gain = Math.Clamp(value, (ushort)100, (ushort)1000);
    }
    public (ushort Min, ushort Max)? GainRange => (100, 1000);
    public bool SupportsWhiteBalance => true;
    public void WhiteBalanceOnce() { }
}

/// <summary>Модуль эмулятора камеры.</summary>
public sealed class SimulatedCameraModule : IMicroLabModule
{
    private readonly SimulatedCameraOptions _options;
    public SimulatedCameraModule() : this(new SimulatedCameraOptions()) { }
    public SimulatedCameraModule(SimulatedCameraOptions options) => _options = options;
    public string Name => "Эмулятор камеры";
    public void Register(IServiceCollection services) =>
        services.AddSingleton<ICameraProvider>(new SimulatedCameraProvider(_options));
}
