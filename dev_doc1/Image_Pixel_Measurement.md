# Image Pixel Measurement

Open an image and choose **Measure** at the end of the top menu. Click two places on the image. Each click leaves a white dot, and the menu shows their straight-line distance in image pixels (up to two decimal places). Click the result to clear both dots and return to **Measure**. Pressing Escape also clears a measurement.

## Coordinate handling

`MainWindow.Measurement.cs` stores the points in oriented image-pixel coordinates. A click is read relative to `Surface` and divided by the current zoom scale; when zoom changes, the dots are drawn from those same coordinates multiplied by the new scale. Scrolling moves the entire surface, and quarter-turn rotation remaps the points with the image. Downsampled previews and full-resolution tiles use the same surface. The dots are not annotations and are never saved, exported, or carried to the next image.

## Smoke checks

1. Open a test image at 100% and pick two points with a horizontal difference of 30 px and a vertical difference of 40 px. Expect `50 px`.
2. Zoom in, zoom out, pan, and rotate. Both dots should stay attached to the same image details; the result should not change. Repeat on an image that uses the large-file preview.
3. Click the result and start again. Verify that clicks on scrollbars do not select a point and that opening another image or entering edit mode clears the dots.
