using CommunityToolkit.Mvvm.ComponentModel;

namespace MicroLab.App;

public enum MicroscopeDesignType
{
    Revolver,
    Stereo,
}

/// <summary>An editable magnification row for a stereo zoom or front-lens list.</summary>
public sealed partial class MagnificationOption : ObservableObject
{
    public MagnificationOption(double value) => _value = value;

    [ObservableProperty]
    private double _value;
}
