using Microsoft.Win32;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using TANGERINE_PhotoViewer.DefaultApps;

namespace TANGERINE_PhotoViewer;

public partial class MainWindow
{
    private enum NoteTool { Brush, Eraser, Text, Crop, Rotate }
    private enum SaveNotesResult { Saved, Canceled, Failed }

    private const int NoteTileSize = 256;

    /// <summary>
    /// Each tile owns exactly 256 × 256 original-image pixels, independent of the preview
    /// resolution. The UI bitmap exists only for that occupied tile; a huge photo with a few
    /// marks therefore allocates memory for those marks rather than for the entire photo.
    /// </summary>
    private sealed class NoteTile
    {
        internal readonly int Width;
        internal readonly int Height;
        internal readonly byte[] Pixels;
        internal readonly WriteableBitmap Bitmap;
        internal readonly Image View = new() { Stretch = Stretch.Fill, IsHitTestVisible = false };
        internal int Occupied;

        internal NoteTile(int width, int height)
        {
            Width = width;
            Height = height;
            Pixels = new byte[width * height * 4];
            Bitmap = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgra32, null);
            RenderOptions.SetBitmapScalingMode(View, BitmapScalingMode.NearestNeighbor);
        }
    }

    private readonly Dictionary<(int X, int Y), NoteTile> noteTiles = new();
    private bool editingNotes;
    private bool drawingNote;
    private bool savingNotes;
    private bool noteStatusResult;
    private Point? lastNotePoint;
    private NoteTool noteTool = NoteTool.Brush;
    private Color brushColor = Colors.White;
    private readonly System.Windows.Threading.DispatcherTimer noteMenuDelay = new()
    {
        Interval = TimeSpan.FromMilliseconds(70)
    };
    private double brushDiameter;
    private double eraserDiameter;
    private bool diameterInitialized;
    private double monitorDpiScale = 1;
    private Ellipse? activeEraserPreview;
    private Point activeEraserPosition;
    private long notesVersion;
    private long savedNotesVersion;
    private CancellationTokenSource? notesSaveOperation;

    // An edit remains unsaved even when an eraser removes the last visible mark.
    // Undoing to the saved history version makes the image clean again.
    private bool NotesDirty => notesVersion != savedNotesVersion;

    private bool unsavedDecisionActive;

    /// <summary>
    /// Guards every action that would replace or discard the current image.
    /// A successful Save As is awaited before the requested action continues.
    /// A failed export offers retry, discard, and cancel; canceling the file
    /// dialog simply keeps the current image and its edits.
    /// </summary>
    private async Task<bool> ConfirmUnsavedChangesAsync(string actionKey)
    {
        if (!NotesDirty) return true;
        if (unsavedDecisionActive) return false;
        unsavedDecisionActive = true;
        try
        {
            var answer = MessageBox.Show(this, LanguageManager.Get("UnsavedChangesPrompt"),
                LanguageManager.Get("AppTitle"), MessageBoxButton.YesNoCancel, MessageBoxImage.Warning);
            if (answer == MessageBoxResult.No) return true;
            if (answer != MessageBoxResult.Yes) return false;

            while (true)
            {
                var saveResult = await SaveNotesAsAsync();
                if (saveResult == SaveNotesResult.Saved) return true;
                if (saveResult == SaveNotesResult.Canceled) return false;

                // The buttons name the pending action explicitly, so a discard
                // choice cannot be confused with another Save As attempt.
                var failureWindow = new UnsavedSaveFailureWindow(LanguageManager.Get(actionKey))
                    { Owner = this };
                failureWindow.ShowDialog();
                if (failureWindow.SelectedChoice == UnsavedSaveFailureWindow.Choice.Discard) return true;
                if (failureWindow.SelectedChoice != UnsavedSaveFailureWindow.Choice.Retry) return false;
            }
        }
        catch (Exception ex)
        {
            ShowNotesError(new StageException("NOTES0006",
                LanguageManager.Get("UnsavedChangesPromptFailed"), ex)); // NOTES0006
            return false;
        }
        finally
        {
            unsavedDecisionActive = false;
        }
    }

    private void ApplyNotesText()
    {
        NotesItem.Header = LanguageManager.Get("Notes");
        BrushItem.Header = EditBrushItem.Header = LanguageManager.Get("Brush");
        BrushEraserItem.Header = EditEraserItem.Header = LanguageManager.Get("BrushEraser");
        TextItem.Header = EditTextItem.Header = LanguageManager.Get("TextTool");
        CropItem.Header = EditCropItem.Header = LanguageManager.Get("CropTool");
        EditRotateItem.Header = EditRotateToolItem.Header = LanguageManager.Get("RotateEditTool");
        CropRecenterButton.Content = LanguageManager.Get("CropRecenter");
        CropBoundaryTipText.Text = LanguageManager.Get("CropBoundaryTip");
        RotateEditLeftButton.Content = LanguageManager.Get("RotateLeft");
        RotateEditRightButton.Content = LanguageManager.Get("RotateRight");
        TextSettingsItem.Header = LanguageManager.Get("TextSettings");
        TextFontSizeItem.Header = LanguageManager.Get("TextFontSize");
        SaveAsItem.Header = LanguageManager.Get("SaveAs");
        SwitchToolItem.Header = LanguageManager.Get("SwitchTool");
        ExitEditModeItem.Header = LanguageManager.Get("ExitEditMode");
        UndoItem.Header = LanguageManager.Get("Undo");
        RedoItem.Header = LanguageManager.Get("Redo");
        TimelineItem.Header = LanguageManager.Get("Timeline");
        ApplyBrushAppearance();
        UpdateNoteStatus();
    }

    private void RefreshNotesMenu(bool loaded)
    {
        if (editingNotes && !loaded) ExitNotesMode();
        foreach (var item in new[] { OpenItem, ZoomInItem, ZoomOutItem, RotateLeftItem, RotateRightItem,
                     NotesItem, CropItem, EditRotateItem, SaveAsItem, GifItem, DetailsItem, UnloadItem, StopItem, SystemItem, AboutItem })
            if (editingNotes) item.Visibility = Visibility.Collapsed;
        EditingDocumentItem.Visibility = SwitchToolItem.Visibility = ExitEditModeItem.Visibility =
            editingNotes ? Visibility.Visible : Visibility.Collapsed;
        TextSettingsItem.Visibility = editingNotes && noteTool == NoteTool.Text && HasSelectedText
            ? Visibility.Visible : Visibility.Collapsed;
        TextFontSizeItem.Visibility = editingNotes && noteTool == NoteTool.Text && selectedTextNote is not null
            ? Visibility.Visible : Visibility.Collapsed;
        if (!editingNotes)
        {
            OpenItem.Visibility = SystemItem.Visibility = AboutItem.Visibility = Visibility.Visible;
            foreach (var item in new[] { ZoomInItem, ZoomOutItem, RotateLeftItem, RotateRightItem, DetailsItem, UnloadItem })
                item.Visibility = loaded ? Visibility.Visible : Visibility.Collapsed;
            NotesItem.Visibility = loaded ? Visibility.Visible : Visibility.Collapsed;
            CropItem.Visibility = EditRotateItem.Visibility = loaded ? Visibility.Visible : Visibility.Collapsed;
            GifItem.Visibility = loaded && isGif ? Visibility.Visible : Visibility.Collapsed;
            SaveAsItem.Visibility = loaded && NotesDirty ? Visibility.Visible : Visibility.Collapsed;
            StopItem.Visibility = operation is not null || directoryScan is not null || gifWindow?.IsWorking == true ||
                savingNotes ? Visibility.Visible : Visibility.Collapsed;
        }
        EditingDocumentItem.Header = string.Format(LanguageManager.Get("EditingDocumentWithTool"),
            LanguageManager.Get(noteTool switch
            {
                NoteTool.Brush => "Brush",
                NoteTool.Eraser => "BrushEraser",
                NoteTool.Text => "TextTool",
                NoteTool.Crop => "CropTool",
                _ => "RotateEditTool"
            }));
        EditBrushItem.Background = noteTool == NoteTool.Brush ? Brushes.Gray : Brushes.Black;
        EditEraserItem.Background = noteTool == NoteTool.Eraser ? Brushes.Gray : Brushes.Black;
        EditTextItem.Background = noteTool == NoteTool.Text ? Brushes.Gray : Brushes.Black;
        EditCropItem.Background = noteTool == NoteTool.Crop ? Brushes.Gray : Brushes.Black;
        EditRotateToolItem.Background = noteTool == NoteTool.Rotate ? Brushes.Gray : Brushes.Black;
        EditBrushItem.Foreground = EditEraserItem.Foreground = Brushes.White;
        EditCropItem.Foreground = EditRotateToolItem.Foreground = Brushes.White;
        CropTools.Visibility = editingNotes && noteTool == NoteTool.Crop ? Visibility.Visible : Visibility.Collapsed;
        RotateEditTools.Visibility = editingNotes && noteTool == NoteTool.Rotate ? Visibility.Visible : Visibility.Collapsed;
        ApplyTextToolAppearance();
        UpdateTextSelectionMenu();
        UpdateHistoryMenu();
    }

    private void ResetNotesForNewImage()
    {
        ResetMeasurement();
        ResetColorPicker();
        noteMenuDelay.Stop();
        noteMenuDelay.Tick -= NotesMenuDelay_Tick;
        ResetTextNotes();
        ExitNotesMode();
        dragPoint = null;
        Viewer.ReleaseMouseCapture();
        NotesCanvas.Children.Clear();
        activeEraserPreview = null;
        noteTiles.Clear();
        cropRect = null;
        CancelCropRecenter();
        Surface.RenderTransform = Transform.Identity;
        cropBoundaryTipDelay.Stop();
        CropBoundaryTip.Visibility = Visibility.Collapsed;
        UpdateCropOverlay();
        notesVersion++;
        savedNotesVersion = notesVersion;
        ResetNoteHistory();
        noteStatusResult = false;
        UpdateNoteStatus();
    }

    private void UpdateNotesGeometry()
    {
        if (source is null) return;
        NotesCanvas.Width = rotation is 90 or 270 ? imageHeight : imageWidth;
        NotesCanvas.Height = rotation is 90 or 270 ? imageWidth : imageHeight;
        NotesCanvas.RenderTransform = new ScaleTransform(scale, scale);
        UpdateActiveEraserPreview();
        // Image.Source is a raster bitmap tile. Rotations change only its position and
        // RenderTransform; original pixel dimensions and byte arrays stay unchanged.
        foreach (var entry in noteTiles)
            PositionNoteTile(entry.Key.X, entry.Key.Y, entry.Value);
        UpdateTextNoteGeometry();
    }

    private void RotateNotes(int degrees)
    {
        if (noteTiles.Count == 0) return;
        var wasClean = notesVersion == savedNotesVersion;
        notesVersion++;
        if (wasClean) savedNotesVersion = notesVersion;
    }

    private void PositionNoteTile(int tileX, int tileY, NoteTile tile)
    {
        var x = tileX * NoteTileSize;
        var y = tileY * NoteTileSize;
        switch (rotation)
        {
            case 90:
                Canvas.SetLeft(tile.View, imageHeight - y);
                Canvas.SetTop(tile.View, x);
                tile.View.RenderTransform = new RotateTransform(90);
                break;
            case 180:
                Canvas.SetLeft(tile.View, imageWidth - x);
                Canvas.SetTop(tile.View, imageHeight - y);
                tile.View.RenderTransform = new RotateTransform(180);
                break;
            case 270:
                Canvas.SetLeft(tile.View, y);
                Canvas.SetTop(tile.View, imageWidth - x);
                tile.View.RenderTransform = new RotateTransform(270);
                break;
            default:
                Canvas.SetLeft(tile.View, x);
                Canvas.SetTop(tile.View, y);
                tile.View.RenderTransform = Transform.Identity;
                break;
        }
    }

    private void ApplyBrushAppearance()
    {
        var inverse = Color.FromRgb((byte)(255 - brushColor.R), (byte)(255 - brushColor.G),
            (byte)(255 - brushColor.B));
        BrushItem.Foreground = new SolidColorBrush(brushColor);
        BrushItem.Background = new SolidColorBrush(inverse);
    }

    private void EnterNotesMode(NoteTool tool)
    {
        if (source is null || savingNotes) return;
        // The finished open message must release the footer before the tool's
        // clean/dirty editing status becomes the primary left-side message.
        ClearCompletedTaskProgress();
        if (drawingNote && noteTool == NoteTool.Eraser && tool != NoteTool.Eraser)
        {
            CancelActiveEraserPreview();
            Viewer.ReleaseMouseCapture();
        }
        if (tool is NoteTool.Brush or NoteTool.Eraser)
        {
            try
            {
                EnsureDefaultDiameters();
                monitorDpiScale = DisplayPixelMetrics.Get(this).DpiScale;
            }
            catch (StageException ex) { ShowNotesError(ex); return; }
        }
        noteTool = tool;
        FinishCropDrag(false);
        if (tool != NoteTool.Eraser) HideActiveEraserPreview();
        editingNotes = true;
        noteStatusResult = false;
        NotesCanvas.IsHitTestVisible = true;
        UpdateCropOverlay();
        UpdateTextEditorsInteractivity();
        if (tool == NoteTool.Text) OnTextModeEntered();
        ApplyBrushAppearance();
        UpdateNoteStatus();
        RefreshMenu();
    }

    private void ExitNotesMode()
    {
        if (recordingStroke) FinishNoteStroke();
        if (noteTool == NoteTool.Eraser && drawingNote)
            Viewer.ReleaseMouseCapture();
        editingNotes = false;
        CancelCropRecenter();
        FinishCropDrag(false);
        CropTools.Visibility = RotateEditTools.Visibility = Visibility.Collapsed;
        cropBoundaryTipDelay.Stop();
        CropBoundaryTip.Visibility = Visibility.Collapsed;
        drawingNote = false;
        lastNotePoint = null;
        HideActiveEraserPreview();
        CancelTextNoteEditing();
        NotesCanvas.IsHitTestVisible = false;
        UpdateCropOverlay();
    }

    private void Brush_Click(object sender, RoutedEventArgs e) => EnterNotesMode(NoteTool.Brush);
    private void BrushEraser_Click(object sender, RoutedEventArgs e) => EnterNotesMode(NoteTool.Eraser);
    private void TextTool_Click(object sender, RoutedEventArgs e) => EnterNotesMode(NoteTool.Text);
    private void Crop_Click(object sender, RoutedEventArgs e) => EnterNotesMode(NoteTool.Crop);
    private void EditRotate_Click(object sender, RoutedEventArgs e) => EnterNotesMode(NoteTool.Rotate);
    private void TextSettings_Click(object sender, RoutedEventArgs e) => OpenSelectedTextOptions();
    private void TextFontSize_Click(object sender, RoutedEventArgs e) => OpenTextFontSizeOptions();
    private void Text_OptionsRightClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        NotesItem.IsSubmenuOpen = SwitchToolItem.IsSubmenuOpen = false;
        Dispatcher.BeginInvoke(OpenTextToolOptions, System.Windows.Threading.DispatcherPriority.Input);
    }
    private void ExitEditMode_Click(object sender, RoutedEventArgs e)
    {
        ExitNotesMode();
        UpdateNoteStatus();
        RefreshMenu();
    }

    private void Brush_OptionsRightClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        NotesItem.IsSubmenuOpen = SwitchToolItem.IsSubmenuOpen = false;
        Dispatcher.BeginInvoke(() =>
        {
            try
            {
                var (minimum, maximum, dpiScale) = DisplayPixelMetrics.Get(this);
                EnsureDefaultDiameters(minimum);
                var window = new NoteOptionsWindow(true, brushColor, brushDiameter,
                    minimum, maximum, dpiScale) { Owner = this };
                if (window.ShowDialog() != true) return;
                brushColor = window.SelectedColor;
                brushDiameter = window.SelectedDiameter;
                ApplyBrushAppearance();
                UpdateNoteStatus();
            }
            catch (StageException ex)
            {
                ShowNotesError(ex);
            }
        }, System.Windows.Threading.DispatcherPriority.Input);
    }

    private void Eraser_OptionsRightClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        NotesItem.IsSubmenuOpen = SwitchToolItem.IsSubmenuOpen = false;
        Dispatcher.BeginInvoke(() =>
        {
            try
            {
                var (minimum, maximum, dpiScale) = DisplayPixelMetrics.Get(this);
                EnsureDefaultDiameters(minimum);
                var window = new NoteOptionsWindow(false, brushColor, eraserDiameter,
                    minimum, maximum * 5, dpiScale) { Owner = this };
                if (window.ShowDialog() != true) return;
                eraserDiameter = window.SelectedDiameter;
                UpdateActiveEraserPreview();
                UpdateNoteStatus();
            }
            catch (StageException ex)
            {
                ShowNotesError(ex);
            }
        }, System.Windows.Threading.DispatcherPriority.Input);
    }

    private void EnsureDefaultDiameters(double? initialMinimum = null)
    {
        if (diameterInitialized) return;
        var minimum = initialMinimum ?? DisplayPixelMetrics.Get(this).Minimum;
        brushDiameter = eraserDiameter = minimum;
        diameterInitialized = true;
    }

    private void ShowNotesError(StageException ex)
    {
        noteStatusResult = true;
        EditStatusLabel.Visibility = Visibility.Visible;
        EditStatusText.Text = string.Format(LanguageManager.Get("OperationFailed"),
            $"{ex.StageCode}: {ex.Message}");
    }

    private bool HandleNotesMouseDown(MouseButtonEventArgs e)
    {
        if (!editingNotes) return false;
        if (noteTool == NoteTool.Crop && e.ChangedButton == MouseButton.Left &&
            !Keyboard.IsKeyDown(Key.Space)) return BeginCropDrag(e);
        if (noteTool == NoteTool.Rotate && e.ChangedButton == MouseButton.Left &&
            !Keyboard.IsKeyDown(Key.Space)) return true;
        if (noteTool == NoteTool.Text && TryBeginTextFrameDrag(e)) return true;
        if (e.ChangedButton == MouseButton.Middle ||
            (e.ChangedButton == MouseButton.Left && Keyboard.IsKeyDown(Key.Space)))
        {
            NotesCanvas.IsHitTestVisible = false;
            dragPoint = e.GetPosition(Viewer);
            Viewer.CaptureMouse();
            e.Handled = true;
            return true;
        }
        if (noteTool == NoteTool.Text && IsTextEditorEvent(e)) return false;
        if (e.ChangedButton != MouseButton.Left) return true;
        if (noteTool == NoteTool.Text)
        {
            StartTextNoteDrag(e.GetPosition(NotesCanvas));
            Viewer.CaptureMouse();
            e.Handled = true;
            return true;
        }
        drawingNote = true;
        BeginNoteStroke();
        var canvasPoint = e.GetPosition(NotesCanvas);
        lastNotePoint = ToOriginalPoint(canvasPoint);
        PaintNoteSegment(lastNotePoint.Value, lastNotePoint.Value);
        if (noteTool == NoteTool.Eraser) ShowActiveEraserPreview(canvasPoint);
        Viewer.CaptureMouse();
        e.Handled = true;
        UpdateNoteStatus();
        return true;
    }

    private bool HandleNotesMouseMove(MouseEventArgs e)
    {
        if (drawingCrop) return UpdateCropDrag(e);
        if (UpdateTextFrameDrag(e)) return true;
        UpdateTextFrameHover(e.GetPosition(NotesCanvas));
        if (noteTool == NoteTool.Text && IsTextEditorEvent(e)) return false;
        if (!editingNotes || !drawingNote) return false;
        if (noteTool == NoteTool.Text)
        {
            MoveTextNoteDrag(e.GetPosition(NotesCanvas));
            e.Handled = true;
            return true;
        }
        if (e.LeftButton != MouseButtonState.Pressed || lastNotePoint is null)
        {
            drawingNote = false;
            lastNotePoint = null;
            HideActiveEraserPreview();
            FinishNoteStroke();
            return true;
        }
        var canvasPoint = e.GetPosition(NotesCanvas);
        var current = ToOriginalPoint(canvasPoint);
        PaintNoteSegment(lastNotePoint.Value, current);
        if (noteTool == NoteTool.Eraser) ShowActiveEraserPreview(canvasPoint);
        lastNotePoint = current;
        e.Handled = true;
        return true;
    }

    private void HandleNotesMouseUp(MouseButtonEventArgs e)
    {
        if (drawingCrop && e.ChangedButton == MouseButton.Left)
        {
            FinishCropDrag(true);
            e.Handled = true;
            return;
        }
        if (noteTool is NoteTool.Crop or NoteTool.Rotate) return;
        if (FinishTextFrameDrag(e)) return;
        if (noteTool == NoteTool.Text && IsTextEditorEvent(e)) return;
        if (!editingNotes || e.ChangedButton != MouseButton.Left || dragPoint is not null) return;
        if (noteTool == NoteTool.Text)
        {
            FinishTextNoteDrag(e.GetPosition(NotesCanvas));
            Viewer.ReleaseMouseCapture();
            RefreshMenu();
            UpdateNoteStatus();
            return;
        }
        drawingNote = false;
        lastNotePoint = null;
        HideActiveEraserPreview();
        FinishNoteStroke();
        Viewer.ReleaseMouseCapture();
        RefreshMenu();
        UpdateNoteStatus();
    }

    private void RestoreNotesHitTestingAfterPan()
    {
        if (editingNotes) NotesCanvas.IsHitTestVisible = true;
    }

    /// <summary>
    /// Shows one reusable screen-sized eraser indicator while the left mouse
    /// button is held. Its dark translucent center is only a UI overlay;
    /// source pixels and the saved annotation tiles remain untouched.
    /// </summary>
    private void ShowActiveEraserPreview(Point canvasPoint)
    {
        activeEraserPosition = canvasPoint;
        if (activeEraserPreview is null)
        {
            activeEraserPreview = new Ellipse
            {
                IsHitTestVisible = false,
                Fill = new SolidColorBrush(Color.FromArgb(92, 0, 0, 0)),
                Stroke = Brushes.White,
                Visibility = Visibility.Collapsed
            };
            Panel.SetZIndex(activeEraserPreview, int.MaxValue);
            NotesCanvas.Children.Add(activeEraserPreview);
        }
        activeEraserPreview.Visibility = Visibility.Visible;
        UpdateActiveEraserPreview();
    }

    private void UpdateActiveEraserPreview()
    {
        if (activeEraserPreview is null || !drawingNote || noteTool != NoteTool.Eraser)
            return;
        // The configured diameter is physical monitor pixels. NotesCanvas is
        // scaled by image zoom, so divide by both zoom and monitor DPI here.
        var displayScale = scale * monitorDpiScale;
        if (!double.IsFinite(displayScale) || displayScale <= 0) return;
        var diameter = eraserDiameter / displayScale;
        activeEraserPreview.Width = diameter;
        activeEraserPreview.Height = diameter;
        activeEraserPreview.StrokeThickness = 1 / displayScale;
        Canvas.SetLeft(activeEraserPreview, activeEraserPosition.X - diameter / 2);
        Canvas.SetTop(activeEraserPreview, activeEraserPosition.Y - diameter / 2);
    }

    private void HideActiveEraserPreview()
    {
        if (activeEraserPreview is not null)
            activeEraserPreview.Visibility = Visibility.Collapsed;
    }

    private void CancelActiveEraserPreview()
    {
        if (noteTool != NoteTool.Eraser || !drawingNote) return;
        drawingNote = false;
        lastNotePoint = null;
        HideActiveEraserPreview();
        FinishNoteStroke();
        UpdateNoteStatus();
    }

    private void FinishInterruptedBrushStroke()
    {
        if (noteTool != NoteTool.Brush || !drawingNote) return;
        drawingNote = false;
        lastNotePoint = null;
        FinishNoteStroke();
        RefreshMenu();
        UpdateNoteStatus();
    }

    private Point ToOriginalPoint(Point point) => rotation switch
    {
        90 => new Point(point.Y, imageHeight - point.X),
        180 => new Point(imageWidth - point.X, imageHeight - point.Y),
        270 => new Point(imageWidth - point.Y, point.X),
        _ => point
    };

    private void PaintNoteSegment(Point start, Point end)
    {
        if (imageWidth <= 0 || imageHeight <= 0) return;
        if (!double.IsFinite(start.X + start.Y + end.X + end.Y)) return;
        // One displayed image pixel occupies `scale * dpiScale` physical screen pixels.
        // Rasterize the chosen screen diameter into source-image pixels at stroke time.
        var diameter = noteTool == NoteTool.Brush ? brushDiameter : eraserDiameter;
        var radius = diameter / (2 * scale * monitorDpiScale);
        // Clip the center line first; otherwise a pointer move far outside the canvas could
        // create an enormous scan rectangle even though it paints no image pixels.
        var margin = radius + 1;
        if (!ClipNoteSegment(ref start, ref end, -margin, -margin,
                imageWidth + margin, imageHeight + margin)) return;
        var x0 = (int)Math.Clamp(Math.Floor(Math.Min(start.X, end.X) - radius), 0, imageWidth - 1);
        var y0 = (int)Math.Clamp(Math.Floor(Math.Min(start.Y, end.Y) - radius), 0, imageHeight - 1);
        var x1 = (int)Math.Clamp(Math.Ceiling(Math.Max(start.X, end.X) + radius), 0, imageWidth - 1);
        var y1 = (int)Math.Clamp(Math.Ceiling(Math.Max(start.Y, end.Y) + radius), 0, imageHeight - 1);
        if (x0 > x1 || y0 > y1) return;
        var vx = end.X - start.X;
        var vy = end.Y - start.Y;
        var lengthSquared = vx * vx + vy * vy;
        var changed = false;
        var dirtyTiles = new HashSet<(int X, int Y)>();
        // Scan only the stroke's pixel bounds. This is an integer disk/segment rasterizer:
        // each covered original-image pixel is written exactly once into a sparse BGRA tile.
        for (var y = y0; y <= y1; y++)
        {
            // Restrict each scan line to the centerline portion within one radius of it.
            // A diagonal across a large image must not scan its entire bounding rectangle.
            var tMin = 0d;
            var tMax = 1d;
            if (Math.Abs(vy) > 0.0000001)
            {
                var a = (y + .5 - radius - start.Y) / vy;
                var b = (y + .5 + radius - start.Y) / vy;
                tMin = Math.Max(0, Math.Min(a, b));
                tMax = Math.Min(1, Math.Max(a, b));
                if (tMin > tMax) continue;
            }
            var rowLeft = Math.Max(x0, (int)Math.Floor(Math.Min(start.X + tMin * vx,
                start.X + tMax * vx) - radius));
            var rowRight = Math.Min(x1, (int)Math.Ceiling(Math.Max(start.X + tMin * vx,
                start.X + tMax * vx) + radius));
            for (var x = rowLeft; x <= rowRight; x++)
            {
                var t = lengthSquared <= 0 ? 0 : Math.Clamp(((x + .5 - start.X) * vx +
                    (y + .5 - start.Y) * vy) / lengthSquared, 0, 1);
                var dx = x + .5 - (start.X + t * vx);
                var dy = y + .5 - (start.Y + t * vy);
                if (dx * dx + dy * dy > radius * radius) continue;
                var key = (x / NoteTileSize, y / NoteTileSize);
                if (!noteTiles.TryGetValue(key, out var tile))
                {
                    if (noteTool == NoteTool.Eraser) continue;
                    tile = new NoteTile(Math.Min(NoteTileSize, imageWidth - key.Item1 * NoteTileSize),
                        Math.Min(NoteTileSize, imageHeight - key.Item2 * NoteTileSize));
                    tile.View.Source = tile.Bitmap;
                    tile.View.Width = tile.Width;
                    tile.View.Height = tile.Height;
                    noteTiles.Add(key, tile);
                    NotesCanvas.Children.Add(tile.View);
                    PositionNoteTile(key.Item1, key.Item2, tile);
                }
                var pixel = ((y % NoteTileSize) * tile.Width + x % NoteTileSize) * 4;
                var oldAlpha = tile.Pixels[pixel + 3];
                var newAlpha = noteTool == NoteTool.Brush ? (byte)255 : (byte)0;
                if (oldAlpha == newAlpha && (newAlpha == 0 ||
                    (tile.Pixels[pixel] == brushColor.B && tile.Pixels[pixel + 1] == brushColor.G &&
                     tile.Pixels[pixel + 2] == brushColor.R))) continue;
                CaptureTileBefore(key, tile.Occupied == 0 && oldAlpha == 0 ? null : tile);
                if (oldAlpha == 0 && newAlpha != 0) tile.Occupied++;
                if (oldAlpha != 0 && newAlpha == 0) tile.Occupied--;
                tile.Pixels[pixel] = newAlpha == 0 ? (byte)0 : brushColor.B;
                tile.Pixels[pixel + 1] = newAlpha == 0 ? (byte)0 : brushColor.G;
                tile.Pixels[pixel + 2] = newAlpha == 0 ? (byte)0 : brushColor.R;
                tile.Pixels[pixel + 3] = newAlpha;
                dirtyTiles.Add(key);
                changed = true;
            }
        }
        if (!changed) return;
        foreach (var key in dirtyTiles)
        {
            var tile = noteTiles[key];
            if (tile.Occupied == 0)
            {
                NotesCanvas.Children.Remove(tile.View);
                noteTiles.Remove(key);
                continue;
            }
            tile.Bitmap.WritePixels(new Int32Rect(0, 0, tile.Width, tile.Height), tile.Pixels,
                tile.Width * 4, 0);
        }
        notesVersion++;
        noteStatusResult = false;
        if (!noteMenuDelay.IsEnabled)
        {
            noteMenuDelay.Tick += NotesMenuDelay_Tick;
            noteMenuDelay.Start();
        }
    }

    private void NotesMenuDelay_Tick(object? sender, EventArgs e)
    {
        noteMenuDelay.Stop();
        noteMenuDelay.Tick -= NotesMenuDelay_Tick;
        RefreshMenu();
    }

    private void UpdateNoteMonitorScale()
    {
        if (!editingNotes) return;
        try
        {
            monitorDpiScale = DisplayPixelMetrics.Get(this).DpiScale;
            UpdateActiveEraserPreview();
            UpdateNoteStatus();
        }
        catch (StageException ex) { ShowNotesError(ex); }
    }

    private static bool ClipNoteSegment(ref Point start, ref Point end,
        double left, double top, double right, double bottom)
    {
        var dx = end.X - start.X;
        var dy = end.Y - start.Y;
        var enter = 0d;
        var leave = 1d;
        bool Edge(double p, double q)
        {
            if (Math.Abs(p) < 0.0000001) return q >= 0;
            var t = q / p;
            if (p < 0) enter = Math.Max(enter, t);
            else leave = Math.Min(leave, t);
            return enter <= leave;
        }
        if (!Edge(-dx, start.X - left) || !Edge(dx, right - start.X) ||
            !Edge(-dy, start.Y - top) || !Edge(dy, bottom - start.Y)) return false;
        var originalStart = start;
        start = new Point(originalStart.X + enter * dx, originalStart.Y + enter * dy);
        end = new Point(originalStart.X + leave * dx, originalStart.Y + leave * dy);
        return true;
    }

    private IReadOnlyList<AnnotationTile> SnapshotNotes()
    {
        return noteTiles.Select(entry => new AnnotationTile(entry.Key.X * NoteTileSize,
            entry.Key.Y * NoteTileSize, entry.Value.Width, entry.Value.Height,
            (byte[])entry.Value.Pixels.Clone())).ToArray();
    }

    private async void SaveAs_Click(object sender, RoutedEventArgs e) => await SaveNotesAsAsync();

    /// <summary>
    /// Distinguishes a failed export from an intentionally canceled dialog so
    /// navigation and closing only offer retry/discard after a real failure.
    /// </summary>
    private async Task<SaveNotesResult> SaveNotesAsAsync()
    {
        try { return await SaveNotesAsCoreAsync(); }
        catch (Exception ex)
        {
            ShowNotesError(ex is StageException stage ? stage :
                new StageException("NOTES0004", ex.Message, ex)); // NOTES0004
            return SaveNotesResult.Failed;
        }
    }

    private async Task<SaveNotesResult> SaveNotesAsCoreAsync()
    {
        if (!NotesDirty) return SaveNotesResult.Saved;
        if (path is null || savingNotes) return SaveNotesResult.Canceled;
        var inputPath = path;
        var extension = System.IO.Path.GetExtension(inputPath).TrimStart('.');
        var originalSupported = !string.IsNullOrWhiteSpace(extension) && AnnotationExport.CanSaveAsOriginal(inputPath);
        var filter = originalSupported ? string.Format(LanguageManager.Get("SaveAsOriginalFilter"), extension)
            : LanguageManager.Get("SaveAsPngFilter");
        var dialog = new SaveFileDialog
        {
            Filter = filter,
            DefaultExt = originalSupported ? extension : "png",
            FileName = System.IO.Path.GetFileNameWithoutExtension(inputPath) + "-notes",
            InitialDirectory = System.IO.Path.GetDirectoryName(inputPath),
            FilterIndex = 1,
            AddExtension = true,
            OverwritePrompt = true
        };
        if (dialog.ShowDialog(this) != true) return SaveNotesResult.Canceled;
        if (string.Equals(System.IO.Path.GetFullPath(dialog.FileName), System.IO.Path.GetFullPath(inputPath),
            StringComparison.OrdinalIgnoreCase))
        {
            EditStatusLabel.Visibility = Visibility.Visible;
            var overwrite = new StageException("NOTES0003", LanguageManager.Get("SaveAsCannotOverwriteOriginal"));
            noteStatusResult = true;
            EditStatusText.Text = string.Format(LanguageManager.Get("SaveFailed"),
                $"{overwrite.StageCode}: {overwrite.Message}");
            return SaveNotesResult.Failed;
        }
        var snapshot = SnapshotNotes();
        ClearCompletedTaskProgress();
        var version = notesVersion;
        var angle = rotation;
        var crop = SnapshotCrop();
        var save = new CancellationTokenSource();
        notesSaveOperation = save;
        savingNotes = true;
        noteStatusResult = false;
        EditStatusLabel.Visibility = Visibility.Visible;
        SetTaskProgress("save", LanguageManager.Get("SaveAsAction"), 0);
        RefreshMenu();
        var completed = false;
        var failed = false;
        var textSourceProgressVisible = false;
        var finalSaveMessage = LanguageManager.Get("Stopped");
        try
        {
            var progress = new Progress<int>(value =>
            {
                if (ReferenceEquals(notesSaveOperation, save))
                    SetTaskProgress("save", LanguageManager.Get("SaveAsAction"), value);
            });
            // Freeze text state on the UI thread, then let the exporter request only
            // the regions it is currently encoding. A large text area cannot force
            // all of its full-resolution raster tiles into managed memory at once.
            using var textSource = CreateTextAnnotationSource(value =>
                Dispatcher.BeginInvoke(() =>
                {
                    if (ReferenceEquals(notesSaveOperation, save))
                        SetTaskProgress("text", LanguageManager.Get("TextRenderingAction"), value);
                }));
            textSourceProgressVisible = textSource is { HasVisibleText: true };
            if (textSourceProgressVisible)
                SetTaskProgress("text", LanguageManager.Get("TextRenderingAction"), 0);
            await AnnotationExport.SaveAsync(inputPath, dialog.FileName, angle,
                snapshot, textSource, crop, save.Token, progress);
            if (ReferenceEquals(notesSaveOperation, save))
            {
                if (version == notesVersion && path == inputPath && angle == rotation)
                    savedNotesVersion = version;
                completed = true;
                noteStatusResult = true;
            }
        }
        catch (OperationCanceledException)
        {
            if (ReferenceEquals(notesSaveOperation, save))
            {
                finalSaveMessage = LanguageManager.Get("Stopped");
                noteStatusResult = true;
            }
        }
        catch (Exception ex)
        {
            failed = true;
            var code = ex is StageException stage ? stage.StageCode : "NOTES0004";
            if (ReferenceEquals(notesSaveOperation, save))
            {
                finalSaveMessage = string.Format(LanguageManager.Get("SaveFailed"),
                    $"{code}: {ex.Message}");
                noteStatusResult = true;
            }
        }
        finally
        {
            if (ReferenceEquals(notesSaveOperation, save))
            {
                notesSaveOperation = null;
                savingNotes = false;
                // A region read can finish while Save As is starting and append
                // an unrelated completion. The save result owns this status
                // snapshot, so discard older completions on either outcome.
                ClearCompletedTaskProgress();
                if (completed)
                {
                    if (textSourceProgressVisible)
                        CompleteTaskProgress("text", TaskCompletedMessage("TextRenderingAction"));
                    CompleteTaskProgress("save", string.Format(
                        LanguageManager.Get("SaveAsComplete"), dialog.FileName));
                }
                else
                {
                    ClearTaskProgress("text");
                    // A failed save is a terminal task result too. Keep it in
                    // the shared summary so another running job cannot hide it.
                    CompleteTaskProgress("save", finalSaveMessage);
                }
                RefreshMenu();
            }
            save.Dispose();
        }
        if (completed && !NotesDirty && path == inputPath) return SaveNotesResult.Saved;
        return failed || completed ? SaveNotesResult.Failed : SaveNotesResult.Canceled;
    }

    private void UpdateNoteStatus()
    {
        if (EditStatusLabel is null) return;
        if (activeTaskProgress.Count > 0)
        {
            RefreshTaskProgress();
            return;
        }
        if (footerNoticeKey is not null)
        {
            StatusLabel.Visibility = Visibility.Collapsed;
            EditStatusLabel.Visibility = Visibility.Visible;
            EditStatusText.Text = LanguageManager.Get(footerNoticeKey);
            return;
        }
        EditStatusLabel.Visibility = editingNotes || savingNotes || noteStatusResult
            ? Visibility.Visible : Visibility.Collapsed;
        StatusLabel.Visibility = EditStatusLabel.Visibility == Visibility.Visible
            ? Visibility.Collapsed : Visibility.Visible;
        if (savingNotes || noteStatusResult || !editingNotes) return;
        if (drawingNote)
        {
            EditStatusText.Text = LanguageManager.Get(noteTool switch
            {
                NoteTool.Brush => "BrushInUse",
                NoteTool.Eraser => "EraserInUse",
                NoteTool.Text => "TextInUse",
                NoteTool.Crop => "CropTool",
                _ => "RotateEditTool"
            });
            return;
        }
        if (noteTool == NoteTool.Brush)
        {
            EditStatusText.Text = string.Format(LanguageManager.Get("BrushPixelStatus"),
                brushDiameter.ToString("0.##"),
                (brushDiameter / (scale * monitorDpiScale)).ToString("0.##"));
            return;
        }
        EditStatusText.Text = noteTool == NoteTool.Text
            ? LanguageManager.Get("TextEditingStatus")
            : LanguageManager.Get(NotesDirty ? "EditedUnsaved" : "EditingUnmodified");
    }

    private void CancelNotesSave() => notesSaveOperation?.Cancel();
}
