using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace TANGERINE_PhotoViewer;

public partial class MainWindow
{
    private bool measuring;
    // Store continuous positions in oriented image pixels, not in the viewport or preview bitmap.
    // The same coordinates therefore work even when a large image is rendered in tiles.
    private Point? firstMeasurementPoint;
    private Point? secondMeasurementPoint;

    private void Measure_Click(object sender, RoutedEventArgs e)
    {
        if (source is null || editingNotes) return;
        if (measuring)
        {
            ResetMeasurement();
            return;
        }

        ResetColorPicker();
        measuring = true;
        RefreshMeasurementMenu();
    }

    private void RefreshMeasurementMenu()
    {
        MeasureItem.Visibility = editingNotes ? Visibility.Collapsed : Visibility.Visible;
        MeasureItem.IsEnabled = source is not null && !editingNotes;
        if (!MeasureItem.IsEnabled)
        {
            measuring = false;
            firstMeasurementPoint = secondMeasurementPoint = null;
            MeasurementCanvas.Children.Clear();
        }

        MeasureItem.Header = (measuring, firstMeasurementPoint, secondMeasurementPoint) switch
        {
            (true, Point first, Point second) => string.Format(CultureInfo.CurrentCulture,
                LanguageManager.Get("MeasureDistance"), (second - first).Length),
            (true, not null, _) => LanguageManager.Get("MeasureSecondPoint"),
            (true, null, _) => LanguageManager.Get("MeasureFirstPoint"),
            _ => LanguageManager.Get("Measure")
        };
    }

    private void ResetMeasurement()
    {
        measuring = false;
        firstMeasurementPoint = secondMeasurementPoint = null;
        MeasurementCanvas.Children.Clear();
        RefreshMeasurementMenu();
    }

    private bool TrySelectMeasurementPoint(MouseButtonEventArgs e)
    {
        if (!measuring || secondMeasurementPoint is not null || !TryGetImagePointer(e, out var imagePoint))
            return false;
        if (firstMeasurementPoint is null)
            firstMeasurementPoint = imagePoint;
        else
            secondMeasurementPoint = imagePoint;

        UpdateMeasurementMarkers();
        RefreshMeasurementMenu();
        return true;
    }

    private void UpdateMeasurementMarkers()
    {
        MeasurementCanvas.Children.Clear();
        // The centers follow image geometry, while the dots stay readable at every zoom level.
        var diameter = MeasureItem.FontSize * 0.6;
        AddMarker(firstMeasurementPoint);
        AddMarker(secondMeasurementPoint);

        void AddMarker(Point? point)
        {
            if (point is not { } pixel) return;
            var marker = new Ellipse { Width = diameter, Height = diameter, Fill = Brushes.White,
                Stroke = Brushes.Black, StrokeThickness = diameter * 0.12 };
            Canvas.SetLeft(marker, pixel.X * scale - diameter / 2);
            Canvas.SetTop(marker, pixel.Y * scale - diameter / 2);
            MeasurementCanvas.Children.Add(marker);
        }
    }

    private void RotateMeasurementPoints(int degrees, int oldWidth, int oldHeight)
    {
        firstMeasurementPoint = RotatePoint(firstMeasurementPoint);
        secondMeasurementPoint = RotatePoint(secondMeasurementPoint);

        // Continuous edge-based coordinates rotate about the image bounds, as the crop does.
        Point? RotatePoint(Point? point) => point is not { } pixel ? null : degrees == 90
            ? new Point(oldHeight - pixel.Y, pixel.X)
            : new Point(pixel.Y, oldWidth - pixel.X);
    }
}
