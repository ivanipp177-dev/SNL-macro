using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MicroLab.Hardware.Abstractions;
using MicroLab.Methods.Abstractions;
using MicroLab.Session;
using Microsoft.Extensions.Logging;

namespace MicroLab.App;

public sealed partial class MainViewModel
{
    private readonly SessionService _sessionService;
    private readonly IMethodCatalog _methodCatalog;
    private readonly IHardwareActionAdapter _hardwareActionAdapter;
    private MethodInstructionTab? _methodInstructionTab;
    private ManualMethodRun? _methodRun;

    [ObservableProperty] private IMicroscopeMethod? _selectedMethod;
    [ObservableProperty] private int _rightPanelTabIndex;
    [ObservableProperty] private string _methodProgressText = "";

    public ObservableCollection<MethodChecklistItem> MethodChecklist { get; } = [];
    public ObservableCollection<SessionEvent> SessionEvents { get; } = [];
    public IReadOnlyList<IMicroscopeMethod> Methods => _methodCatalog.Methods
        .Where(IsMethodCompatibleWithCurrentOptics)
        .Where(method => _identity.IsAdmin || _identity.AllowedMethodIds.Contains(method.Id, StringComparer.OrdinalIgnoreCase))
        .ToArray();
    public bool IsAdmin => _identity.IsAdmin;
    public bool HasMethods => Methods.Count > 0;
    public bool IsEditingOtherEnvironment => !string.Equals(_preferencesOwnerId, _identity.Id, StringComparison.OrdinalIgnoreCase);
    public string UserDisplayText => $"Пользователь: {_identity.UserName} ({RoleDisplayName(_identity.Role)})";
    public string EnvironmentDisplayText => IsEditingOtherEnvironment
        ? $"Настраивается окружение: {_environmentOwnerName}"
        : $"Окружение: {_identity.UserName}";
    public bool IsSessionActive => _sessionService.IsActive;
    public bool HasSessionHistory => SessionEvents.Count > 0;
    public bool HasActiveMethod => _methodRun is not null;
    public string SessionDisplayText => (_sessionService.Current ?? _sessionService.Last) is { } current
        ? $"{(current.Record.EndedAt is null ? "Сеанс" : "Последний сеанс")}: {current.Record.Sample} · {current.Record.Operator} · {current.Record.Folder}"
        : "Сеанс не создан";
    public string HardwareModeText => "Аппаратура: " + _hardwareActionAdapter.Name;

    public void StartSession(string parentFolder, string sample, string operatorName)
    {
        var workspace = _sessionService.Start(parentFolder, sample, operatorName);
        workspace.EventAdded += OnSessionEventAdded;
        SessionEvents.Clear();
        foreach (var entry in workspace.ReadEvents()) SessionEvents.Add(entry);
        OnPropertyChanged(nameof(IsSessionActive));
        OnPropertyChanged(nameof(HasSessionHistory));
        OnPropertyChanged(nameof(SessionDisplayText));
        StartMethodCommand.NotifyCanExecuteChanged();
        Status = $"Создан сеанс: {workspace.Record.Sample}";
        Warning = null;
    }

    public void EndSession()
    {
        var workspace = _sessionService.Current;
        if (workspace is null) return;
        if (_methodRun is { IsCompleted: false })
            RecordSessionEvent("method", "Методика завершена без отметки всех пунктов.", _methodRun.Method.Id);
        CloseMethodInstructionTabs();
        _sessionService.End();
        workspace.EventAdded -= OnSessionEventAdded;
        _methodRun = null;
        ClearMethodChecklist();
        OnPropertyChanged(nameof(IsSessionActive));
        OnPropertyChanged(nameof(HasSessionHistory));
        OnPropertyChanged(nameof(SessionDisplayText));
        StartMethodCommand.NotifyCanExecuteChanged();
        Status = "Сеанс завершён";
    }

    public void SwitchEnvironmentTo(AccountSummary account)
    {
        if (!_identity.IsAdmin) throw new UnauthorizedAccessException("Только Admin может переключать окружение пользователей.");
        if (IsSessionActive) throw new InvalidOperationException("Завершите текущий сеанс перед сменой окружения.");
        var existing = _accessControl.GetAccounts().FirstOrDefault(item =>
            string.Equals(item.Id, account.Id, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException("Учётная запись больше не существует.");
        SwitchEnvironmentCore(existing.Id, existing.UserName);
    }

    public void ReturnToMyEnvironment()
    {
        if (!_identity.IsAdmin) throw new UnauthorizedAccessException("Только Admin может переключать окружение пользователей.");
        if (IsSessionActive) throw new InvalidOperationException("Завершите текущий сеанс перед сменой окружения.");
        SwitchEnvironmentCore(_identity.Id, _identity.UserName);
    }

    private void SwitchEnvironmentCore(string ownerId, string ownerName)
    {
        if (string.Equals(_preferencesOwnerId, ownerId, StringComparison.OrdinalIgnoreCase)) return;
        _preferences.Save();
        Presenter.Attach(null);
        _session.Close();
        _preferencesOwnerId = ownerId;
        _environmentOwnerName = string.Equals(ownerId, _identity.Id, StringComparison.OrdinalIgnoreCase) ? null : ownerName;
        _preferences = AppPreferences.Load(ownerId);
        _calibrationService.ReplaceRecords(_preferences.Calibrations);
        _session.Settings.SnapshotDirectory = _preferences.SessionDirectory;
        _session.Settings.SnapshotPrefix = _preferences.SnapshotPrefix;
        _session.Settings.OutputDirectory = _preferences.VideoDirectory;
        _session.Settings.VideoResolution = _preferences.VideoResolution;
        _session.Settings.PhotoResolution = _preferences.PhotoResolution;
        Objectives.Clear();
        foreach (var objective in _preferences.Objectives) Objectives.Add(objective.Clone());
        FrontLensMagnifications.Clear();
        foreach (double value in _preferences.FrontLensMagnifications) FrontLensMagnifications.Add(value);
        RefreshPreviewMagnifications();
        CurrentObjectiveMagnification = _preferences.CurrentObjectiveMagnification;
        CurrentFrontLensMagnification = _preferences.SelectedFrontLensMagnification;
        OutputDirectory = _preferences.VideoDirectory;
        SelectedCamera = null;
        RefreshCameras();
        OnPropertyChanged(nameof(IsEditingOtherEnvironment));
        OnPropertyChanged(nameof(EnvironmentDisplayText));
        OnPropertyChanged(nameof(CurrentMicrometersPerPixel));
        OnPropertyChanged(nameof(CanMeasureLine));
        OnPropertyChanged(nameof(MeasurementSignificantDigits));
        OnPropertyChanged(nameof(MeasurementLineColor));
        OnPropertyChanged(nameof(ScaleBarLengthMicrometers));
        NotifyState();
        _logger?.LogInformation("Admin switched environment profile to {UserName} ({AccountId})", ownerName, ownerId);
    }

    private static string RoleDisplayName(AccessRole role) => role switch
    {
        AccessRole.Admin => "Admin",
        AccessRole.Demo => "Demo",
        _ => "User",
    };

    [RelayCommand(CanExecute = nameof(CanStartMethod))]
    private void StartMethod(IMicroscopeMethod? method)
    {
        if (method is null || !IsSessionActive || !IsMethodCompatibleWithCurrentOptics(method) ||
            (!IsAdmin && !_identity.AllowedMethodIds.Contains(method.Id, StringComparer.OrdinalIgnoreCase))) return;
        if (_methodRun is { IsCompleted: false })
            RecordSessionEvent("method", $"Методика «{_methodRun.Method.Name}» остановлена.", _methodRun.Method.Id);

        CloseMethodInstructionTabs();
        ClearMethodChecklist();
        _methodRun = new ManualMethodRun(method);
        _methodRun.ProgressChanged += OnMethodProgressChanged;
        SelectedMethod = method;
        OnPropertyChanged(nameof(HasActiveMethod));
        foreach (var step in method.Steps)
        {
            var item = new MethodChecklistItem(step);
            item.PropertyChanged += OnMethodChecklistItemChanged;
            MethodChecklist.Add(item);
        }
        MethodProgressText = $"0 / {method.Steps.Count}";
        RecordSessionEvent("method", $"Начата методика «{method.Name}».", method.Id);
        IsResultsPanelOpen = true;
        RightPanelTabIndex = 1;
        Status = "Методика запущена: " + method.Name;
        if (MethodChecklist.Count > 0) OpenMethodStep(MethodChecklist[0]);
    }

    private bool IsMethodCompatibleWithCurrentOptics(IMicroscopeMethod method) =>
        !(IsStereoMicroscope && string.Equals(method.Id, "demo.kohler-brightfield", StringComparison.OrdinalIgnoreCase));

    private bool CanStartMethod(IMicroscopeMethod? method) => method is not null && IsSessionActive &&
        IsMethodCompatibleWithCurrentOptics(method) &&
        (IsAdmin || _identity.AllowedMethodIds.Contains(method.Id, StringComparer.OrdinalIgnoreCase));

    [RelayCommand]
    private void OpenMethodStep(MethodChecklistItem? item)
    {
        if (item is null || SelectedMethod is null) return;
        foreach (var checklistItem in MethodChecklist)
            checklistItem.IsCurrent = ReferenceEquals(checklistItem, item);
        if (_methodInstructionTab is null || !WorkspaceTabs.Contains(_methodInstructionTab))
        {
            _methodInstructionTab = new MethodInstructionTab(SelectedMethod.Name, item);
            WorkspaceTabs.Add(_methodInstructionTab);
        }
        else
        {
            _methodInstructionTab.ShowStep(SelectedMethod.Name, item);
        }
        SelectedWorkspaceTab = _methodInstructionTab;
        RightPanelTabIndex = 1;
        RecordSessionEvent("method-step", $"Открыта инструкция: {item.Step.Title}.", SelectedMethod.Id, item.Step.Id);
    }

    private void OnMethodChecklistItemChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(MethodChecklistItem.IsCompleted) || sender is not MethodChecklistItem item || _methodRun is null)
            return;
        if (item.IsCompleted && _methodRun.Method.Id == "demo.kohler-brightfield" &&
            item.Step.Id == "objective-10x" && CurrentObjectiveMagnification != 10)
        {
            item.IsCompleted = false;
            System.Windows.MessageBox.Show("Установите объектив 10х", "Методика по Кёлеру",
                System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);
            return;
        }
        _methodRun.SetStepCompleted(item.Step.Id, item.IsCompleted);
    }

    private void OnMethodProgressChanged(object? sender, MethodStepProgressEventArgs e)
    {
        if (_methodRun is null || SelectedMethod is null) return;
        var step = _methodRun.Method.Steps.FirstOrDefault(candidate => candidate.Id == e.StepId);
        string title = step?.Title ?? e.StepId;
        string state = e.Completed ? "отмечен выполненным" : "снова открыт";
        RecordSessionEvent("method-step", $"Пункт «{title}» {state} ({e.CompletedCount}/{e.TotalCount}).",
            _methodRun.Method.Id, e.StepId);
        MethodProgressText = $"{e.CompletedCount} / {e.TotalCount}";
        if (_methodRun.IsCompleted)
        {
            RecordSessionEvent("method", $"Все пункты методики «{_methodRun.Method.Name}» выполнены.", _methodRun.Method.Id);
            Status = "Методика выполнена: " + _methodRun.Method.Name;
        }
    }

    private void OnSessionEventAdded(object? sender, SessionEvent entry)
    {
        SessionEvents.Add(entry);
        OnPropertyChanged(nameof(HasSessionHistory));
    }

    private void RecordSessionEvent(string category, string message, string? methodId = null, string? stepId = null)
    {
        try { _sessionService.Current?.AppendEvent(category, message, methodId, stepId); }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Could not append session journal event {Category}", category);
            Warning = "Не удалось записать событие сеанса: " + ex.Message;
        }
    }

    private void CloseMethodInstructionTabs()
    {
        if (SelectedWorkspaceTab is MethodInstructionTab)
            SelectedWorkspaceTab = WorkspaceTabs.OfType<LivePreviewTab>().FirstOrDefault();
        foreach (var tab in WorkspaceTabs.OfType<MethodInstructionTab>().ToArray())
            WorkspaceTabs.Remove(tab);
        _methodInstructionTab = null;
    }

    private void ClearMethodChecklist()
    {
        foreach (var item in MethodChecklist) item.PropertyChanged -= OnMethodChecklistItemChanged;
        MethodChecklist.Clear();
        if (_methodRun is not null) _methodRun.ProgressChanged -= OnMethodProgressChanged;
        _methodRun = null;
        SelectedMethod = null;
        OnPropertyChanged(nameof(HasActiveMethod));
        MethodProgressText = string.Empty;
    }
}
