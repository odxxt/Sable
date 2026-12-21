using System.Windows.Automation;
using System.Windows.Controls.Primitives;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using SableLatch.Core.Downloads;
using SableLatch.Desktop.Downloads;

namespace SableLatch.Desktop;

public partial class MainWindow
{
    private static DoubleAnimation DownloadMotion(double from, double to, int milliseconds) =>
        new(from, to, TimeSpan.FromMilliseconds(milliseconds))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        };

    private sealed class DownloadStatusLine : TextBlock
    {
        private readonly TranslateTransform sweep = new();
        private readonly LinearGradientBrush shine;
        private readonly Brush muted;

        public DownloadStatusLine(Brush muted)
        {
            this.muted = muted;
            var color = ((SolidColorBrush)muted).Color;
            shine = new LinearGradientBrush
            {
                StartPoint = new Point(0, .5), EndPoint = new Point(1, .5),
                RelativeTransform = sweep,
                GradientStops = { new(color, .28), new(Colors.White, .5), new(color, .72) }
            };
            Margin = new Thickness(0, 2, 0, 6);
            FontSize = 11;
            Visibility = Visibility.Collapsed;
            HorizontalAlignment = HorizontalAlignment.Left;
            TextTrimming = TextTrimming.CharacterEllipsis;
            Unloaded += (_, _) => Display("");
        }

        public void Display(string message, bool busy = false)
        {
            var animate = busy && SystemParameters.ClientAreaAnimation;
            if (animate && Foreground != shine)
            {
                Foreground = shine;
                sweep.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(-.8, .8, TimeSpan.FromMilliseconds(1600))
                    { RepeatBehavior = RepeatBehavior.Forever });
            }
            else if (!animate)
            {
                sweep.BeginAnimation(TranslateTransform.XProperty, null);
                Foreground = muted;
            }
            if (busy && Text != message && animate)
                BeginAnimation(OpacityProperty, DownloadMotion(.55, 1, 200));
            Text = message;
            TextWrapping = busy ? TextWrapping.NoWrap : TextWrapping.Wrap;
            Visibility = message.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private static DockPanel DownloadTitle(TextBlock name, out Border preview, bool video, string file = "")
    {
        var title = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        var extension = Path.GetExtension(file).TrimStart('.');
        var badge = !video && extension.Length is >= 1 and <= 5 && extension.All(char.IsAsciiLetterOrDigit);
        preview = new Border
        {
            Width = 48, Height = 30, CornerRadius = new CornerRadius(5),
            Background = (Brush)Application.Current.FindResource("HoverSurface"), Margin = new Thickness(0, 0, 8, 0),
            Child = new TextBlock
            {
                Text = badge ? extension.ToUpperInvariant() : video ? "\uE714" : "\uE8A5",
                FontSize = badge ? 10 : 14, FontFamily = new FontFamily(badge ? "Segoe UI" : "Segoe MDL2 Assets"),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            }
        };
        title.Children.Add(preview);
        name.VerticalAlignment = VerticalAlignment.Center;
        name.Margin = new Thickness(0);
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        name.ToolTip = name.Text;
        title.Children.Add(name);
        return title;
    }

    private static void PaintThumbnail(Border preview, ImageSource image)
    {
        preview.Child = null;
        preview.Background = new ImageBrush(image) { Stretch = Stretch.UniformToFill };
    }

    private static async Task<ImageSource?> LoadThumbnailAsync(Uri uri, CancellationToken token)
    {
        try
        {
            var bytes = await DownloadNetwork.ReadPreviewAsync(uri, token).ConfigureAwait(false);
            if (bytes == null) return null;
            return await Task.Run(() => DecodeThumbnail(bytes), token).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsDownloadUiError(ex) || ex is FormatException or NotSupportedException or OverflowException)
        { return null; }
    }

    internal static ImageSource? DecodeThumbnail(byte[] bytes)
    {
        if (bytes.Length is < 8 or > 524288) return null;
        using var stream = new MemoryStream(bytes, writable: false);
        BitmapDecoder? decoder = bytes[0] == 255 && bytes[1] == 216 && bytes[2] == 255
            ? new JpegBitmapDecoder(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None)
            : bytes.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })
                ? new PngBitmapDecoder(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None) : null;
        if (decoder?.Frames.FirstOrDefault() is not { PixelWidth: > 0 and <= 4096, PixelHeight: > 0 and <= 4096 } frame ||
            (long)frame.PixelHeight * frame.PixelWidth > 4_194_304) return null;
        stream.Position = 0;
        var image = new BitmapImage();
        image.BeginInit();
        image.StreamSource = stream;
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
        if (frame.PixelWidth >= frame.PixelHeight) image.DecodePixelWidth = Math.Min(128, frame.PixelWidth);
        else image.DecodePixelHeight = Math.Min(128, frame.PixelHeight);
        image.EndInit();
        image.Freeze();
        return image;
    }

    private Func<bool> DownloadCutSwitch(StackPanel host, Action changed)
    {
        var track = new Grid { Height = 32, FlowDirection = FlowDirection.LeftToRight };
        var position = new TranslateTransform();
        var highlight = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Left, Background = (Brush)FindResource("HoverSurface"),
            CornerRadius = new CornerRadius(7), RenderTransform = position
        };
        track.Children.Add(highlight);
        var labels = new UniformGrid { Columns = 2 };
        track.Children.Add(labels);
        var fast = new RadioButton { Content = "Fast cut", IsChecked = true, Style = (Style)FindResource("DownloadSegment") };
        var exact = new RadioButton { Content = "Exact cut", Style = fast.Style };
        labels.Children.Add(fast);
        labels.Children.Add(exact);
        host.Children.Add(new Border
        {
            Background = (Brush)FindResource("ControlSurface"), Padding = new Thickness(2),
            CornerRadius = new CornerRadius(9), Child = track, Margin = new Thickness(0, 0, 0, 6)
        });
        track.SizeChanged += (_, _) => { highlight.Width = track.ActualWidth / 2; Move(false); };
        fast.Checked += (_, _) => Move(true);
        exact.Checked += (_, _) => Move(true);
        return () => exact.IsChecked == true;

        void Move(bool animate)
        {
            var previous = position.X;
            position.BeginAnimation(TranslateTransform.XProperty, null);
            position.X = exact.IsChecked == true ? track.ActualWidth / 2 : 0;
            if (animate && SystemParameters.ClientAreaAnimation)
                position.BeginAnimation(TranslateTransform.XProperty, DownloadMotion(previous, position.X, 145));
            if (animate) changed();
        }
    }

    private Func<string> DownloadQuality(StackPanel host, IReadOnlyList<DownloadVideoQuality> choices)
    {
        if (choices.Count == 0) return () => "best";
        var caption = Text("Quality", 11, true);
        caption.Margin = new Thickness(0);
        caption.VerticalAlignment = VerticalAlignment.Center;
        var value = Text(choices[0].Label, 12);
        value.Margin = new Thickness(0);
        value.HorizontalAlignment = HorizontalAlignment.Right;
        var row = new Grid { Margin = new Thickness(0, 0, 0, 4) };
        row.Children.Add(caption);
        row.Children.Add(value);
        host.Children.Add(row);
        if (choices.Count == 1) return () => choices[0].Id;
        var slider = new Slider
        {
            Minimum = 0, Maximum = choices.Count - 1, Value = choices.Count - 1, SmallChange = 1, LargeChange = 1,
            IsSnapToTickEnabled = true, TickFrequency = 1, IsMoveToPointEnabled = true,
            Style = (Style)FindResource("DownloadQualitySlider"), FlowDirection = FlowDirection.LeftToRight,
            Margin = new Thickness(0, 0, 0, 3)
        };
        DownloadVideoQuality Current() => choices[choices.Count - 1 - (int)Math.Round(slider.Value)];
        void Describe()
        {
            value.Text = Current().Label;
            AutomationProperties.SetName(slider, "Quality · " + value.Text);
        }
        slider.ValueChanged += (_, _) => Describe();
        Describe();
        host.Children.Add(slider);
        return () => Current().Id;
    }
}
