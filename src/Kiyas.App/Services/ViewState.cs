using CommunityToolkit.Mvvm.ComponentModel;
using Kiyas.App.Rendering;

namespace Kiyas.App.Services;

public enum ViewMode { Slider, SideBySide, Difference, Flip }

/// <summary>Görünümün bütün ayarları. Herhangi biri değişince görüntü yeniden çizilir.</summary>
public sealed partial class ViewState : ObservableObject
{
    [ObservableProperty] private ViewMode _mode = ViewMode.Slider;
    /// <summary>Sürgünün yeri, görünümün oranı olarak.</summary>
    [ObservableProperty] private double _split = 0.5;
    [ObservableProperty] private bool _splitHorizontal;
    [ObservableProperty] private bool _splitFollowsMouse;
    /// <summary>A'nın karşısına konan dosya (1 = B). İkiden çok dosya açıkken seçilir.</summary>
    [ObservableProperty] private int _against = 1;
    /// <summary>Değiştir görünümünde ekrandaki dosya.</summary>
    [ObservableProperty] private int _flip;
    [ObservableProperty] private bool _blink;
    [ObservableProperty] private bool _fit = true;
    /// <summary>Ekran pikseli / A pikseli.</summary>
    [ObservableProperty] private double _zoom = 1;
    [ObservableProperty] private double _centerX;
    [ObservableProperty] private double _centerY;
    [ObservableProperty] private ChannelView _channel;
    [ObservableProperty] private bool _smooth;
    [ObservableProperty] private bool _grid = true;
    [ObservableProperty] private bool _loupe;
    /// <summary>Merceğin kendi seçtiği büyütmenin katı.</summary>
    [ObservableProperty] private double _loupePower = 1;
    [ObservableProperty] private double _loupeSize = 1;
    [ObservableProperty] private bool _inspect = true;
    [ObservableProperty] private bool _toneMap = true;
    [ObservableProperty] private bool _heat;
    [ObservableProperty] private bool _lumaOnly;
    [ObservableProperty] private double _gain = 8;
    [ObservableProperty] private double _exposureStops;
    [ObservableProperty] private double _gamma = 1;
    [ObservableProperty] private bool _labels = true;

    /// <summary>Ayar değişmeden yeniden çizdirir (yerleşim değişince).</summary>
    public void Touch() => OnPropertyChanged(nameof(Fit));

    public bool Adjusted => ExposureStops != 0 || Gamma != 1;
    partial void OnExposureStopsChanged(double value) => OnPropertyChanged(nameof(Adjusted));
    partial void OnGammaChanged(double value) => OnPropertyChanged(nameof(Adjusted));
}
