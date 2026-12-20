using System.Diagnostics;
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
        settings.ToolTip = "Download settings";
        AutomationProperties.SetName(settings, "Download settings");
        var stack = Form("Downloads", mode: "downloads", parent: ShowList, accessory: settings, compact: true);
        var page = Body.Content;
        bool Current() => vault.IsUnlocked && DownloadsEnabled && ReferenceEquals(Body.Content, page);

        stack.Children.Add(InputCaption("Download link"));
        var inputRow = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        var link = DownloadLinkInput("Download link");
        var paste = Button("Paste", () =>
        {
            if (!Current()) return;
            try
            {
                var text = Clipboard.GetText().Trim();
                if (text.Length > link.MaxLength) { ShowError("Paste a single download link."); return; }
                link.Text = text;
                link.Focus();
                link.CaretIndex = text.Length;
            }
            catch (ExternalException) { ShowError("The clipboard is busy. Try again."); }
        });
        paste.Margin = new Thickness(5, 0, 0, 0);
        DockPanel.SetDock(paste, Dock.Right);
        inputRow.Children.Add(paste);
        inputRow.Children.Add(link);
        stack.Children.Add(inputRow);

        var kind = SelectControl("Download type", ["Auto", "File", "Video or audio"], "Auto");
        kind.Margin = new Thickness(0, 0, 0, 8);
        stack.Children.Add(kind);
        var notice = Text("", 11, true);
        notice.Visibility = Visibility.Collapsed;
        stack.Children.Add(notice);

        var review = new StackPanel();
        stack.Children.Add(review);
        var queueMessage = Text("", 11, true);
        stack.Children.Add(queueMessage);
        stack.Children.Add(Text("Queue", 13));
        var queueHost = new StackPanel();
        stack.Children.Add(queueHost);
        var cards = new Dictionary<Guid, DownloadQueueRow>();
        var empty = Text("Your downloads will appear here.", 11, true);
        queueHost.Children.Add(empty);

        CancellationTokenSource? inspecting = null;
        Uri? reviewedSource = null;
        Uri? allowedHttp = null;
        string? fileName = null;
        TextBox? checksum = null;
        Func<DownloadVideoSelection?>? videoSelection = null;
        var primary = Button("Check link", () => { }, true);
        primary.Click += async (_, _) => await Submit();
        PageAction(primary);

        void ShowNotice(string message)
        {
            notice.Text = message;
            notice.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
        }

        void ClearReview()
        {
            inspecting?.Cancel();
            reviewedSource = allowedHttp = null;
            fileName = null;
            checksum = null;
            videoSelection = null;
            review.Children.Clear();
            primary.Content = "Check link";
            primary.IsEnabled = true;
            if (Current()) ShowNotice("");
        }

        link.TextChanged += (_, _) => ClearReview();
        kind.SelectionChanged += (_, _) => ClearReview();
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
            var jobs = Downloads.Jobs;
            queueMessage.Text = Downloads.QueueError ?? "";
            queueMessage.Visibility = string.IsNullOrEmpty(queueMessage.Text) ? Visibility.Collapsed : Visibility.Visible;
            empty.Visibility = jobs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            var ids = jobs.Select(job => job.Id).ToHashSet();
            foreach (var id in cards.Keys.Where(id => !ids.Contains(id)).ToArray())
            {
                cards[id].Link.Clear();
                queueHost.Children.Remove(cards[id].Container);
                cards.Remove(id);
            }
            for (var index = 0; index < jobs.Count; index++)
            {
                var job = jobs[index];
                if (!cards.TryGetValue(job.Id, out var card))
                {
                    card = CreateDownloadRow(job, Current, Refresh);
                    cards.Add(job.Id, card);
                }
                var currentIndex = queueHost.Children.IndexOf(card.Container);
                if (currentIndex != index + 1)
                {
                    if (currentIndex >= 0) queueHost.Children.RemoveAt(currentIndex);
                    queueHost.Children.Insert(index + 1, card.Container);
                }
                UpdateDownloadRow(card, job);
            }
        }

        async Task Submit()
        {
            if (!Current() || inspecting != null) return;
            if (!TryDownloadLink(link.Text, out var source))
            {
                ShowNotice("Enter a complete HTTPS or HTTP link.");
                link.Focus();
                return;
            }
            var video = Equals(kind.SelectedItem, "Video or audio") ||
                Equals(kind.SelectedItem, "Auto") && DownloadVideoEngine.Supports(source);
            if (video && source.Scheme != Uri.UriSchemeHttps)
            {
                ShowNotice("Video links require HTTPS.");
                return;
            }
            if (source.Scheme == Uri.UriSchemeHttp && allowedHttp != source)
            {
                allowedHttp = source;
                ShowNotice("HTTP is unencrypted. Anyone on the network could read or change the file.");
                primary.Content = "Continue over HTTP";
                return;
            }
            if (source == reviewedSource)
            {
                try
                {
                    if (video)
                    {
                        if (videoSelection?.Invoke() is not { } options) return;
                        Downloads.EnqueueVideo(source, options.Name, options.QualityId, options.From, options.To, options.Mode);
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
                        Downloads.EnqueueDirect(source, string.IsNullOrEmpty(expected) ? null : expected, fileName, allowedHttp == source);
                    }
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
            ShowNotice(video ? "Reading video information…" : "Checking the file…");
            try
            {
                if (video)
                {
                    if (!DownloadVideoEngine.Supports(source))
                    {
                        ShowNotice("Use a public YouTube or Vimeo video link.");
                        return;
                    }
                    if (!Downloads.Tools.IsInstalled)
                    {
                        ShowNotice("Video tools are missing. Open Plugins & modules to repair the Downloads setup.");
                        return;
                    }
                    var info = await Downloads.Video.ProbeAsync(source, cancel.Token);
                    if (!Current() || cancel.IsCancellationRequested) return;
                    videoSelection = BuildVideoDownloadReview(review, info, label => primary.Content = label);
                }
                else
                {
                    var info = await Downloads.ProbeDirectAsync(source, cancel.Token);
                    if (!Current() || cancel.IsCancellationRequested) return;
                    fileName = info.SuggestedFileName;
                    review.Children.Add(Text(fileName, 13));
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
                    primary.Content = "Add download";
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
                    primary.Content = "Check link";
                    ShowNotice(video ? "Could not read this video. Check that the link is public and supported." : "Could not read this file. Check the link and try again.");
                }
            }
            finally
            {
                inspecting = null;
                if (Current()) primary.IsEnabled = true;
            }
        }
    }

    private TextBox DownloadLinkInput(string label)
    {
        var input = InputControl(label, "");
        input.IsUndoEnabled = false;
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

    private void ShowDownloadSettings() => ShowDownloadSettings(ShowModules);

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
        stack.Children.Add(Button("Verify video tools", () => { if (Current()) ReviewDownloadsEnable(); }));
        var disable = Button("Disable Downloads", () => { });
        var disableArmed = false;
        disable.Click += (_, _) =>
        {
            if (!Current()) return;
            if (disableArmed) { DisableDownloads(); return; }
            disableArmed = true;
            disable.Content = "Confirm disable";
            message.Text = "Active work will stop. Finished files stay where they are.";
        };
        stack.Children.Add(disable);
        PageAction(Button("Save destination", () =>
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
        public required TextBlock Name { get; init; }
        public required TextBlock Status { get; init; }
        public required TextBlock Detail { get; init; }
        public required ProgressBar Progress { get; init; }
        public required Button Primary { get; init; }
        public required Button Remove { get; init; }
        public required StackPanel LinkEditor { get; init; }
        public required TextBox Link { get; init; }
        public required StackPanel Confirmation { get; init; }
        public required TextBlock ConfirmationText { get; init; }
        public required DownloadJob Job { get; set; }
        public DownloadJobState? PreviousState { get; set; }
        public Uri? ApprovedHttp { get; set; }
        public Action? PendingConfirmation { get; set; }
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
        body.Children.Add(name);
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
        body.Children.Add(primary);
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
        contents.Children.Add(remove);

        var confirmation = new StackPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 6, 0, 0) };
        var confirmationText = Text("", 11, true);
        var options = new UniformGrid { Columns = 2 };
        var confirm = Button("", () => { });
        var back = Button("Keep job", () => { });
        options.Children.Add(confirm);
        options.Children.Add(back);
        confirmation.Children.Add(confirmationText);
        confirmation.Children.Add(options);
        body.Children.Add(confirmation);

        var row = new DownloadQueueRow
        {
            Job = job, Container = border, Name = name, Status = status, Detail = detail, Progress = progress,
            Primary = primary, Remove = remove, LinkEditor = linkEditor, Link = link,
            Confirmation = confirmation, ConfirmationText = confirmationText
        };
        void Run(Action action)
        {
            if (!current()) return;
            try { action(); refresh(); }
            catch (Exception ex) when (IsDownloadUiError(ex)) { ShowError("Could not complete that download action. Try again."); }
        }
        void Confirm(string description, string label, Action action)
        {
            row.PendingConfirmation = action;
            confirmationText.Text = description;
            confirm.Content = label;
            confirmation.Visibility = Visibility.Visible;
        }

        back.Click += (_, _) => HideDownloadConfirmation(row);
        confirm.Click += (_, _) =>
        {
            var action = row.PendingConfirmation;
            HideDownloadConfirmation(row);
            if (action != null) Run(action);
        };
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
                    Confirm("Stop this video job? Sable keeps usable temporary files.", "Stop", () => Downloads.Pause(id));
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
                    Confirm("Restart this download from zero? Its current partial data will be discarded.",
                        "Restart", () => Downloads.Restart(id));
                    break;
                case DownloadJobState.Finished when row.Job.OutputPath is { Length: > 0 } output:
                    Run(() => RevealDownloadFile(output));
                    break;
            }
        };
        remove.Click += (_, _) =>
        {
            if (!current()) return;
            var id = row.Job.Id;
            if (row.Job.State == DownloadJobState.Finished) Run(() => Downloads.Remove(id));
            else Confirm("Remove this unfinished job from the queue?", "Remove", () => Downloads.Remove(id));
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

    private static void HideDownloadConfirmation(DownloadQueueRow row)
    {
        row.PendingConfirmation = null;
        row.Confirmation.Visibility = Visibility.Collapsed;
    }

    private static void UpdateDownloadRow(DownloadQueueRow row, DownloadJob job)
    {
        row.Job = job;
        var state = job.State;
        if (state != row.PreviousState)
        {
            HideDownloadConfirmation(row);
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
            DownloadJobState.Finished => "Finished",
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
            DownloadJobState.Finished => "Show in folder",
            DownloadJobState.Failed => "Retry",
            _ => ""
        };
        row.Primary.Content = action;
        row.Primary.Visibility = action.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        row.LinkEditor.Visibility = job.Kind == DownloadJobKind.Direct &&
            state is (DownloadJobState.Paused or DownloadJobState.Waiting or DownloadJobState.RestartRequired or DownloadJobState.Failed)
            ? Visibility.Visible : Visibility.Collapsed;
        row.Remove.Visibility = running || action.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        row.Remove.Content = state == DownloadJobState.Finished ? "Remove from history" : "Remove from queue";
    }

    private static void RevealDownloadFile(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.Contains('"') || !File.Exists(path))
            throw new IOException("The downloaded file is no longer available.");
        Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"))
        {
            Arguments = "/select,\"" + path + "\"", UseShellExecute = false
        });
    }

    private sealed record DownloadVideoSelection(string Name, string QualityId, TimeSpan? From, TimeSpan? To, DownloadVideoMode Mode);

    private Func<DownloadVideoSelection?> BuildVideoDownloadReview(StackPanel review, DownloadVideoInfo info, Action<string> labelChanged)
    {
        review.Children.Add(Text(info.Title, 13));
        review.Children.Add(Text(ClipTimestamp(info.Duration), 11, true));
        var choices = new List<string>();
        if (info.Qualities.Count > 0) choices.Add("Video");
        if (info.HasAudio) { choices.Add("MP3"); choices.Add("Original audio"); }
        if (choices.Count == 0) throw new InvalidDataException("No compatible output is available.");

        var format = Select(review, "Save as", choices, choices[0]);
        var qualityHost = new StackPanel();
        review.Children.Add(qualityHost);
        var quality = Select(qualityHost, "Quality", info.Qualities.Select(option => option.Label), info.Qualities.Count > 0 ? info.Qualities[0].Label : "");
        var trim = Check(review, "Trim", false);
        var timeline = new StackPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 2, 0, 0) };
        review.Children.Add(timeline);
        Action rangeChanged = () => { };
        var readTimes = BuildDownloadTimeline(timeline, info.Duration, () => rangeChanged());
        var cutHost = new StackPanel();
        timeline.Children.Add(cutHost);
        var cut = Select(cutHost, "Cut mode", ["Fast cut", "Exact cut"], "Fast cut");
        var note = Text("", 11, true);
        review.Children.Add(note);

        format.SelectionChanged += (_, _) => CheckLabel();
        cut.SelectionChanged += (_, _) => CheckLabel();
        trim.Click += (_, _) => CheckLabel();
        rangeChanged = CheckLabel;
        CheckLabel();
        return ReadSelection;

        void CheckLabel()
        {
            var chosen = format.SelectedItem as string;
            var isVideo = chosen == "Video";
            var isClip = trim.IsChecked == true;
            var exact = Equals(cut.SelectedItem, "Exact cut");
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
                _ when trimmed && Equals(cut.SelectedItem, "Exact cut") => DownloadVideoMode.Exact,
                _ => DownloadVideoMode.Fast
            };
            var qualityId = (mode is DownloadVideoMode.Fast or DownloadVideoMode.Exact) &&
                quality.SelectedIndex >= 0 && quality.SelectedIndex < info.Qualities.Count
                ? info.Qualities[quality.SelectedIndex].Id : "best";
            return new(info.Title, qualityId, clip?.From, clip?.To, mode);
        }
    }

    private Func<(TimeSpan From, TimeSpan To)?> BuildDownloadTimeline(StackPanel host, TimeSpan duration, Action changed)
    {
        const double thumbSize = 15;
        var total = duration.TotalSeconds;
        var gap = Math.Min(0.001, total);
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
        var to = Input(right, "To", ClipTimestamp(duration));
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
                first < TimeSpan.Zero || first >= last || last > duration)
                return null;
            return (first, last);
        }

        void Edit()
        {
            if (updating) return;
            if (Read() is { } range) { start = range.From.TotalSeconds; end = range.To.TotalSeconds; }
            Render();
            changed();
        }

        void Move(bool first, double seconds)
        {
            if (first) start = Math.Clamp(Math.Round(seconds, 3), 0, Math.Max(0, end - gap));
            else end = Math.Clamp(Math.Round(seconds, 3), Math.Min(total, start + gap), total);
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
        var hours = (long)time.TotalHours;
        var fraction = time.Milliseconds == 0 ? "" : $".{time.Milliseconds:000}".TrimEnd('0');
        return hours > 0 ? $"{hours}:{time.Minutes:00}:{time.Seconds:00}{fraction}" : $"{time.Minutes}:{time.Seconds:00}{fraction}";
    }

    private static bool TryClipTime(string text, out TimeSpan value)
    {
        value = default;
        var input = text.Trim();
        if (input.Length is 0 or > 22) return false;
        var pieces = input.Split(':');
        if (pieces.Length > 3 ||
            !decimal.TryParse(pieces[^1], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var seconds) ||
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
