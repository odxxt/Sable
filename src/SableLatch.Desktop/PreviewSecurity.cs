#if DEBUG
using System.Windows.Automation;
using System.Windows.Media.Imaging;

namespace SableLatch.Desktop;

public partial class MainWindow
{
    // Drives the real security screens against a disposable vault.
    private async Task PreviewSecurity()
    {
        var output = Path.Combine(App.DataDirectory, "renders"); Directory.CreateDirectory(output); var checks = new List<string>();
        void Check(bool value, string name) { if (!value) throw new InvalidOperationException(name); checks.Add("PASS: " + name); File.WriteAllLines(Path.Combine(output, "checks.txt"), checks); }
        PasswordBox Field(string name) { UpdateLayout(); return Descendants<PasswordBox>(Body).Single(b => AutomationProperties.GetName(b) == name); }
        async Task Submit() { UpdateLayout(); pageSubmit!.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent)); for (var i = 0; i < 100 && busy; i++) await Task.Delay(100); UpdateLayout(); }
        async Task Render(string name)
        {
            await Task.Delay(150); UpdateLayout(); var bitmap = new RenderTargetBitmap(342, 411, 96, 96, PixelFormats.Pbgra32); bitmap.Render(this);
            var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bitmap)); using var stream = File.Create(Path.Combine(output, name + ".png")); png.Save(stream);
        }
        try
        {
            const string password = "Security-fictional-phrase";
            var oldRecovery = Crypto.NewRecoveryKey();
            vault.Create(password, oldRecovery); session.Unlock();
            vault.Mutate(d =>
            {
                d.Settings.Startup = false; d.Settings.FirstEntryTourPending = false; d.QuickUnlock = PinConfiguration.Create("803194");
                d.Items.Add(new() { Label = "Fixture", Payload = System.Text.Json.JsonSerializer.SerializeToElement(new { text = "fictional-value" }) });
            });
            RefreshQuickUnlock();
            ShowRotateRecovery(); await Render("01-replace-recovery-key");
            Field("Current app password").Password = "wrong-fictional-phrase"; await Submit();
            Check(screen == "settings" && vault.IsUnlocked, "A wrong password leaves the recovery key and session unchanged");
            Field("Current app password").Password = password; await Submit();
            Check(screen == "recovery-key", "The replacement screen shows the new key once after re-encryption");
            await Render("02-new-recovery-key");
            ShowList(); UpdateLayout();
            Check(vault.Document!.Items.Single().Field("text") == "fictional-value", "Entries remain available after replacing the key");
            ForceLock("Locked"); UpdateLayout();
            Check(screen == "pin" && quickUnlock?.Available == true, "Quick PIN stays available after replacing the key");
            Descendants<PasswordBox>(Body).Single().Password = "803194"; await Submit();
            Check(vault.IsUnlocked && screen == "list", "The same PIN reopens the re-encrypted vault");
            ShowChangePassword(); await Render("03-change-password");
            Field("Current app password").Password = password;
            Field("New password · at least 15 characters").Password = "password1234"; Field("Confirm new password").Password = "password1234"; await Submit();
            await Render("04-weak-password");
            ForceLock("Locked"); quickUnlock?.Dispose(); quickUnlock = null;
            vault.Unlock(password); Check(vault.IsUnlocked, "A predictable new password is refused and the current one still works");
            vault.Lock();
            var refused = false; try { vault.Recover(oldRecovery, password); } catch (System.Security.Cryptography.CryptographicException) { refused = true; }
            Check(refused, "The replaced recovery key no longer opens the vault");
            vault.Unlock(password); session.Unlock();
            ShowChangePassword(); UpdateLayout();
            const string next = "New-fictional-security-phrase";
            Field("Current app password").Password = password;
            Field("New password · at least 15 characters").Password = next;
            Field("Confirm new password").Password = next;
            LogicalDescendants(Body).OfType<CheckBox>().Single(c => c.Content is TextBlock t && t.Text == "Also replace the recovery key").IsChecked = true;
            await Submit();
            Check(screen == "recovery-key", "Combined password and recovery change opens the new key screen");
            vault.Lock(); vault.Unlock(next);
            Check(vault.Document!.Items.Single().Field("text") == "fictional-value", "New password opens the combined rotation");
            File.WriteAllText(Path.Combine(output, "complete.txt"), "Completed " + checks.Count + " security checks");
        }
        catch (Exception ex) { File.WriteAllText(Path.Combine(output, "preview-error.txt"), ex.ToString()); }
        finally { Application.Current.Shutdown(); }
    }
}
#endif
