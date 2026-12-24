using System.Security.Cryptography;
using System.Text.Json;
using SableLatch.Desktop.Downloads;

namespace SableLatch.Desktop;

public partial class MainWindow
{
    private const string DownloadsModuleId = "sable.downloads";
    private DownloadQueue? downloadQueue;
    private bool exitingForDownloads;

    private DownloadQueue Downloads => downloadQueue ??= new(
        App.DataDirectory,
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Sable", "Downloads"),
        new WindowsDeviceProtector());

    // The signed host owns the Downloads descriptor. External ZIPs cannot replace it.
    private static readonly Lazy<ModulePackage> BundledDownloads = new(() =>
    {
        var bytes = ModuleTrust.Resource("downloads.json");
        var manifest = Codec.Decode<ModuleManifest>(bytes);
        manifest.Validate();
        if (manifest.Id != DownloadsModuleId || manifest.Handler != "downloads")
            throw new InvalidDataException("Invalid built-in Downloads descriptor.");
        return new(manifest, [], Convert.ToHexString(SHA256.HashData(bytes)), false);
    });

    private bool DownloadsInstalled => !App.PreviewMode && vault.IsUnlocked &&
        vault.Document!.ExtensionSettings.TryGetValue(DownloadsModuleId, out var value) && value.ValueKind == JsonValueKind.True;
    private bool DownloadsEnabled => DownloadsInstalled &&
        !vault.Document!.Settings.DisabledModules.Contains("module." + DownloadsModuleId);
    // Only a visibility hint for cold starts. The vault setting always gates access.
    private static string DownloadTrayHint => Path.Combine(App.DataDirectory, "downloads-tray.enabled");
    private bool downloadsTrayAvailable = !App.PreviewMode && File.Exists(DownloadTrayHint);
    private void SyncDownloadsTray()
    {
        if (App.PreviewMode) return;
        downloadsTrayAvailable = DownloadsEnabled;
        try
        {
            if (downloadsTrayAvailable)
            {
                if (!File.Exists(DownloadTrayHint))
                    using (new FileStream(DownloadTrayHint, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
            }
            else if (File.Exists(DownloadTrayHint) && new FileInfo(DownloadTrayHint).Length == 0)
                File.Delete(DownloadTrayHint);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
    private bool openDownloadsOnUnlock;

    private void OpenDownloadsFromTray()
    {
        if (busy || modalDepth > 0 || !downloadsTrayAvailable) return;
        OpenPanel();
        if (!vault.IsUnlocked) { openDownloadsOnUnlock = true; return; }
        if (DownloadsEnabled && screen != "downloads") NavigateSettings(ShowDownloads);
    }

    private void SyncDownloadsSession()
    {
        if (DownloadsInstalled != installedModules.Any(p => p.Manifest.Handler == "downloads"))
            ReloadModuleProviders();
        SyncDownloadsTray();
        if (DownloadsEnabled) Downloads.SetUnlocked(vault.VaultId, isEnabled: true);
        else { downloadDraft = null; downloadQueue?.Disable(); }
    }

    private void StartDownloadEntry(VaultItem entry)
    {
        if (!DownloadsEnabled || busy || entry.DeletedAt != null || !ModuleAvailable(entry)) return;
        var format = entry.Field("format");
        OpenDownloadPanel(entry.Field("clipboard") == "true" && format is "Choose" or "Video" or "MP3" or "Original audio" ? format : null);
    }

    private FrameworkElement BuildDownloadsFields(DeclarativeProvider provider, VaultItem? existing, Action<VaultItem> save)
    {
        var stack = new StackPanel();
        var label = Input(stack, "Name", existing?.Label ?? (editorSharedLabel.Length > 0 ? editorSharedLabel : provider.Descriptor.Name));
        var initial = existing?.Field("clipboard") != "true" ? "Open only" :
            existing.Field("format") == "Choose" ? "Choose first" : "Start now";
        var options = new StackPanel();
        var hint = Text("", 11, true);
        void UpdateOptions(string mode)
        {
            options.Visibility = mode == "Start now" ? Visibility.Visible : Visibility.Collapsed;
            hint.Text = mode switch
            {
                "Open only" => "Open Downloads without reading the clipboard.",
                "Choose first" => "Check the clipboard link, then let me choose the format and trim before downloading.",
                _ => "Download the clipboard link to the default folder. Video uses the best available quality."
            };
        }
        var behavior = DownloadSegments(stack, "When clicked", ["Open only", "Choose first", "Start now"], initial, UpdateOptions);
        stack.Children.Add(options);
        var format = DownloadSegments(options, "For video links", ["Video", "MP3", "Original audio"], existing?.Field("format"), _ => { });
        stack.Children.Add(hint);
        UpdateOptions(initial);
        if (existing is null) stack.Children.Add(Button("Open Downloads", ShowDownloads));
        VaultItem Capture()
        {
            var item = existing == null ? new VaultItem { ContentType = provider.Descriptor.Id, FolderId = folder,
                Order = vault.Document!.Items.Count } : Codec.Clone(existing);
            item.Payload = JsonSerializer.SerializeToElement(new { clipboard = behavior() == "Open only" ? "false" : "true", format = behavior() == "Choose first" ? "Choose" : format() });
            item.Label = label.Text.Trim();
            item.ModuleSchema = provider.Package.Manifest.SchemaFingerprint();
            return item;
        }
        captureEditorDraft = Capture;
        PageAction(Button("Save entry", () =>
        {
            if (label.Text.Trim().Length is < 1 or > 300) { RejectInput(label, "Use a name from 1 to 300 characters."); return; }
            save(Capture());
        }, true));
        return stack;
    }

    private void ReviewDownloadsEnable(ModulePackage package)
    {
        if (!vault.IsUnlocked || App.PreviewMode) return;
        var stack = Form(DownloadsInstalled ? "Update module" : "Install module", "", "downloads-enable", parent: ShowModules);
        stack.Children.Add(Text(package.Manifest.Name, 17));
        stack.Children.Add(Text($"Sable · {package.Manifest.Version}" + (package.Official ? " · Verified Sable module" : " · Included with Sable"), 11, true));
        stack.Children.Add(Text("Download files or save video clips and audio from supported sites.", 12));
        stack.Children.Add(Text($"Optional video tools include yt-dlp, FFmpeg and Deno. Download size is about {Math.Ceiling(DownloadVideoTools.DownloadBytes / (1024d * 1024))} MiB.", 11, true));
        stack.Children.Add(Text("Only links you submit are sent to their source. Downloaded and partial files are outside the encrypted vault.", 11, true));
        var status = Text("", 11, true);
        status.TextWrapping = TextWrapping.Wrap;
        var meter = new ProgressBar
        {
            Height = 5, Maximum = 1, Visibility = Visibility.Collapsed,
            Foreground = (Brush)FindResource("Muted"), Background = (Brush)FindResource("ControlSurface"),
            BorderThickness = new Thickness(0)
        };
        stack.Children.Add(status);
        stack.Children.Add(meter);
        var page = Body.Content;
        var startEpoch = epoch;
        bool Current() => startEpoch == epoch && vault.IsUnlocked && ReferenceEquals(page, Body.Content);
        void EnableDownloads()
        {
            if (!Current()) return;
            if (!Change(d =>
            {
                d.ExtensionSettings[DownloadsModuleId] = JsonSerializer.SerializeToElement(true);
                d.Settings.DisabledModules.Remove(package.Manifest.ContentType);
            })) return;
            ReloadModuleProviders();
            SyncDownloadsSession();
            Audit(AuditEvent.ModuleInstalled);
            ShowModules();
            SetStatus("Sable Downloads enabled");
        }
        if (!DownloadsInstalled)
            stack.Children.Add(Button("Enable without downloading tools", EnableDownloads));
        var action = Button(DownloadsEnabled ? "Verify and repair tools" : "Install tools and enable", () => { }, true);
        action.Click += async (_, _) =>
        {
            if (!Current() || !action.IsEnabled) return;
            action.IsEnabled = false;
            using var token = CancellationTokenSource.CreateLinkedTokenSource(sessionCancellation.Token);
            void Leaving(object sender, RoutedEventArgs e) => token.Cancel();
            stack.Unloaded += Leaving;
            meter.Visibility = Visibility.Visible;
            meter.IsIndeterminate = true;
            status.Text = "Verifying video tools…";
            try
            {
                var progress = new Progress<DownloadVideoProgress>(p =>
                {
                    if (!Current() || token.IsCancellationRequested) return;
                    status.Text = p.Stage;
                    meter.IsIndeterminate = !p.Fraction.HasValue;
                    if (p.Fraction is { } value) meter.Value = Math.Clamp(value, 0, 1);
                });
                await Downloads.Tools.InstallAsync(progress, token.Token);
                if (!Current() || token.IsCancellationRequested) return;
                if (DownloadsEnabled)
                {
                    status.Text = "Video tools verified.";
                    return;
                }
                EnableDownloads();
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
                or System.Net.Http.HttpRequestException or CryptographicException or InvalidOperationException or OperationCanceledException)
            {
                if (Current()) status.Text = "Could not install and verify the video tools. Check your connection and free space, then retry.";
            }
            finally
            {
                stack.Unloaded -= Leaving;
                meter.Visibility = Visibility.Collapsed;
                action.IsEnabled = true;
            }
        };
        PageAction(action);
        pageSubmit = null;
    }

    private void UninstallDownloads(ModulePackage package)
    {
        if (!DownloadsInstalled) return;
        try
        {
            if (!Change(d =>
            {
                d.ExtensionSettings.Remove(DownloadsModuleId);
                d.Settings.DisabledModules.Remove(package.Manifest.ContentType);
            })) return;
            SyncDownloadsSession();
            Audit(AuditEvent.ModuleRemoved);
            ShowModules();
            SetStatus("Module removed · entries and files preserved");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ShowError("The module could not be removed."); }
    }

    private async Task<bool> PrepareDownloadsForExitAsync()
    {
        if (downloadQueue == null) return true;
        try
        {
            await downloadQueue.StopForExitAsync().WaitAsync(TimeSpan.FromSeconds(12));
            return true;
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or InvalidOperationException)
        {
            if (vault.IsUnlocked) SyncDownloadsSession();
            ShowError("Sable is still stopping a download. Try again in a moment.");
            return false;
        }
    }
}
