using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Documents;
using MicroLab.Wpf;
using MicroLab.Measurement;
using MicroLab.Imaging;
using MicroLab.Methods.Abstractions;
using DomainLineMeasurement = MicroLab.Measurement.LineMeasurement;
using DomainCircleMeasurement = MicroLab.Measurement.CircleMeasurement;
using DomainEllipseMeasurement = MicroLab.Measurement.EllipseMeasurement;
using DomainFreeContourMeasurement = MicroLab.Measurement.FreeContourMeasurement;
using DomainRectangleMeasurement = MicroLab.Measurement.RectangleMeasurement;
using DomainPolylineMeasurement = MicroLab.Measurement.PolylineMeasurement;

namespace MicroLab.App;

public abstract class WorkspaceTab : INotifyPropertyChanged
{
    private Rect _viewportRect = new(0, 0, 1, 1);
    private bool _scaleBarVisible;
    private bool _scaleBarSelected;
    private Point? _scaleBarPosition;
    private bool _synchronizingMeasurements;
    private Guid? _selectedMeasurementId;

    protected WorkspaceTab(string header, bool canClose)
    {
        Header = header;
        CanClose = canClose;
        Measurements.CollectionChanged += OnMeasurementsChanged;
        LineMeasurements.CollectionChanged += (_, e) => OnLegacyCollectionChanged(LineMeasurements, e);
        CircleMeasurements.CollectionChanged += (_, e) => OnLegacyCollectionChanged(CircleMeasurements, e);
        EllipseMeasurements.CollectionChanged += (_, e) => OnLegacyCollectionChanged(EllipseMeasurements, e);
        FreeContourMeasurements.CollectionChanged += (_, e) => OnLegacyCollectionChanged(FreeContourMeasurements, e);
        RectangleMeasurements.CollectionChanged += (_, e) => OnLegacyCollectionChanged(RectangleMeasurements, e);
        PolylineMeasurements.CollectionChanged += (_, e) => OnLegacyCollectionChanged(PolylineMeasurements, e);
    }

    public string Header { get; }
    public bool CanClose { get; }

    /// <summary>Единая коллекция измерительных фигур документа.</summary>
    public ObservableCollection<IMeasurementFigure> Measurements { get; } = [];

    // Transitional typed views retained for the existing WPF control bindings.
    // They mirror Measurements and will be removed when ZoomImageView migrates to the unified collection.
    public ObservableCollection<DomainLineMeasurement> LineMeasurements { get; } = [];
    public ObservableCollection<DomainCircleMeasurement> CircleMeasurements { get; } = [];
    public ObservableCollection<DomainEllipseMeasurement> EllipseMeasurements { get; } = [];
    public ObservableCollection<DomainFreeContourMeasurement> FreeContourMeasurements { get; } = [];
    public ObservableCollection<DomainRectangleMeasurement> RectangleMeasurements { get; } = [];
    public ObservableCollection<DomainPolylineMeasurement> PolylineMeasurements { get; } = [];

    /// <summary>Единый идентификатор выбранной измерительной фигуры.</summary>
    public Guid? SelectedMeasurementId
    {
        get => _selectedMeasurementId;
        set
        {
            if (_selectedMeasurementId == value) return;
            _selectedMeasurementId = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SelectedLineId));
            OnPropertyChanged(nameof(SelectedCircleId));
            OnPropertyChanged(nameof(SelectedEllipseId));
            OnPropertyChanged(nameof(SelectedFreeContourId));
            OnPropertyChanged(nameof(SelectedRectangleId));
            OnPropertyChanged(nameof(SelectedPolylineId));
        }
    }

    private Guid? GetSelectedId<T>() where T : class, IMeasurementFigure =>
        _selectedMeasurementId is { } id && Measurements.Any(item => item.Id == id && item is T) ? id : null;

    private void SetSelectedId<T>(Guid? id) where T : class, IMeasurementFigure
    {
        if (id is { } selectedId)
        {
            if (Measurements.Any(item => item.Id == selectedId && item is T)) SelectedMeasurementId = selectedId;
        }
        else if (GetSelectedId<T>() is not null)
        {
            SelectedMeasurementId = null;
        }
    }

    public Guid? SelectedRectangleId
    {
        get => GetSelectedId<DomainRectangleMeasurement>();
        set => SetSelectedId<DomainRectangleMeasurement>(value);
    }

    public Guid? SelectedPolylineId
    {
        get => GetSelectedId<DomainPolylineMeasurement>();
        set => SetSelectedId<DomainPolylineMeasurement>(value);
    }

    public bool ScaleBarVisible
    {
        get => _scaleBarVisible;
        set
        {
            if (_scaleBarVisible == value) return;
            _scaleBarVisible = value;
            if (!value) ScaleBarSelected = false;
            OnPropertyChanged();
        }
    }

    public bool ScaleBarSelected
    {
        get => _scaleBarSelected;
        set
        {
            if (_scaleBarSelected == value) return;
            _scaleBarSelected = value;
            OnPropertyChanged();
        }
    }

    /// <summary>Положение начала масштабной линейки в нормализованных координатах области просмотра.</summary>
    public Point? ScaleBarPosition
    {
        get => _scaleBarPosition;
        set
        {
            if (_scaleBarPosition == value) return;
            _scaleBarPosition = value;
            OnPropertyChanged();
        }
    }

    public Guid? SelectedFreeContourId
    {
        get => GetSelectedId<DomainFreeContourMeasurement>();
        set => SetSelectedId<DomainFreeContourMeasurement>(value);
    }

    public Guid? SelectedEllipseId
    {
        get => GetSelectedId<DomainEllipseMeasurement>();
        set => SetSelectedId<DomainEllipseMeasurement>(value);
    }

    public Guid? SelectedCircleId
    {
        get => GetSelectedId<DomainCircleMeasurement>();
        set => SetSelectedId<DomainCircleMeasurement>(value);
    }

    public Guid? SelectedLineId
    {
        get => GetSelectedId<DomainLineMeasurement>();
        set => SetSelectedId<DomainLineMeasurement>(value);
    }

    /// <summary>Нормализованная область изображения, видимая в главном окне.</summary>
    public Rect ViewportRect
    {
        get => _viewportRect;
        set
        {
            if (_viewportRect == value) return;
            _viewportRect = value;
            OnPropertyChanged();
        }
    }

    private void OnLegacyCollectionChanged<T>(ObservableCollection<T> source,
        NotifyCollectionChangedEventArgs e) where T : IMeasurementFigure
    {
        if (_synchronizingMeasurements) return;
        _synchronizingMeasurements = true;
        try
        {
            switch (e.Action)
            {
                case NotifyCollectionChangedAction.Add:
                    foreach (T item in e.NewItems!.Cast<T>()) Measurements.Add(item);
                    break;
                case NotifyCollectionChangedAction.Remove:
                    foreach (T item in e.OldItems!.Cast<T>()) RemoveFigure(item);
                    break;
                case NotifyCollectionChangedAction.Replace:
                {
                    T[] oldItems = e.OldItems!.Cast<T>().ToArray();
                    T[] newItems = e.NewItems!.Cast<T>().ToArray();
                    for (int i = 0; i < Math.Min(oldItems.Length, newItems.Length); i++)
                        ReplaceFigure(oldItems[i], newItems[i]);
                    for (int i = newItems.Length; i < oldItems.Length; i++) RemoveFigure(oldItems[i]);
                    for (int i = oldItems.Length; i < newItems.Length; i++) Measurements.Add(newItems[i]);
                    break;
                }
                case NotifyCollectionChangedAction.Reset:
                    foreach (IMeasurementFigure item in Measurements.Where(item => item.GetType() == typeof(T)).ToArray())
                        Measurements.Remove(item);
                    break;
            }
        }
        finally
        {
            _synchronizingMeasurements = false;
        }
    }

    private void OnMeasurementsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_synchronizingMeasurements) return;
        _synchronizingMeasurements = true;
        try
        {
            switch (e.Action)
            {
                case NotifyCollectionChangedAction.Add:
                    foreach (IMeasurementFigure item in e.NewItems!.Cast<IMeasurementFigure>()) AddToTypedCollection(item);
                    break;
                case NotifyCollectionChangedAction.Remove:
                    foreach (IMeasurementFigure item in e.OldItems!.Cast<IMeasurementFigure>())
                    {
                        RemoveFromTypedCollection(item);
                        if (_selectedMeasurementId == item.Id) SelectedMeasurementId = null;
                    }
                    break;
                case NotifyCollectionChangedAction.Replace:
                {
                    IMeasurementFigure[] oldItems = e.OldItems!.Cast<IMeasurementFigure>().ToArray();
                    IMeasurementFigure[] newItems = e.NewItems!.Cast<IMeasurementFigure>().ToArray();
                    for (int i = 0; i < Math.Min(oldItems.Length, newItems.Length); i++)
                        ReplaceInTypedCollection(oldItems[i], newItems[i]);
                    for (int i = newItems.Length; i < oldItems.Length; i++) RemoveFromTypedCollection(oldItems[i]);
                    for (int i = oldItems.Length; i < newItems.Length; i++) AddToTypedCollection(newItems[i]);
                    break;
                }
                case NotifyCollectionChangedAction.Reset:
                    SelectedMeasurementId = null;
                    LineMeasurements.Clear();
                    CircleMeasurements.Clear();
                    EllipseMeasurements.Clear();
                    FreeContourMeasurements.Clear();
                    RectangleMeasurements.Clear();
                    PolylineMeasurements.Clear();
                    break;
            }
        }
        finally
        {
            _synchronizingMeasurements = false;
        }
    }

    private void RemoveFigure(IMeasurementFigure figure)
    {
        int index = -1;
        for (int i = 0; i < Measurements.Count; i++)
        {
            if (Measurements[i].GetType() == figure.GetType() && Measurements[i].Id == figure.Id)
            {
                index = i;
                break;
            }
        }
        if (index >= 0) Measurements.RemoveAt(index);
        if (_selectedMeasurementId == figure.Id) SelectedMeasurementId = null;
    }

    private void ReplaceFigure(IMeasurementFigure oldFigure, IMeasurementFigure newFigure)
    {
        int index = FindFigureIndex(oldFigure);
        if (index < 0) Measurements.Add(newFigure);
        else Measurements[index] = newFigure;
    }

    private int FindFigureIndex(IMeasurementFigure figure)
    {
        for (int i = 0; i < Measurements.Count; i++)
            if (Measurements[i].GetType() == figure.GetType() && Measurements[i].Id == figure.Id) return i;
        return -1;
    }

    private void ReplaceInTypedCollection(IMeasurementFigure oldFigure, IMeasurementFigure newFigure)
    {
        if (oldFigure.GetType() != newFigure.GetType())
        {
            RemoveFromTypedCollection(oldFigure);
            AddToTypedCollection(newFigure);
            return;
        }

        switch (newFigure)
        {
            case DomainLineMeasurement item: ReplaceById(LineMeasurements, item); break;
            case DomainCircleMeasurement item: ReplaceById(CircleMeasurements, item); break;
            case DomainEllipseMeasurement item: ReplaceById(EllipseMeasurements, item); break;
            case DomainFreeContourMeasurement item: ReplaceById(FreeContourMeasurements, item); break;
            case DomainRectangleMeasurement item: ReplaceById(RectangleMeasurements, item); break;
            case DomainPolylineMeasurement item: ReplaceById(PolylineMeasurements, item); break;
        }
    }

    private static void ReplaceById<T>(ObservableCollection<T> collection, T figure)
        where T : IMeasurementFigure
    {
        for (int i = 0; i < collection.Count; i++)
            if (collection[i].Id == figure.Id) { collection[i] = figure; return; }
        collection.Add(figure);
    }

    private void AddToTypedCollection(IMeasurementFigure figure)
    {
        switch (figure)
        {
            case DomainLineMeasurement item: LineMeasurements.Add(item); break;
            case DomainCircleMeasurement item: CircleMeasurements.Add(item); break;
            case DomainEllipseMeasurement item: EllipseMeasurements.Add(item); break;
            case DomainFreeContourMeasurement item: FreeContourMeasurements.Add(item); break;
            case DomainRectangleMeasurement item: RectangleMeasurements.Add(item); break;
            case DomainPolylineMeasurement item: PolylineMeasurements.Add(item); break;
        }
    }

    private void RemoveFromTypedCollection(IMeasurementFigure figure)
    {
        switch (figure)
        {
            case DomainLineMeasurement item: RemoveById(LineMeasurements, item); break;
            case DomainCircleMeasurement item: RemoveById(CircleMeasurements, item); break;
            case DomainEllipseMeasurement item: RemoveById(EllipseMeasurements, item); break;
            case DomainFreeContourMeasurement item: RemoveById(FreeContourMeasurements, item); break;
            case DomainRectangleMeasurement item: RemoveById(RectangleMeasurements, item); break;
            case DomainPolylineMeasurement item: RemoveById(PolylineMeasurements, item); break;
        }
    }

    private static void RemoveById<T>(ObservableCollection<T> collection, T figure)
        where T : IMeasurementFigure
    {
        int index = -1;
        for (int i = 0; i < collection.Count; i++)
            if (collection[i].Id == figure.Id) { index = i; break; }
        if (index >= 0) collection.RemoveAt(index);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    protected void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

public sealed class LivePreviewTab() : WorkspaceTab("Камера", canClose: false);

public sealed class MarkdownReportTab(string path, string markdown)
    : WorkspaceTab(System.IO.Path.GetFileName(path), canClose: true)
{
    public string Path { get; } = path;
    public string Markdown { get; } = markdown;
    public FlowDocument Document { get; } = MarkdownReportDocumentBuilder.Build(markdown, path);
}

public sealed class MethodInstructionTab(string methodName, MethodChecklistItem checklistItem)
    : WorkspaceTab("Инструкция методики", canClose: true)
{
    private string _methodName = methodName;
    private MethodChecklistItem _checklistItem = checklistItem;

    public string MethodName => _methodName;
    public MethodChecklistItem ChecklistItem => _checklistItem;
    public MethodStepDefinition Step => _checklistItem.Step;

    public void ShowStep(string methodName, MethodChecklistItem checklistItem)
    {
        _methodName = methodName;
        _checklistItem = checklistItem;
        OnPropertyChanged(nameof(MethodName));
        OnPropertyChanged(nameof(ChecklistItem));
        OnPropertyChanged(nameof(Step));
    }
}

public sealed class SnapshotTab(string path, BitmapSource image, ImageDocumentMetadata? metadata = null) : WorkspaceTab(System.IO.Path.GetFileName(path), canClose: true)
{
    private double _zoomFactor = 1;
    private BitmapSource _displayImage = image;

    public string Path { get; } = path;
    public BitmapSource Image { get; } = image;
    public ImageDocumentMetadata? Metadata { get; set; } = metadata;
    public string? ProcessingSummary { get; set; }
    public IReadOnlyList<EdfProcessingStageTiming> ProcessingStageTimings { get; set; } = [];
    private bool _showProcessingDetails;
    public bool ShowProcessingDetails
    {
        get => _showProcessingDetails;
        set
        {
            if (_showProcessingDetails == value) return;
            _showProcessingDetails = value;
            OnPropertyChanged();
        }
    }
    public BitmapSource DisplayImage
    {
        get => _displayImage;
        set
        {
            if (ReferenceEquals(_displayImage, value)) return;
            _displayImage = value;
            OnPropertyChanged();
        }
    }
    public double ZoomFactor
    {
        get => _zoomFactor;
        set
        {
            if (Math.Abs(_zoomFactor - value) < 0.0001) return;
            _zoomFactor = value;
            OnPropertyChanged();
        }
    }
}
