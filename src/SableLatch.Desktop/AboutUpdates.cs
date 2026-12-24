using System.Diagnostics;
using System.Text.Json;

namespace SableLatch.Desktop;

public partial class MainWindow
{
    private UpdateNotifications.Release? pendingUpdate;
    private DateTimeOffset dismissedUpdateUntil, nextUpdateCheck;
    private CancellationTokenSource? automaticUpdate;
    private CancellationToken fullUnlockSession;
    private StackPanel? updatePromptHost;
    private FrameworkElement? updatePrompt;
    private bool folderRenameDeferred;

    internal void ShowUpdateRestartStatus() => SetStatus($"Sable v{UpdateNotifications.Installed.ToString(3)} · Update complete");

    private static bool NeedsVersionedFolder =>
        !string.Equals(new DirectoryInfo(AppContext.BaseDirectory).Name,
            $"Sable v{UpdateNotifications.Installed.ToString(3)}", StringComparison.OrdinalIgnoreCase);

    private void AllowAutomaticUpdateCheck()
    {
        if (App.PreviewMode) return;
        fullUnlockSession = sessionCancellation.Token;
        MaybeCheckForUpdate();
    }

    private async void MaybeCheckForUpdate()
    {
        if (!fullUnlockSession.CanBeCanceled || fullUnlockSession.IsCancellationRequested ||
            automaticUpdate != null || !UpdateNotifications.Enabled || DateTimeOffset.UtcNow < nextUpdateCheck) return;
        nextUpdateCheck = DateTimeOffset.UtcNow.AddMinutes(1);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(fullUnlockSession);
        automaticUpdate = cancel;
        try
        {
            var release = await UpdateNotifications.DailyAsync(cancel.Token);
            if (cancel.IsCancellationRequested || !vault.IsUnlocked || !UpdateNotifications.Enabled) return;
            if (release != pendingUpdate) dismissedUpdateUntil = default;
            pendingUpdate = release;
            ShowPendingUpdatePrompt();
        }
        catch (Exception ex) when (IsUpdateError(ex)) { }
        finally { automaticUpdate = null; }
    }

    private void ShowPendingUpdatePrompt()
    {
        if (screen != "list" || !vault.IsUnlocked || updatePromptHost is not { } host || App.PreviewMode) return;
        if (updatePrompt != null) host.Children.Remove(updatePrompt);
        updatePrompt = null;
        var release = UpdateNotifications.Enabled && DateTimeOffset.UtcNow >= dismissedUpdateUntil ? pendingUpdate : null;
        if (release == null && (!NeedsVersionedFolder || folderRenameDeferred)) return;
        var prompt = new StackPanel { Margin = new Thickness(0, 0, 0, 5) };
        prompt.Children.Add(Text(release == null ? "Finish setting up the versioned app folder" : $"Sable {release.Tag} is available", 11, true));
        var actions = new StackPanel { Orientation = Orientation.Horizontal };
        actions.Children.Add(Button(release == null ? "Review folder update" : "Review update", () => OpenAbout(this, new RoutedEventArgs())));
        actions.Children.Add(Button("Later", () =>
        {
            if (release == null) folderRenameDeferred = true;
            else dismissedUpdateUntil = DateTimeOffset.UtcNow.AddDays(1);
            ShowPendingUpdatePrompt();
        }));
        prompt.Children.Add(actions);
        updatePrompt = prompt;
        host.Children.Insert(0, prompt);
    }

    private void AddUpdateControls(StackPanel stack)
    {
        var status = Text("", 11, true);
        status.TextWrapping = TextWrapping.Wrap;
        status.Visibility = Visibility.Collapsed;
        var progress = new ProgressBar
        {
            Height = 5, Maximum = 1, Visibility = Visibility.Collapsed,
            Foreground = (Brush)FindResource("Muted"), Background = (Brush)FindResource("ControlSurface"),
            BorderThickness = new Thickness(0)
        };
        System.Windows.Automation.AutomationProperties.SetName(progress, "Sable update download progress");
        var check = new CheckBox
        {
            Content = "Check daily after full unlock",
            IsChecked = UpdateNotifications.Enabled,
            IsEnabled = !App.PreviewMode,
            Margin = new Thickness(0, 5, 0, 5)
        };
        check.Click += (_, _) =>
        {
            try
            {
                UpdateNotifications.SetEnabled(check.IsChecked == true);
                if (check.IsChecked == true)
                {
                    nextUpdateCheck = default;
                    MaybeCheckForUpdate();
                }
                else
                {
                    automaticUpdate?.Cancel();
                    pendingUpdate = null;
                }
            }
            catch (Exception ex) when (IsUpdateError(ex))
            {
                check.IsChecked = UpdateNotifications.Enabled;
                ShowError("Could not save the update preference. Check app folder permissions.");
            }
        };
        stack.Children.Add(check);
        var offered = pendingUpdate;
        var update = Button(offered == null ? "Check for updates" : $"Update to {offered.Tag} and restart", () => { });
        update.IsEnabled = !App.PreviewMode;
        Button? move = null;
        if (NeedsVersionedFolder && !App.PreviewMode)
        {
            move = Button($"Rename folder to Sable v{UpdateNotifications.Installed.ToString(3)}", () => { });
            move.Click += async (_, _) => await RunInstaller(move, null, true);
            stack.Children.Add(move);
        }
        stack.Children.Add(status);
        stack.Children.Add(progress);
        stack.Children.Add(update);
        update.Click += async (_, _) =>
        {
            if (busy || !update.IsEnabled || App.PreviewMode) return;
            if (offered is { } release)
            {
                await RunInstaller(update, release, false);
                return;
            }
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(sessionCancellation.Token);
            void Cancel(object sender, RoutedEventArgs args) => cancel.Cancel();
            update.Unloaded += Cancel;
            update.IsEnabled = false;
            try
            {
                update.Content = "Checking for updates…";
                offered = await UpdateNotifications.CheckAsync(cancel.Token);
                if (offered != null) pendingUpdate = offered;
                update.Content = offered == null ? "Up to date · Check again" : $"Update to {offered.Tag} and restart";
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
            catch (Exception ex) when (IsUpdateError(ex)) { update.Content = "Check failed · Retry"; }
            finally
            {
                update.Unloaded -= Cancel;
                update.IsEnabled = true;
            }
        };

        async Task RunInstaller(Button button, UpdateNotifications.Release? release, bool renameOnly)
        {
            if (busy || !vault.IsUnlocked) return;
            update.IsEnabled = false;
            if (move != null) move.IsEnabled = false;
            status.Text = renameOnly ? "Preparing the folder move…" : "Starting the update helper…";
            status.Visibility = Visibility.Visible;
            progress.Visibility = Visibility.Visible;
            progress.IsIndeterminate = true;
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(sessionCancellation.Token);
            void Cancel(object sender, RoutedEventArgs args) => cancel.Cancel();
            button.Unloaded += Cancel;
            Process? installer = null;
            var handedOff = false;
            var cancelName = $@"Local\SableCancel-{Guid.NewGuid():N}";
            using var cancelSignal = new EventWaitHandle(false, EventResetMode.ManualReset, cancelName);
            try
            {
                installer = StartInstaller(release, renameOnly, cancelName);
                using var input = installer.StandardInput;
                var errors = installer.StandardError.ReadToEndAsync();
                while (await installer.StandardOutput.ReadLineAsync(cancel.Token) is { } line)
                {
                    const string prefix = "SABLE_PROGRESS_V1 ";
                    if (line.Length <= 4096 && line.StartsWith(prefix, StringComparison.Ordinal))
                    {
                        using var message = JsonDocument.Parse(line.AsMemory(prefix.Length));
                        var data = message.RootElement;
                        status.Text = data.GetProperty("message").GetString();
                        var received = data.GetProperty("received").GetInt64();
                        var total = data.GetProperty("total").GetInt64();
                        var speed = data.GetProperty("speed").GetInt64();
                        progress.IsIndeterminate = received < 0 || total <= 0;
                        if (!progress.IsIndeterminate)
                        {
                            progress.Value = Math.Clamp((double)received / total, 0, 1);
                            status.Text += $" · {received / 1048576d:F1} / {total / 1048576d:F1} MiB";
                            if (speed > 0) status.Text += $" · {speed / 1048576d:F1} MiB/s";
                        }
                    }
                    else if (line == "SABLE_READY")
                    {
                        if (cancel.IsCancellationRequested || !button.IsLoaded || !IsVisible || busy || !vault.IsUnlocked) return;
                        if (!await PrepareDownloadsForExitAsync()) return;
                        if (cancel.IsCancellationRequested || !button.IsLoaded || !IsVisible || busy || !vault.IsUnlocked)
                        {
                            if (vault.IsUnlocked) SyncDownloadsSession();
                            return;
                        }
                        status.Text = "Restarting Sable…";
                        input.WriteLine("INSTALL");
                        input.Flush();
                        handedOff = true;
                        ExitApp();
                        return;
                    }
                }
                var error = await errors;
                status.Text = error.Contains("release key", StringComparison.OrdinalIgnoreCase)
                    ? "This preview has no release key. Update installation is disabled."
                    : error.Contains("release signature", StringComparison.OrdinalIgnoreCase)
                    ? "Sable could not verify the publisher. The update was blocked."
                    : error.Contains("already exists", StringComparison.OrdinalIgnoreCase)
                    ? "The versioned folder is occupied. Check for another Sable installation."
                    : "Could not prepare the update. Check the network and app folder, then try again.";
                offered = null;
                update.Content = "Check for updates";
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
            catch (Exception ex) when (IsUpdateError(ex))
            {
                status.Text = "Update failed · try again from About Sable.";
                offered = null;
                update.Content = "Check for updates";
            }
            finally
            {
                button.Unloaded -= Cancel;
                if (!handedOff && installer != null)
                {
                    try
                    {
                        cancelSignal.Set();
                        using var settle = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                        await installer.WaitForExitAsync(settle.Token);
                    }
                    catch (OperationCanceledException)
                    {
                        try { if (!installer.HasExited) installer.Kill(entireProcessTree: true); }
                        catch (Exception ex) when (IsUpdateError(ex)) { }
                    }
                    catch (Exception ex) when (IsUpdateError(ex)) { }
                }
                installer?.Dispose();
                progress.Visibility = Visibility.Collapsed;
                update.IsEnabled = true;
                if (move != null) move.IsEnabled = true;
            }
        }
    }

    private static bool IsUpdateError(Exception error) => error is IOException or UnauthorizedAccessException
        or System.Net.Http.HttpRequestException or JsonException or OperationCanceledException or InvalidOperationException
        or System.ComponentModel.Win32Exception or KeyNotFoundException or ArgumentException;

    private static Process StartInstaller(UpdateNotifications.Release? release, bool renameOnly, string cancelName)
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        var script = Path.Combine(folder.FullName, "install.ps1");
        if (!File.Exists(script)) throw new FileNotFoundException("Extract the complete portable package.");
        var powershell = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PowerShell", "7", "pwsh.exe");
        if (!File.Exists(powershell)) powershell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        var start = new ProcessStartInfo(powershell)
        {
            WorkingDirectory = folder.Parent?.FullName ?? throw new IOException("Sable needs a dedicated app folder."),
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        // Match Sable.cmd's process policy while allowing the complete app directory to move.
        start.ArgumentList.Add("-NoProfile");
        start.ArgumentList.Add("-NonInteractive");
        start.ArgumentList.Add("-Command");
        start.ArgumentList.Add("""
            $ErrorActionPreference = 'Stop'
            if (!((Get-ExecutionPolicy -List).ExecutionPolicy -ne 'Undefined')) {
                Set-ExecutionPolicy -Scope Process -ExecutionPolicy RemoteSigned -Force
            }
            & $env:SABLE_UPDATE_SCRIPT -InstallDir $env:SABLE_UPDATE_FOLDER -SableAction $env:SABLE_UPDATE_ACTION
            """);
        start.Environment.Remove("PSModulePath");
        start.Environment["SABLE_UPDATE_SCRIPT"] = script;
        start.Environment["SABLE_UPDATE_FOLDER"] = folder.FullName;
        start.Environment["SABLE_UPDATE_ACTION"] = renameOnly ? "finish-update" : "about-update";
        start.Environment["SABLE_UPDATE_HASH"] = release?.Hash ?? "";
        start.Environment["SABLE_UPDATE_VERSION"] = release?.Build.ToString() ?? "";
        start.Environment["SABLE_UPDATE_PID"] = Environment.ProcessId.ToString();
        start.Environment["SABLE_UPDATE_DATA"] = App.DataDirectory;
        start.Environment["SABLE_UPDATE_CANCEL"] = cancelName;
        return Process.Start(start) ?? throw new IOException("Unable to start Sable's updater.");
    }
}
