using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using MicroLab.Methods.Abstractions;

namespace MicroLab.App;

public sealed partial class MethodChecklistItem(MethodStepDefinition step) : ObservableObject
{
    public MethodStepDefinition Step { get; } = step;

    [ObservableProperty]
    private bool _isCompleted;

    [ObservableProperty]
    private bool _isCurrent;

    public string Title => Step.Title;
    public string Summary => Step.Summary;
}
