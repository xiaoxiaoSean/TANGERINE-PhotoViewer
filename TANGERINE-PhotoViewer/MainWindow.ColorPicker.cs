using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using TANGERINE_PhotoViewer.DefaultApps;

namespace TANGERINE_PhotoViewer;

public partial class MainWindow
{
    private const int ColorPickerTileSize = 256;
    private const double ColorPickerHoldDelaySeconds = 0.25;
    private const double ColorPickerHoldSpeed = 12;          // Source pixels per second.
    private const double ColorPickerHoldAcceleration = 48;   // Source pixels per second squared.
    private const string MenuBackgroundBrushKey = "TopMenuBackgroundBrush";
    private const string MenuForegroundBrushKey = "TopMenuForegroundBrush";
    private readonly record struct ColorPixel(int X, int Y);
    private sealed record ColorTile(Int32Rect Bounds, BitmapSource Bitmap)
    {
        public bool Contains(ColorPixel point) => point.X >= Bounds.X && point.Y >= Bounds.Y &&
            point.X - Bounds.X < Bounds.Width && point.Y - Bounds.Y < Bounds.Height;
    }

    private bool colorPickerActive;
    private bool colorPickerPrecision;
    private Key colorPickerHeldArrow;
    private long colorPickerHoldStarted;
    private int colorPickerHoldApplied;
    private DispatcherTimer? colorPickerHoldTimer;
    private ColorPixel? sampledColorPixel;
    private bool draggingColorPicker;
    private Vector colorPickerDragOffset;
    private ColorPixel? colorPickerPoint;
    private string? pickedColor;
    private bool colorPickerMenuTemplateApplied;
    private ColorPixel? pendingColorPixel;
    private ColorTile? colorPickerTile;
    private CancellationTokenSource? colorPickerRead;

    private void ColorPicker_Click(object sender, RoutedEventArgs e)
    {
        if (source is null || editingNotes) return;
        if (colorPickerActive)
        {
            ResetColorPicker();
            return;
        }

        ResetMeasurement();
        colorPickerActive = true;
        RefreshColorPickerMenu();
    }

    private void RefreshColorPickerMenu()
    {
        ColorPickerItem.Visibility = editingNotes ? Visibility.Collapsed : Visibility.Visible;
        ColorPickerItem.IsEnabled = source is not null && !editingNotes;
        if (!ColorPickerItem.IsEnabled) ClearColorPickerState();
        ColorPickerItem.Header = (colorPickerActive, colorPickerPrecision, colorPickerPoint) switch
        {
            (false, _, _) => LanguageManager.Get("ColorPicker"),
            (true, true, ColorPixel point) => string.Format(LanguageManager.Get("ColorPickerPrecision"),
                point.X, point.Y, sampledColorPixel == point ? pickedColor : "…"),
            (true, _, null) => LanguageManager.Get("ColorPickerSelectPoint"),
            _ => pickedColor ?? LanguageManager.Get("ColorPickerReading")
        };
    }

    private void ResetColorPicker()
    {
        ClearColorPickerState();
        RefreshColorPickerMenu();
    }

    private void ClearColorPickerState()
    {
        EndColorPickerDrag();
        StopColorPickerArrowHold();
        colorPickerActive = colorPickerPrecision = false;
        sampledColorPixel = null;
        pickedColor = null;
        // Removing the scoped overrides restores the original menu styles and brushes.
        TopMenu.Resources.Remove(MenuBackgroundBrushKey);
        TopMenu.Resources.Remove(MenuForegroundBrushKey);
        if (colorPickerMenuTemplateApplied)
        {
            foreach (var item in TopMenu.Items.OfType<MenuItem>()) item.ClearValue(MenuItem.TemplateProperty);
            colorPickerMenuTemplateApplied = false;
        }
        colorPickerPoint = pendingColorPixel = null;
        colorPickerTile = null;
        ColorPickerMarker.Visibility = Visibility.Collapsed;
        colorPickerRead?.Cancel();
        // The reader owns its token source and disposes it after cancellation completes.
        colorPickerRead = null;
    }

    private bool TrySelectColorPickerPoint(MouseButtonEventArgs e)
    {
        if (!colorPickerActive || !TryGetImagePointer(e, out var point)) return false;
        var pointer = e.GetPosition(Surface);
        if (colorPickerPoint is { } selected)
        {
            // The non-interactive overlay never intercepts scrolling or panning. Hit-test its
            // marker explicitly and preserve the pointer-to-center offset when grabbing its edge.
            colorPickerDragOffset = pointer - ColorPickerMarkerCenter(selected);
            if (colorPickerDragOffset.LengthSquared > Math.Pow(ColorPickerMarker.Width / 2, 2)) return false;
            if (e.ClickCount == 2)
            {
                ToggleColorPickerPrecision();
                return true; // A mode switch never starts a new drag or changes the sample.
            }
        }
        else
        {
            QueueColorPickerPoint(point);
            colorPickerDragOffset = default;
        }

        draggingColorPicker = Viewer.CaptureMouse();
        return true;
    }

    private void ToggleColorPickerPrecision()
    {
        colorPickerPrecision = !colorPickerPrecision;
        if (colorPickerPrecision) Viewer.Focus();
        else StopColorPickerArrowHold();
        RefreshColorPickerMenu();
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        // Own the repeat cadence rather than inheriting the system's fixed-rate key repeat.
        if (!colorPickerPrecision || Keyboard.Modifiers != ModifierKeys.None ||
            e.Key is not (Key.Left or Key.Right or Key.Up or Key.Down)) return;
        e.Handled = true;
        if (e.IsRepeat || !NudgeColorPicker(e.Key)) return;

        colorPickerHeldArrow = e.Key;
        colorPickerHoldStarted = Stopwatch.GetTimestamp();
        colorPickerHoldApplied = 0;
        if (colorPickerHoldTimer is null)
        {
            colorPickerHoldTimer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(16) };
            colorPickerHoldTimer.Tick += ColorPickerArrowHold_Tick;
        }
        colorPickerHoldTimer.Start();
    }

    private void Window_PreviewKeyUp(object sender, KeyEventArgs e)
    {
        if (e.Key != colorPickerHeldArrow || colorPickerHeldArrow == Key.None) return;
        StopColorPickerArrowHold();
        e.Handled = true;
    }

    private void StopColorPickerArrowHold()
    {
        colorPickerHeldArrow = Key.None;
        colorPickerHoldTimer?.Stop();
    }

    private void ColorPickerArrowHold_Tick(object? sender, EventArgs e)
    {
        if (colorPickerHeldArrow == Key.None || Keyboard.Modifiers != ModifierKeys.None)
        {
            StopColorPickerArrowHold();
            return;
        }
        var distance = ColorPickerHoldDistance(Stopwatch.GetElapsedTime(colorPickerHoldStarted).TotalSeconds);
        var nextSteps = distance - colorPickerHoldApplied;
        colorPickerHoldApplied = distance;
        if (nextSteps > 0 && !NudgeColorPicker(colorPickerHeldArrow, nextSteps)) StopColorPickerArrowHold();
    }

    private static int ColorPickerHoldDistance(double elapsedSeconds)
    {
        // Integrate linear velocity over elapsed time instead of advancing one step per tick.
        // Dropped timer ticks won't change the acceleration, and fractional travel accumulates.
        var t = Math.Max(0, elapsedSeconds - ColorPickerHoldDelaySeconds);
        return (int)Math.Min(int.MaxValue, ColorPickerHoldSpeed * t + 0.5 * ColorPickerHoldAcceleration * t * t);
    }

    private bool NudgeColorPicker(Key key, int steps = 1)
    {
        if (!colorPickerPrecision || colorPickerPoint is not { } pixel) return false;
        var (dx, dy) = key switch
        {
            Key.Left => (-1, 0), Key.Right => (1, 0), Key.Up => (0, -1), Key.Down => (0, 1), _ => (0, 0)
        };
        if (dx == 0 && dy == 0) return false;
        // Arrow keys follow the visible axes after rotation; the readout stays in source axes.
        var displayed = RotateColorPixel(pixel, rotation, imageWidth, imageHeight);
        QueueColorPickerPoint(new Point(displayed.X + dx * (double)steps, displayed.Y + dy * (double)steps));
        return true;
    }

    private void MoveColorPicker(Point pointer)
    {
        var center = pointer - colorPickerDragOffset;
        QueueColorPickerPoint(new Point(center.X / scale, center.Y / scale));
    }

    private void EndColorPickerDrag()
    {
        if (!draggingColorPicker) return;
        draggingColorPicker = false;
        Viewer.ReleaseMouseCapture();
    }

    private void QueueColorPickerPoint(Point point)
    {
        // Store the original pixel indices. The marker and sampled color then refer to the
        // same pixel even if the view is zoomed, scrolled, or rotated while a read is pending.
        var displayed = new ColorPixel((int)Math.Clamp(point.X, 0, OrientedWidth - 1),
            (int)Math.Clamp(point.Y, 0, OrientedHeight - 1));
        var pixel = RotateColorPixel(displayed, (360 - rotation) % 360, OrientedWidth, OrientedHeight);
        if (pixel == colorPickerPoint || source is not { } bitmap) return;
        colorPickerPoint = pendingColorPixel = pixel;
        UpdateColorPickerMarker();
        if (colorPickerPrecision) RefreshColorPickerMenu();
        if (colorPickerRead is null)
            _ = ReadColorPickerQueueAsync(bitmap, large ? path : null, imageWidth, imageHeight);
    }

    private Point ColorPickerMarkerCenter(ColorPixel pixel)
    {
        var oriented = RotateColorPixel(pixel, rotation, imageWidth, imageHeight);
        return new Point((oriented.X + 0.5) * scale, (oriented.Y + 0.5) * scale);
    }

    private void UpdateColorPickerMarker()
    {
        if (colorPickerPoint is not { } pixel) return;
        var center = ColorPickerMarkerCenter(pixel);
        var diameter = ColorPickerItem.FontSize * 0.6;
        ColorPickerMarker.Width = ColorPickerMarker.Height = diameter;
        ColorPickerMarker.StrokeThickness = diameter * 0.12;
        Canvas.SetLeft(ColorPickerMarker, center.X - diameter / 2);
        Canvas.SetTop(ColorPickerMarker, center.Y - diameter / 2);
        ColorPickerMarker.Visibility = Visibility.Visible;
    }

    private async Task ReadColorPickerQueueAsync(BitmapSource bitmap, string? regionPath, int width, int height)
    {
        using var read = new CancellationTokenSource();
        colorPickerRead = read;
        var token = read.Token;
        RefreshColorPickerMenu();
        try
        {
            while (pendingColorPixel is { } point)
            {
                // Coalesce mouse moves: there is one in-flight read and at most one pending
                // point. Small moves reuse the same full-resolution tile without disk I/O.
                pendingColorPixel = null;
                var tile = colorPickerTile;
                if (regionPath is not null && (tile is null || !tile.Contains(point)))
                {
                    var left = point.X / ColorPickerTileSize * ColorPickerTileSize;
                    var top = point.Y / ColorPickerTileSize * ColorPickerTileSize;
                    var rect = new Int32Rect(left, top, Math.Min(ColorPickerTileSize, width - left),
                        Math.Min(ColorPickerTileSize, height - top));
                    await regionDecodeGate.WaitAsync(token);
                    BitmapSource? region;
                    try
                    {
                        region = await ImageLoader.LoadRegionParallelAsync(regionPath, rect,
                            0, 1, token, new Progress<int>());
                    }
                    finally { regionDecodeGate.Release(); }
                    token.ThrowIfCancellationRequested();
                    if (region is null || region.PixelWidth != rect.Width || region.PixelHeight != rect.Height)
                        throw new StageException("COLOR0001", LanguageManager.Get("ColorPickerReadFailed"));
                    tile = colorPickerTile = new ColorTile(rect, region);
                    if (pendingColorPixel is { } latest && tile.Contains(latest))
                    {
                        point = latest;
                        pendingColorPixel = null;
                    }
                }

                // Decoder bitmaps are frozen, so WIC conversion can run away from the UI thread.
                var sample = tile?.Bitmap ?? bitmap;
                var color = await Task.Run(() => ReadColor(sample, point.X - (tile?.Bounds.X ?? 0),
                    point.Y - (tile?.Bounds.Y ?? 0)), token);
                token.ThrowIfCancellationRequested();
                // Retain the sample's coordinates so the precision readout never pairs a
                // background result with a different pixel while a newer sample is pending.
                sampledColorPixel = point;
                ApplyPickedColor(color);
                RefreshColorPickerMenu();
                if (draggingColorPicker) await Task.Delay(16, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!ReferenceEquals(colorPickerRead, read)) return;
            var error = ex as StageException ?? new StageException("COLOR0001", LanguageManager.Get("ColorPickerReadFailed"), ex);
            ResetColorPicker();
            StatusText.Text = string.Format(LanguageManager.Get("OperationFailed"), $"{error.StageCode}: {error.Message}");
        }
        finally
        {
            if (ReferenceEquals(colorPickerRead, read)) colorPickerRead = null;
        }
    }

    private static ColorPixel RotateColorPixel(ColorPixel point, int rotation, int width, int height) => rotation switch
    {
        90 => new ColorPixel(height - 1 - point.Y, point.X),
        180 => new ColorPixel(width - 1 - point.X, height - 1 - point.Y),
        270 => new ColorPixel(point.Y, width - 1 - point.X),
        _ => point
    };

    private void ApplyPickedColor(Color color)
    {
        pickedColor = $"#{color.R:X2}{color.G:X2}{color.B:X2}";
        // The menu background previews the sampled pixel; its text uses the exact RGB inverse.
        var foreground = Color.FromRgb((byte)(255 - color.R), (byte)(255 - color.G), (byte)(255 - color.B));
        TopMenu.Resources[MenuBackgroundBrushKey] = new SolidColorBrush(color);
        TopMenu.Resources[MenuForegroundBrushKey] = new SolidColorBrush(foreground);
        if (!colorPickerMenuTemplateApplied)
        {
            // Scope the preview template to the top row. Menus opened below it retain their native controls.
            var template = (ControlTemplate)FindResource("ColorPickerTopMenuItemTemplate");
            foreach (var item in TopMenu.Items.OfType<MenuItem>()) item.Template = template;
            colorPickerMenuTemplateApplied = true;
        }
    }

    private static Color ReadColor(BitmapSource bitmap, int x, int y)
    {
        // Crop before conversion to keep the allocation independent of the source bitmap size.
        var crop = new CroppedBitmap(bitmap, new Int32Rect(x, y, 1, 1));
        var bgra = new FormatConvertedBitmap(crop, PixelFormats.Bgra32, null, 0);
        var channels = new byte[4];
        bgra.CopyPixels(channels, channels.Length, 0);
        return Color.FromRgb(channels[2], channels[1], channels[0]);
    }
}
