using System.Diagnostics;

namespace SableLatch.Desktop;

public partial class MainWindow
{
    private Button CreateUpdateButton()
    {
        UpdateNotifications.Release? offered = null;
        var button = new Button
        {
            Content = "Check for updates",
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 5, 0, 0),
            IsEnabled = !App.PreviewMode
        };
        button.Click += async (_, _) =>
        {
            if (busy || !button.IsEnabled || App.PreviewMode) return;
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(sessionCancellation.Token);
            void Cancel(object sender, RoutedEventArgs args) => cancel.Cancel();
            button.Unloaded += Cancel;
            button.IsEnabled = false;
            button.ToolTip = null;
            try
            {
                if (offered is null)
                {
                    button.Content = "Checking for updates…";
                    offered = await UpdateNotifications.CheckAsync(cancel.Token);
                    button.Content = offered == null ? "Up to date · Check again" : $"Update to {offered.Tag} and restart";
                }
                else
                {
                    button.Content = "Downloading and verifying…";
                    using var installer = StartInstaller(offered);
                    using var input = installer.StandardInput;
                    var errors = installer.StandardError.ReadToEndAsync();
                    while (await installer.StandardOutput.ReadLineAsync(cancel.Token) is { } line)
                    {
                        if (line != "SABLE_READY") continue;
                        if (cancel.IsCancellationRequested || !button.IsLoaded || !IsVisible || busy || !vault.IsUnlocked)
                        {
                            button.Content = "Update paused · Retry";
                            return;
                        }
                        // No await between the final session check and normal vault shutdown.
                        input.WriteLine("INSTALL");
                        input.Flush();
                        ExitApp();
                        return;
                    }
                    await errors;
                    throw new IOException("The installer could not prepare the update.");
                }
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
                or System.Net.Http.HttpRequestException or System.Text.Json.JsonException or OperationCanceledException
                or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                button.Content = offered == null ? "Check failed · Retry" : "Update failed · Check again";
                button.ToolTip = "Check your GitHub connection and folder permissions, or run Sable.cmd update after exiting.";
                offered = null;
            }
            finally
            {
                button.Unloaded -= Cancel;
                button.IsEnabled = true;
            }
        };
        return button;
    }

    private static Process StartInstaller(UpdateNotifications.Release release)
    {
        var folder = AppContext.BaseDirectory;
        if (!File.Exists(Path.Combine(folder, "Sable.cmd")) || !File.Exists(Path.Combine(folder, "install.ps1")))
            throw new FileNotFoundException("Extract the complete portable package.");
        var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"))
        {
            WorkingDirectory = folder,
            Arguments = @"/d /c .\Sable.cmd about-update",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        info.Environment["SABLE_UPDATE_HASH"] = release.Hash;
        info.Environment["SABLE_UPDATE_PID"] = Environment.ProcessId.ToString();
        info.Environment["SABLE_UPDATE_DATA"] = App.DataDirectory;
        return Process.Start(info) ?? throw new IOException("Unable to start Sable's updater.");
    }
}
