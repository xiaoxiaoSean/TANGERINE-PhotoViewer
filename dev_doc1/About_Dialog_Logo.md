# About Dialog Logo and Version 1.2.5

The About dialog reuses the bundled software logo. Its upper grid row takes the space left by the lower information row. WPF's uniform stretch provides Zoom behavior: the logo grows as large as the upper slot allows without clipping or changing its aspect ratio.

The lower row is sized to its localized, selectable text. Text wraps only as needed, and there is no vertically stretched text area. The version shown in this dialog is read from the assembly, built with project version `1.2.5`.

To check, open About in Chinese and English, confirm the version line, and resize the dialog. The square logo should scale in the upper row, while the information box should grow vertically only if its text wraps.
