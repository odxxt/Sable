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

    private bool DownloadsEnabled => !App.PreviewMode && vault.IsUnlocked &&
        vault.Document!.ExtensionSettings.TryGetValue(DownloadsModuleId, out var value) && value.ValueKind == JsonValueKind.True;

    private void SyncDownloadsSession()
    {
        if (DownloadsEnabled) Downloads.SetUnlocked(vault.VaultId, isEnabled: true);
        else downloadQueue?.Disable();
    }

    private void AddDownloadsModule(StackPanel panel)
    {
        if (App.PreviewMode) return;
        panel.Children.Add(Button(DownloadsEnabled ? "Sable Downloads  ✓" : "Sable Downloads  ›",
            () => { if (DownloadsEnabled) ShowDownloadSettings(); else ReviewDownloadsEnable(); }));
    }

    private void ReviewDownloadsEnable(ModulePackage? package = null)
    {
        if (!vault.IsUnlocked || App.PreviewMode) return;
        var stack = Form("Sable Downloads", "", "downloads-enable", parent: ShowModules, compact: true);
        stack.Children.Add(Text("Download files or save video clips and audio from supported sites.", 12));
        stack.Children.Add(Text($"Enabling installs yt-dlp, FFmpeg and Deno from their verified sources. Download size is about {Math.Ceiling(DownloadVideoTools.DownloadBytes / (1024d * 1024))} MiB.", 11, true));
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
                if (package != null) { modules.Install(package); ReloadModules(); }
                if (!Change(d => d.ExtensionSettings[DownloadsModuleId] = JsonSerializer.SerializeToElement(true))) return;
                SyncDownloadsSession();
                Audit(AuditEvent.ModuleInstalled);
                ShowDownloads();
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

    private void DisableDownloads()
    {
        if (!DownloadsEnabled) return;
        if (!Change(d => d.ExtensionSettings.Remove(DownloadsModuleId))) return;
        downloadQueue?.Disable();
        Audit(AuditEvent.ModuleRemoved);
        ShowModules();
        SetStatus("Sable Downloads disabled");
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
