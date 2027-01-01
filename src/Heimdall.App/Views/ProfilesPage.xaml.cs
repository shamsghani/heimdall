using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Heimdall.App.ViewModels;
using Heimdall.Core.Models;

namespace Heimdall.App.Views;

/// <summary>
/// Stage 6e / v0.9: Page 02 (Profiles &amp; Curves) Swiss Blueprint view.
/// Renders a crisp fan-curve graph for every fan profile mode, with interactive
/// drag/add/remove curve editing in Custom mode. Zero direct hardware writes.
/// </summary>
public partial class ProfilesPage : System.Windows.Controls.UserControl
{
    private const double MinTempC = 30.0;
    private const double MaxTempC = 100.0;
    private const double MaxDutyRaw = 229.0;
    private const double PadLeft = 44.0;
    private const double PadRight = 42.0;
    private const double PadTop = 16.0;
    private const double PadBottom = 26.0;
    private const double HitRadiusPx = 12.0;

    private static readonly System.Windows.Media.FontFamily MonoFont =
        new("Cascadia Mono, Consolas, Menlo, Courier New");

    private ProfilesViewModel? _subscribedVm;
    private int _dragIndex = -1;
    private int _hoverIndex = -1;

    public ProfilesPage()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_subscribedVm != null)
            _subscribedVm.CurveVisualChanged -= RenderGraph;

        _subscribedVm = DataContext as ProfilesViewModel;
        if (_subscribedVm != null)
            _subscribedVm.CurveVisualChanged += RenderGraph;

        RenderGraph();
    }

    private void FanCurveCanvas_SizeChanged(object sender, SizeChangedEventArgs e) => RenderGraph();

    private void FanCurveCanvas_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_subscribedVm is not { IsCustomModeSelected: true } vm) return;
        System.Windows.Point pos = e.GetPosition(FanCurveCanvas);
        if (!TryGetPlotBounds(out double pw, out double ph)) return;

        int hit = HitTestNode(pos, vm.EditingCurvePoints, pw, ph);
        if (hit >= 0)
        {
            _dragIndex = hit;
            _hoverIndex = hit;
            vm.BeginDrag();
            FanCurveCanvas.CaptureMouse();
            RenderGraph();
            e.Handled = true;
            return;
        }

        if (e.ClickCount == 2)
        {
            int tempC = (int)Math.Round(MapXToTemp(pos.X, pw));
            int dutyRaw = (int)Math.Round(MapYToDuty(pos.Y, ph));
            if (vm.AddEditingPoint(tempC, dutyRaw))
                RenderGraph();
            e.Handled = true;
        }
    }

    private void FanCurveCanvas_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (_subscribedVm is not { IsCustomModeSelected: true } vm)
        {
            FanCurveCanvas.Cursor = System.Windows.Input.Cursors.Arrow;
            return;
        }

        if (!TryGetPlotBounds(out double pw, out double ph)) return;
        System.Windows.Point pos = e.GetPosition(FanCurveCanvas);

        if (_dragIndex >= 0 && e.LeftButton == MouseButtonState.Pressed)
        {
            int tempC = (int)Math.Round(MapXToTemp(pos.X, pw));
            int dutyRaw = (int)Math.Round(MapYToDuty(pos.Y, ph));
            if (vm.UpdateEditingPoint(_dragIndex, tempC, dutyRaw))
                RenderGraph();
            return;
        }

        int hit = HitTestNode(pos, vm.EditingCurvePoints, pw, ph);
        FanCurveCanvas.Cursor = hit >= 0 ? System.Windows.Input.Cursors.SizeAll : System.Windows.Input.Cursors.Cross;
        if (hit != _hoverIndex)
        {
            _hoverIndex = hit;
            RenderGraph();
        }
    }

    private void FanCurveCanvas_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_dragIndex >= 0)
        {
            _dragIndex = -1;
            FanCurveCanvas.ReleaseMouseCapture();
            _subscribedVm?.EndDrag();
            RenderGraph();
        }
    }

    private void FanCurveCanvas_MouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_subscribedVm is not { IsCustomModeSelected: true } vm) return;
        if (!TryGetPlotBounds(out double pw, out double ph)) return;

        int hit = HitTestNode(e.GetPosition(FanCurveCanvas), vm.EditingCurvePoints, pw, ph);
        if (hit >= 0 && vm.RemoveEditingPoint(hit))
        {
            _hoverIndex = -1;
            RenderGraph();
            e.Handled = true;
        }
    }

    private void FanCurveCanvas_MouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (_dragIndex < 0 && _hoverIndex >= 0)
        {
            _hoverIndex = -1;
            RenderGraph();
        }
    }

    private bool TryGetPlotBounds(out double plotW, out double plotH)
    {
        plotW = FanCurveCanvas.ActualWidth - PadLeft - PadRight;
        plotH = FanCurveCanvas.ActualHeight - PadTop - PadBottom;
        return plotW >= 100 && plotH >= 60;
    }

    private static double MapTempToX(double tempC, double plotW)
    {
        double t = Math.Clamp((tempC - MinTempC) / (MaxTempC - MinTempC), 0.0, 1.0);
        return PadLeft + t * plotW;
    }

    private static double MapDutyToY(double dutyRaw, double plotH)
    {
        double d = Math.Clamp(dutyRaw / MaxDutyRaw, 0.0, 1.0);
        return PadTop + (1.0 - d) * plotH;
    }

    private static double MapXToTemp(double x, double plotW) =>
        MinTempC + Math.Clamp((x - PadLeft) / plotW, 0.0, 1.0) * (MaxTempC - MinTempC);

    private static double MapYToDuty(double y, double plotH) =>
        (1.0 - Math.Clamp((y - PadTop) / plotH, 0.0, 1.0)) * MaxDutyRaw;

    private static int HitTestNode(System.Windows.Point pos, IReadOnlyList<CustomFanCurvePoint> pts, double pw, double ph)
    {
        int best = -1;
        double bestDist = HitRadiusPx;
        for (int i = 0; i < pts.Count; i++)
        {
            double nx = MapTempToX(pts[i].TempC, pw);
            double ny = MapDutyToY(pts[i].DutyRaw, ph);
            double dist = Math.Sqrt(Math.Pow(pos.X - nx, 2) + Math.Pow(pos.Y - ny, 2));
            if (dist <= bestDist)
            {
                bestDist = dist;
                best = i;
            }
        }
        return best;
    }

    private void RenderGraph()
    {
        FanCurveCanvas.Children.Clear();
        if (!TryGetPlotBounds(out double pw, out double ph)) return;
        ProfilesViewModel? vm = _subscribedVm;
        if (vm == null) return;

        var gridBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(203, 213, 225));
        var axisTextBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(71, 85, 105));
        var cobaltBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0, 71, 171));
        var cobaltFill = new SolidColorBrush(System.Windows.Media.Color.FromArgb(30, 0, 71, 171));
        var refSlateBrush = new SolidColorBrush(System.Windows.Media.Color.FromArgb(145, 100, 116, 139));
        var amberBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(180, 83, 9));
        var cyanBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(2, 132, 199));
        var emeraldBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(4, 120, 87));

        // 1. Subtle forbidden band below minimum fixed duty (57/229) for Fixed / Custom
        if (vm.SelectedFan is FanProfileMode.Fixed or FanProfileMode.Custom)
        {
            double yMinFloor = MapDutyToY(AppSettingsV2.MinFixedFanDuty, ph);
            double yZero = MapDutyToY(0, ph);
            var band = new System.Windows.Shapes.Rectangle
            {
                Width = pw,
                Height = Math.Max(1, yZero - yMinFloor),
                Fill = new SolidColorBrush(System.Windows.Media.Color.FromArgb(24, 220, 38, 38))
            };
            Canvas.SetLeft(band, PadLeft);
            Canvas.SetTop(band, yMinFloor);
            FanCurveCanvas.Children.Add(band);

            AddCanvasLabel(PadLeft + 6, yZero - 14, "Min Fixed Floor (57/229 · 25%)",
                new SolidColorBrush(System.Windows.Media.Color.FromArgb(180, 185, 28, 28)), 8.5);
        }

        // 2. Horizontal grid lines + % left axis + raw /229 right axis
        (int Raw, string Pct)[] yTicks = [(0, "0%"), (57, "25%"), (115, "50%"), (172, "75%"), (229, "100%")];
        foreach (var (raw, pct) in yTicks)
        {
            double y = MapDutyToY(raw, ph);
            FanCurveCanvas.Children.Add(new Line
            {
                X1 = PadLeft,
                X2 = PadLeft + pw,
                Y1 = y,
                Y2 = y,
                Stroke = gridBrush,
                StrokeThickness = raw is 0 or 229 ? 1.2 : 0.8
            });
            AddCanvasLabel(6, y - 7, pct, axisTextBrush, 9.5, rightAlignInWidth: PadLeft - 10);
            AddCanvasLabel(PadLeft + pw + 6, y - 7, $"{raw}", axisTextBrush, 9);
        }

        // 3. Vertical grid lines + °C bottom axis
        for (int t = 30; t <= 100; t += 10)
        {
            double x = MapTempToX(t, pw);
            FanCurveCanvas.Children.Add(new Line
            {
                X1 = x,
                X2 = x,
                Y1 = PadTop,
                Y2 = PadTop + ph,
                Stroke = new SolidColorBrush(System.Windows.Media.Color.FromArgb(t is 30 or 100 ? (byte)220 : (byte)130, 203, 213, 225)),
                StrokeThickness = t is 30 or 100 ? 1.2 : 0.8
            });
            AddCanvasLabel(x - 14, PadTop + ph + 6, $"{t}°C", axisTextBrush, 9.5);
        }

        // 4. Safety floor dashed guide for active power profile (>= 70°C) in Custom / Fixed
        if (vm.SelectedFan is FanProfileMode.Custom or FanProfileMode.Fixed)
        {
            double x70 = MapTempToX(70.0, pw);
            double x100 = MapTempToX(100.0, pw);
            double yLoad = MapDutyToY(vm.ActiveLoadFloorDuty, ph);
            FanCurveCanvas.Children.Add(new Line
            {
                X1 = x70,
                X2 = x100,
                Y1 = yLoad,
                Y2 = yLoad,
                Stroke = amberBrush,
                StrokeThickness = 1.4,
                StrokeDashArray = new DoubleCollection { 5, 3 }
            });
            AddCanvasLabel(x70, Math.Min(PadTop + ph - 18, yLoad + 4),
                $"{vm.SelectedPower} load floor ≥{vm.ActiveLoadFloorDuty}", amberBrush, 8.5,
                rightAlignInWidth: (x100 - x70) - 4, bg: true);
        }

        if (vm.DynamicFloorActive)
        {
            double yDyn = MapDutyToY(160, ph);
            FanCurveCanvas.Children.Add(new Line
            {
                X1 = PadLeft,
                X2 = PadLeft + pw,
                Y1 = yDyn,
                Y2 = yDyn,
                Stroke = new SolidColorBrush(System.Windows.Media.Color.FromRgb(234, 88, 12)),
                StrokeThickness = 1.2,
                StrokeDashArray = new DoubleCollection { 3, 3 }
            });
            AddCanvasLabel(PadLeft + 6, yDyn - 13, "Dynamic floor active ≥160/229", amberBrush, 8.5, bg: true);
        }

        // 5. Reference EC firmware curve (solid in Normal, dashed slate in other modes)
        List<System.Windows.Point> ecPts = BuildEcPlotPoints(vm.FanCurvePoints, pw, ph);
        if (ecPts.Count >= 2)
        {
            if (vm.SelectedFan == FanProfileMode.Normal)
            {
                AddFilledCurve(ecPts, pw, ph, cobaltBrush, cobaltFill, 2.2);
                foreach (FanCurvePoint pt in vm.FanCurvePoints)
                {
                    if (pt.TemperatureC < 20) continue;
                    double px = MapTempToX(Math.Clamp(pt.TemperatureC, MinTempC, MaxTempC), pw);
                    double py = MapDutyToY(pt.DutyRaw, ph);
                    var dot = new Ellipse
                    {
                        Width = 6,
                        Height = 6,
                        Fill = System.Windows.Media.Brushes.White,
                        Stroke = cobaltBrush,
                        StrokeThickness = 1.6,
                        ToolTip = $"EC [{pt.Index}] {pt.TemperatureC}°C → {pt.DutyRaw}/229 ({pt.DutyPercent:F1}%)"
                    };
                    Canvas.SetLeft(dot, px - 3);
                    Canvas.SetTop(dot, py - 3);
                    FanCurveCanvas.Children.Add(dot);
                }
            }
            else
            {
                var refPoly = new Polyline
                {
                    Stroke = refSlateBrush,
                    StrokeThickness = 1.3,
                    StrokeDashArray = new DoubleCollection { 5, 4 },
                    StrokeLineJoin = PenLineJoin.Round
                };
                foreach (var p in ecPts) refPoly.Points.Add(p);
                FanCurveCanvas.Children.Add(refPoly);
            }
        }

        // 6. Mode-specific active curve
        switch (vm.SelectedFan)
        {
            case FanProfileMode.Auto:
            case FanProfileMode.Step:
                AddCenteredCallout(pw, ph,
                    vm.SelectedFan == FanProfileMode.Auto
                        ? "EC Firmware AutoFan=1 (dynamic — live operating point tracked)"
                        : "EC Firmware StepFan=1 (stepped — live operating point tracked)",
                    cobaltBrush);
                break;

            case FanProfileMode.Quiet:
            {
                double xStart = MapTempToX(30, pw);
                double xLift = MapTempToX(72, pw);
                double yZero = MapDutyToY(0, ph);
                FanCurveCanvas.Children.Add(new Line
                {
                    X1 = xStart,
                    X2 = xLift,
                    Y1 = yZero,
                    Y2 = yZero,
                    Stroke = cyanBrush,
                    StrokeThickness = 2.8
                });
                FanCurveCanvas.Children.Add(new Line
                {
                    X1 = xLift,
                    X2 = xLift,
                    Y1 = PadTop,
                    Y2 = PadTop + ph,
                    Stroke = amberBrush,
                    StrokeThickness = 1.4,
                    StrokeDashArray = new DoubleCollection { 4, 3 }
                });
                AddCanvasLabel(xStart + 8, yZero - 18, "0 RPM idle (NvThermalTarget=1)", cyanBrush, 9.5, bg: true);
                AddCanvasLabel(xLift + 6, PadTop + 6, "Dyn Lift ≥72°C GPU / 78°C CPU → Normal", amberBrush, 8.8, bg: true);
                break;
            }

            case FanProfileMode.Fixed:
            {
                double yEff = MapDutyToY(vm.EffectiveFixedDuty, ph);
                if (vm.RequestedFixedDuty != vm.EffectiveFixedDuty)
                {
                    double yReq = MapDutyToY(vm.RequestedFixedDuty, ph);
                    FanCurveCanvas.Children.Add(new Line
                    {
                        X1 = PadLeft,
                        X2 = PadLeft + pw,
                        Y1 = yReq,
                        Y2 = yReq,
                        Stroke = refSlateBrush,
                        StrokeThickness = 1.3,
                        StrokeDashArray = new DoubleCollection { 3, 3 }
                    });
                    AddCanvasLabel(PadLeft + 8, yReq + 3, $"Requested {vm.RequestedFixedDuty}/229 (floor lifted)", axisTextBrush, 8.5, bg: true);
                }

                FanCurveCanvas.Children.Add(new Line
                {
                    X1 = PadLeft,
                    X2 = PadLeft + pw,
                    Y1 = yEff,
                    Y2 = yEff,
                    Stroke = cobaltBrush,
                    StrokeThickness = 2.6
                });
                AddCanvasLabel(PadLeft + 8, Math.Max(PadTop + 2, yEff - 16),
                    $"Fixed {vm.EffectiveFixedDuty}/229 ({vm.EffectiveFixedDuty / 229.0 * 100.0:F0}%)", cobaltBrush, 9.5, bg: true);
                break;
            }

            case FanProfileMode.Custom:
                RenderCustomCurve(vm.EditingCurvePoints, pw, ph, cobaltBrush, cobaltFill, axisTextBrush);
                break;
        }

        // 7. Live operating point crosshair + emerald dot (all modes)
        if (vm.LiveTempC.HasValue && vm.LiveDutyRaw.HasValue)
        {
            double lx = MapTempToX(vm.LiveTempC.Value, pw);
            double ly = MapDutyToY(vm.LiveDutyRaw.Value, ph);

            FanCurveCanvas.Children.Add(new Line
            {
                X1 = lx,
                X2 = lx,
                Y1 = ly,
                Y2 = PadTop + ph,
                Stroke = emeraldBrush,
                StrokeThickness = 1.0,
                StrokeDashArray = new DoubleCollection { 3, 3 },
                Opacity = 0.75
            });
            FanCurveCanvas.Children.Add(new Line
            {
                X1 = PadLeft,
                X2 = lx,
                Y1 = ly,
                Y2 = ly,
                Stroke = emeraldBrush,
                StrokeThickness = 1.0,
                StrokeDashArray = new DoubleCollection { 3, 3 },
                Opacity = 0.75
            });

            var ring = new Ellipse
            {
                Width = 12,
                Height = 12,
                Fill = emeraldBrush,
                Stroke = System.Windows.Media.Brushes.White,
                StrokeThickness = 2
            };
            Canvas.SetLeft(ring, lx - 6);
            Canvas.SetTop(ring, ly - 6);
            System.Windows.Controls.Panel.SetZIndex(ring, 20);
            FanCurveCanvas.Children.Add(ring);
        }
    }

    private void RenderCustomCurve(
        IReadOnlyList<CustomFanCurvePoint> pts,
        double pw,
        double ph,
        SolidColorBrush cobaltBrush,
        SolidColorBrush cobaltFill,
        SolidColorBrush axisTextBrush)
    {
        if (pts.Count == 0) return;

        var plotPts = new List<System.Windows.Point>(pts.Count + 2)
        {
            new(MapTempToX(MinTempC, pw), MapDutyToY(pts[0].DutyRaw, ph))
        };
        foreach (CustomFanCurvePoint pt in pts)
            plotPts.Add(new System.Windows.Point(MapTempToX(pt.TempC, pw), MapDutyToY(pt.DutyRaw, ph)));
        plotPts.Add(new System.Windows.Point(MapTempToX(MaxTempC, pw), MapDutyToY(pts[^1].DutyRaw, ph)));

        AddFilledCurve(plotPts, pw, ph, cobaltBrush, cobaltFill, 2.4);

        for (int i = 0; i < pts.Count; i++)
        {
            CustomFanCurvePoint pt = pts[i];
            double nx = MapTempToX(pt.TempC, pw);
            double ny = MapDutyToY(pt.DutyRaw, ph);
            bool active = i == _dragIndex || i == _hoverIndex;
            double sz = active ? 12 : 9;

            var handle = new System.Windows.Shapes.Rectangle
            {
                Width = sz,
                Height = sz,
                Fill = active ? cobaltBrush : System.Windows.Media.Brushes.White,
                Stroke = cobaltBrush,
                StrokeThickness = active ? 2.2 : 1.8
            };
            Canvas.SetLeft(handle, nx - sz / 2.0);
            Canvas.SetTop(handle, ny - sz / 2.0);
            System.Windows.Controls.Panel.SetZIndex(handle, active ? 30 : 15);
            FanCurveCanvas.Children.Add(handle);

            if (active)
            {
                string tip = $"{pt.TempC}°C · {pt.DutyRaw}/229 ({pt.DutyPercent:F0}%)";
                double tx = Math.Clamp(nx - 58, PadLeft + 4, PadLeft + pw - 135);
                double ty = ny > PadTop + 26 ? ny - 26 : ny + 12;
                AddCanvasLabel(tx, ty, tip, cobaltBrush, 9, bg: true, borderBrush: cobaltBrush);
            }
        }
    }

    private List<System.Windows.Point> BuildEcPlotPoints(IReadOnlyList<FanCurvePoint> ecPts, double pw, double ph)
    {
        var pts = new List<System.Windows.Point>();
        if (ecPts.Count == 0) return pts;

        var sorted = ecPts.OrderBy(p => p.TemperatureC).ToList();
        foreach (FanCurvePoint p in sorted)
        {
            double clampedT = Math.Clamp(p.TemperatureC, MinTempC, MaxTempC);
            pts.Add(new System.Windows.Point(MapTempToX(clampedT, pw), MapDutyToY(p.DutyRaw, ph)));
        }
        if (pts[0].X > PadLeft)
            pts.Insert(0, new System.Windows.Point(PadLeft, pts[0].Y));
        if (pts[^1].X < PadLeft + pw)
            pts.Add(new System.Windows.Point(PadLeft + pw, pts[^1].Y));
        return pts;
    }

    private void AddFilledCurve(
        IReadOnlyList<System.Windows.Point> pts,
        double pw,
        double ph,
        SolidColorBrush stroke,
        SolidColorBrush fill,
        double thickness)
    {
        double yBase = MapDutyToY(0, ph);
        var polyFill = new Polygon { Fill = fill };
        polyFill.Points.Add(new System.Windows.Point(pts[0].X, yBase));
        foreach (var p in pts) polyFill.Points.Add(p);
        polyFill.Points.Add(new System.Windows.Point(pts[^1].X, yBase));
        FanCurveCanvas.Children.Add(polyFill);

        var line = new Polyline
        {
            Stroke = stroke,
            StrokeThickness = thickness,
            StrokeLineJoin = PenLineJoin.Round
        };
        foreach (var p in pts) line.Points.Add(p);
        FanCurveCanvas.Children.Add(line);
    }

    private void AddCenteredCallout(double pw, double ph, string text, SolidColorBrush color)
    {
        var b = new Border
        {
            Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(235, 255, 255, 255)),
            BorderBrush = color,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 4, 10, 4),
            Child = new TextBlock { Text = text, FontFamily = MonoFont, FontSize = 10, FontWeight = FontWeights.Bold, Foreground = color }
        };
        b.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
        Canvas.SetLeft(b, PadLeft + Math.Max(8, (pw - b.DesiredSize.Width) / 2.0));
        Canvas.SetTop(b, PadTop + 10);
        System.Windows.Controls.Panel.SetZIndex(b, 12);
        FanCurveCanvas.Children.Add(b);
    }

    private void AddCanvasLabel(
        double x,
        double y,
        string text,
        System.Windows.Media.Brush fg,
        double fontSize,
        double? rightAlignInWidth = null,
        bool bg = false,
        System.Windows.Media.Brush? borderBrush = null)
    {
        var tb = new TextBlock
        {
            Text = text,
            FontFamily = MonoFont,
            FontSize = fontSize,
            Foreground = fg,
            FontWeight = bg ? FontWeights.Bold : FontWeights.Normal
        };

        FrameworkElement el;
        if (bg)
        {
            el = new Border
            {
                Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(235, 255, 255, 255)),
                BorderBrush = borderBrush,
                BorderThickness = borderBrush != null ? new Thickness(1) : new Thickness(0),
                Padding = new Thickness(4, 1, 4, 1),
                Child = tb
            };
        }
        else
        {
            el = tb;
        }

        if (rightAlignInWidth.HasValue)
        {
            el.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
            Canvas.SetLeft(el, Math.Max(2, x + rightAlignInWidth.Value - el.DesiredSize.Width));
        }
        else
        {
            Canvas.SetLeft(el, x);
        }
        Canvas.SetTop(el, y);
        System.Windows.Controls.Panel.SetZIndex(el, 25);
        FanCurveCanvas.Children.Add(el);
    }
}
