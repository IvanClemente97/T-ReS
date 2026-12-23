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

    public static readonly DependencyProperty ShowClassColumnProperty =
        DependencyProperty.Register(
            nameof(ShowClassColumn), typeof(bool), typeof(TowerControl),
            new PropertyMetadata(false, OnShowClassColumnChanged));

    public static readonly DependencyProperty ClassColumnWidthProperty =
        DependencyProperty.Register(
            nameof(ClassColumnWidth), typeof(GridLength), typeof(TowerControl),
            new PropertyMetadata(new GridLength(0)));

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

    // Responsive column widths: the tower must never overflow its panel.
    // Full widths on wide windows; narrower gap/sector columns as the
    // panel shrinks, and sectors hidden only on very small windows.
    public static readonly DependencyProperty PosColumnWidthProperty = RegisterWidth(nameof(PosColumnWidth), 34);
    public static readonly DependencyProperty NumberColumnWidthProperty = RegisterWidth(nameof(NumberColumnWidth), 38);
    public static readonly DependencyProperty MainColumnWidthProperty = RegisterWidth(nameof(MainColumnWidth), 86);
    public static readonly DependencyProperty SecondaryColumnWidthProperty = RegisterWidth(nameof(SecondaryColumnWidth), 72);
    public static readonly DependencyProperty SectorColumnWidthProperty = RegisterWidth(nameof(SectorColumnWidth), 68);

    private static DependencyProperty RegisterWidth(string name, double width) =>
        DependencyProperty.Register(name, typeof(GridLength), typeof(TowerControl),
            new PropertyMetadata(new GridLength(width)));

    public GridLength PosColumnWidth { get => (GridLength)GetValue(PosColumnWidthProperty); set => SetValue(PosColumnWidthProperty, value); }
    public GridLength NumberColumnWidth { get => (GridLength)GetValue(NumberColumnWidthProperty); set => SetValue(NumberColumnWidthProperty, value); }
    public GridLength MainColumnWidth { get => (GridLength)GetValue(MainColumnWidthProperty); set => SetValue(MainColumnWidthProperty, value); }
    public GridLength SecondaryColumnWidth { get => (GridLength)GetValue(SecondaryColumnWidthProperty); set => SetValue(SecondaryColumnWidthProperty, value); }
    public GridLength SectorColumnWidth { get => (GridLength)GetValue(SectorColumnWidthProperty); set => SetValue(SectorColumnWidthProperty, value); }

    public TowerControl()
    {
        InitializeComponent();
        SizeChanged += (_, _) => ApplyResponsiveWidths(ActualWidth);
    }

    private void ApplyResponsiveWidths(double width)
    {
        if (width <= 0) return;
        var strategy = ShowStrategyColumns;
        double pos, number, main, secondary, sector, tyre, age, pits, last, classWidth;
        if (width >= (strategy ? 900 : 620))
        { pos = 34; number = 38; main = 86; secondary = 72; sector = 68; tyre = 92; age = 76; pits = 62; last = 80; classWidth = 118; }
        else if (width >= (strategy ? 760 : 540))
        { pos = 32; number = 36; main = 76; secondary = 64; sector = 60; tyre = 80; age = 64; pits = 54; last = 70; classWidth = 104; }
        else if (width >= (strategy ? 640 : 460))
        { pos = 30; number = 34; main = 68; secondary = 58; sector = 54; tyre = 72; age = 54; pits = 48; last = 0; classWidth = 92; }
        else
        { pos = 30; number = 34; main = 64; secondary = 54; sector = 0; tyre = 64; age = 0; pits = 44; last = 0; classWidth = 82; }
        PosColumnWidth = new GridLength(pos);
        NumberColumnWidth = new GridLength(number);
        MainColumnWidth = new GridLength(main);
        SecondaryColumnWidth = new GridLength(secondary);
        SectorColumnWidth = new GridLength(sector);
        ClassColumnWidth = new GridLength(ShowClassColumn ? classWidth : 0);
        HeaderClassColumn.Width = ClassColumnWidth;
        if (strategy)
        {
            TyreColumnWidth = new GridLength(tyre);
            AgeColumnWidth = new GridLength(age);
            PitsColumnWidth = new GridLength(pits);
            LastColumnWidth = new GridLength(last);
            HeaderTyreColumn.Width = TyreColumnWidth;
            HeaderAgeColumn.Width = AgeColumnWidth;
            HeaderPitsColumn.Width = PitsColumnWidth;
            HeaderLastColumn.Width = LastColumnWidth;
        }
    }

    /// <summary>Shows the strategy columns (neumático/edad/paradas/última).</summary>
    public bool ShowStrategyColumns
    {
        get => (bool)GetValue(ShowStrategyColumnsProperty);
        set => SetValue(ShowStrategyColumnsProperty, value);
    }

    /// <summary>Shows the multiclass class column (chip per driver).</summary>
    public bool ShowClassColumn
    {
        get => (bool)GetValue(ShowClassColumnProperty);
        set => SetValue(ShowClassColumnProperty, value);
    }

    public GridLength ClassColumnWidth
    {
        get => (GridLength)GetValue(ClassColumnWidthProperty);
        set => SetValue(ClassColumnWidthProperty, value);
    }

    /// <summary>Class legend under the tower, e.g. "Clases: Hypercar · LMGT3".</summary>
    public string ClassLegend
    {
        get => ClassLegendLabel.Text;
        set => ClassLegendLabel.Text = value;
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

    private static void OnShowClassColumnChanged(
        DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        var tower = (TowerControl)sender;
        if (!(bool)e.NewValue)
        {
            tower.ClassColumnWidth = new GridLength(0);
            tower.HeaderClassColumn.Width = tower.ClassColumnWidth;
            tower.ClassLegend = string.Empty;
        }

        tower.ApplyResponsiveWidths(tower.ActualWidth);
    }

    private static void OnShowStrategyColumnsChanged(
        DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        var tower = (TowerControl)sender;
        var show = (bool)e.NewValue;
        if (!show)
        {
            tower.TyreColumnWidth = new GridLength(0);
            tower.AgeColumnWidth = new GridLength(0);
            tower.PitsColumnWidth = new GridLength(0);
            tower.LastColumnWidth = new GridLength(0);
            tower.HeaderTyreColumn.Width = tower.TyreColumnWidth;
            tower.HeaderAgeColumn.Width = tower.AgeColumnWidth;
            tower.HeaderPitsColumn.Width = tower.PitsColumnWidth;
            tower.HeaderLastColumn.Width = tower.LastColumnWidth;
        }
        tower.ApplyResponsiveWidths(tower.ActualWidth);
    }

    private static Brush Frozen(byte red, byte green, byte blue)
    {
        var brush = new SolidColorBrush(Color.FromRgb(red, green, blue));
        brush.Freeze();
        return brush;
    }
}
