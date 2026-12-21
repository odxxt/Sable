using System.Windows.Media.Animation;
using System.Globalization;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using SableLatch.Desktop.Downloads;

namespace SableLatch.Desktop;

public partial class MainWindow
{
    private void ShowDownloads()
    {
        if (!vault.IsUnlocked || !DownloadsEnabled) return;
        var settings = Button("\uE713", () => ShowDownloadSettings(ShowDownloads));
        settings.Style = (Style)FindResource("IconButton");
        settings.Width = settings.Height = 32;
        settings.Margin = new Thickness(0);
        settings.HorizontalContentAlignment = HorizontalAlignment.Center;
        settings.VerticalContentAlignment = VerticalAlignment.Center;
        settings.ToolTip = "Download settings";
        AutomationProperties.SetName(settings, "Download settings");
        var stack = Form("Downloads", mode: "downloads", parent: ShowList, accessory: settings, compact: true);
        var page = (Grid)Body.Content;
        var editor = page.Children.OfType<ScrollViewer>().Single();
        SmoothScrolling.UseShortWheelMotion(editor);
        bool Current() => vault.IsUnlocked && DownloadsEnabled && ReferenceEquals(Body.Content, page);
        var caption = InputCaption("Download link");
        var hint = Text("Double-click to paste", 11, true);
        hint.HorizontalAlignment = HorizontalAlignment.Right;
        stack.Children.Add(new Grid { Children = { caption, hint } });
        var link = DownloadLinkInput("Download link");
        link.Margin = new Thickness(0, 0, 0, 6);
        stack.Children.Add(link);
        var notice = new DownloadStatusLine((Brush)FindResource("Muted"));
        stack.Children.Add(notice);
        var review = new StackPanel();
        stack.Children.Add(review);
        var queueMessage = Text("", 11, true);
        var queueHost = new StackPanel { Margin = new Thickness(4, 4, 4, 0) };
        var empty = Text("No pending downloads.", 11, true);
        queueHost.Children.Add(queueMessage);
        queueHost.Children.Add(empty);
        var cards = new Dictionary<Guid, DownloadQueueRow>();
        var slide = new TranslateTransform();
        var drawer = new ScrollViewer
        {
            Content = queueHost, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            RenderTransform = slide, Background = Brushes.Transparent
        };
        SmoothScrolling.UseShortWheelMotion(drawer);
        var overlay = new Grid { ClipToBounds = true, Visibility = Visibility.Collapsed, Children = { drawer } };
        Grid.SetRow(overlay, 2);
        page.Children.Add(overlay);
        var expanded = false;
        var toggle = Button("", () => { });
        toggle.Margin = new Thickness(0);
        toggle.Padding = new Thickness(5, 5, 6, 5);
        toggle.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        var arrow = new TextBlock { FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 10,
            Text = "\uE70E", Width = 20, VerticalAlignment = VerticalAlignment.Center };
        var summary = Text("", 11, true);
        summary.Margin = new Thickness(0);
        summary.TextWrapping = TextWrapping.NoWrap;
        summary.TextTrimming = TextTrimming.CharacterEllipsis;
        summary.HorizontalAlignment = HorizontalAlignment.Right;
        var heading = Text("Queue", 12);
        heading.Margin = new Thickness(0, 0, 10, 0);
        toggle.Content = new DockPanel { Children = { arrow, heading, summary } };
        var thumbnails = new Dictionary<Guid, ImageSource>();
        Border? preview = null;
        CancellationTokenSource? imageRequest = null;
        var elapsed = new System.Diagnostics.Stopwatch();
        var stage = "";
        var lastSeconds = -1;
        CancellationTokenSource? inspecting = null;
        Uri? reviewedSource = null;
        Uri? allowedHttp = null;
        string? fileName = null;
        TextBox? checksum = null;
        Func<DownloadVideoSelection?>? videoSelection = null;
        var currentLabel = "Check link";
        var primary = Button(currentLabel, () => { }, true);
        void SetLabel(string value)
        {
            currentLabel = value;
            if (!expanded) primary.Content = value;
        }
        toggle.Click += (_, _) => SetQueueOpen(!expanded);
        primary.Click += async (_, _) => await Submit();
        PageAction(primary);
        pageFooter!.Content = null;
        pageFooter.Content = new StackPanel { Children = { toggle, primary } };

        void SetQueueOpen(bool open)
        {
            if (expanded == open) return;
            expanded = open;
            primary.Content = open ? "Back to link" : currentLabel;
            primary.IsEnabled = open || inspecting == null;
            arrow.Text = open ? "\uE70D" : "\uE70E";
            AutomationProperties.SetName(toggle, open ? "Collapse queue" : "Expand queue");
            var height = editor.ActualHeight;
            var from = overlay.Visibility == Visibility.Visible ? slide.Y : height;
            overlay.Visibility = Visibility.Visible;
            overlay.IsEnabled = open;
            editor.IsEnabled = !open;
            var opacity = editor.Opacity;
            var targetY = open ? 0 : height;
            var targetOpacity = open ? 0 : 1;
            slide.Y = targetY;
            editor.Opacity = targetOpacity;
            if (height > 0 && SystemParameters.ClientAreaAnimation)
            {
                var animation = DownloadMotion(from, targetY, 170);
                animation.Completed += (_, _) => { if (!expanded && !open) overlay.Visibility = Visibility.Collapsed; };
                slide.BeginAnimation(TranslateTransform.YProperty, animation);
                editor.BeginAnimation(OpacityProperty, DownloadMotion(opacity, targetOpacity, 130));
            }
            else if (!open) overlay.Visibility = Visibility.Collapsed;
            if (open) Refresh();
            else foreach (var card in cards.Values) card.CancelConfirmation?.Invoke();
        }

        void ShowNotice(string message)
        {
            elapsed.Reset();
            notice.Display(message);
        }

        void ShowStage(string message)
        {
            stage = message;
            lastSeconds = (int)elapsed.Elapsed.TotalSeconds;
            notice.Display(stage + (lastSeconds < 2 ? "" : $"  ·  {lastSeconds}s"), true);
        }

        async Task PreviewAsync(Uri? uri, Border target)
        {
            if (uri == null) return;
            using var request = CancellationTokenSource.CreateLinkedTokenSource(sessionCancellation.Token);
            imageRequest = request;
            try
            {
                var image = await LoadThumbnailAsync(uri, request.Token);
                if (Current() && !request.IsCancellationRequested && image != null && preview == target)
                    PaintThumbnail(target, image);
            }
            finally { if (imageRequest == request) imageRequest = null; }
        }

        void ClearReview()
        {
            inspecting?.Cancel();
            inspecting = null;
            imageRequest?.Cancel();
            preview = null;
            reviewedSource = allowedHttp = null;
            fileName = null;
            checksum = null;
            videoSelection = null;
            review.Children.Clear();
            SetLabel("Check link");
            primary.IsEnabled = true;
            if (Current()) ShowNotice("");
        }

        link.TextChanged += (_, _) => ClearReview();
        AutomationProperties.SetName(toggle, "Expand queue");
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(500) };
        timer.Tick += (_, _) => Refresh();
        stack.IsVisibleChanged += (_, _) =>
        {
            if (stack.IsVisible && Current()) { Refresh(); timer.Start(); }
            else timer.Stop();
        };
        stack.Unloaded += (_, _) =>
        {
            timer.Stop();
            imageRequest?.Cancel();
            thumbnails.Clear();
            inspecting?.Cancel();
            queueHost.Children.Clear();
            cards.Clear();
            // SetBody clears text inputs. Release metadata and detail controls at the same time.
            review.Children.Clear();
        };
        Refresh();
        if (stack.IsVisible) timer.Start();

        void Refresh()
        {
            if (!Current()) return;
            if (elapsed.IsRunning && (int)elapsed.Elapsed.TotalSeconds != lastSeconds) ShowStage(stage);
            if (!Downloads.TrySnapshot(out var jobs, out var queueError)) return;
            var active = jobs.FirstOrDefault(job => job.State == DownloadJobState.Downloading);
            var percent = active?.Fraction ?? (active is { Total: > 0 } ? (double)active.Received / active.Total : null);
            var count = jobs.Count == 1 ? "1 job" : $"{jobs.Count} jobs";
            var status = queueError != null ? "Check queue" : jobs.Count == 0 ? "Empty" :
                count + (percent is double p ? $"  ·  {Math.Clamp(p, 0, 1):P0}" : active != null ? "  ·  Downloading" :
                jobs.Any(j => j.State is DownloadJobState.Failed or DownloadJobState.RestartRequired) ? "  ·  Needs attention" : "");
            if (summary.Text != status) summary.Text = status;
            if (thumbnails.Count != 0)
                foreach (var id in thumbnails.Keys.Where(id => !jobs.Any(job => job.Id == id)).ToArray()) thumbnails.Remove(id);
            if (!expanded && cards.Count == 0) return;
            queueMessage.Text = queueError ?? "";
            queueMessage.Visibility = string.IsNullOrEmpty(queueMessage.Text) ? Visibility.Collapsed : Visibility.Visible;
            empty.Visibility = jobs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            var ids = jobs.Select(job => job.Id).ToHashSet();
            foreach (var id in cards.Keys.Where(id => !ids.Contains(id)).ToArray())
            {
                cards[id].Link.Clear();
                queueHost.Children.Remove(cards[id].Container);
                cards.Remove(id);
            }
            if (!expanded) return;
            for (var index = 0; index < jobs.Count; index++)
            {
                var job = jobs[index];
                if (!cards.TryGetValue(job.Id, out var card))
                {
                    card = CreateDownloadRow(job, Current, Refresh);
                    if (thumbnails.TryGetValue(job.Id, out var image)) PaintThumbnail(card.Preview, image);
                    cards.Add(job.Id, card);
                }
                var currentIndex = queueHost.Children.IndexOf(card.Container);
                if (currentIndex != index + 2)
                {
                    if (currentIndex >= 0) queueHost.Children.RemoveAt(currentIndex);
                    queueHost.Children.Insert(index + 2, card.Container);
                }
                if (card.PreviousState == null || card.Job != job) UpdateDownloadRow(card, job);
            }
        }

        async Task Submit()
        {
            if (!Current()) return;
            if (expanded) { SetQueueOpen(false); return; }
            if (inspecting != null) return;
            if (!TryDownloadLink(link.Text, out var source))
            {
                ShowNotice("Enter a complete HTTPS or HTTP link.");
                link.Focus();
                return;
            }
            var video = DownloadVideoEngine.Supports(source);
            if (!video && source.IdnHost is "youtube.com" or "www.youtube.com" or "m.youtube.com" or "youtu.be" or "vimeo.com" or "www.vimeo.com" or "player.vimeo.com")
            {
                ShowNotice("Use an HTTPS link to a public YouTube or Vimeo video.");
                return;
            }
            if (source.Scheme == Uri.UriSchemeHttp && allowedHttp != source)
            {
                allowedHttp = source;
                ShowNotice("HTTP is unencrypted. Anyone on the network could read or change the file.");
                SetLabel("Continue over HTTP");
                return;
            }
            if (source == reviewedSource)
            {
                try
                {
                    Guid jobId;
                    if (video)
                    {
                        if (videoSelection?.Invoke() is not { } options) return;
                        jobId = Downloads.EnqueueVideo(source, options.Name, options.QualityId, options.From, options.To, options.Mode);
                    }
                    else
                    {
                        var expected = checksum?.Text.Trim();
                        if (!string.IsNullOrEmpty(expected) && (expected.Length != 64 || !expected.All(Uri.IsHexDigit)))
                        {
                            ShowNotice("Use a 64-character SHA-256 checksum.");
                            checksum?.Focus();
                            return;
                        }
                        jobId = Downloads.EnqueueDirect(source, string.IsNullOrEmpty(expected) ? null : expected, fileName, allowedHttp == source);
                    }
                    if (preview?.Background is ImageBrush { ImageSource: { } image }) thumbnails[jobId] = image;
                    link.Clear();
                    ShowNotice("Added to the queue.");
                    Refresh();
                }
                catch (Exception ex) when (IsDownloadUiError(ex))
                {
                    ShowNotice("Could not queue this download. Check the destination and queue space.");
                }
                return;
            }

            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(sessionCancellation.Token);
            inspecting = cancel;
            primary.IsEnabled = false;
            review.Children.Clear();
            elapsed.Restart();
            ShowStage("Checking the link…");
            var progress = new Progress<string>(message =>
            {
                if (Current() && inspecting == cancel && !cancel.IsCancellationRequested && message != stage) ShowStage(message);
            });
            try
            {
                if (video)
                {
                    if (!Downloads.Tools.IsInstalled)
                    {
                        ShowNotice("Video tools are missing. Open Plugins & modules to repair the Downloads setup.");
                        return;
                    }
                    var info = await Downloads.Video.ProbeAsync(source, cancel.Token, progress);
                    if (!Current() || cancel.IsCancellationRequested) return;
                    review.Children.Add(DownloadTitle(Text(info.Title, 13), out preview, true));
                    _ = PreviewAsync(info.Thumbnail, preview);
                    videoSelection = BuildVideoDownloadReview(review, info, SetLabel);
                }
                else
                {
                    var info = await Downloads.ProbeDirectAsync(source, cancel.Token, progress);
                    if (!Current() || cancel.IsCancellationRequested) return;
                    fileName = info.SuggestedFileName;
                    review.Children.Add(DownloadTitle(Text(fileName, 13), out preview, false, fileName));
                    _ = PreviewAsync(info.PreviewImage, preview);
                    review.Children.Add(Text(info.Length is long size
                        ? FileSize(size) + (info.SupportsResume ? " · Can resume" : " · May need to restart")
                        : (info.SupportsResume ? "Can resume" : "File size unknown · May need to restart"), 11, true));
                    var advanced = new Expander { Header = "Verify a checksum", Foreground = (Brush)FindResource("Muted"), Margin = new Thickness(0, 0, 0, 6) };
                    var checks = new StackPanel { Margin = new Thickness(0, 5, 0, 0) };
                    checksum = Input(checks, "SHA-256 (optional)");
                    checksum.MaxLength = 64;
                    checksum.Margin = new Thickness(0, 0, 0, 3);
                    advanced.Content = checks;
                    review.Children.Add(advanced);
                    SetLabel("Add download");
                }
                var destination = Text("Save to " + Downloads.DefaultDirectory, 11, true);
                destination.ToolTip = Downloads.DefaultDirectory;
                review.Children.Add(destination);
                reviewedSource = source;
                ShowNotice("");
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
            catch (Exception ex) when (IsDownloadUiError(ex))
            {
                if (Current() && !cancel.IsCancellationRequested)
                {
                    review.Children.Clear();
                    SetLabel("Check link");
                    ShowNotice(video ? "Could not read this video. Check that the link is public and supported." : "Could not read this file. Check the link and try again.");
                }
            }
            finally
            {
                if (inspecting == cancel)
                {
                    inspecting = null;
                    elapsed.Reset();
                    if (Current()) primary.IsEnabled = true;
                }
            }
        }
    }

    private TextBox DownloadLinkInput(string label)
    {
        var input = InputControl(label, "");
        input.IsUndoEnabled = false;
        input.ToolTip = "Double-click to paste a link";
        input.PreviewMouseDoubleClick += (sender, e) =>
        {
            if (e.ChangedButton != MouseButton.Left || !vault.IsUnlocked || !DownloadsEnabled) return;
            e.Handled = true;
            try
            {
                var text = Clipboard.GetText().Trim();
                if (!TryDownloadLink(text, out _) || text.Any(char.IsWhiteSpace))
                { ShowError("Copy a single HTTP or HTTPS link first."); return; }
                input.Text = text;
                input.Focus();
                input.CaretIndex = text.Length;
            }
            catch (ExternalException) { ShowError("The clipboard is busy. Try again."); }
        };
        input.MaxLength = 4096;
        input.Margin = new Thickness(0);
        return input;
    }

    private static bool TryDownloadLink(string value, out Uri source)
    {
        if (value.Length <= 4096 && Uri.TryCreate(value.Trim(), UriKind.Absolute, out var candidate) &&
            (candidate.Scheme == Uri.UriSchemeHttps || candidate.Scheme == Uri.UriSchemeHttp) && candidate.Host.Length > 0 &&
            candidate.UserInfo.Length == 0)
        {
            source = candidate;
            return true;
        }
        source = null!;
        return false;
    }

    private static string FileSize(double bytes)
    {
        if (bytes > 1024 * 1024 * 1024) return $"{bytes / 1073741824:F1} GiB";
        if (bytes >= 1024 * 1024) return $"{bytes / 1048576:F1} MiB";
        if (bytes >= 1024) return $"{bytes / 1024:F1} KiB";
        return $"{Math.Max(0, bytes):F0} B";
    }

    private static bool IsDownloadUiError(Exception error) => error is IOException or InvalidDataException or InvalidOperationException or ArgumentException
        or UnauthorizedAccessException or HttpRequestException or ExternalException or OperationCanceledException;

    private void ShowDownloadsModuleSettings(ModulePackage package)
    {
        if (!DownloadsInstalled) return;
        var stack = Form(package.Manifest.Name, "", "settings", parent: ShowModules);
        stack.Children.Add(Text(package.Manifest.Version + (package.Official ? " · Verified Sable module" : " · Included with Sable"), 11, true));
        var enabled = Check(stack, "Enabled", DownloadsEnabled);
        stack.Children.Add(Text("Disabling stops active transfers. Saved entries, queue progress and completed files are kept.", 11, true));
        if (DownloadsEnabled)
        {
            stack.Children.Add(Button("Open Downloads", () => NavigateSettings(ShowDownloads)));
            stack.Children.Add(Button("Download settings", () => NavigateSettings(() => ShowDownloadSettings(() => ShowDownloadsModuleSettings(package)))));
            stack.Children.Add(Button("Verify video tools", () => NavigateSettings(() => ReviewDownloadsEnable(package))));
        }
        var uninstall = Button("Uninstall module", () => { });
        var armed = false;
        uninstall.Click += (_, _) =>
        {
            if (!armed) { armed = true; uninstall.Content = "Confirm uninstall"; return; }
            UninstallDownloads(package);
        };
        stack.Children.Add(uninstall);
        SettingsSave(stack, Button("Save settings", () =>
        {
            if (!Change(d =>
            {
                d.Settings.DisabledModules.Remove(package.Manifest.ContentType);
                if (enabled.IsChecked != true) d.Settings.DisabledModules.Add(package.Manifest.ContentType);
            })) return;
            SyncDownloadsSession();
            ShowModules();
        }, true));
    }

    private void ShowDownloadSettings(Action back)
    {
        if (!vault.IsUnlocked || !DownloadsEnabled) return;
        var stack = Form("Download settings", mode: "download-settings", parent: back, compact: true);
        string destination;
        try { destination = Downloads.DefaultDirectory; }
        catch (Exception ex) when (IsDownloadUiError(ex))
        {
            stack.Children.Add(Text(Downloads.QueueError ?? "Download settings are unavailable.", 11, true));
            return;
        }
        var path = Input(stack, "Default destination", destination);
        path.MaxLength = 1024;
        stack.Children.Add(Text("Completed files and partial downloads are ordinary files outside the vault.", 11, true));
        stack.Children.Add(Text("A local process inspector can see the public source link while the video tools run.", 11, true));
        var message = Text("", 11, true);
        stack.Children.Add(message);
        var page = Body.Content;
        bool Current() => vault.IsUnlocked && DownloadsEnabled && ReferenceEquals(Body.Content, page);
        var clear = Button("Clear unused cache", () => { });
        clear.Click += (_, _) =>
        {
            if (!Current()) return;
            try
            {
                var freed = Downloads.ClearUnusedCache();
                message.Text = freed > 0 ? $"{FileSize(freed)} reclaimed." : "No unused cache was removed.";
                RefreshCache();
            }
            catch (Exception ex) when (IsDownloadUiError(ex)) { message.Text = "Could not finish cleaning the cache."; }
        };
        stack.Children.Add(clear);
        SettingsSave(stack, Button("Save destination", () =>
        {
            if (!Current()) return;
            try
            {
                Downloads.DefaultDirectory = path.Text.Trim();
                back();
            }
            catch (Exception ex) when (IsDownloadUiError(ex))
            {
                ShowError("Choose a full local folder path that Sable can use.");
            }
        }, true));
        RefreshCache();

        void RefreshCache()
        {
            try
            {
                var bytes = Downloads.UnusedCacheBytes;
                clear.Content = $"Clear unused cache · {FileSize(bytes)}";
                clear.IsEnabled = bytes > 0;
            }
            catch (Exception ex) when (IsDownloadUiError(ex))
            {
                clear.IsEnabled = false;
                message.Text = "Sable could not measure the unused cache.";
            }
        }
    }

    private sealed class DownloadQueueRow
    {
        public required Border Container { get; init; }
        public required Border Preview { get; init; }
        public required TextBlock Name { get; init; }
        public required TextBlock Status { get; init; }
        public required TextBlock Detail { get; init; }
        public required ProgressBar Progress { get; init; }
        public required Button Primary { get; init; }
        public required Button Remove { get; init; }
        public required StackPanel LinkEditor { get; init; }
        public required TextBox Link { get; init; }
        public Action? CancelConfirmation { get; set; }
        public required DownloadJob Job { get; set; }
        public DownloadJobState? PreviousState { get; set; }
        public Uri? ApprovedHttp { get; set; }

    }

    private DownloadQueueRow CreateDownloadRow(DownloadJob job, Func<bool> current, Action refresh)
    {
        var body = new StackPanel();
        var border = new Border
        {
            Child = body, Padding = new Thickness(8), Margin = new Thickness(0, 0, 0, 5),
            Background = (Brush)FindResource("ControlSurface"), CornerRadius = new CornerRadius(7)
        };
        var name = Text("", 12);
        name.Margin = new Thickness(0, 0, 0, 2);
        name.TextWrapping = TextWrapping.NoWrap;
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        body.Children.Add(DownloadTitle(name, out var preview, job.Kind == DownloadJobKind.Video, job.Name));
        var status = Text("", 11, true);
        status.Margin = new Thickness(0, 0, 0, 2);
        body.Children.Add(status);
        var progress = new ProgressBar
        {
            Height = 4, Maximum = 1, Margin = new Thickness(0, 4, 0, 2), BorderThickness = new Thickness(0),
            Foreground = (Brush)FindResource("Muted"), Background = (Brush)FindResource("Line")
        };
        AutomationProperties.SetName(progress, "File progress");
        body.Children.Add(progress);

        var primary = Button("", () => { });
        var primarySlot = new Grid { Children = { primary } };
        body.Children.Add(primarySlot);
        var details = new Expander
        {
            Header = "Details", Foreground = (Brush)FindResource("Muted"), Margin = new Thickness(0, 4, 0, 0)
        };
        var contents = new StackPanel { Margin = new Thickness(0, 3, 0, 0) };
        details.Content = contents;
        body.Children.Add(details);
        var detail = Text("", 11, true);
        contents.Children.Add(detail);
        var linkEditor = new StackPanel();
        linkEditor.Children.Add(InputCaption("Replace link"));
        var link = DownloadLinkInput("Replacement download link");
        linkEditor.Children.Add(link);
        var use = Button("Use new link", () => { });
        linkEditor.Children.Add(use);
        contents.Children.Add(linkEditor);
        var remove = Button("Remove from queue", () => { });
        var removeSlot = new Grid { Children = { remove } };
        contents.Children.Add(removeSlot);

        var row = new DownloadQueueRow
        {
            Job = job, Container = border, Name = name, Status = status, Detail = detail, Progress = progress,
            Primary = primary, Remove = remove, LinkEditor = linkEditor, Link = link,
            Preview = preview
        };
        void Run(Action action)
        {
            if (!current()) return;
            try { action(); refresh(); }
            catch (Exception ex) when (IsDownloadUiError(ex)) { ShowError("Could not complete that download action. Try again."); }
        }
        void Confirm(Button trigger, string label, string description, Action action)
        {
            row.CancelConfirmation?.Invoke();
            var slot = (Grid)trigger.Parent;
            var confirm = Button(label, () => { });
            var keep = Button("Keep", () => { });
            var options = new UniformGrid { Columns = 2, Children = { keep, confirm } };
            foreach (var button in new[] { keep, confirm })
            {
                button.HorizontalContentAlignment = HorizontalAlignment.Center;
                button.Background = (Brush)FindResource("HoverSurface");
                button.Margin = new Thickness(1, 5, 1, 0);
            }
            confirm.ToolTip = description;
            AutomationProperties.SetHelpText(confirm, description);
            var expected = row.Job.State;
            trigger.Visibility = Visibility.Hidden;
            slot.Children.Add(options);
            void Cancel()
            {
                slot.Children.Remove(options);
                trigger.Visibility = Visibility.Visible;
                row.CancelConfirmation = null;
            }
            row.CancelConfirmation = Cancel;
            keep.Click += (_, _) => Cancel();
            confirm.Click += (_, _) =>
            {
                if (options.Parent != slot || !current() || row.Job.State != expected) return;
                Cancel();
                Run(action);
            };
            keep.Focus();
        }

        details.Collapsed += (_, _) => row.CancelConfirmation?.Invoke();
        primary.Click += (_, _) =>
        {
            if (!current()) return;
            var id = row.Job.Id;
            switch (row.Job.State)
            {
                case DownloadJobState.Queued:
                    Run(() => Downloads.StartNext(id));
                    break;
                case DownloadJobState.Downloading when row.Job.Kind == DownloadJobKind.Video:
                    Confirm(primary, "Stop", "Stop the video and keep usable temporary files.", () => Downloads.Pause(id));
                    break;
                case DownloadJobState.Downloading:
                    Run(() => Downloads.Pause(id));
                    break;
                case DownloadJobState.Paused:
                case DownloadJobState.Waiting:
                case DownloadJobState.Failed:
                    Run(() => Downloads.Resume(id));
                    break;
                case DownloadJobState.RestartRequired:
                    Confirm(primary, "Restart", "Discard partial data and restart from zero.", () => Downloads.Restart(id));
                    break;
            }
        };
        remove.Click += (_, _) =>
        {
            if (!current()) return;
            var id = row.Job.Id;
            Confirm(remove, "Remove", "Remove this job and discard its partial file.", () => Downloads.Remove(id));
        };
        link.TextChanged += (_, _) =>
        {
            row.ApprovedHttp = null;
            use.Content = "Use new link";
        };
        use.Click += (_, _) =>
        {
            if (!current()) return;
            if (!TryDownloadLink(link.Text, out var source))
            {
                ShowError("Enter a complete HTTPS or HTTP link.");
                return;
            }
            var allowHttp = source.Scheme == Uri.UriSchemeHttp;
            if (allowHttp && row.Job.Kind == DownloadJobKind.Video)
            {
                ShowError("Video links require HTTPS.");
                return;
            }
            if (allowHttp && row.ApprovedHttp != source)
            {
                row.ApprovedHttp = source;
                use.Content = "Use unencrypted link";
                ShowError("HTTP is unencrypted. Confirm only if you trust the connection.");
                return;
            }
            Run(() => Downloads.ReplaceLink(row.Job.Id, source, allowHttp));
            link.Clear();
        };
        return row;
    }

    private static void UpdateDownloadRow(DownloadQueueRow row, DownloadJob job)
    {
        row.Job = job;
        var state = job.State;
        if (state != row.PreviousState)
        {
            row.CancelConfirmation?.Invoke();
            row.PreviousState = state;
        }
        row.Name.Text = job.Name;
        row.Name.ToolTip = job.Name;
        var running = state == DownloadJobState.Downloading;
        var showProgress = running || state is DownloadJobState.Paused or DownloadJobState.Waiting;
        var activity = state switch
        {
            DownloadJobState.Downloading => string.IsNullOrWhiteSpace(job.Stage) ? "Downloading" : job.Stage,
            DownloadJobState.Queued => "Queued",
            DownloadJobState.Paused => "Paused",
            DownloadJobState.RestartRequired => "Restart required",
            DownloadJobState.Waiting => "Waiting to retry",
            DownloadJobState.Failed => "Failed",
            _ => "Stopping…"
        };
        var known = Math.Max(0, job.Total);
        var fraction = job.Fraction is double value && double.IsFinite(value) ? Math.Clamp(value, 0, 1) : (double?)null;
        if (showProgress && (job.Received > 0 || known > 0))
            activity += " · " + FileSize(job.Received) + (known == 0 ? "" : " / " + FileSize(known));
        if (running && job.Speed > 0)
            activity += " · " + FileSize(job.Speed) + "/s";
        if (showProgress && fraction is double videoProgress)
            activity += $" · {videoProgress:P0}";
        row.Status.Text = activity;
        row.Detail.Text = string.IsNullOrWhiteSpace(job.Error) ? job.Destination : job.Error + Environment.NewLine + job.Destination;
        row.Progress.Visibility = showProgress && (known > 0 || running || fraction.HasValue) ? Visibility.Visible : Visibility.Collapsed;
        row.Progress.IsIndeterminate = running && known == 0 && !fraction.HasValue;
        row.Progress.Value = fraction ?? (known > 0 ? Math.Clamp((double)job.Received / known, 0, 1) : 0);

        var action = state switch
        {
            DownloadJobState.Queued => "Start next",
            DownloadJobState.Downloading => job.Kind == DownloadJobKind.Video ? "Stop" : "Pause",
            DownloadJobState.Paused => "Resume",
            DownloadJobState.RestartRequired => "Restart from zero",
            DownloadJobState.Waiting => "Retry now",
            DownloadJobState.Failed => "Retry",
            _ => ""
        };
        if (row.CancelConfirmation != null) return;
        row.Primary.Content = action;
        row.Primary.Visibility = action.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        row.LinkEditor.Visibility = job.Kind == DownloadJobKind.Direct &&
            state is (DownloadJobState.Paused or DownloadJobState.Waiting or DownloadJobState.RestartRequired or DownloadJobState.Failed)
            ? Visibility.Visible : Visibility.Collapsed;
        row.Remove.Visibility = running || action.Length == 0 ? Visibility.Collapsed : Visibility.Visible;

    }

    private sealed record DownloadVideoSelection(string Name, string QualityId, TimeSpan? From, TimeSpan? To, DownloadVideoMode Mode);

    private Func<DownloadVideoSelection?> BuildVideoDownloadReview(StackPanel review, DownloadVideoInfo info, Action<string> labelChanged)
    {
        review.Children.Add(Text(ClipTimestamp(info.Duration), 11, true));
        var choices = new List<string>();
        if (info.Qualities.Count > 0) choices.Add("Video");
        if (info.HasAudio) { choices.Add("MP3"); choices.Add("Original audio"); }
        if (choices.Count == 0) throw new InvalidDataException("No compatible output is available.");

        var format = Select(review, "Save as", choices, choices[0]);
        var qualityHost = new StackPanel();
        review.Children.Add(qualityHost);
        var quality = DownloadQuality(qualityHost, info.Qualities);
        var trim = Check(review, "Trim", false);
        var timeline = new StackPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 2, 0, 0) };
        review.Children.Add(timeline);
        Action rangeChanged = () => { };
        var readTimes = BuildDownloadTimeline(timeline, info.Duration, () => rangeChanged());
        var cutHost = new StackPanel();
        timeline.Children.Add(cutHost);
        var exactCut = DownloadCutSwitch(cutHost, () => rangeChanged());
        var note = Text("", 11, true);
        review.Children.Add(note);

        format.SelectionChanged += (_, _) => CheckLabel();
        trim.Click += (_, _) => CheckLabel();
        rangeChanged = CheckLabel;
        CheckLabel();
        return ReadSelection;

        void CheckLabel()
        {
            var chosen = format.SelectedItem as string;
            var isVideo = chosen == "Video";
            var isClip = trim.IsChecked == true;
            var exact = exactCut();
            qualityHost.Visibility = isVideo ? Visibility.Visible : Visibility.Collapsed;
            timeline.Visibility = isClip ? Visibility.Visible : Visibility.Collapsed;
            cutHost.Visibility = isVideo && isClip ? Visibility.Visible : Visibility.Collapsed;
            note.Text = chosen switch
            {
                "MP3" => "MP3 conversion uses this PC.",
                "Original audio" when isClip => "The clip can begin near an audio frame.",
                "Video" when isClip && exact => "Exact cut may re-encode the video on this PC.",
                "Video" when isClip => "Fast cut can start near a keyframe. The source may send extra video.",
                _ => ""
            };
            note.Visibility = note.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            var selected = isClip ? readTimes() : null;
            labelChanged(chosen == "MP3" ? "Download MP3"
                : selected is { } range ? $"Download {ClipTimestamp(range.To - range.From)} clip"
                : chosen == "Original audio" ? "Download audio" : "Add download");
        }

        DownloadVideoSelection? ReadSelection()
        {
            var trimmed = trim.IsChecked == true;
            var clip = trimmed ? readTimes() : null;
            if (trimmed && clip == null)
            {
                ShowError("Choose a From time before To, within the video duration.");
                return null;
            }
            var mode = format.SelectedItem switch
            {
                "MP3" => DownloadVideoMode.Mp3,
                "Original audio" => DownloadVideoMode.OriginalAudio,
                _ when trimmed && exactCut() => DownloadVideoMode.Exact,
                _ => DownloadVideoMode.Fast
            };
            var qualityId = mode is DownloadVideoMode.Fast or DownloadVideoMode.Exact ? quality() : "best";
            return new(info.Title, qualityId, clip?.From, clip?.To, mode);
        }
    }

    private Func<(TimeSpan From, TimeSpan To)?> BuildDownloadTimeline(StackPanel host, TimeSpan duration, Action changed)
    {
        const double thumbSize = 15;
        // Whole-second ticks, with the final tick mapping to the actual media endpoint.
        var total = Math.Ceiling(duration.TotalSeconds);
        const double gap = 1;
        var start = 0d;
        var end = total;
        var updating = false;

        var canvas = new Canvas { Height = 26, ClipToBounds = true, FlowDirection = FlowDirection.LeftToRight };
        var track = new Border { Height = 3, Background = (Brush)FindResource("Line"), CornerRadius = new CornerRadius(2) };
        var selection = new Border { Height = 3, Background = (Brush)FindResource("Muted"), CornerRadius = new CornerRadius(2) };
        canvas.Children.Add(track);
        canvas.Children.Add(selection);
        var lower = Handle("From");
        var upper = Handle("To");
        canvas.Children.Add(lower);
        canvas.Children.Add(upper);
        host.Children.Add(canvas);

        var timestampInputs = new UniformGrid { Columns = 2, FlowDirection = FlowDirection.LeftToRight };
        var left = new StackPanel { Margin = new Thickness(0, 0, 4, 0) };
        var right = new StackPanel { Margin = new Thickness(4, 0, 0, 0) };
        timestampInputs.Children.Add(left);
        timestampInputs.Children.Add(right);
        var from = Input(left, "From", ClipTimestamp(TimeSpan.Zero));
        var to = Input(right, "To", ClipTimestamp(TimeSpan.FromSeconds(total)));
        from.MaxLength = to.MaxLength = 22;
        from.Margin = to.Margin = new Thickness(0, 0, 0, 4);
        host.Children.Add(timestampInputs);
        var length = Text("", 11, true);
        host.Children.Add(length);

        lower.DragDelta += (_, e) => Drag(true, e.HorizontalChange);
        upper.DragDelta += (_, e) => Drag(false, e.HorizontalChange);
        lower.PreviewKeyDown += (_, e) => Nudge(true, e);
        upper.PreviewKeyDown += (_, e) => Nudge(false, e);
        canvas.SizeChanged += (_, _) => Render();
        from.TextChanged += (_, _) => Edit();
        to.TextChanged += (_, _) => Edit();
        Render();
        return Read;

        Thumb Handle(string name)
        {
            var handleBrush = (Brush)FindResource("Muted");
            var outline = (Brush)FindResource("Surface");
            var appearance = new FrameworkElementFactory(typeof(Border));
            appearance.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
            appearance.SetValue(Border.BorderBrushProperty, outline);
            appearance.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            appearance.SetValue(Border.CornerRadiusProperty, new CornerRadius(5));
            var thumb = new Thumb
            {
                Width = thumbSize, Height = thumbSize, Focusable = true, IsTabStop = true,
                Background = handleBrush, Cursor = Cursors.SizeWE,
                Template = new ControlTemplate(typeof(Thumb)) { VisualTree = appearance }
            };
            thumb.GotKeyboardFocus += (_, _) => thumb.Background = (Brush)FindResource("Accent");
            thumb.LostKeyboardFocus += (_, _) => thumb.Background = handleBrush;
            AutomationProperties.SetName(thumb, name + " clip handle");
            return thumb;
        }

        void Render()
        {
            var width = Math.Max(0, canvas.ActualWidth - thumbSize);
            var x = total > 0 ? width * start / total : 0;
            var y = total > 0 ? width * end / total : 0;
            track.Width = width;
            selection.Width = Math.Max(0, y - x);
            Canvas.SetLeft(track, thumbSize / 2);
            Canvas.SetTop(track, 12);
            Canvas.SetLeft(selection, x + thumbSize / 2);
            Canvas.SetTop(selection, 12);
            Canvas.SetLeft(lower, x);
            Canvas.SetTop(lower, 6);
            Canvas.SetLeft(upper, y);
            Canvas.SetTop(upper, 6);
            AutomationProperties.SetHelpText(lower, "From " + ClipTimestamp(TimeSpan.FromSeconds(start)) + ". Use the arrow keys to adjust.");
            AutomationProperties.SetHelpText(upper, "To " + ClipTimestamp(TimeSpan.FromSeconds(end)) + ". Use the arrow keys to adjust.");
            length.Text = Read() is { } range ? "Selected " + ClipTimestamp(range.To - range.From) : "Choose a valid time range.";
        }

        (TimeSpan From, TimeSpan To)? Read()
        {
            if (!TryClipTime(from.Text, out var first) || !TryClipTime(to.Text, out var last) ||
                first < TimeSpan.Zero || first >= last || last.TotalSeconds > total)
                return null;
            if (last.TotalSeconds == total) last = duration;
            return last <= duration && last - first >= TimeSpan.FromMilliseconds(100) ? (first, last) : null;
        }

        void Edit()
        {
            if (updating) return;
            if (Read() is { } range) { start = range.From.TotalSeconds; end = range.To == duration ? total : range.To.TotalSeconds; }
            Render();
            changed();
        }

        void Move(bool first, double seconds)
        {
            if (first) start = Math.Clamp(Math.Round(seconds), 0, Math.Max(0, end - gap));
            else end = Math.Clamp(Math.Round(seconds), Math.Min(total, start + gap), total);
            updating = true;
            from.Text = ClipTimestamp(TimeSpan.FromSeconds(start));
            to.Text = ClipTimestamp(TimeSpan.FromSeconds(end));
            updating = false;
            Render();
            changed();
        }

        void Drag(bool first, double pixels)
        {
            var width = canvas.ActualWidth - thumbSize;
            if (width <= 0) return;
            Move(first, (first ? start : end) + pixels * total / width);
        }

        void Nudge(bool first, KeyEventArgs args)
        {
            var step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 5 : 1;
            var position = first ? start : end;
            switch (args.Key)
            {
                case Key.Left:
                case Key.Down: position -= step; break;
                case Key.Right:
                case Key.Up: position += step; break;
                case Key.Home: position = 0; break;
                case Key.End: position = total; break;
                default: return;
            }
            Move(first, position);
            args.Handled = true;
        }
    }

    private static string ClipTimestamp(TimeSpan time)
    {
        var rounded = TimeSpan.FromSeconds(Math.Ceiling(time.TotalSeconds));
        return rounded.TotalHours >= 1 ? $"{(long)rounded.TotalHours}:{rounded.Minutes:00}:{rounded.Seconds:00}"
            : $"{rounded.Minutes}:{rounded.Seconds:00}";
    }

    private static bool TryClipTime(string text, out TimeSpan value)
    {
        value = default;
        var input = text.Trim();
        if (input.Length is 0 or > 22) return false;
        var pieces = input.Split(':');
        if (pieces.Length > 3 ||
            !decimal.TryParse(pieces[^1], NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) ||
            seconds < 0 || (pieces.Length > 1 && seconds >= 60))
            return false;
        for (var index = pieces.Length - 2; index >= 0; index--)
        {
            if (!uint.TryParse(pieces[index], NumberStyles.None, CultureInfo.InvariantCulture, out var unit) ||
                (index == 1 && unit >= 60))
                return false;
            seconds += pieces.Length - index == 2 ? unit * 60m : unit * 3600m;
        }
        if (seconds > 8640000) return false;
        value = TimeSpan.FromSeconds((double)seconds);
        return true;
    }
}
