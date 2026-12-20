using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;

namespace TReS.App;

/// <summary>
/// One timing-tower row. Rows are pooled and updated in place at the 10 Hz
/// classification cadence instead of being recreated every refresh: setters
/// only raise <see cref="INotifyPropertyChanged.PropertyChanged"/> when the
/// displayed value actually changes, so WPF re-renders just the changed cells.
/// </summary>
public sealed class CarRowViewModel : INotifyPropertyChanged
{
    private string _position = "—";
    private string _raceNumber = "—";
    private string _driver = "—";
    private string _team = "—";
    private string _laps = "—";
    private string _lastLap = "—";
    private string _bestLap = "—";
    private string _gapLeader = "—";
    private string _interval = "—";
    private string _tyreCompound = "—";
    private string _tyreAge = "—";
    private string _sector = "—";
    private bool _isPlayer;
    private bool _isLeader;
    private Brush _teamBrush = Brushes.Gray;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Position { get => _position; set => Set(ref _position, value); }
    public string RaceNumber { get => _raceNumber; set => Set(ref _raceNumber, value); }
    public string Driver { get => _driver; set => Set(ref _driver, value); }
    public string Team { get => _team; set => Set(ref _team, value); }
    public string Laps { get => _laps; set => Set(ref _laps, value); }
    public string LastLap { get => _lastLap; set => Set(ref _lastLap, value); }
    public string BestLap { get => _bestLap; set => Set(ref _bestLap, value); }
    public string GapLeader { get => _gapLeader; set => Set(ref _gapLeader, value); }
    public string Interval { get => _interval; set => Set(ref _interval, value); }
    public string TyreCompound { get => _tyreCompound; set => Set(ref _tyreCompound, value); }
    public string TyreAge { get => _tyreAge; set => Set(ref _tyreAge, value); }
    public string Sector { get => _sector; set => Set(ref _sector, value); }
    public bool IsPlayer { get => _isPlayer; set => Set(ref _isPlayer, value); }
    public bool IsLeader { get => _isLeader; set => Set(ref _isLeader, value); }
    public Brush TeamBrush { get => _teamBrush; set => Set(ref _teamBrush, value); }

    private void Set<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (Equals(field, value))
            return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}

/// <summary>One adapter in the bottom strip / diagnostics panel; also pooled.</summary>
public sealed class AdapterStatusRowViewModel : INotifyPropertyChanged
{
    private string _displayName = "—";
    private string _shortName = "—";
    private string _state = "—";
    private string _stateShort = "—";
    private string _traffic = "—";
    private string _lastSample = "—";
    private string _detail = string.Empty;
    private Brush _dotBrush = Brushes.Gray;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string DisplayName { get => _displayName; set => Set(ref _displayName, value); }
    public string ShortName { get => _shortName; set => Set(ref _shortName, value); }
    public string State { get => _state; set => Set(ref _state, value); }
    public string StateShort { get => _stateShort; set => Set(ref _stateShort, value); }
    public string Traffic { get => _traffic; set => Set(ref _traffic, value); }
    public string LastSample { get => _lastSample; set => Set(ref _lastSample, value); }
    public string Detail { get => _detail; set => Set(ref _detail, value); }
    public Brush DotBrush { get => _dotBrush; set => Set(ref _dotBrush, value); }

    private void Set<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (Equals(field, value))
            return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}

/// <summary>
/// One engineer-tower row (qualifying sectors / race gaps / practice).
/// Pooled like <see cref="CarRowViewModel"/> and updated at most at 4 Hz.
/// Sector brushes carry purple/green/yellow semantics from the analyzer.
/// </summary>
public sealed class EngineerRowViewModel : INotifyPropertyChanged
{
    private string _position = "—";
    private string _raceNumber = "—";
    private string _driver = "—";
    private string _driverCode = "—";
    private string _main = "—";
    private string _secondary = "—";
    private string _sector1 = "—";
    private string _sector2 = "—";
    private string _sector3 = "—";
    private bool _isPlayer;
    private bool _showCutLine;
    private double _rowHeight = 38;
    private Brush _teamBrush = Brushes.Gray;
    private Brush _sector1Brush = Brushes.Gray;
    private Brush _sector2Brush = Brushes.Gray;
    private Brush _sector3Brush = Brushes.Gray;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Position { get => _position; set => Set(ref _position, value); }
    public string RaceNumber { get => _raceNumber; set => Set(ref _raceNumber, value); }
    public string Driver { get => _driver; set => Set(ref _driver, value); }
    public string DriverCode { get => _driverCode; set => Set(ref _driverCode, value); }
    public string Main { get => _main; set => Set(ref _main, value); }
    public string Secondary { get => _secondary; set => Set(ref _secondary, value); }
    public string Sector1 { get => _sector1; set => Set(ref _sector1, value); }
    public string Sector2 { get => _sector2; set => Set(ref _sector2, value); }
    public string Sector3 { get => _sector3; set => Set(ref _sector3, value); }
    public bool IsPlayer { get => _isPlayer; set => Set(ref _isPlayer, value); }
    public bool ShowCutLine { get => _showCutLine; set => Set(ref _showCutLine, value); }
    public double RowHeight { get => _rowHeight; set => Set(ref _rowHeight, value); }
    public Brush TeamBrush { get => _teamBrush; set => Set(ref _teamBrush, value); }
    public Brush Sector1Brush { get => _sector1Brush; set => Set(ref _sector1Brush, value); }
    public Brush Sector2Brush { get => _sector2Brush; set => Set(ref _sector2Brush, value); }
    public Brush Sector3Brush { get => _sector3Brush; set => Set(ref _sector3Brush, value); }

    private void Set<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (Equals(field, value))
            return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
