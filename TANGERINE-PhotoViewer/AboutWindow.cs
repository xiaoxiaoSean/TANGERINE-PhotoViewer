using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace TANGERINE_PhotoViewer;

public sealed class AboutWindow : Window
{
    public AboutWindow()
    {
        Title = LanguageManager.Get("About");
        Icon = IconAssets.WindowIcon;
        var workArea = SystemParameters.WorkArea;
        Width = workArea.Width * 0.38;
        Height = workArea.Height * 0.46;
        MinWidth = Width * 0.78;
        MinHeight = Height * 0.75;
        Background = Brushes.Black;
        Foreground = Brushes.White;

        var version = typeof(AboutWindow).Assembly.GetName().Version?.ToString(3)
            ?? LanguageManager.Get("UnknownVersion");
        var lines = new[]
        {
            LanguageManager.Get("AboutProduct"),
            LanguageManager.Get("AboutThanks"),
            LanguageManager.Get("AboutFounder"),
            string.Format(LanguageManager.Get("AboutVersion"), version),
            string.Format(LanguageManager.Get("AboutProjectLink"), LanguageManager.Get("AboutProjectUrl"))
        };

        // Give the logo all vertical space left after the text determines its own
        // height. Uniform scaling is Zoom: fit the whole logo without stretching or cropping.
        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.Children.Add(new Image { Source = IconAssets.WindowIcon, Stretch = Stretch.Uniform });

        // Keep the information selectable, but size its box to the localized content.
        // Wrapping only adds height when a line does not fit the available window width.
        var information = new TextBox
        {
            Text = string.Join(Environment.NewLine, lines),
            IsReadOnly = true,
            IsReadOnlyCaretVisible = true,
            TextWrapping = TextWrapping.Wrap,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Background = Brushes.Black,
            Foreground = Brushes.White,
            BorderBrush = Brushes.White,
            BorderThickness = new Thickness(1),
            Margin = new Thickness(16),
            Padding = new Thickness(12),
            FontSize = 16
        };
        Grid.SetRow(information, 1);
        layout.Children.Add(information);
        Content = layout;
    }
}
