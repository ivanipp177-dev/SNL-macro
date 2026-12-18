using MicroLab.Core;
using MicroLab.Imaging;
using MicroLab.Session;

namespace MicroLab.App;

public sealed partial class MainViewModel
{
    public EdfSettingsDraft CreateEdfSettingsDraft()
    {
        if (!IsOpen || _session.Camera is not { } open)
            throw new InvalidOperationException("Откройте камеру, чтобы настроить EDF.");
        Resolution? selected = MatchResolution(open.Info.Resolutions, _preferences.EdfResolution)
            ?? open.CurrentResolution
            ?? SelectedResolution;
        IEnumerable<Resolution> resolutions = open.Info.Resolutions;
        return new EdfSettingsDraft(
            _identity.UserName,
            resolutions,
            selected,
            _preferences.EdfMaxFramesLow,
            _preferences.EdfMaxFramesHigh,
            _preferences.EdfIntervalLowMs,
            _preferences.EdfIntervalHighMs,
            _preferences.EdfShowDebugInfo,
            _preferences.EdfDeleteStackFramesOnNewSession);
    }

    public void ApplyEdfSettings(EdfSettingsDraft draft)
    {
        draft.Normalize();
        if (draft.HasResolutions)
            _preferences.EdfResolution = draft.SelectedResolution?.Resolution;
        _preferences.EdfMaxFramesLow = draft.MaxFramesLow;
        _preferences.EdfMaxFramesHigh = draft.MaxFramesHigh;
        _preferences.EdfIntervalLowMs = draft.IntervalLowMs;
        _preferences.EdfIntervalHighMs = draft.IntervalHighMs;
        _preferences.EdfShowDebugInfo = draft.ShowDebugInfo;
        _preferences.EdfDeleteStackFramesOnNewSession = draft.DeleteStackFramesOnNewSession;
        _preferences.Save();
        bool switched = TryApplyEdfResolution(out Resolution? applied);
        Status = switched && applied is { } resolution
            ? $"Настройки EDF сохранены. Разрешение по умолчанию {resolution.Width}×{resolution.Height}. На панели «Камера» его можно сменить, не меняя это значение."
            : "Настройки EDF сохранены.";
    }

    private void ApplySavedEdfResolutionDefault()
    {
        if (!IsOpen || IsRecording || IsEdfCapturing || IsEdfSaving || _session.Camera is not { } camera) return;
        if (MatchResolution(camera.Info.Resolutions, _preferences.EdfResolution) is not { } resolution) return;
        if (camera.CurrentResolution == resolution)
        {
            _syncing = true;
            SelectedResolution = resolution;
            _syncing = false;
            return;
        }
        try
        {
            _session.ChangeResolution(resolution);
            _session.Settings.VideoResolution = resolution;
            _syncing = true;
            SelectedResolution = resolution;
            _syncing = false;
        }
        catch (Exception ex)
        {
            Warning = "Не удалось применить разрешение EDF по умолчанию: " + ex.Message;
        }
    }

    private bool TryApplyEdfResolution(out Resolution? applied)
    {
        applied = null;
        if (_preferences.EdfResolution is not { } wanted) return false;
        if (!IsOpen || IsRecording || IsEdfCapturing || IsEdfSaving || _session.Camera is not { } camera)
            return false;
        if (MatchResolution(camera.Info.Resolutions, wanted) is not { } resolution) return false;
        if (camera.CurrentResolution != resolution)
        {
            _session.ChangeResolution(resolution);
            _syncing = true;
            SelectedResolution = resolution;
            _syncing = false;
        }
        applied = camera.CurrentResolution ?? resolution;
        return true;
    }

    private static Resolution? MatchResolution(IEnumerable<Resolution> available, Resolution? saved)
    {
        if (saved is not { Width: > 0, Height: > 0 } wanted) return null;
        foreach (Resolution item in available)
        {
            if (item.Width == wanted.Width && item.Height == wanted.Height)
                return item;
        }
        return null;
    }

    private string DeletePreviousEdfStacks(string keepFolder)
    {
        if (!_preferences.EdfDeleteStackFramesOnNewSession || IsEdfCapturing || IsEdfSaving)
            return "";
        DiscardIdleEdfStackFrames();
        var cleanup = SessionWorkspace.DeleteOtherStackFrames(
            _preferences.SessionDirectory, _identity.UserName, keepFolder);
        if (cleanup.FailedFolders.Count > 0)
            Warning = "Не удалось удалить временные RAW-стеки: " + string.Join("; ", cleanup.FailedFolders);
        if (cleanup.RemovedFolders.Count == 0) return "";
        RecordSessionEvent("edf", "Удалены временные RAW-стеки предыдущих сеансов: " +
            string.Join("; ", cleanup.RemovedFolders));
        return $" Удалены временные RAW-стеки: {cleanup.RemovedFolders.Count}.";
    }
}
