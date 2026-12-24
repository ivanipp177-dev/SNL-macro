using MicroLab.Core;
using MicroLab.Imaging;
using Microsoft.Extensions.DependencyInjection;

namespace MicroLab.Camera.ToupTek;

/// <summary>Камеры ToupTek (ToupCamSDK). Обёртка над классом производителя <c>Toupcam</c>.</summary>
public sealed class ToupTekCameraProvider : ICameraProvider
{
    private static readonly object InitLock = new();
    private static bool _initialized;

    public string Name => "ToupTek";

    /// <summary>Ошибка загрузки toupcam.dll, если была.</summary>
    public string? LoadError { get; private set; }

    private void EnsureInit()
    {
        lock (InitLock)
        {
            if (_initialized) return;
            _initialized = true;
            try { Toupcam.GigeEnable(null); } // поддержка GigE-камер; для USB не мешает
            catch (EntryPointNotFoundException) { }
        }
    }

    public IReadOnlyList<CameraInfo> Enumerate()
    {
        try
        {
            EnsureInit();
            var devices = Toupcam.EnumV2();
            LoadError = null;
            return devices.Select(d => new CameraInfo(
                    Name, d.id, d.displayname,
                    (d.model.flag & (ulong)Toupcam.eFLAG.FLAG_MONO) != 0,
                    Enumerable.Range(0, (int)Math.Min(d.model.preview, (uint)d.model.res.Length))
                        .Select(i => new Resolution(i, (int)d.model.res[i].width, (int)d.model.res[i].height))
                        .ToList()) { Model = d.model.name })
                .ToList();
        }
        catch (DllNotFoundException ex)
        {
            LoadError = "Не найден toupcam.dll рядом с программой. " + ex.Message;
            return [];
        }
    }

    public ICamera Open(CameraInfo info)
    {
        EnsureInit();
        var cam = Toupcam.Open(info.Id) ?? throw new InvalidOperationException($"Не удалось открыть камеру «{info.Name}».");
        return new ToupTekCamera(info, cam);
    }
}

public sealed class ToupTekCamera : ICamera, ICameraImageControls, ICameraOrientation, ICameraIdentity
{
    private readonly Toupcam _cam;
    private readonly object _lock = new();
    private readonly FpsMeter _meter = new();
    private Frame? _latest;
    private long _total;
    private long _seq;
    private int _orientationBits;
    private int _width, _height;
    private volatile bool _running;
    private bool _disposed;

    internal ToupTekCamera(CameraInfo info, Toupcam cam)
    {
        Info = info;
        _cam = cam;
        // Bgr32 — родной формат WPF (как в примере SDK demowpf)
        _cam.put_Option(Toupcam.eOPTION.OPTION_RGB, 2);
        _cam.put_Option(Toupcam.eOPTION.OPTION_BYTEORDER, 1);
        // отдельный поток для колбэков, чтобы обработка кадра не тормозила приём
        _cam.put_Option(Toupcam.eOPTION.OPTION_CALLBACK_THREAD, 1);
        _cam.put_AutoExpoEnable(true);
        // Read once on open: the serial number does not change while the device is open.
        SerialNumber = TryGetSerialNumber(_cam);
    }

    public CameraInfo Info { get; }
    public string Model => Info.Model ?? Info.Name;
    /// <summary>Cached serial number, or null when the SDK cannot report it.</summary>
    public string? SerialNumber { get; }
    public Resolution? CurrentResolution { get; private set; }

    private static string? TryGetSerialNumber(Toupcam camera) =>
        CameraSerialNumber.TryRead(() => ReadSerialNumberFromSdk(camera));

    private static string? ReadSerialNumberFromSdk(Toupcam camera)
    {
        // Wrapper versions differ: newer ones expose a SerialNumber property,
        // older ones expose bool get_SerialNumber(out string). Reflection keeps both compiling.
        Type type = camera.GetType();
        if (type.GetProperty("SerialNumber")?.GetValue(camera) is { } value)
            return value.ToString();
        var method = type.GetMethod("get_SerialNumber", [typeof(string).MakeByRefType()]);
        if (method is null) return null;
        object?[] args = [null];
        return method.Invoke(camera, args) is true ? args[0] as string : null;
    }
    public bool IsRunning => _running;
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
    public long TotalFrames => Interlocked.Read(ref _total);
    public ICameraImageControls? Controls => this;
    public FrameOrientation Orientation
    {
        get => FrameOrientation.FromBits(Volatile.Read(ref _orientationBits));
        set => Volatile.Write(ref _orientationBits, value.ToBits());
    }

    public double MeasuredFps
    {
        get
        {
            if (_cam.get_FrameRate(out uint n, out uint t, out _) && t > 0) return n * 1000.0 / t;
            return _meter.Fps;
        }
    }

    public event EventHandler? FrameArrived;
    public event EventHandler<CameraFault>? Faulted;
    public event EventHandler? ExposureChanged;

    public void Start(Resolution resolution)
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_running)
            {
                _running = false;
                _cam.Stop();
            }
            ClearLatestFrame();
            if (!_cam.put_eSize((uint)resolution.Index))
                throw new InvalidOperationException($"Камера не приняла разрешение {resolution}.");
            if (!_cam.get_FinalSize(out _width, out _height))
                throw new InvalidOperationException("Не удалось получить размер кадра.");
            CurrentResolution = resolution;
            Volatile.Write(ref _latest, null);
            _seq = 0;
            _meter.Reset();
            _running = true;
            if (!_cam.StartPullModeWithCallback(OnEvent))
            {
                _running = false;
                throw new InvalidOperationException("Не удалось запустить камеру.");
            }
        }
    }

    public void Stop()
    {
        lock (_lock)
        {
            if (_running)
            {
                _running = false;
                _cam.Stop();
            }
            ClearLatestFrame();
        }
    }

    // Вызывается из потока toupcam.dll
    private void OnEvent(Toupcam.eEVENT evt)
    {
        switch (evt)
        {
            case Toupcam.eEVENT.EVENT_IMAGE:
                PullFrame();
                break;
            case Toupcam.eEVENT.EVENT_EXPOSURE:
                ExposureChanged?.Invoke(this, EventArgs.Empty);
                break;
            case Toupcam.eEVENT.EVENT_DISCONNECTED:
                _running = false;
                ClearLatestFrame();
                Faulted?.Invoke(this, new CameraFault(CameraFaultKind.Disconnected, "Камера отключена."));
                break;
            case Toupcam.eEVENT.EVENT_ERROR:
                _running = false;
                ClearLatestFrame();
                Faulted?.Invoke(this, new CameraFault(CameraFaultKind.Error, "Ошибка камеры."));
                break;
            case Toupcam.eEVENT.EVENT_NOFRAMETIMEOUT:
                Faulted?.Invoke(this, new CameraFault(CameraFaultKind.NoFrameTimeout, "Камера перестала отдавать кадры."));
                break;
        }
    }

    private void PullFrame()
    {
        if (!_running) return;
        int w = _width, h = _height, stride = checked(w * 4);
        var buffer = CameraFramePool.Shared.TryRent(checked(stride * h));
        if (buffer is null) return;
        try
        {
            if (!_cam.PullImage(buffer.Buffer, 0, 32, stride, out Toupcam.FrameInfoV4 _)) return;
            if (!_running) return;
            FrameOrientationTransform.Apply(Orientation, buffer.Buffer, w, h, stride, PixelFormat.Bgr32);

            var frame = new Frame(w, h, PixelFormat.Bgr32, buffer.Buffer, stride, _seq++, DateTimeOffset.Now, buffer);
            buffer = null;
            Frame? previous = Interlocked.Exchange(ref _latest, frame);
            Interlocked.Increment(ref _total);
            _meter.Tick();
            try { FrameArrived?.Invoke(this, EventArgs.Empty); }
            finally { previous?.Dispose(); }
        }
        finally
        {
            buffer?.Dispose();
        }
    }

    private void ClearLatestFrame() => Interlocked.Exchange(ref _latest, null)?.Dispose();

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            _running = false;
            try { _cam.Close(); } // останавливает поток SDK
            finally { ClearLatestFrame(); }
        }
    }

    // ---- ICameraImageControls ----
    public bool AutoExposure
    {
        get => _cam.get_AutoExpoEnable(out bool on) && on;
        set => _cam.put_AutoExpoEnable(value);
    }
    public uint ExposureTimeUs
    {
        get => _cam.get_ExpoTime(out uint t) ? t : 0;
        set => _cam.put_ExpoTime(value);
    }
    public (uint Min, uint Max) ExposureTimeRange =>
        _cam.get_ExpTimeRange(out uint lo, out uint hi, out _) ? (lo, Math.Max(lo, hi)) : (0u, 0u);
    public ushort Gain
    {
        get => _cam.get_ExpoAGain(out ushort g) ? g : (ushort)100;
        set => _cam.put_ExpoAGain(value);
    }
    public (ushort Min, ushort Max)? GainRange =>
        _cam.get_ExpoAGainRange(out ushort lo, out ushort hi, out _) && hi > lo ? (lo, hi) : null;
    public bool SupportsWhiteBalance => !Info.IsMono;
    public void WhiteBalanceOnce() => _cam.AwbOnce();
}

/// <summary>Модуль камер ToupTek.</summary>
public sealed class ToupTekCameraModule : IMicroLabModule
{
    public string Name => "Камеры ToupTek";
    public void Register(IServiceCollection services) =>
        services.AddSingleton<ICameraProvider, ToupTekCameraProvider>();
}
