using System.Collections;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace TReS.App;

/// <summary>
/// The single timing tower of T-ReS MS, shared by TIMING (normal and
/// engineer), TELEMETRÍA and ESTRATEGIA so the timetable looks identical
/// in every tab. All three instances bind to the same pooled row
/// collection, updated once per classification refresh; only the visible
/// tab renders. ESTRATEGIA additionally shows tyre/age/pits/last-lap
/// columns to the right of S3 (<see cref="ShowStrategyColumns"/>).
/// </summary>
public partial class TowerControl : UserControl
{
    private static readonly Brush LiveDotBrush = Frozen(0x4A, 0xDE, 0x80);
    private static readonly Brush WaitingDotBrush = Frozen(0xF5, 0xB5, 0x44);

    public static readonly DependencyProperty ShowStrategyColumnsProperty =
        DependencyProperty.Register(
            nameof(ShowStrategyColumns), typeof(bool), typeof(TowerControl),
            new PropertyMetadata(false, OnShowStrategyColumnsChanged));

    public static readonly DependencyProperty TyreColumnWidthProperty =
        DependencyProperty.Register(
            nameof(TyreColumnWidth), typeof(GridLength), typeof(TowerControl),
            new PropertyMetadata(new GridLength(0)));

    public static readonly DependencyProperty AgeColumnWidthProperty =
        DependencyProperty.Register(
            nameof(AgeColumnWidth), typeof(GridLength), typeof(TowerControl),
            new PropertyMetadata(new GridLength(0)));

    public static readonly DependencyProperty PitsColumnWidthProperty =
        DependencyProperty.Register(
            nameof(PitsColumnWidth), typeof(GridLength), typeof(TowerControl),
            new PropertyMetadata(new GridLength(0)));

    public static readonly DependencyProperty LastColumnWidthProperty =
        DependencyProperty.Register(
            nameof(LastColumnWidth), typeof(GridLength), typeof(TowerControl),
            new PropertyMetadata(new GridLength(0)));

    public TowerControl()
    {
        InitializeComponent();
    }

    /// <summary>Shows the strategy columns (neumático/edad/paradas/última).</summary>
    public bool ShowStrategyColumns
    {
        get => (bool)GetValue(ShowStrategyColumnsProperty);
        set => SetValue(ShowStrategyColumnsProperty, value);
    }

    public GridLength TyreColumnWidth
    {
        get => (GridLength)GetValue(TyreColumnWidthProperty);
        set => SetValue(TyreColumnWidthProperty, value);
    }

    public GridLength AgeColumnWidth
    {
        get => (GridLength)GetValue(AgeColumnWidthProperty);
        set => SetValue(AgeColumnWidthProperty, value);
    }

    public GridLength PitsColumnWidth
    {
        get => (GridLength)GetValue(PitsColumnWidthProperty);
        set => SetValue(PitsColumnWidthProperty, value);
    }

    public GridLength LastColumnWidth
    {
        get => (GridLength)GetValue(LastColumnWidthProperty);
        set => SetValue(LastColumnWidthProperty, value);
    }

    /// <summary>Pooled rows shared with the other tower instances.</summary>
    public IEnumerable? RowsSource
    {
        get => RowsItems.ItemsSource;
        set => RowsItems.ItemsSource = value;
    }

    /// <summary>Height available for rows, to stretch them over the panel.</summary>
    public double RowsViewportHeight => RowsItems.ActualHeight;

    public string Title
    {
        get => TitleLabel.Text;
        set => TitleLabel.Text = value;
    }

    public string MainHeader
    {
        get => MainHeaderLabel.Text;
        set => MainHeaderLabel.Text = value;
    }

    public string SecondaryHeader
    {
        get => SecondaryHeaderLabel.Text;
        set => SecondaryHeaderLabel.Text = value;
    }

    public string Footer
    {
        get => FooterLabel.Text;
        set => FooterLabel.Text = value;
    }

    /// <summary>Right-hand footer note (elimination cut / provisional).</summary>
    public string Note
    {
        get => NoteLabel.Text;
        set => NoteLabel.Text = value;
    }

    public string EmptyText
    {
        get => EmptyLabel.Text;
        set => EmptyLabel.Text = value;
    }

    public bool EmptyVisible
    {
        get => EmptyLabel.Visibility == Visibility.Visible;
        set => EmptyLabel.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Chip state: ACTUALIZADO (live), RETENIDO or ESPERANDO.</summary>
    public void SetUpdatedState(string text, bool live)
    {
        UpdatedLabel.Text = text;
        UpdatedDot.Fill = live ? LiveDotBrush : WaitingDotBrush;
    }

    private static void OnShowStrategyColumnsChanged(
        DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        var tower = (TowerControl)sender;
        var show = (bool)e.NewValue;
        tower.TyreColumnWidth = new GridLength(show ? 92 : 0);
        tower.AgeColumnWidth = new GridLength(show ? 76 : 0);
        tower.PitsColumnWidth = new GridLength(show ? 62 : 0);
        tower.LastColumnWidth = new GridLength(show ? 80 : 0);
        tower.HeaderTyreColumn.Width = tower.TyreColumnWidth;
        tower.HeaderAgeColumn.Width = tower.AgeColumnWidth;
        tower.HeaderPitsColumn.Width = tower.PitsColumnWidth;
        tower.HeaderLastColumn.Width = tower.LastColumnWidth;
    }

    private static Brush Frozen(byte red, byte green, byte blue)
    {
        var brush = new SolidColorBrush(Color.FromRgb(red, green, blue));
        brush.Freeze();
        return brush;
    }
}
