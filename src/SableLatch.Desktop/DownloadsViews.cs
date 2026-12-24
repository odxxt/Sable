using System.Windows.Media.Animation;
using System.Globalization;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using SableLatch.Desktop.Downloads;
using SableLatch.Core.Downloads;

namespace SableLatch.Desktop;

public partial class MainWindow
{
    // An unfinished link belongs to this unlocked session only. Do not retain controls,
    // pending network operations or HTTP consent across pages.
    private sealed class DownloadDraft
    {
        public string Link = "";
        public DirectDownloadProbe? File;
        public DownloadVideoInfo? Video;
        public ImageSource? Image;
        public string Checksum = "";
        public bool ShowChecksum, Expanded, Autofilled;
        public double Scroll;
        public ClipDraft Clip = new();
    }

    private sealed class ClipDraft
    {
        public string Format = "Video", Quality = "best";
        public string? From, To;
        public bool Trim, Exact;
    }

    private DownloadDraft? downloadDraft;
    private void ShowDownloads() => OpenDownloadPanel(null);

    private void OpenDownloadPanel(string? clipboardFormat, Func<string>? readClipboard = null)
    {
        if (!vault.IsUnlocked || !DownloadsEnabled) return;
        returnToDownloads = false;
        var draft = downloadDraft ??= new DownloadDraft();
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
        link.Text = draft.Link;
        link.Tag = "quiet-validation";
        link.Margin = new Thickness(0, 0, 0, 6);
        stack.Children.Add(link);
        var notice = new DownloadStatusLine((Brush)FindResource("Muted"));
        stack.Children.Add(notice);
        var review = new StackPanel();
        stack.Children.Add(review);
        var queueMessage = Text("", 11, true);
        var queueHost = new StackPanel { Margin = new Thickness(0) };
        var empty = Text("No pending downloads.", 11, true);
        queueHost.Children.Add(queueMessage);
        queueHost.Children.Add(empty);
        var cards = new Dictionary<Guid, DownloadQueueRow>();
        Guid? revealJob = null;
        var slide = new TranslateTransform();
        var drawer = new ScrollViewer
        {
            Content = queueHost, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Background = Brushes.Transparent
        };
        SmoothScrolling.UseShortWheelMotion(drawer);
        var sheet = new Border
        {
            Background = (Brush)FindResource("PickerSurface"), CornerRadius = new CornerRadius(12, 12, 0, 0),
            Margin = new Thickness(7, 0, 7, 0), Padding = new Thickness(10, 8, 10, 0),
            RenderTransform = slide, Child = drawer
        };
        var overlay = new Grid { ClipToBounds = true, Visibility = Visibility.Collapsed, Children = { sheet } };
        Grid.SetRow(overlay, 2);
        page.Children.Add(overlay);
        var expanded = false;
        var toggle = Button("", () => { });
        toggle.Margin = new Thickness(0);
        EntryPress.SetEnabled(toggle, false);
        toggle.Background = Brushes.Transparent;
        toggle.Padding = new Thickness(12, 8, 12, 8);
        toggle.MinHeight = 34;
        toggle.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        var arrow = new TextBlock { FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 10,
            Text = "\uE70E", Width = 16, TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 0, 9, 0), VerticalAlignment = VerticalAlignment.Center };
        var summary = Text("", 11, true);
        summary.Margin = new Thickness(0);
        summary.TextWrapping = TextWrapping.NoWrap;
        summary.TextTrimming = TextTrimming.CharacterEllipsis;
        summary.HorizontalAlignment = HorizontalAlignment.Right;
        var heading = Text("Queue", 12);
        heading.Margin = new Thickness(0, 0, 10, 0);
        toggle.Content = new DockPanel { Children = { arrow, heading, summary } };
        string? completedPath = null;
        var completedLabel = Text("", 11);
        completedLabel.TextWrapping = TextWrapping.NoWrap;
        completedLabel.TextTrimming = TextTrimming.CharacterEllipsis;
        completedLabel.Margin = new Thickness(0);
        var completed = Button("", () => { });
        void OpenCompletedFolder()
        {
            if (!Current() || completedPath == null) return;
            try
            {
                var folderPath = Path.GetDirectoryName(completedPath);
                if (folderPath == null || !Path.IsPathFullyQualified(folderPath) || !Directory.Exists(folderPath))
                    throw new DirectoryNotFoundException();
                // Always open the containing directory. Never execute the downloaded file.
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"))
                    { UseShellExecute = false, ArgumentList = { folderPath } });
                Downloads.DismissCompletion(completedPath);
                Refresh();
            }
            catch (Exception ex) when (IsDownloadUiError(ex) || ex is System.ComponentModel.Win32Exception)
            { ShowError("Could not open the download folder. Check that it is still available."); }
        }
        completed.Visibility = Visibility.Collapsed;
        completed.Margin = new Thickness(0);
        EntryPress.SetEnabled(completed, false);
        var dismiss = Button("×", () => { });
        dismiss.Margin = new Thickness(0, 0, 4, 0);
        dismiss.FontSize = 16;
        dismiss.Width = dismiss.Height = 28;
        dismiss.Padding = new Thickness(0);
        dismiss.HorizontalContentAlignment = HorizontalAlignment.Center;
        dismiss.ToolTip = "Dismiss completion";
        AutomationProperties.SetName(dismiss, "Dismiss completion");
        DockPanel.SetDock(dismiss, Dock.Right);
        var noticeRow = new DockPanel { Visibility = Visibility.Collapsed, Children = { dismiss, completed } };
        completed.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        completed.Padding = new Thickness(12, 6, 12, 6);
        var folderIcon = new TextBlock { Text = "\uE8B7", FontFamily = new FontFamily("Segoe MDL2 Assets"),
            Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(folderIcon, Dock.Right);
        completed.Content = new DockPanel { Children = { folderIcon, completedLabel } };
        var thumbnails = new Dictionary<Guid, ImageSource>();
        var pendingImages = new Dictionary<Border, Guid>();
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
        completed.Click += (_, _) => OpenCompletedFolder();
        PageAction(primary);
        pageFooter!.Content = null;
        pageFooter.Margin = new Thickness(4, 0, 4, 0);
        var basePanel = new Border
        {
            Margin = new Thickness(3, 0, 3, 0), Background = sheet.Background,
            CornerRadius = new CornerRadius(10),
            Child = new StackPanel { Children = { noticeRow, toggle } }
        };
        pageFooter.Content = new StackPanel { Children = { basePanel, primary } };
        toggle.Click += (_, _) => SetQueueOpen(!expanded);
        primary.Click += async (_, _) => await Submit();
        dismiss.Click += (_, _) =>
        {
            if (!Current() || completedPath == null) return;
            try { Downloads.DismissCompletion(completedPath); Refresh(); }
            catch (Exception ex) when (IsDownloadUiError(ex)) { ShowError("Could not dismiss this completion."); }
        };

        void SetQueueOpen(bool open)
        {
            if (expanded == open) return;
            draft.Expanded = expanded = open;
            basePanel.CornerRadius = new CornerRadius(0, 0, 10, 10);
            void Closed()
            {
                overlay.Visibility = Visibility.Collapsed;
                basePanel.CornerRadius = new CornerRadius(10);
            }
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
                animation.Completed += (_, _) => { if (!expanded && !open) Closed(); };
                slide.BeginAnimation(TranslateTransform.YProperty, animation);
                editor.BeginAnimation(OpacityProperty, DownloadMotion(opacity, targetOpacity, 130));
            }
            else if (!open) Closed();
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
                if (!Current() || request.IsCancellationRequested || image == null) return;
                if (pendingImages.TryGetValue(target, out var jobId))
                {
                    thumbnails[jobId] = image;
                    if (cards.TryGetValue(jobId, out var card)) PaintThumbnail(card.Preview, image);
                }
                else if (preview == target)
                {
                    draft.Image = image;
                    PaintThumbnail(target, image);
                }
            }
            finally { pendingImages.Remove(target); if (imageRequest == request) imageRequest = null; }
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

        link.TextChanged += (_, _) =>
        {
            if (clearingEditors || !Current()) return;
            draft.Link = link.Text;
            draft.Autofilled = false;
            draft.File = null;
            draft.Video = null;
            draft.Clip = new();
            draft.Image = null;
            draft.Checksum = "";
            draft.ShowChecksum = false;
            draft.Scroll = 0;
            link.ToolTip = "Double-click to paste a link";
            AutomationProperties.SetHelpText(link, "");
            ClearReview();
        };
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
        if (TryDownloadLink(link.Text, out var savedSource) && (draft.File != null || draft.Video != null))
        {
            try { BuildReview(savedSource, restoring: true); }
            catch (Exception ex) when (IsDownloadUiError(ex))
            {
                ClearReview();
                ShowNotice("Check the link again to refresh this download.");
            }
        }
        if (draft.Scroll > 0) editor.ScrollToVerticalOffset(draft.Scroll);
        editor.ScrollChanged += (_, e) =>
        {
            if (Current() && ReferenceEquals(e.OriginalSource, editor)) draft.Scroll = editor.VerticalOffset;
        };
        Refresh();
        if (stack.IsVisible) timer.Start();
        if (draft.Expanded && clipboardFormat == null) SetQueueOpen(true);
        if (clipboardFormat != null)
        {
            draft.Expanded = false;
            if (draft.Autofilled && draft.File == null && draft.Video == null) link.Clear();
            if (link.Text.Length > 0)
            {
                ShowNotice("Your draft is still here. Clear it before using a new clipboard link.");
                return;
            }
            string text;
            try { text = (readClipboard ?? TypeClipboardReader.Read)().Trim(); }
            catch (Exception ex) when (ex is InvalidOperationException or ExternalException) { text = ""; }
            if (!TryDownloadLink(text, out _) || text.Any(char.IsWhiteSpace))
            {
                RejectLink("Paste a direct file or public video link.");
                return;
            }
            link.Text = text;
            draft.Autofilled = true;
            link.CaretIndex = text.Length;
            draft.Clip.Format = clipboardFormat == "Choose" ? "Video" : clipboardFormat;
            _ = Submit(automatic: clipboardFormat != "Choose");
        }

        void RejectLink(string message)
        {
            if (!Current()) return;
            if (expanded) SetQueueOpen(false);
            ShowNotice(message);
            editor.ScrollToTop();
            void Feedback()
            {
                if (!Current()) return;
                RejectInput(link, message);
                link.SelectAll();
            }
            if (link.IsLoaded) Feedback();
            else link.Loaded += (_, _) => Feedback();
        }

        void BuildReview(Uri source, bool restoring)
        {
            review.Children.Clear();
            Uri? image;
            if (draft.Video is { } videoInfo)
            {
                review.Children.Add(DownloadTitle(Text(videoInfo.Title, 13), out preview, true, subtitle: ClipTimestamp(videoInfo.Duration)));
                image = videoInfo.Thumbnail;
                videoSelection = BuildVideoDownloadReview(review, videoInfo, SetLabel, draft.Clip);
            }
            else if (draft.File is { } info)
            {
                fileName = info.SuggestedFileName;
                var fileDetails = info.Length is long size
                    ? FileSize(size) + (info.SupportsResume ? " · Can resume" : " · May need to restart")
                    : "File size unknown · May need to restart";
                review.Children.Add(DownloadTitle(Text(fileName, 13), out preview, false, fileName, fileDetails));
                image = info.PreviewImage;
                var advanced = new Expander { Header = "Verify a checksum", IsExpanded = draft.ShowChecksum,
                    Foreground = (Brush)FindResource("Muted"), Margin = new Thickness(0, 0, 0, 6) };
                advanced.Expanded += (_, _) => draft.ShowChecksum = true;
                advanced.Collapsed += (_, _) => draft.ShowChecksum = false;
                var checks = new StackPanel { Margin = new Thickness(0, 5, 0, 0) };
                var hash = Input(checks, "SHA-256 (optional)", draft.Checksum);
                hash.MaxLength = 64;
                hash.Margin = new Thickness(0, 0, 0, 3);
                hash.TextChanged += (_, _) => { if (!clearingEditors && Current()) draft.Checksum = hash.Text; };
                checksum = hash;
                advanced.Content = checks;
                review.Children.Add(advanced);
                SetLabel("Add download");
            }
            else return;
            if (draft.Image != null) PaintThumbnail(preview, draft.Image);
            else if (!restoring) _ = PreviewAsync(image, preview);
            var path = Downloads.DefaultDirectory;
            var destination = Text("Save to " + (path.Length > 38 ? "…\\" + Path.GetFileName(path) : path), 11, true);
            destination.TextWrapping = TextWrapping.NoWrap;
            destination.TextTrimming = TextTrimming.CharacterEllipsis;
            destination.ToolTip = path;
            review.Children.Add(destination);
            reviewedSource = source;
            ShowNotice("");
        }

        void Refresh()
        {
            if (!Current()) return;
            if (elapsed.IsRunning && (int)elapsed.Elapsed.TotalSeconds != lastSeconds) ShowStage(stage);
            if (!Downloads.TrySnapshot(out var jobs, out var queueError, out var latest)) return;
            if (completedPath != latest)
            {
                completedPath = latest;
                noticeRow.Visibility = completed.Visibility = latest == null ? Visibility.Collapsed : Visibility.Visible;
                completedLabel.Text = latest == null ? "" : "✓  Done  ·  " + Path.GetFileName(latest);
                completed.ToolTip = latest == null ? null : "Open folder · " + latest;
                AutomationProperties.SetName(completed, completedLabel.Text + " · Open folder");
                if (latest != null && !elapsed.IsRunning && notice.Text == "Added to the queue.") ShowNotice("");
            }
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
                if (revealJob == job.Id)
                {
                    revealJob = null;
                    card.Container.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
                    {
                        if (Current() && expanded && card.Container.IsVisible) card.Container.BringIntoView();
                    }));
                }
                if (card.PreviousState == null || card.Job != job) UpdateDownloadRow(card, job);
            }
        }

        async Task Submit(bool automatic = false)
        {
            if (!Current()) return;
            if (expanded) { SetQueueOpen(false); return; }
            if (inspecting != null) return;
            if (!TryDownloadLink(link.Text, out var source))
            {
                RejectLink("Enter a complete HTTPS or HTTP link.");
                return;
            }
            var video = DownloadVideoEngine.Supports(source);
            if (!video && source.IdnHost is "youtube.com" or "www.youtube.com" or "m.youtube.com" or "youtu.be" or "vimeo.com" or "www.vimeo.com" or "player.vimeo.com")
            {
                RejectLink("Use an HTTPS link to a public YouTube or Vimeo video.");
                return;
            }
            if (source.Scheme == Uri.UriSchemeHttp && allowedHttp != source)
            {
                allowedHttp = source;
                ShowNotice("HTTP is unencrypted. Anyone on the network could read or change the file.");
                SetLabel("Continue over HTTP");
                return;
            }
            if (source == reviewedSource) { EnqueueReviewed(); return; }

            void EnqueueReviewed()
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
                    else if (preview != null && imageRequest != null)
                    {
                        pendingImages[preview] = jobId;
                        imageRequest = null;
                    }
                    link.Clear();
                    ShowNotice("Added to the queue.");
                    if (automatic) { revealJob = jobId; SetQueueOpen(true); }
                    Refresh();
                }
                catch (Exception ex) when (IsDownloadUiError(ex))
                {
                    ShowNotice("Could not queue this download. Check the destination and queue space.");
                }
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
                    draft.Video = info;
                    if (automatic && (draft.Clip.Format == "Video" ? info.Qualities.Count == 0 : !info.HasAudio))
                    {
                        draft.Video = null;
                        RejectLink("This source lacks the selected format. Paste another link or check it manually.");
                        return;
                    }
                }
                else
                {
                    var info = await Downloads.ProbeDirectAsync(source, cancel.Token, progress);
                    if (!Current() || cancel.IsCancellationRequested) return;
                    if (!info.IsDownload)
                    {
                        RejectLink("This looks like a page. Paste a direct file or public video link.");
                        return;
                    }
                    draft.File = info;
                }
                BuildReview(source, restoring: false);
                if (automatic && Current() && !cancel.IsCancellationRequested) EnqueueReviewed();
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
            catch (Exception ex) when (IsDownloadUiError(ex))
            {
                if (Current() && !cancel.IsCancellationRequested)
                {
                    review.Children.Clear();
                    SetLabel("Check link");
                    RejectLink(video ? "Could not read this video. Check that the link is public and supported." : "Could not read this file. Check the link and try again.");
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
                { RejectInput(input, "Copy a single HTTP or HTTPS link first."); return; }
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
        if (value.Length <= 4096 && !value.Trim().Any(char.IsWhiteSpace) && Uri.TryCreate(value.Trim(), UriKind.Absolute, out var candidate) &&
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
        or UnauthorizedAccessException or HttpRequestException or ExternalException or OperationCanceledException
        or System.Text.Json.JsonException or System.Security.Cryptography.CryptographicException or FormatException;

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
            stack.Children.Add(Button(Downloads.Tools.IsInstalled ? "Verify video tools" : "Install video tools", () => NavigateSettings(() => ReviewDownloadsEnable(package))));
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
            Child = body, Padding = new Thickness(0, 2, 0, 8), Margin = new Thickness(0, 0, 0, 6),
            BorderBrush = (Brush)FindResource("Line"), BorderThickness = new Thickness(0, 0, 0, 1)
        };
        var name = Text("", 12);
        name.Margin = new Thickness(0, 0, 0, 2);
        name.TextWrapping = TextWrapping.NoWrap;
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        var preview = new Border
        {
            Width = 32, Height = 25, CornerRadius = new CornerRadius(5), Margin = new Thickness(0, 0, 8, 0),
            Background = (Brush)FindResource("HoverSurface"),
            Child = new TextBlock { Text = job.Kind == DownloadJobKind.Video ? "\uE714" : "\uE8A5",
                FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 13,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
        };
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 3) };
        header.Children.Add(preview);
        name.VerticalAlignment = VerticalAlignment.Center;
        body.Children.Add(header);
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
        var remove = Button("×", () => { });
        remove.FontSize = 16;
        remove.ToolTip = "Remove from queue";
        AutomationProperties.SetName(remove, "Remove from queue");
        var removeSlot = new Grid { Children = { remove } };
        foreach (var button in new[] { primary, remove })
        {
            button.HorizontalContentAlignment = HorizontalAlignment.Center;
            button.Margin = new Thickness(2, 0, 0, 0);
            button.Padding = new Thickness(5, 0, 5, 0);
            button.MinWidth = 28;
            button.Height = 28;
        }
        DockPanel.SetDock(removeSlot, Dock.Right);
        DockPanel.SetDock(primarySlot, Dock.Right);
        header.Children.Add(removeSlot);
        header.Children.Add(primarySlot);
        header.Children.Add(name);
        var detail = Text("", 11, true);
        body.Children.Add(detail);
        var linkEditor = new StackPanel();
        linkEditor.Children.Add(InputCaption("Replace link"));
        var link = DownloadLinkInput("Replacement download link");
        linkEditor.Children.Add(link);
        var use = Button("Use new link", () => { });
        linkEditor.Children.Add(use);
        body.Children.Add(linkEditor);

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
                button.Margin = new Thickness(1, 0, 1, 0);
                button.Padding = new Thickness(6, 2, 6, 2);
                button.Height = 28;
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
        if (running && job.Kind == DownloadJobKind.Direct && job.Streams > 0)
        {
            var percent = known > 0 ? $"{(double)job.Received / known:P0}" : FileSize(job.Received);
            var speed = job.Speed > 0 ? " · " + FileSize(job.Speed) + "/s" : "";
            var eta = known > job.Received && job.Speed > 0 ? " · " + ClipTimestamp(TimeSpan.FromSeconds(
                Math.Min(86400, (known - job.Received) / (double)job.Speed))) + " left" : "";
            activity = $"{percent}{speed} · {job.Streams} " + (job.Streams == 1 ? "stream" : "streams") + eta;
        }
        row.Status.Text = activity;
        row.Status.ToolTip = FileSize(job.Received) + (known > 0 ? " / " + FileSize(known) : "") + Environment.NewLine + job.Destination;
        row.Detail.Text = job.Error ?? "";
        row.Detail.Visibility = string.IsNullOrEmpty(job.Error) ? Visibility.Collapsed : Visibility.Visible;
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
        var symbol = action switch { "Pause" => "\uE769", "Resume" => "\uE768", "Stop" => "\uE71A",
            "Start next" => "\uE74A", "Retry" or "Retry now" => "\uE72C", _ => null };
        row.Primary.ToolTip = action;
        AutomationProperties.SetName(row.Primary, action);
        if (symbol == null) row.Primary.Content = action;
        else if (row.Primary.Content is not TextBlock glyph || glyph.Text != symbol)
            row.Primary.Content = new TextBlock { Text = symbol, FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 12 };
        row.Primary.Visibility = action.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        row.LinkEditor.Visibility = job.Kind == DownloadJobKind.Direct &&
            state is (DownloadJobState.RestartRequired or DownloadJobState.Failed)
            ? Visibility.Visible : Visibility.Collapsed;
        row.Remove.Visibility = running || action.Length == 0 ? Visibility.Collapsed : Visibility.Visible;

    }

    private sealed record DownloadVideoSelection(string Name, string QualityId, TimeSpan? From, TimeSpan? To, DownloadVideoMode Mode);

    private Func<DownloadVideoSelection?> BuildVideoDownloadReview(StackPanel review, DownloadVideoInfo info, Action<string> labelChanged, ClipDraft draft)
    {
        var choices = new List<string>();
        if (info.Qualities.Count > 0) choices.Add("Video");
        if (info.HasAudio) { choices.Add("MP3"); choices.Add("Original audio"); }
        if (choices.Count == 0) throw new InvalidDataException("No compatible output is available.");

        Action rangeChanged = () => { };
        var format = DownloadSegments(review, "Save as", choices, draft.Format, value =>
        {
            draft.Format = value;
            rangeChanged();
        });
        var qualityHost = new StackPanel();
        review.Children.Add(qualityHost);
        var quality = DownloadQuality(qualityHost, info.Qualities, draft);
        var trimRow = new StackPanel();
        var trim = Check(trimRow, "Trim", draft.Trim);
        var length = Text("", 11, true);
        length.VerticalAlignment = VerticalAlignment.Center;
        length.HorizontalAlignment = HorizontalAlignment.Right;
        length.Margin = new Thickness(0);
        review.Children.Add(new Grid { Children = { trimRow, length } });
        var timeline = new StackPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 2, 0, 0) };
        review.Children.Add(timeline);
        var readTimes = BuildDownloadTimeline(timeline, info.Duration, draft, length, () => rangeChanged());
        var cutHost = new StackPanel();
        timeline.Children.Add(cutHost);
        var cutMode = DownloadSegments(cutHost, "", ["Fast cut", "Exact cut"], draft.Exact ? "Exact cut" : "Fast cut", value =>
        {
            draft.Exact = value == "Exact cut";
            rangeChanged();
        });
        var note = Text("", 11, true);
        review.Children.Add(note);

        trim.Click += (_, _) =>
        {
            draft.Trim = trim.IsChecked == true;
            CheckLabel();
            if (draft.Trim) timeline.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                if (timeline.IsVisible) timeline.BringIntoView();
            }));
        };
        rangeChanged = CheckLabel;
        CheckLabel();
        return ReadSelection;

        void CheckLabel()
        {
            var chosen = format();
            var isVideo = chosen == "Video";
            var isClip = trim.IsChecked == true;
            var exact = cutMode() == "Exact cut";
            qualityHost.Visibility = isVideo ? Visibility.Visible : Visibility.Collapsed;
            length.Visibility = isClip ? Visibility.Visible : Visibility.Collapsed;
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
            var mode = format() switch
            {
                "MP3" => DownloadVideoMode.Mp3,
                "Original audio" => DownloadVideoMode.OriginalAudio,
                _ when trimmed && cutMode() == "Exact cut" => DownloadVideoMode.Exact,
                _ => DownloadVideoMode.Fast
            };
            var qualityId = mode is DownloadVideoMode.Fast or DownloadVideoMode.Exact ? quality() : "best";
            return new(info.Title, qualityId, clip?.From, clip?.To, mode);
        }
    }

    private Func<(TimeSpan From, TimeSpan To)?> BuildDownloadTimeline(StackPanel host, TimeSpan duration, ClipDraft draft, TextBlock length, Action changed)
    {
        const double thumbSize = 23;
        // Whole-second ticks, with the final tick mapping to the actual media endpoint.
        var total = Math.Ceiling(duration.TotalSeconds);
        const double gap = 1;
        var start = 0d;
        var end = total;
        var updating = false;

        // The grips sit just outside the trimmed region so both stay reachable even
        // for a one-second selection on a long video.
        var canvas = new Canvas
        {
            Height = 40, ClipToBounds = true, FlowDirection = FlowDirection.LeftToRight,
            Background = Brushes.Transparent, Cursor = Cursors.Hand
        };
        var track = new Border { Height = 20, Background = (Brush)FindResource("ControlSurface"), CornerRadius = new CornerRadius(6) };
        var selection = new Border
        {
            Height = 20, Background = (Brush)FindResource("HoverSurface"), Cursor = Cursors.SizeAll,
            BorderBrush = (Brush)FindResource("Muted"), BorderThickness = new Thickness(0, 1, 0, 1)
        };
        canvas.Children.Add(track);
        canvas.Children.Add(selection);
        var marks = new UniformGrid { Columns = 21, Height = 20, IsHitTestVisible = false };
        for (int i = 0; i < 21; i++)
            marks.Children.Add(new Border { Width = 1, Height = i % 5 == 0 ? 10 : 5, Opacity = i % 5 == 0 ? .65 : .32,
                Background = (Brush)FindResource("Muted"), VerticalAlignment = VerticalAlignment.Center });
        canvas.Children.Add(marks);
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
        var from = Input(left, "From", draft.From ?? ClipTimestamp(TimeSpan.Zero));
        var to = Input(right, "To", draft.To ?? ClipTimestamp(TimeSpan.FromSeconds(total)));
        from.MaxLength = to.MaxLength = 22;
        from.Margin = to.Margin = new Thickness(0, 0, 0, 8);
        host.Children.Add(timestampInputs);


        double anchor = 0, originalStart = 0, originalEnd = 0;
        double UsableWidth() => Math.Max(1, canvas.ActualWidth - 2 * thumbSize);
        void Anchor()
        {
            anchor = Mouse.GetPosition(canvas).X;
            originalStart = start;
            originalEnd = end;
        }
        double Delta() => Math.Round((Mouse.GetPosition(canvas).X - anchor) * total / UsableWidth());
        lower.DragStarted += (_, _) => Anchor();
        upper.DragStarted += (_, _) => Anchor();
        lower.DragDelta += (_, _) => Move(true, originalStart + Delta());
        upper.DragDelta += (_, _) => Move(false, originalEnd + Delta());
        selection.MouseLeftButtonDown += (_, e) =>
        {
            Anchor();
            selection.CaptureMouse();
            e.Handled = true;
        };
        selection.MouseMove += (_, e) =>
        {
            if (!selection.IsMouseCaptured || e.LeftButton != MouseButtonState.Pressed) return;
            var delta = Math.Clamp(Delta(), -originalStart, total - originalEnd);
            start = originalStart + delta;
            end = originalEnd + delta;
            ApplyRange();
        };
        selection.MouseLeftButtonUp += (_, e) =>
        {
            if (!selection.IsMouseCaptured) return;
            selection.ReleaseMouseCapture();
            e.Handled = true;
        };
        canvas.MouseLeftButtonDown += (_, e) =>
        {
            if (e.OriginalSource != canvas && e.OriginalSource != track) return;
            var second = (e.GetPosition(canvas).X - thumbSize) * total / UsableWidth();
            var first = Math.Abs(second - start) <= Math.Abs(second - end);
            (first ? lower : upper).Focus();
            Move(first, second);
            e.Handled = true;
        };
        lower.PreviewKeyDown += (_, e) => Nudge(true, e);
        upper.PreviewKeyDown += (_, e) => Nudge(false, e);
        canvas.SizeChanged += (_, _) => Render();
        from.TextChanged += (_, _) => Edit();
        to.TextChanged += (_, _) => Edit();
        if (Read() is { } saved) { start = saved.From.TotalSeconds; end = saved.To == duration ? total : saved.To.TotalSeconds; }
        Render();
        return Read;

        Thumb Handle(string name)
        {
            var thumb = new Thumb { Style = (Style)FindResource("ClipHandle"), IsTabStop = true };
            AutomationProperties.SetName(thumb, name + " clip handle");
            return thumb;
        }

        void Render()
        {
            var width = UsableWidth();
            var x = width * start / total;
            var y = width * end / total;
            track.Width = width + thumbSize;
            marks.Width = width;
            selection.Width = y - x + thumbSize;
            Canvas.SetLeft(track, thumbSize / 2);
            Canvas.SetLeft(marks, thumbSize);
            Canvas.SetLeft(selection, x + thumbSize / 2);
            Canvas.SetTop(track, 10);
            Canvas.SetTop(marks, 10);
            Canvas.SetTop(selection, 10);
            Canvas.SetLeft(lower, x);
            Canvas.SetTop(lower, 2);
            Canvas.SetLeft(upper, y + thumbSize);
            Canvas.SetTop(upper, 2);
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
            if (updating || clearingEditors) return;
            draft.From = from.Text;
            draft.To = to.Text;
            if (Read() is { } range) { start = range.From.TotalSeconds; end = range.To == duration ? total : range.To.TotalSeconds; }
            Render();
            changed();
        }

        void Move(bool first, double seconds)
        {
            if (first) start = Math.Clamp(Math.Round(seconds), 0, Math.Max(0, end - gap));
            else end = Math.Clamp(Math.Round(seconds), Math.Min(total, start + gap), total);
            ApplyRange();
        }

        void ApplyRange()
        {
            updating = true;
            draft.From = from.Text = ClipTimestamp(TimeSpan.FromSeconds(start));
            draft.To = to.Text = ClipTimestamp(TimeSpan.FromSeconds(end));
            updating = false;
            Render();
            changed();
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
