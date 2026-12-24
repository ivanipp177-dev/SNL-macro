using System.IO;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MicroLab.Capture;
using MicroLab.Calibration;
using MicroLab.Core;
using MicroLab.Imaging;
using MicroLab.Recording;
using MicroLab.Wpf;
using Microsoft.Extensions.Logging;

using MicroLab.Measurement;
using CalibrationRecordModel = MicroLab.Calibration.CalibrationRecord;

namespace MicroLab.App;

public sealed partial class MainViewModel
{
    [ObservableProperty] private ObservableCollection<CalibrationMark> _calibrationMarks = [];

    public void SetCalibrationMarks(IEnumerable<CalibrationMark> marks)
    {
        CalibrationMarks.Clear();
        foreach (CalibrationMark mark in marks) CalibrationMarks.Add(mark);
    }

    public BitmapSource? GetCalibrationImage()
    {
        EnsureAdminCalibrationAccess();
        if (SelectedWorkspaceTab is SnapshotTab snapshot) return snapshot.Image;
        using var lease = _session.Camera?.AcquireLatestFrame();
        if (lease is null) return null;
        var frame = lease.Frame;
        var format = frame.Format switch
        {
            MicroLab.Core.PixelFormat.Gray8 => System.Windows.Media.PixelFormats.Gray8,
            MicroLab.Core.PixelFormat.Bgr24 => System.Windows.Media.PixelFormats.Bgr24,
            _ => System.Windows.Media.PixelFormats.Bgr32,
        };
        var bitmap = BitmapSource.Create(frame.Width, frame.Height, 96, 96, format, null, frame.Data, frame.Stride);
        bitmap.Freeze();
        return bitmap;
    }

    public string? GetCalibrationCameraId()
    {
        if (SelectedWorkspaceTab is SnapshotTab snapshot)
        {
            if (snapshot.Metadata?.CalibrationKey?.CameraId is { } savedCameraId) return savedCameraId;
            if (snapshot.Metadata?.CalibrationReferenceKey?.CameraId is { } referenceCameraId) return referenceCameraId;
            if (CameraSerialNumber.TryGetSerialNumber(_session.Camera) is { } activeSerial) return activeSerial;
            return snapshot.Metadata?.Camera?.DeviceId ?? _session.Camera?.Info.Id ?? SelectedCamera?.Id;
        }
        return _session.Camera is { } camera
            ? CameraSerialNumber.CalibrationCameraId(camera)
            : SelectedCamera?.Id;
    }

    public IReadOnlyList<Resolution> GetCalibrationSupportedResolutions()
    {
        string? cameraId = GetCalibrationCameraId();
        CameraInfo? info = _session.Camera?.Info is { } active &&
            (active.Id == cameraId || cameraId is not null && CameraSerialNumber.TryGetSerialNumber(_session.Camera) == cameraId)
            ? active
            : Cameras.FirstOrDefault(camera => camera.Id == cameraId);
        if (info is not null) return info.Resolutions;
        return SelectedWorkspaceTab is SnapshotTab snapshot
            ? [new Resolution(0, snapshot.Image.PixelWidth, snapshot.Image.PixelHeight)]
            : Array.Empty<Resolution>();
    }

    public double? CurrentCMountMagnification => _preferences.CMountMagnification;

    public IReadOnlyList<CalibrationRecordModel> GetCalibrationRecords()
    {
        EnsureAdminCalibrationAccess();
        return _calibrationRecords.ToArray();
    }

    public IReadOnlyList<CalibrationRecordModel> GetCalibrationReferenceCandidates()
    {
        if (SelectedWorkspaceTab is not SnapshotTab snapshot) return Array.Empty<CalibrationRecordModel>();
        string? cameraId = snapshot.Metadata?.CalibrationKey?.CameraId ??
            snapshot.Metadata?.CalibrationReferenceKey?.CameraId ?? GetCalibrationCameraId();
        if (string.IsNullOrWhiteSpace(cameraId)) return Array.Empty<CalibrationRecordModel>();
        double aspect = snapshot.Image.PixelWidth / (double)snapshot.Image.PixelHeight;
        double? targetCMount = snapshot.Metadata?.CalibrationKey?.CMountMagnification ?? _preferences.CMountMagnification;
        return _calibrationRecords
            .Where(record => record.Key.CameraId == cameraId &&
                Math.Abs(record.Key.Width / (double)record.Key.Height - aspect) <= 1e-6 &&
                (record.Key.CMountMagnification is null) == (targetCMount is null))
            .OrderBy(record => record.Key.Width)
            .ThenBy(record => record.Key.Height)
            .ThenBy(record => record.Key.ObjectiveMagnification)
            .ThenBy(record => record.Key.FrontLensMagnification)
            .ThenBy(record => record.Source == CalibrationSource.Measured ? 0 : 1)
            .ThenByDescending(record => record.CalibratedAt)
            .ToArray();
    }

    public bool ApplyCalibrationReference(CalibrationKey referenceKey)
    {
        if (SelectedWorkspaceTab is not SnapshotTab snapshot) return false;
        string? cameraId = referenceKey.CameraId;
        ImageDocumentMetadata metadata = snapshot.Metadata ?? new ImageDocumentMetadata
        {
            ImageFileName = Path.GetFileName(snapshot.Path),
            ImageWidth = snapshot.Image.PixelWidth,
            ImageHeight = snapshot.Image.PixelHeight,
            ObjectiveMagnification = CurrentObjectiveMagnification,
        };
        double objective = metadata.ObjectiveMagnification > 0
            ? metadata.ObjectiveMagnification : CurrentObjectiveMagnification;
        CalibrationLookup lookup = FindCalibrationLookup(snapshot.Image.PixelWidth, snapshot.Image.PixelHeight,
            objective, metadata, cameraId, referenceKey);
        if (lookup.Scale is null || lookup.Key is null ||
            lookup.Status is not (CalibrationValidityStatus.Valid or CalibrationValidityStatus.CalculatedFromReference))
            return false;

        metadata.ImageWidth = snapshot.Image.PixelWidth;
        metadata.ImageHeight = snapshot.Image.PixelHeight;
        metadata.CalibrationReferenceKey = referenceKey;
        metadata.CalibrationKey = lookup.Key;
        metadata.MicrometersPerPixelX = lookup.Scale.MicrometersPerPixelX;
        metadata.MicrometersPerPixelY = lookup.Scale.MicrometersPerPixelY;
        metadata.CalibrationScaleIsAuthoritative = false;
        ImageSidecarStore.Save(snapshot.Path, metadata);
        snapshot.Metadata = metadata;
        NotifyCalibrationState();
        OnPropertyChanged(nameof(Conclusion));
        return true;
    }

    public void SaveCalibrationRecords(IEnumerable<CalibrationRecordModel> records)
    {
        EnsureAdminCalibrationAccess();
        List<CalibrationRecordModel> sharedRecords = records.ToList();
        CalibrationStore.Save(sharedRecords);
        _calibrationRecords = sharedRecords.ToArray();
        _calibrationService.ReplaceRecords(_calibrationRecords);
        NotifyCalibrationState();
    }

    private void EnsureAdminCalibrationAccess()
    {
        if (!_identity.IsAdmin) throw new UnauthorizedAccessException("Калибровка доступна только Admin.");
    }

    public OpticalSystemSettingsDraft CreateOpticalSystemSettingsDraft() => new(
        Cameras.ToArray(), SelectedCamera, _preferences.CMountMagnification, _preferences.MicroscopeModel, IsRecording,
        _preferences.StereoMagnifications,
        _preferences.FrontLensMagnifications, _preferences.SelectedFrontLensMagnification);

    public void ApplyOpticalSystemSettings(OpticalSystemSettingsDraft draft)
    {
            if (draft.StereoMagnifications.Count == 0)
                throw new InvalidOperationException("Добавьте хотя бы одно увеличение для стереомикроскопа.");
            if (draft.StereoMagnifications.Any(item => !double.IsFinite(item.Value) || item.Value <= 0 ||
                item.Value > 1000))
                throw new InvalidOperationException("Увеличения зума должны быть положительными числами не больше 1000×.");
            if (draft.StereoMagnifications.Select(item => Math.Round(item.Value, 6)).Distinct().Count() != draft.StereoMagnifications.Count)
                throw new InvalidOperationException("Значения увеличения зума должны быть уникальны.");
            if (draft.FrontLensMagnifications.Count == 0)
                throw new InvalidOperationException("Добавьте хотя бы одно значение фронтальной линзы.");
            if (draft.FrontLensMagnifications.Any(item => !double.IsFinite(item.Value) || item.Value <= 0))
                throw new InvalidOperationException("Увеличение фронтальной линзы должно быть положительным.");
            if (draft.FrontLensMagnifications.Select(item => item.Value).Distinct().Count() != draft.FrontLensMagnifications.Count)
                throw new InvalidOperationException("Значения фронтальной линзы должны быть уникальны.");
            if (!draft.FrontLensMagnifications.Any(item => Math.Abs(item.Value - draft.SelectedFrontLensMagnification) < 1e-9))
                throw new InvalidOperationException("Выберите фронтальную линзу из списка.");
        if (draft.CMountMagnification is { } cMount &&
            (!double.IsFinite(cMount) || cMount < 0.30 || cMount > 2.50))
            throw new InvalidOperationException("Увеличение C-mount должно быть в диапазоне 0,30–2,50× или оставаться пустым.");
        if (IsRecording && draft.SelectedCamera is { } requestedCamera && !SameCamera(SelectedCamera, requestedCamera))
            throw new InvalidOperationException("Остановите запись перед сменой камеры.");
        if (draft.SelectedCamera is { } selected && !Cameras.Any(camera => SameCamera(camera, selected)))
            throw new InvalidOperationException("Выбранная камера больше не обнаружена. Обновите список камер.");

        List<double> stereoMagnifications = draft.StereoMagnifications
            .Select(item => item.Value).Distinct().Order().ToList();
        List<double> frontLensMagnifications = draft.FrontLensMagnifications
            .Select(item => item.Value).Distinct().Order().ToList();

        _preferences.StereoMagnifications = stereoMagnifications;
        _preferences.FrontLensMagnifications = frontLensMagnifications;
        _preferences.CMountMagnification = draft.CMountMagnification;
        _preferences.MicroscopeModel = draft.MicroscopeModel.Trim();
        FrontLensMagnifications.Clear();
        foreach (double value in frontLensMagnifications) FrontLensMagnifications.Add(value);
        RefreshPreviewMagnifications();
        OnPropertyChanged(nameof(Methods));
        OnPropertyChanged(nameof(HasMethods));
        _preferences.CurrentObjectiveMagnification = CurrentObjectiveMagnification;
        double defaultLens = frontLensMagnifications.FirstOrDefault(value => Math.Abs(value - 1.0) < 1e-9,
            frontLensMagnifications[0]);
        double selectedLens = frontLensMagnifications.FirstOrDefault(value =>
            Math.Abs(value - draft.SelectedFrontLensMagnification) < 1e-9, defaultLens);
        _preferences.SelectedFrontLensMagnification = selectedLens;
        CurrentFrontLensMagnification = selectedLens;
        _preferences.Save();
        NotifyCalibrationState();

        if (draft.SelectedCamera is { } camera && !SameCamera(SelectedCamera, camera))
            SelectedCamera = camera;
    }

    public string GetOpticalCameraDetails(CameraInfo? camera)
    {
        if (camera is null) return "Камера не выбрана.";
        var lines = new List<string>
        {
            $"Название: {camera.Name}",
            $"Тип: {(camera.IsMono ? "монохромная" : "цветная")}",
            $"ID устройства: {camera.Id}",
            $"Доступные разрешения: {(camera.Resolutions.Count == 0 ? "нет данных" : string.Join("; ", camera.Resolutions))}",
        };
        if (_session.Camera is { } active && SameCamera(active.Info, camera))
        {
            if (active.Controls is { } controls)
            {
                var exposure = controls.ExposureTimeRange;
                var gain = controls.GainRange;
                lines.Add($"Экспозиция: {controls.ExposureTimeUs} мкс (диапазон {exposure.Min}–{exposure.Max} мкс)");
                lines.Add(gain is { } range
                    ? $"Усиление: {controls.Gain} (диапазон {range.Min}–{range.Max})"
                    : "Усиление: камера не сообщает поддержку");
            }
            else
            {
                lines.Add("Экспозиция и усиление: камера не сообщает поддержку");
            }
            using var frameLease = active.AcquireLatestFrame();
            lines.Add(frameLease is { } lease
                ? $"Формат потока: {lease.Frame.Format}, 8 бит на канал (разрядность сенсора отдельно не сообщается)"
                : "Разрядность: ожидается первый кадр");
        }
        else
        {
            lines.Add("Экспозиция и усиление: откройте выбранную камеру для чтения параметров");
            lines.Add("Разрядность сенсора: не предоставлена драйвером");
        }
        return string.Join(Environment.NewLine, lines);
    }

    private FrameOrientation _cameraOrientationBeforeSettings;

    public CameraSettingsDraft CreateCameraSettingsDraft()
    {
        _cameraOrientationBeforeSettings = SavedCameraOrientation();
        RememberCameraControlsForCancel();
        var (exposureMs, exposureMin, exposureMax, gain, gainMin, gainMax, gainSupported) = StartupControlSeed();
        var draft = new CameraSettingsDraft(
            Cameras.ToArray(),
            SelectedCamera,
            IsOpen,
            IsRecording,
            SelectedResolution ?? _preferences.VideoResolution,
            _preferences.PhotoResolution,
            _preferences.AutoExposureOnStartup,
            exposureMs,
            exposureMin,
            exposureMax,
            gain,
            gainMin,
            gainMax,
            gainSupported,
            _preferences.StartupExposureMs is not null,
            _preferences.StartupGain is not null,
            _preferences.CameraRotate180,
            _preferences.CameraFlipHorizontal,
            _preferences.CameraFlipVertical,
            CanChangeCameraOrientation,
            Codecs,
            SelectedCodec,
            FpsText);
        draft.TestCamera = CameraTestOverlayVisible;
        return draft;
    }

    public void PreviewCameraOrientation(FrameOrientation orientation)
    {
        if (!CanChangeCameraOrientation) return;
        _session.SetOrientation(orientation);
        Status = DescribeCameraOrientation(orientation);
    }

    public void RestoreCameraOrientation()
    {
        if (_session.Orientation == _cameraOrientationBeforeSettings) return;
        _session.SetOrientation(_cameraOrientationBeforeSettings);
        Status = DescribeCameraOrientation(_cameraOrientationBeforeSettings);
    }

    private FrameOrientation SavedCameraOrientation() =>
        new(_preferences.CameraRotate180, _preferences.CameraFlipHorizontal, _preferences.CameraFlipVertical);

    private void SetCameraOrientation(FrameOrientation orientation, bool persist)
    {
        _session.SetOrientation(orientation);
        if (!persist) return;
        if (_preferences.CameraRotate180 == orientation.Rotate180 &&
            _preferences.CameraFlipHorizontal == orientation.FlipHorizontal &&
            _preferences.CameraFlipVertical == orientation.FlipVertical)
            return;
        _preferences.CameraRotate180 = orientation.Rotate180;
        _preferences.CameraFlipHorizontal = orientation.FlipHorizontal;
        _preferences.CameraFlipVertical = orientation.FlipVertical;
        _preferences.Save();
        Status = DescribeCameraOrientation(orientation);
        RecordSessionEvent("camera", DescribeCameraOrientation(orientation));
    }

    private static string DescribeCameraOrientation(FrameOrientation orientation)
    {
        if (orientation.IsIdentity) return "Ориентация изображения: без изменений";
        var parts = new List<string>(3);
        if (orientation.Rotate180) parts.Add("поворот на 180°");
        if (orientation.FlipHorizontal) parts.Add("отражение по горизонтали");
        if (orientation.FlipVertical) parts.Add("отражение по вертикали");
        return "Ориентация изображения: " + string.Join(", ", parts);
    }

    public void ApplyCameraSettings(CameraSettingsDraft draft)
    {
        if (CanChangeCameraOrientation)
            SetCameraOrientation(draft.Orientation, persist: true);
        if (IsRecording && (!SameCamera(SelectedCamera, draft.SelectedCamera) ||
            draft.VideoResolution != _session.Camera?.CurrentResolution))
            throw new InvalidOperationException("Остановите запись перед сменой камеры или разрешения видео.");
        if (draft.SelectedCamera is { } selected)
        {
            if (draft.VideoResolution is not { } video || draft.PhotoResolution is not { } photo ||
                !selected.Resolutions.Contains(video) || !selected.Resolutions.Contains(photo))
                throw new InvalidOperationException("Выберите поддерживаемые разрешения для видео и фото.");
        }
        if (draft.SelectedCodec is null || !Codecs.Any(codec => codec.Codec == draft.SelectedCodec.Codec))
            throw new InvalidOperationException("Выберите кодек видеозаписи.");
        string fpsText = draft.RecordFpsText.Replace(',', '.').Trim();
        if (!double.TryParse(fpsText, NumberStyles.Float, CultureInfo.InvariantCulture, out double recordFps) ||
            !double.IsFinite(recordFps) || recordFps < 0)
            throw new InvalidOperationException("Частота записи должна быть неотрицательным числом; 0 означает частоту камеры.");
        if (IsRecording && (draft.SelectedCodec.Codec != SelectedCodec.Codec ||
            Math.Abs(recordFps - _preferences.RecordingFps) > 1e-9))
            throw new InvalidOperationException("Остановите запись перед изменением кодека или частоты.");

        _preferences.RecordingCodec = draft.SelectedCodec.Codec;
        _preferences.RecordingFps = recordFps;
        SelectedCodec = Codecs.First(codec => codec.Codec == draft.SelectedCodec.Codec);
        FpsText = recordFps.ToString("0.##", CultureInfo.InvariantCulture);
        _session.Settings.Codec = SelectedCodec.Codec;
        _session.Settings.RecordFps = recordFps;
        _preferences.AutoExposureOnStartup = draft.AutoExposureOnStartup;
        if (draft.ExposureSpecified) _preferences.StartupExposureMs = draft.ExposureMs;
        if (draft.GainSpecified) _preferences.StartupGain = draft.Gain;
        _preferences.StartupExposureMinMs = draft.ExposureMinMs;
        _preferences.StartupExposureMaxMs = draft.ExposureMaxMs;
        _preferences.StartupGainMin = draft.GainMin;
        _preferences.StartupGainMax = draft.GainMax;
        if (draft.SelectedCamera is { } selectedCamera)
        {
            _preferences.CameraProvider = selectedCamera.Provider;
            _preferences.CameraId = selectedCamera.Id;
        }
        if (draft.VideoResolution is { } preferredVideo)
            _preferences.VideoResolution = preferredVideo;
        if (draft.PhotoResolution is { } preferredPhoto)
            _preferences.PhotoResolution = preferredPhoto;
        _session.Settings.VideoResolution = draft.VideoResolution;
        _session.Settings.PhotoResolution = draft.PhotoResolution;
        _preferences.Save();

        if (draft.SelectedCamera is { } camera && !SameCamera(SelectedCamera, camera))
            SelectedCamera = camera;
        else if (draft.SelectedCamera is { } currentCamera)
            ApplyCameraResolutionPreferences(currentCamera, draft.VideoResolution, draft.PhotoResolution);

        ApplyStartupCameraControls();
    }

    private bool _restoreCameraControls;
    private bool _restoreAutoExposure;
    private uint _restoreExposureUs;
    private ushort _restoreGain;

    public void RememberCameraControlsForCancel()
    {
        if (_session.Camera?.Controls is not { } controls)
        {
            _restoreCameraControls = false;
            return;
        }
        _restoreCameraControls = true;
        _restoreAutoExposure = controls.AutoExposure;
        _restoreExposureUs = controls.ExposureTimeUs;
        _restoreGain = controls.Gain;
    }

    public void RestoreCameraExposure()
    {
        if (!_restoreCameraControls || _session.Camera?.Controls is not { } controls) return;
        controls.AutoExposure = _restoreAutoExposure;
        if (!_restoreAutoExposure)
        {
            controls.ExposureTimeUs = _restoreExposureUs;
            if (controls.GainRange is not null) controls.Gain = _restoreGain;
        }
        LoadControls();
    }

    public void PreviewCameraExposure(bool autoExposure, double exposureMs, double gain)
    {
        if (_session.Camera?.Controls is not { } controls) return;
        controls.AutoExposure = autoExposure;
        if (!autoExposure)
        {
            var (minUs, maxUs) = controls.ExposureTimeRange;
            controls.ExposureTimeUs = (uint)Math.Clamp(exposureMs * 1000, minUs, Math.Max(minUs, maxUs));
            if (controls.GainRange is { } range)
                controls.Gain = (ushort)Math.Clamp(Math.Round(gain), range.Min, range.Max);
        }
        LoadControls();
    }

    private (double ExposureMs, double ExposureMinMs, double ExposureMaxMs, double Gain, double GainMin, double GainMax, bool GainSupported) StartupControlSeed()
    {
        double exposureMin = _preferences.StartupExposureMinMs;
        double exposureMax = _preferences.StartupExposureMaxMs;
        double gainMin = _preferences.StartupGainMin;
        double gainMax = _preferences.StartupGainMax;
        double exposureMs = _preferences.StartupExposureMs ?? 20;
        double gain = _preferences.StartupGain ?? gainMin;
        bool gainSupported = true;
        if (_session.Camera?.Controls is { } controls)
        {
            var (minUs, maxUs) = controls.ExposureTimeRange;
            exposureMin = minUs / 1000.0;
            exposureMax = Math.Min(maxUs / 1000.0, 2000);
            if (_preferences.StartupExposureMs is null)
                exposureMs = controls.ExposureTimeUs / 1000.0;
            if (controls.GainRange is { } range)
            {
                gainMin = range.Min;
                gainMax = range.Max;
                if (_preferences.StartupGain is null)
                    gain = controls.Gain;
            }
            else
            {
                gainSupported = false;
            }
        }
        if (exposureMax <= exposureMin) exposureMax = exposureMin + 0.001;
        exposureMs = Math.Clamp(exposureMs, exposureMin, exposureMax);
        if (gainMax <= gainMin) gainMax = gainMin + 1;
        gain = Math.Clamp(gain, gainMin, gainMax);
        return (exposureMs, exposureMin, exposureMax, gain, gainMin, gainMax, gainSupported);
    }

    public bool TryGetCameraControlRanges(out double exposureMinMs, out double exposureMaxMs,
        out double gainMin, out double gainMax, out bool gainSupported)
    {
        exposureMinMs = 0.1;
        exposureMaxMs = 2000;
        gainMin = 100;
        gainMax = 500;
        gainSupported = false;
        if (_session.Camera?.Controls is not { } controls) return false;
        var (minUs, maxUs) = controls.ExposureTimeRange;
        exposureMinMs = minUs / 1000.0;
        exposureMaxMs = Math.Min(maxUs / 1000.0, 2000);
        if (exposureMaxMs <= exposureMinMs) exposureMaxMs = exposureMinMs + 0.001;
        if (controls.GainRange is { } range)
        {
            gainMin = range.Min;
            gainMax = range.Max > range.Min ? range.Max : range.Min + 1;
            gainSupported = true;
        }
        return true;
    }

    private void ApplyStartupCameraControls()
    {
        if (_session.Camera?.Controls is not { } controls) return;
        controls.AutoExposure = _preferences.AutoExposureOnStartup;
        if (!_preferences.AutoExposureOnStartup)
        {
            if (_preferences.StartupExposureMs is { } exposureMs && double.IsFinite(exposureMs) && exposureMs > 0)
            {
                var (minUs, maxUs) = controls.ExposureTimeRange;
                controls.ExposureTimeUs = (uint)Math.Clamp(exposureMs * 1000, minUs, Math.Max(minUs, maxUs));
            }
            if (_preferences.StartupGain is { } gain && controls.GainRange is { } range)
                controls.Gain = (ushort)Math.Clamp(Math.Round(gain), range.Min, range.Max);
        }
        LoadControls();
    }

    private void ApplyCameraResolutionPreferences(CameraInfo camera, Resolution? video, Resolution? photo)
    {
        if (_session.Camera is { } openCamera && SameCamera(openCamera.Info, camera))
        {
            if (video is { } selectedVideo && selectedVideo != openCamera.CurrentResolution)
            {
                _session.ChangeResolution(selectedVideo);
                _syncing = true;
                SelectedResolution = selectedVideo;
                _syncing = false;
            }
        }
        _session.Settings.VideoResolution = video;
        _session.Settings.PhotoResolution = photo;
        if (photo is { } selectedPhoto && Resolutions.Any(r => r == selectedPhoto))
        {
            _syncing = true;
            SelectedPhotoResolution = selectedPhoto;
            _syncing = false;
        }
    }

    private static bool SameCamera(CameraInfo? left, CameraInfo? right) =>
        left is not null && right is not null && left.Provider == right.Provider && left.Id == right.Id;

}
