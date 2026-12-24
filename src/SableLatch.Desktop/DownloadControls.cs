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

    private static Grid DownloadTitle(TextBlock name, out Border preview, bool video, string file = "", string? subtitle = null)
    {
        var title = new Grid { Margin = new Thickness(0, 2, 0, 8) };
        title.ColumnDefinitions.Add(new() { Width = new GridLength(37, GridUnitType.Star) });
        title.ColumnDefinitions.Add(new() { Width = new GridLength(63, GridUnitType.Star) });
        var extension = Path.GetExtension(file).TrimStart('.');
        var badge = !video && extension.Length is >= 1 and <= 5 && extension.All(char.IsAsciiLetterOrDigit);
        preview = new Border
        {
            Height = 60, CornerRadius = new CornerRadius(7),
            Background = (Brush)Application.Current.FindResource("HoverSurface"),
            Child = new TextBlock
            {
                Text = badge ? extension.ToUpperInvariant() : video ? "\uE714" : "\uE8A5",
                FontSize = badge ? 12 : 18, FontFamily = new FontFamily(badge ? "Segoe UI" : "Segoe MDL2 Assets"),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            }
        };
        preview.SizeChanged += (sender, e) =>
        {
            if (e.WidthChanged && sender is Border box && e.NewSize.Width > 0)
                box.Height = Math.Round(e.NewSize.Width * 9 / 16);
        };
        title.Children.Add(preview);
        name.VerticalAlignment = VerticalAlignment.Center;
        var description = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
        Grid.SetColumn(description, 1);
        name.MaxHeight = subtitle == null ? 54 : 36;
        name.TextWrapping = TextWrapping.Wrap;
        name.Margin = new Thickness(0);
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        name.ToolTip = name.Text;
        description.Children.Add(name);
        if (subtitle != null)
        {
            var meta = Text(subtitle, 11, true);
            meta.Margin = new Thickness(0, 3, 0, 0);
            description.Children.Add(meta);
        }
        title.Children.Add(description);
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

    private Func<string> DownloadSegments(StackPanel host, string label, IReadOnlyList<string> options,
        string? initial, Action<string> changed, int maxColumns = 4)
    {
        if (options.Count == 0) throw new ArgumentException("At least one choice is needed.");
        if (label.Length > 0)
        {
            var caption = Text(label, 11, true);
            caption.Margin = new Thickness(0, 0, 0, 5);
            host.Children.Add(caption);
        }
        var selected = Math.Max(0, options.ToList().IndexOf(initial ?? ""));
        var rows = (options.Count + maxColumns - 1) / maxColumns;
        var track = new Grid { FlowDirection = FlowDirection.LeftToRight, ClipToBounds = true };
        var position = new TranslateTransform();
        var highlight = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            Background = (Brush)FindResource("Line"), CornerRadius = new CornerRadius(7),
            RenderTransform = position, IsHitTestVisible = false, Height = 30
        };
        track.Children.Add(highlight);
        var buttons = new List<RadioButton>();
        var list = new StackPanel();
        var pointer = false;
        var group = Guid.NewGuid().ToString("N");
        for (int row = 0; row < rows; row++)
        {
            int columns = (options.Count - buttons.Count + rows - row - 1) / (rows - row);
            var line = new UniformGrid { Columns = columns, Height = 32 };
            list.Children.Add(line);
            for (int column = 0; column < columns; column++)
            {
                int index = buttons.Count;
                var button = new RadioButton
                {
                    GroupName = group, Content = options[index], FontSize = 11.5,
                    Style = (Style)FindResource("DownloadSegment"), IsChecked = index == selected
                };
                button.Checked += (_, _) =>
                {
                    selected = index;
                    PlaceHighlight(pointer);
                    pointer = false;
                    changed(options[index]);
                };
                // WPF raises Checked after releasing the mouse, so remember the input method.
                button.PreviewMouseLeftButtonDown += (_, _) => pointer = true;
                button.PreviewKeyDown += (_, _) => pointer = false;
                line.Children.Add(button);
                buttons.Add(button);
            }
        }
        track.Children.Add(list);
        track.SizeChanged += (_, _) => PlaceHighlight(false);
        host.Children.Add(new Border
        {
            Background = (Brush)FindResource("ControlSurface"), Padding = new Thickness(2),
            CornerRadius = new CornerRadius(9), Child = track, Margin = new Thickness(0, 0, 0, 10)
        });
        return () => options[selected];

        void PlaceHighlight(bool animate)
        {
            var target = buttons[selected];
            if (target.ActualWidth <= 0) return;
            var point = target.TranslatePoint(new Point(1, 1), track);
            var x = position.X;
            var y = position.Y;
            highlight.Width = Math.Max(0, target.ActualWidth - 2);
            position.BeginAnimation(TranslateTransform.XProperty, null);
            position.BeginAnimation(TranslateTransform.YProperty, null);
            position.X = point.X;
            position.Y = point.Y;
            if (animate && SystemParameters.ClientAreaAnimation)
            {
                position.BeginAnimation(TranslateTransform.XProperty, DownloadMotion(x, point.X, 150));
                position.BeginAnimation(TranslateTransform.YProperty, DownloadMotion(y, point.Y, 150));
            }
        }
    }

    private Func<string> DownloadQuality(StackPanel host, IReadOnlyList<DownloadVideoQuality> choices, ClipDraft draft)
    {
        if (choices.Count == 0) return () => "best";
        var options = choices.ToDictionary(q => q.Id == "best" ? "Best" : q.Label, q => q.Id);
        var initial = options.FirstOrDefault(pair => pair.Value == draft.Quality).Key;
        var read = DownloadSegments(host, "Quality", options.Keys.ToArray(), initial, label => draft.Quality = options[label]);
        return () => options[read()];
    }
}
