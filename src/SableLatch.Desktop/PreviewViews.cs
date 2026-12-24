#if DEBUG
using System.Text.Json;
using System.Windows.Media.Imaging;
#endif

namespace SableLatch.Desktop;

#if DEBUG
internal sealed class PreviewDeviceProtector : IDeviceProtector
{
    private readonly byte[] key = Crypto.Random();
    public byte[] Protect(byte[] bytes) => Codec.Encode(Crypto.Seal(key, bytes, "disposable-preview"));
    public byte[] Unprotect(byte[] bytes) => Crypto.Open(key, Codec.Decode<SealedBox>(bytes), "disposable-preview");
}
internal sealed class PreviewClipboard : IClipboardService
{
    public string LastText { get; private set; } = "";
    public bool LastSensitive { get; private set; }
    public void Copy(CopyValue value, Preferences settings) { LastText = System.Text.Encoding.UTF8.GetString(value.Data); LastSensitive = value.Sensitive; }
    public void ClearOwned() => LastText = "";
    public void Dispose() => ClearOwned();
}
#endif

public partial class MainWindow
{
    public async void ShowPreview()
    {
#if DEBUG
        if (Environment.GetCommandLineArgs().Contains("--preview-polish")) { await PreviewPolish(); return; }
        if (Environment.GetCommandLineArgs().Contains("--preview-security")) { await PreviewSecurity(); return; }
        if (Environment.GetCommandLineArgs().Contains("--preview-navigation")) { await PreviewNavigation(); return; }
        if (Environment.GetCommandLineArgs().Contains("--preview-network-typing")) { await PreviewNetworkTyping(); return; }
        if (Environment.GetCommandLineArgs().Contains("--preview-network-profile")) { await PreviewNetworkProfile(); return; }
        if (Environment.GetCommandLineArgs().Contains("--preview-type")) { await PreviewType(); return; }
        if (Environment.GetCommandLineArgs().Contains("--preview-starters")) { await PreviewStarters(); return; }
        if (Environment.GetCommandLineArgs().Contains("--preview-refine")) { await PreviewRefine(); return; }
        if (Environment.GetCommandLineArgs().Contains("--preview-v91")) { await PreviewV91(); return; }
        try
        {
            if (vault.Exists) throw new InvalidOperationException("Preview requires an empty, disposable data directory.");
            var output = Path.Combine(App.DataDirectory, "renders"); Directory.CreateDirectory(output);
            var checks = new List<string>();
            void CheckView(bool condition, string name) { if (!condition) throw new InvalidOperationException(name); checks.Add("PASS: " + name); }
            bool PressEnter(UIElement? target = null)
            {
                UpdateLayout();
                target ??= (UIElement?)Descendants<PasswordBox>(Body).LastOrDefault(b => b.IsVisible) ?? Descendants<TextBox>(Body).LastOrDefault(b => b.IsVisible) ?? (UIElement)Body;
                var key = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(this), Environment.TickCount, Key.Enter) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                target.RaiseEvent(key); return key.Handled;
            }
            ShowUnlock(); await Render("01-setup");
            CheckView(Native.GetWindowDisplayAffinity(handle, out var mainAffinity) && mainAffinity == CaptureProtection.RequestedAffinity, "Windows confirms capture exclusion on the main panel HWND");
            CheckView(AllowsTransparency == CaptureProtection.AllowTransparentWindows, "Panel uses the OS-appropriate transparency mode before creating its native window");
            CheckView(((SolidColorBrush)FindResource("Surface")).Color.A == 242 && ThemeCatalog.All().All(t => t.Surface.StartsWith("#F2", StringComparison.OrdinalIgnoreCase)), "Default and bundled themes use approximately 95 percent background opacity");
            CheckView(Descendants<Button>(Body).Any(b => b.Content as string == "Restore from backup") && Descendants<Button>(Body).Any(b => b.Content as string == "Create your vault  →") && !Descendants<Button>(Body).Any(b => b.Content as string == "Import an encrypted export  →"), "Welcome focuses on create and restore; import remains in settings");
            var setupDraft = new SetupDraft(); ShowSetupPassword(setupDraft); UpdateLayout();
            foreach (var input in Descendants<PasswordBox>(Body)) input.Password = "Setup-only-passphrase-2026";
            CheckView(PressEnter(), "Enter invokes the setup Next action");
            await Render("22-recovery-hidden");
            CheckView(screen == "recovery-key" && Descendants<TextBox>(Body).All(b => !b.IsVisible && b.Text.Length == 0), "Recovery key starts hidden without plaintext in the textbox");
            CheckView(Descendants<ScrollViewer>(Body).First().ScrollableHeight == 0, "Recovery key step fits without scrolling");
            Descendants<Button>(Body).Single(b => b.Content as string == "Reveal key").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            await Render("23-recovery-revealed");
            CheckView(Descendants<TextBox>(Body).Any(b => b.IsVisible && b.Text == setupDraft.Recovery), "Recovery key is revealed only on request");
            var copyKeyButton = Descendants<Button>(Body).Single(b => b.Content as string == "Copy key");
            copyKeyButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            CheckView(copyKeyButton.Content is TextBlock { Text: "✓ Copied", Foreground: SolidColorBrush copiedInk } && copiedInk.Color.G > copiedInk.Color.R, "Recovery copy shows muted green confirmation");
            await Render("28-recovery-copied");
            GoBack(); UpdateLayout(); CheckView(Descendants<PasswordBox>(Body).All(b => b.Password == "Setup-only-passphrase-2026"), "Setup Back preserves the password draft");
            GoBack(); CheckView(screen == "setup" && !vault.Exists, "Setup Back reaches welcome without creating a vault");
            ShowSetupPassword(new SetupDraft()); UpdateLayout();
            foreach (var input in Descendants<PasswordBox>(Body)) input.Password = "Preview-only-passphrase-2026";
            await Render("26-setup-password");
            CheckView(PressEnter(), "Enter invokes the setup Next action");
            UpdateLayout(); Descendants<CheckBox>(Body).Single().IsChecked = true;
            CheckView(PressEnter(), "Enter invokes the setup Next action");
            await Render("27-setup-pin");
            CheckView(screen == "setup" && !vault.Exists, "Setup does not create files before its final step");
            GoBack(); UpdateLayout();
            CheckView(screen == "recovery-key" && Descendants<TextBox>(Body).All(b => !b.IsVisible), "PIN setup Back returns to the hidden recovery step");
            Descendants<CheckBox>(Body).Single().IsChecked = true;
            CheckView(PressEnter(), "Enter invokes the setup Next action");
            UpdateLayout(); foreach (var input in Descendants<PasswordBox>(Body)) input.Password = "803194";
            CheckView(PressEnter(), "Enter completes vault setup from the PIN step");
            for (var wait = 0; wait < 100 && busy; wait++) await Task.Delay(100);
            await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            CheckView(vault.IsUnlocked && screen == "onboarding-ready" && vault.Document!.QuickUnlock is not null && FirstEntryTour && vault.Document.Items.Count == 0, "Setup creates the vault before inviting a first real entry");
            await Render("84-setup-ready"); PressEnter();
            await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle); UpdateLayout();
            var tourCreate = Descendants<Button>(Body).Single(b => System.Windows.Automation.AutomationProperties.GetName(b) == "Create entry or folder");
            CheckView(screen == "list" && firstEntryTip?.PlacementTarget == tourCreate, "Guide highlights the real plus control");
            await Render("85-tour-plus");
            await Render("87-tour-tooltip", firstEntryTip!);
            Hide(); CheckView(firstEntryTip is null, "Hiding the panel closes its onboarding tooltip"); OpenPanel();
            await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            CheckView(firstEntryTip?.PlacementTarget == tourCreate, "Reopening the panel resumes its real-control guide");
            tourCreate.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle); UpdateLayout();
            var tourNew = tourCreate.ContextMenu.Items.OfType<MenuItem>().Single(m => m.Header as string == "New entry");
            CheckView(tourCreate.ContextMenu.IsOpen && firstEntryTip?.PlacementTarget == tourNew, "Guide highlights New entry in the real menu");
            await Render("86-tour-menu", tourCreate.ContextMenu);
            CheckView(!CaptureProtection.HasFailure, "Guided onboarding tooltips request native capture protection");
            tourCreate.ContextMenu.IsOpen = false; tourNew.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle); UpdateLayout();
            var tourLabel = Descendants<TextBox>(Body).Single(b => System.Windows.Automation.AutomationProperties.GetName(b) == "Label");
            CheckView(screen == "editor" && firstEntryTip?.PlacementTarget == tourLabel, "Guide uses the normal Secret editor and prompts for a label");
            PressEnter(); CheckView(vault.Document!.Items.Count == 0 && FirstEntryTour, "Invalid first-entry submission leaves the guide pending");
            tourLabel.Text = "My first secret";
            var tourValue = Descendants<MaskedSecretBox>(Body).Single();
            CheckView(firstEntryTip?.PlacementTarget == tourValue, "After a label the guide highlights the value field");
            tourValue.Password = "onboarding-value-canary";
            CheckView(firstEntryTip?.PlacementTarget == pageSubmit && FindParent<ScrollViewer>(pageSubmit!) is null, "A completed first entry highlights the fixed Save button");
            await Render("83-first-secret"); var firstSaveEntered = PressEnter();
            CheckView(screen == "list" && !FirstEntryTour && firstEntryTip is null && vault.Document.Items.Single().Field("text") == "onboarding-value-canary", $"Saving the real first entry completes and dismisses the guide (entered={firstSaveEntered}, screen={screen}, count={vault.Document.Items.Count}, context={contextOpen}, modal={modalDepth}, status={Status.Text})");
            UpdateLayout(); var firstCopy = Descendants<Button>(entryList!).First(b => b.Tag as string == "copy");
            RowClick(entryList!, new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent, firstCopy)); await Task.Delay(800); OpenPanel();
            CheckView(((PreviewClipboard)clipboard).LastText == "onboarding-value-canary" && ((PreviewClipboard)clipboard).LastSensitive, "First-entry copy transfers its real value through the protected clipboard path");
            vault.Mutate(d => d.Settings.FirstEntryTourPending = true); ShowSetupReady(); UpdateLayout();
            Descendants<Button>(Body).Single(b => b.Content as string == "Skip").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            CheckView(screen == "list" && !FirstEntryTour && vault.Document.Items.Count == 1, "Skip finishes the guide without removing an existing entry");
            vault.Mutate(d => d.Items.Clear());
            vault.Mutate(d =>
            {
                d.Settings.Startup = false;
                d.Folders.Add(new() { Name = "Work", Order = 0 }); d.Folders.Add(new() { Name = "Personal", Order = 1 }); d.Folders.Add(new() { Name = "Ideas", Order = 2 });
                d.Items.Add(new() { Label = "Email address", Payload = JsonSerializer.SerializeToElement(new { text = "hello@example.com" }), Order = 0 });
                d.Items.Add(new() { Label = "GitHub", ContentType = "sable.login", IsSensitive = true, Payload = JsonSerializer.SerializeToElement(new { username = "sable-demo", password = "fictional-demo-secret" }), Order = 1 });
                d.Items.Add(new() { Label = "Wi-Fi password", ContentType = "sable.secret", IsSensitive = true, Payload = JsonSerializer.SerializeToElement(new { text = "fictional-wifi-secret" }), Order = 2 });
                d.Items.Add(new() { Label = "A thought for later", Payload = JsonSerializer.SerializeToElement(new { text = "Make space for the things worth keeping.\nOne small idea at a time." }), Order = 3 });
                d.Items.Add(new() { Label = "Meeting link", Payload = JsonSerializer.SerializeToElement(new { text = "https://example.com/meet" }), Order = 4 });
            });
            session.Unlock(); ShowList(); await Render("02-vault");
            if (Environment.GetCommandLineArgs().Contains("--preview-features"))
            {
                vault.Mutate(d => d.Folders.AddRange([new() { Name = "Servers", Order = 3 }, new() { Name = "Personal", Order = 4 }, new() { Name = "Archive", Order = 5 }]));
                await CheckSableFeatures(CheckView, Render);
                File.WriteAllLines(Path.Combine(output, "interaction-checks.txt"), checks);
                File.WriteAllText(Path.Combine(output, "complete.txt"), "complete: focused onboarding and Sable 0.9 interaction checks");
                return;
            }
            CheckView(!Descendants<Button>(Body).Any(b => b.Content as string == "All items"), "All items is a plain label with no button hover");
            CheckView(BrandTitle.Effect is System.Windows.Media.Effects.DropShadowEffect shadow && shadow.ShadowDepth == 1, "Text has a subtle contrast shadow");
            Left = SystemParameters.WorkArea.Left + 90; Top = SystemParameters.WorkArea.Top + 80; ResetWindowPosition();
            CheckView(Math.Abs(Left - Math.Max(SystemParameters.WorkArea.Left, SystemParameters.WorkArea.Right - Width - 18)) < 1 && Math.Abs(Top - Math.Max(SystemParameters.WorkArea.Top, SystemParameters.WorkArea.Bottom - Height - 18)) < 1, "Position reset returns to the default bottom-right placement");
            CheckView(!searchVisible && Descendants<TextBox>(Body).All(b => !b.IsVisible), "Search is hidden by default");
            CheckView(Status.Visibility == Visibility.Collapsed, "No permanent footer text");
            CheckView(Descendants<ListBoxItem>(entryList!).First().ActualHeight == 56 && Math.Abs(Height - 411) < 1, "Rows retain their size inside the fixed window");
            CheckView(!Descendants<Button>(Body).Any(b => b.Content as string == "＋  Add entry"), "The redundant bottom Add entry button is removed");
            var createButton = Descendants<Button>(Body).Single(b => System.Windows.Automation.AutomationProperties.GetName(b) == "Create entry or folder");
            createButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            CheckView(createButton.ContextMenu.IsOpen && createButton.ContextMenu.Items.OfType<MenuItem>().Select(m => m.Header as string).SequenceEqual(new[] { "New entry", "New folder" }), "Top plus opens the compact entry/folder menu");
            await Render("69-create-menu", createButton.ContextMenu);
            createButton.ContextMenu.IsOpen = false;
            CheckView((Native.GetWindowLongPtr(handle, -20).ToInt64() & 0x80) != 0, "Unpinned window has the native Alt+Tab exclusion style");
            TogglePin(this, new RoutedEventArgs());
            CheckView((Native.GetWindowLongPtr(handle, -20).ToInt64() & 0x40080) == 0x40000, "Pinned window has the native Alt+Tab inclusion style");
            TogglePin(this, new RoutedEventArgs());
            PinButton.Focus(); TogglePin(this, new RoutedEventArgs()); TogglePin(this, new RoutedEventArgs());
            CheckView(!session.IsPinned && PinButton.Background is SolidColorBrush inactive && inactive.Color.A == 0, "Unpin removes active background even while focused");
            ShowSettings(); ShowSecuritySettings(); GoBack(); UpdateLayout();
            var backPosition = Descendants<Button>(Body).Single(b => b.Content as string == "‹  Back").TranslatePoint(new Point(), Body).Y;
            ShowClipboardSettings(); UpdateLayout();
            CheckView(Descendants<Button>(Body).Single(b => b.Content as string == "‹  Back").TranslatePoint(new Point(), Body).Y == backPosition, "Settings Back remains at the same position across subsections");
            GoBack(); UpdateLayout();
            CheckView(Descendants<Button>(Body).Any(b => b.Content as string == "Security & locking  ›"), "Settings subsection Back returns to settings");
            GoBack(); UpdateLayout(); CheckView(screen == "list", "Settings root Back returns to entries");
            ShowSecuritySettings(); ShowChangePassword(); GoBack(); UpdateLayout();
            CheckView(Descendants<Button>(Body).Any(b => b.Content as string == "Change app password"), "Nested security Back returns to security settings");
            ShowList(); await Render("17-compact-list");
            var loginRow = entryList!.Items.Cast<RowModel>().Single(r => r.Item.ContentType == "sable.login");
            entryList.ScrollIntoView(loginRow); UpdateLayout();
            var loginContainer = (ListBoxItem)entryList.ItemContainerGenerator.ContainerFromItem(loginRow);
            var loginCopy = Descendants<Button>(loginContainer).Single(b => b.Tag as string == "copy");
            loginCopy.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            await Task.Delay(280);
            CheckView(((PreviewClipboard)clipboard).LastText == "sable-demo" && pendingLogin == loginRow.Item.Id && holdForPassword && Topmost && IsVisible && screen == "list", "First login click copies username, stays on list and holds topmost without pinning");
            await Render("09-username-copied");
            loginCopy.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            await Task.Delay(280);
            CheckView(((PreviewClipboard)clipboard).LastText == "fictional-demo-secret" && pendingLogin is null && !holdForPassword && !Topmost && !IsVisible, "Second login click copies password and hides the unpinned panel");
            Show(); session.IsPinned = true; Topmost = true; ShowList(); UpdateLayout();
            loginRow = entryList!.Items.Cast<RowModel>().Single(r => r.Item.ContentType == "sable.login");
            entryList.ScrollIntoView(loginRow); UpdateLayout();
            loginContainer = (ListBoxItem)entryList.ItemContainerGenerator.ContainerFromItem(loginRow);
            loginCopy = Descendants<Button>(loginContainer).Single(b => b.Tag as string == "copy");
            await CopyEntry(loginRow.Item, "Username", loginCopy); await CopyEntry(loginRow.Item, "Password", loginCopy);
            CheckView(IsVisible && Topmost && session.IsPinned, "Pinned login remains open after password copy");
            session.IsPinned = false; Topmost = false;
            ArmDelete(loginRow); UpdateLayout(); await Render("10-delete-confirmation");
            var deleteConfirm = Descendants<Button>(loginContainer).Single(b => b.Tag as string == "confirm-delete");
            var deleteCancel = Descendants<Button>(loginContainer).Single(b => b.Tag as string == "cancel-delete");
            CheckView(vault.Document!.Items.Any(i => i.Id == loginRow.Item.Id) && deleteConfirm.IsVisible && deleteCancel.IsVisible && !loginCopy.IsVisible, "Arming deletion shows an inline confirmation without copying or removing the entry");
            var confirmOrigin = deleteConfirm.TranslatePoint(new Point(), loginContainer);
            CheckView(Math.Abs(confirmOrigin.X + deleteConfirm.ActualWidth / 2 - loginContainer.ActualWidth / 2) < 1 && Math.Abs(confirmOrigin.Y + deleteConfirm.ActualHeight / 2 - loginContainer.ActualHeight / 2) < 1 && loginContainer.ActualHeight == 56, "Delete confirmation is centered horizontally and vertically in the unchanged row");
            deleteCancel.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent)); UpdateLayout();
            CheckView(armedDelete is null && loginCopy.IsVisible && vault.Document.Items.Single(i => i.Id == loginRow.Item.Id).DeletedAt is null, "Cancel restores the row without deleting the entry");
            ArmDelete(loginRow); UpdateLayout();
            var escapeDelete = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(this), Environment.TickCount, Key.Escape) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            entryList!.RaiseEvent(escapeDelete); UpdateLayout();
            CheckView(escapeDelete.Handled && armedDelete is null && loginCopy.IsVisible, "Escape dismisses inline deletion safely");
            ArmDelete(loginRow); UpdateLayout();
            Descendants<Button>(loginContainer).Single(b => b.Tag as string == "confirm-delete").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            CheckView(vault.Document!.Items.Single(i => i.Id == loginRow.Item.Id).DeletedAt is not null, "DELETE confirmation sends a secret login to encrypted trash");
            vault.Mutate(d => d.Items.Single(i => i.Id == loginRow.Item.Id).DeletedAt = null);
            ShowEditor(vault.Document!.Items.First(i => i.ContentType == "sable.login")); await Render("03-login-editor");
            var save = Descendants<Button>(Body).Single(b => b.Content as string == "Save entry");
            var savePosition = save.TranslatePoint(new Point(), Body).Y;
            CheckView(save.IsVisible && FindParent<ScrollViewer>(save) is null && savePosition + save.ActualHeight <= Body.ActualHeight + 1, "Editor Save is always visible outside the scrolling form");
            ShowEditor(null, "sable.secret"); UpdateLayout();
            CheckView(!Descendants<RadioButton>(Body).Any(b => b.Content as string == "Text") && Descendants<RadioButton>(Body).Any(b => b.Content as string == "Secret" && b.IsChecked == true), "Secret is selected by default and Text is absent from entry choices");
            CheckView(Descendants<Button>(Body).Single(b => b.Content as string == "Save entry").TranslatePoint(new Point(), Body).Y == savePosition, "Save position is consistent between login and text editors");
            ShowSettings(); await Render("04-settings");
            ShowClipboardSettings(); await Render("05-clipboard-settings");
            ShowList(); await Render("06-rearrange");
            UpdateLayout();
            var itemBefore = vault.Document!.Items.Where(i => i.DeletedAt is null && i.FolderId == folder).OrderBy(i => i.Order).Select(i => i.Id).ToArray();
            var dropTarget = (ListBoxItem)entryList!.ItemContainerGenerator.ContainerFromIndex(2);
            var location = dropTarget.TranslatePoint(new Point(10, dropTarget.ActualHeight - 1), entryList);
            UpdateDropPoint(location); UpdateLayout();
            CheckView(insertionMarker is not null && insertionIndex == 3, "Drag shows an insertion marker after the lower half of the target row");
            await Render("11-insertion-marker"); PlaceRow(itemBefore[0], insertionIndex); ClearDropMarker();
            var itemAfter = vault.Document!.Items.Where(i => i.DeletedAt is null && i.FolderId == folder).OrderBy(i => i.Order).Select(i => i.Id).ToArray();
            CheckView(itemAfter[2] == itemBefore[0] && itemAfter[0] == itemBefore[1], "Drop inserts at the displayed position");
            ShowRecover(); await Render("07-recovery");
            ShowList();
            var secretCanaries = new[] { "fictional-demo-secret", "fictional-wifi-secret" };
            var labels = Descendants<TextBlock>(this).Select(x => x.Text).Concat(Descendants<TextBox>(this).Select(x => x.Text)).ToArray();
            if (labels.Any(x => secretCanaries.Any(x.Contains))) throw new InvalidOperationException("Secret leaked in list rendering.");
            ShowEditor(null, "sable.secret"); UpdateLayout();
            var fields = Descendants<TextBox>(Body).ToList();
            fields.Single(x => System.Windows.Automation.AutomationProperties.GetName(x) == "Label").Text = "View-save fixture";
            ((MaskedSecretBox)fields.Single(x => System.Windows.Automation.AutomationProperties.GetName(x) == "Secret value")).Password = "First line\nSecond line";
            await Render("12-new-entry");
            CheckView(!Descendants<ComboBox>(Body).Any(c => c.IsVisible), "New entry uses type buttons instead of a dropdown");
            ShowEditor(null, "sable.login"); UpdateLayout();
            CheckView(Descendants<TextBox>(Body).Single(x => System.Windows.Automation.AutomationProperties.GetName(x) == "Label").Text == "View-save fixture", "Switching from text to login preserves the entry name");
            CheckView(Descendants<RadioButton>(Body).Single(r => r.IsChecked == true && r.GroupName.StartsWith("entry-type-")).Content as string == "Login", "Exactly the selected entry type is marked active");
            ShowEditor(null, "sable.secret"); UpdateLayout();
            CheckView(Descendants<TextBox>(Body).Single(x => System.Windows.Automation.AutomationProperties.GetName(x) == "Label").Text == "View-save fixture", "Switching to secret preserves the entry name");
            ShowEditor(null, "sable.secret"); UpdateLayout();
            CheckView(Descendants<MaskedSecretBox>(Body).Single(x => System.Windows.Automation.AutomationProperties.GetName(x) == "Secret value").Password == "First line\nSecond line", "Switching entry types preserves unfinished drafts");
            CheckView(PressEnter(), "Enter saves a multiline entry through the shared page action");
            if (!vault.Document!.Items.Any(i => i.Label == "View-save fixture" && i.Field("text") == "First line\nSecond line")) throw new InvalidOperationException("View save did not persist the multiline entry.");
            search = "View-save fixture"; ShowList();
            if (entryList!.Items.Count != 1) throw new InvalidOperationException("Search did not filter the list.");
            search = "";
            vault.Mutate(d => d.Settings.DisabledModules.Add("sable.secret")); ShowList();
            if (entryList!.Items.Cast<RowModel>().Any(r => r.Item.ContentType == "sable.secret" && r.Available)) throw new InvalidOperationException("Disabled module remained available.");
            vault.Mutate(d => d.Settings.DisabledModules.Clear());
            ShowAppearanceSettings(); UpdateLayout(); await Render("13-shortcut-recorder");
            CheckView(Descendants<Button>(Body).Any(b => b.ToolTip as string == "Record a shortcut") && !Descendants<TextBox>(Body).Any(), "Shortcut setting uses a record control");
            var recorder = Descendants<Button>(Body).Single(b => b.ToolTip as string == "Record a shortcut");
            recorder.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            CheckView(recordingShortcut && recorder.Content as string == "Press keys…", "Shortcut recorder enters capture mode");
            Descendants<Button>(Body).Single(b => b.Content as string == "Restore default").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            CheckView(!recordingShortcut && recorder.Content as string == "Ctrl+Alt+Space", "Restore default resets the shortcut capture control");
            vault.Mutate(d => d.QuickUnlock = PinConfiguration.Create("803194")); RefreshQuickUnlock();
            ShowList();
            TogglePin(this, new RoutedEventArgs());
            if (!session.IsPinned || !Topmost) throw new InvalidOperationException("Pin failed.");
            ForceLock("Locked"); await Render("08-locked");
            if (vault.Document is not null || entryList is not null || session.IsUnlocked) throw new InvalidOperationException("Lock retained active document or list references.");
            CheckView(screen == "pin" && quickUnlock?.Available == true, "Lock retains only a PIN ticket and shows typed PIN input");
            Activate(); FocusLockInput(); await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            CheckView(Descendants<PasswordBox>(Body).Single().IsKeyboardFocused, "Locking an active panel focuses the PIN immediately");
            Hide(); ToggleVisibility(); await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            CheckView(Descendants<PasswordBox>(Body).Single().IsKeyboardFocused, "Opening a locked panel through the shortcut path restores PIN keyboard focus");
            pageSubmit!.Focus(); ToggleVisibility(); await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            CheckView(IsVisible && Descendants<PasswordBox>(Body).Single().IsKeyboardFocused, "Shortcut on an already visible locked panel focuses the PIN instead of hiding");
            CheckView(!Descendants<System.Windows.Controls.Primitives.UniformGrid>(Body).Any() && !Descendants<Button>(Body).Any(b => b.Content as string == "Number pad"), "PIN screen has no number pad");
            var centered = Descendants<StackPanel>(Body).First();
            CheckView(centered.VerticalAlignment == VerticalAlignment.Center && Descendants<TextBlock>(Body).Any(t => t.Text == "Locked"), "Locked screen is centered and explicitly marked locked");
            CheckView(Descendants<PasswordBox>(Body).Single().Background is SolidColorBrush bare && bare.Color.A == 0, "PIN input has no filled box");
            await Render("14-centered-pin");
            Descendants<PasswordBox>(Body).Single().Password = "803194";
            PressEnter();
            for (var attempt = 0; attempt < 100 && (busy || !vault.IsUnlocked); attempt++) await Task.Delay(100);
            CheckView(vault.IsUnlocked && screen == "list" && session.IsUnlocked, "PIN unlock reopens the actual list after system-style locking");
            ShowPinSetup(true); await Render("15-pin-settings");
            var invalidField = Descendants<PasswordBox>(Body).First();
            RejectInput(invalidField, "Test invalid input");
            CheckView(invalidField.RenderTransform is TranslateTransform && invalidField.Background is SolidColorBrush brush && brush.Color.R > brush.Color.G, "Invalid input gets a shake transform and red feedback");
            await Render("16-invalid-input");
            var pinFields = Descendants<PasswordBox>(Body).ToList();
            pinFields.Single(b => System.Windows.Automation.AutomationProperties.GetName(b) == "Current app password").Password = "Preview-only-passphrase-2026";
            pinFields.Single(b => System.Windows.Automation.AutomationProperties.GetName(b) == "PIN · 6–12 digits").Password = "629017";
            pinFields.Single(b => System.Windows.Automation.AutomationProperties.GetName(b) == "Confirm PIN").Password = "629017";
            CheckView(PressEnter(), "Enter invokes Save PIN from the confirmation field");
            for (var attempt = 0; attempt < 100 && busy; attempt++) await Task.Delay(100);
            CheckView(screen == "list" && quickUnlock?.Available == true, "PIN settings save succeeds after full-password verification");
            ForceLock("Locked");
            await Task.Run(() => vault.UnlockWithPin("629017", quickUnlock!)); OnUnlocked(false);
            CheckView(vault.IsUnlocked && screen == "list", "New PIN from the settings form unlocks successfully");
            ForceLock("Locked");
            for (var wrong = 1; wrong <= 5; wrong++)
            {
                UpdateLayout();
                nextUnlockAttempt = default; // Skip only wall-clock delay; exercise actual handler and core attempt budget.
                Descendants<PasswordBox>(Body).Single().Password = "0000";
                PressEnter();
                var activePin = Descendants<PasswordBox>(Body).Single();
                CheckView(pinAttemptRunning && !activePin.IsEnabled, "PIN input is disabled synchronously when a submission starts");
                for (var burst = 0; burst < 10; burst++)
                {
                    activePin.Password = "0000";
                    PressEnter();
                }
                for (var wait = 0; wait < 100 && busy; wait++) await Task.Delay(100);
                await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                if (wrong < 5)
                {
                    CheckView(quickUnlock!.AttemptsRemaining == 5 - wrong && !vault.IsUnlocked, $"PIN failure {wrong} consumes exactly one attempt");
                    var text = Descendants<TextBlock>(Body).Select(t => t.Text).ToArray();
                    CheckView(!text.Any(t => t.Contains("6–12")) && (wrong == 1 ? !text.Any(t => t.Contains("left")) : text.Any(t => t == $"{5 - wrong} {(wrong == 4 ? "attempt" : "attempts")} left")), $"PIN failure {wrong} shows only the requested remaining-attempt hint");
                    PressEnter();
                    CheckView(quickUnlock.AttemptsRemaining == 5 - wrong, "Cooldown blocks rapid retries without changing the attempt budget");
                    if (wrong == 2) await Render("18-three-attempts");
                    for (var wait = 0; wait < 100 && pinAttemptRunning; wait++) await Task.Delay(50);
                    CheckView(activePin.Password.Length == 0 && activePin.IsEnabled, "PIN feedback finishes with an empty input before the next attempt");
                    ShowUnlock();
                }
            }
            CheckView(quickUnlock is null && screen == "unlock" && !vault.IsUnlocked, $"Fifth failed PIN requires the full password (screen={screen}, ticket={quickUnlock?.Available}, remaining={quickUnlock?.AttemptsRemaining}, unlocked={vault.IsUnlocked}, busy={busy})");
            await Render("19-password-required");
            CheckView(screen == "unlock", "Without a live process ticket the full password is required");
            await Task.Run(() => vault.Unlock("Preview-only-passphrase-2026")); OnUnlocked();
            var savedMetadata = vault.Document!.Items.Single(i => i.Label == "View-save fixture");
            CheckView(savedMetadata.CreatedAt is not null && savedMetadata.UpdatedAt is not null, "New entries persist creation and modification timestamps");
            CheckView(audit.Read().Any(r => r.Event == AuditEvent.PinExhausted), "PIN exhaustion is recorded in protected audit history");
            File.WriteAllText(Path.Combine(output, "audit-preview.html"), AuditReport.Build(vault.Document!, audit.Read()));
            ShowAudit(); await Render("20-audit-export");
            ShowMove(vault.Document!.Items.First()); await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle); UpdateLayout();
            CheckView(Descendants<ComboBox>(Body).Single().IsDropDownOpen, "Move to folder opens its choices immediately");
            Descendants<ComboBox>(Body).Single().IsDropDownOpen = false;
            ShowExport(); await Render("24-export");
            ShowRestore(); await Render("25-restore");
            ShowClipboardSettings(); UpdateLayout();
            var secondsInput = Descendants<TextBox>(Body).Single(); var originalSeconds = vault.Document!.Settings.ClipboardSeconds;
            secondsInput.Text = (originalSeconds + 1).ToString();
            var copyingSave = Descendants<Button>(Body).Single(b => b.Content as string == "Save copying settings");
            var copyingSaveY = copyingSave.TranslatePoint(new Point(), Body).Y;
            GoBack(); UpdateLayout();
            CheckView(ReferenceEquals(copyingSave, settingsSave) && discardArmed && draftHint!.IsVisible && copyingSave.RenderTransform is TranslateTransform, "First Back on changed settings stays and shakes Save with a discard hint");
            await Render("29-unsaved-settings");
            CheckView(Math.Abs(copyingSave.TranslatePoint(new Point(), Body).Y - copyingSaveY) <= 1 && FindParent<ScrollViewer>(copyingSave) is null, $"Settings Save stays fixed while the unsaved prompt appears (before={copyingSaveY}, after={copyingSave.TranslatePoint(new Point(), Body).Y})");
            await Render("29-unsaved-settings");
            secondsInput.Text = (originalSeconds + 2).ToString();
            CheckView(!discardArmed, "Further editing resets the discard confirmation");
            GoBack(); GoBack(); UpdateLayout();
            CheckView(vault.Document.Settings.ClipboardSeconds == originalSeconds && Descendants<Button>(Body).Any(b => b.Content as string == "Security & locking  ›"), "Second Back discards only unsaved settings and returns normally");
            ShowClipboardSettings(); UpdateLayout(); secondsInput = Descendants<TextBox>(Body).Single();
            secondsInput.Text = (originalSeconds + 1).ToString(); secondsInput.Text = originalSeconds.ToString(); GoBack(); UpdateLayout();
            CheckView(Descendants<Button>(Body).Any(b => b.Content as string == "Security & locking  ›"), "Reverting a setting does not trigger a false unsaved warning");
            ShowClipboardSettings(); UpdateLayout();
            Descendants<TextBox>(Body).Single().Text = (originalSeconds + 1).ToString();
            CheckView(PressEnter() && vault.Document.Settings.ClipboardSeconds == originalSeconds + 1, "Enter saves settings through the fixed footer action");
            vault.Mutate(d => d.Settings.ClipboardSeconds = originalSeconds);
            ShowList(); var revisionBeforeEnter = vault.Document.Revision;
            CheckView(!PressEnter(Body) && vault.Document.Revision == revisionBeforeEnter, "Leaving a form clears its Enter action instead of resubmitting an old page");
            ShowFolderEditor(vault.Document.Folders.First()); UpdateLayout();
            var iconOptions = Descendants<System.Windows.Controls.Primitives.UniformGrid>(Body).Single();
            CheckView(iconOptions.Visibility == Visibility.Collapsed, "Folder customization is initially collapsed");
            Descendants<Button>(Body).Single(b => b.Content as string == "Customize").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            CheckView(iconOptions.Visibility == Visibility.Visible && Descendants<TextBox>(Body).Single().Text == "Work", "Folder customization expands in the existing page without losing its name");
            Descendants<Button>(Body).Single(b => System.Windows.Automation.AutomationProperties.GetName(b) == "Work icon").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            await Render("30-folder-customize");
            Descendants<Button>(Body).Single(b => b.Content as string == "Save folder").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            CheckView(vault.Document.Folders.First().Icon == "work", "Selected folder icon is saved in the encrypted document");
            ShowBackupSettings(); await Render("31-scroll-top");
            var scroll = Descendants<ScrollViewer>(Body).First();
            var layer = System.Windows.Documents.AdornerLayer.GetAdornerLayer(scroll);
            var edge = layer.GetAdorners(scroll).OfType<ScrollEdgeOverlay>().Single();
            CheckView(scroll.ScrollableHeight > 0 && !edge.HasAbove && edge.HasBelow, "Scrollable settings show only the lower cue at the top");
            var scrollbar = Descendants<System.Windows.Controls.Primitives.ScrollBar>(scroll).First(b => b.Orientation == Orientation.Vertical && b.IsVisible && FindParent<ScrollViewer>(b) == scroll);
            var track = (System.Windows.Controls.Primitives.Track)scrollbar.Template.FindName("PART_Track", scrollbar);
            var thumbTop = track.Thumb.TranslatePoint(new Point(), scrollbar).Y;
            CheckView(track.Orientation == Orientation.Vertical && thumbTop < 10, "Thin scrollbar thumb starts at the actual top rather than the middle");
            scroll.ScrollToVerticalOffset(scroll.ScrollableHeight / 2); await Render("32-scroll-middle");
            CheckView(edge.HasAbove && edge.HasBelow, "Middle of a page shows both scroll cues");
            scroll.ScrollToEnd(); await Render("33-scroll-bottom");
            CheckView(edge.HasAbove && !edge.HasBelow && track.Thumb.TranslatePoint(new Point(), scrollbar).Y > thumbTop, "Scroll thumb follows the content and the lower cue clears at the end");
            var offsetBeforeDrag = scroll.VerticalOffset;
            track.Thumb.RaiseEvent(new System.Windows.Controls.Primitives.DragDeltaEventArgs(0, -20) { RoutedEvent = System.Windows.Controls.Primitives.Thumb.DragDeltaEvent });
            await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle); UpdateLayout();
            CheckView(scroll.VerticalOffset < offsetBeforeDrag, "Dragging the thin thumb actually scrolls the page");
            ShowSetupGuide(); await Render("34-setup-guide");
            CheckView(layer.GetAdorners(scroll) is null, "Unloaded scroll overlays are removed instead of retaining old pages");
            ShowGuideBackup(); UpdateLayout();
            CheckView(Descendants<CheckBox>(Body).Single().IsChecked == false && !vault.Document!.Settings.BackupEnabled, "Backup setup stays opt-in with its checkbox initially off");
            Descendants<CheckBox>(Body).Single().IsChecked = false;
            Descendants<Button>(Body).Single(b => b.Content as string == "Save & continue").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            for (var wait = 0; wait < 100 && busy; wait++) await Task.Delay(100);
            await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle); UpdateLayout();
            CheckView(vault.Document.Settings.CompletedSetupSteps.Contains("backups") && !vault.Document.Settings.BackupEnabled, "Setup guide saves an explicit backup preference before continuing");
            Descendants<TextBox>(Body).Single().Text = "14";
            Descendants<Button>(Body).Single(b => b.Content as string == "Save & continue").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            UpdateLayout(); CheckView(vault.Document.Settings.TrashDays == 14 && vault.Document.Settings.CompletedSetupSteps.Contains("trash"), "Setup guide saves Trash retention and records progress");
            await Render("35-guide-shortcut");
            Descendants<Button>(Body).Single(b => b.Content as string == "Save & continue").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            UpdateLayout(); CheckView(CompletedGuideSteps == 3, "Setup guide finishes after the three essential choices");
            ShowSettings(); UpdateLayout(); CheckView(!Descendants<Button>(Body).Any(b => b.Content as string == "Continue setup" || b.Content is StackPanel p && LogicalDescendants(p).OfType<TextBlock>().Any(t => t.Text == "Continue setup" || t.Text == "Finish setting up")), "Completed setup card disappears from Settings");
            CheckView(Descendants<Button>(Body).Any(b => b.Content as string == "Advanced  ›") && !Descendants<Button>(Body).Any(b => b.Content as string == "Import & export  ›"), "Settings separates everyday controls from advanced vault tools");
            ShowAdvancedSettings(); ShowTransfers(); GoBack(); UpdateLayout();
            CheckView(Descendants<Button>(Body).Any(b => b.Content as string == "Backups & restore  ›"), "Advanced subsection Back returns to the Advanced hub");
            await Render("36-advanced-settings");
            ShowSettings(); await Render("37-everyday-settings");
            foreach (var mode in new[] { "never", "always", "pinned" })
            {
                vault.Mutate(d => d.Settings.TaskbarMode = mode); session.IsPinned = false; ApplyTaskbarVisibility();
                CheckView(ShowInTaskbar == (mode == "always") && ((Native.GetWindowLongPtr(handle, -20).ToInt64() & 0x40000) != 0) == (mode == "always"), "Taskbar and native style agree for unpinned mode " + mode);
                session.IsPinned = true; ApplyTaskbarVisibility();
                CheckView(ShowInTaskbar == (mode != "never"), "Taskbar honors pinned mode " + mode);
                CheckView(Native.GetWindowDisplayAffinity(new System.Windows.Interop.WindowInteropHelper(this).Handle, out var pinnedAffinity) && pinnedAffinity == CaptureProtection.RequestedAffinity, "Native capture protection remains active when pinned with taskbar mode " + mode);
            }
            session.IsPinned = false; Topmost = false; ApplyTaskbarVisibility();
            folder = vault.Document.Folders.First().Id;
            vault.Mutate(d => { for (var i = 0; i < 6; i++) d.Items.Add(new() { FolderId = folder, Label = "Folder note " + i, Payload = JsonSerializer.SerializeToElement(new { text = "Folder fixture" }), Order = i }); });
            ShowList(); await Render("38-folder-spacing");
            CheckView(Body.ActualHeight - entryList!.TranslatePoint(new Point(0, entryList.ActualHeight), Body).Y < 5, "Folder entries use the space freed by the removed footer");
            var listScroll = Descendants<ScrollViewer>(entryList!).First();
            var listEdge = System.Windows.Documents.AdornerLayer.GetAdornerLayer(listScroll).GetAdorners(listScroll).OfType<ScrollEdgeOverlay>().Single();
            CheckView(listEdge.HasBelow && !listEdge.HasAbove, "Folder list exposes a lower overflow cue");
            CheckView(!Descendants<Button>(Body).Any(b => b.Content as string == "Advanced"), "Advanced is absent from the list footer");
            var folderCreate = Descendants<Button>(Body).Single(b => System.Windows.Automation.AutomationProperties.GetName(b) == "Create entry or folder");
            folderCreate.ContextMenu.Items.OfType<MenuItem>().Single(m => m.Header as string == "New entry").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); UpdateLayout();
            var advancedSwitch = LogicalDescendants(Body).OfType<CheckBox>().Single(c => System.Windows.Automation.AutomationProperties.GetName(c) == "Advanced options");
            advancedSwitch.IsChecked = true; advancedSwitch.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); UpdateLayout();
            CheckView(FindParent<ScrollViewer>(advancedSwitch) is null && !Descendants<Button>(Body).Any(b => b.Content as string == "Advanced"), "Advanced is a fixed header switch, separate from content type tabs");
            await Render("44-advanced-switch");
            MaskedSecretBox NamedSecret() => LogicalDescendants(Body).OfType<MaskedSecretBox>().Single(t => System.Windows.Automation.AutomationProperties.GetName(t) == "Secret value");
            TextBox NamedInput(string name) => LogicalDescendants(Body).OfType<TextBox>().Single(t => System.Windows.Automation.AutomationProperties.GetName(t) == name);
            CheckView(advancedEditor && screen == "editor", "Advanced button opens the advanced entry editor");
            NamedInput("Label").Text = "Custom note";
            NamedSecret().Password = "copy only this value";
            Descendants<Button>(Body).Single(b => System.Windows.Automation.AutomationProperties.GetName(b) == "Entry color sage").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle); UpdateLayout();
            var initialKind = LogicalDescendants(Body).OfType<ComboBox>().Single();
            CheckView(!initialKind.IsDropDownOpen && closeChoicePicker is null && !NamedInput("Action target or script").IsVisible, "Advanced reveals a closed dropdown with no unselected action settings");
            CheckView(!LogicalDescendants(Body).OfType<CheckBox>().Any(c => c.Content is TextBlock { Text: "Show an action button" }), "The redundant Show an action button checkbox is removed");
            initialKind.SelectedItem = "Application";
            await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle); UpdateLayout();
            CheckView(closeChoicePicker is not null && NamedInput("Find an application").IsKeyboardFocused, "Choosing Application opens its picker after the type is selected");
            closeChoicePicker!(); UpdateLayout();
            var launchCount = 0; previewActionLaunch = _ => launchCount++;
            Button TestButton() => Descendants<Button>(Body).Single(b => b.Content as string == "Test action");
            void ClickTest() => TestButton().RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            CheckView(pageSubmit!.Content as string == "Save entry" && pageSubmit.Opacity < .5, "Untested actions keep Save entry named consistently and dimmed");
            PressEnter(NamedSecret());
            CheckView(launchCount == 0 && TestButton().RenderTransform is TranslateTransform && screen == "editor", "Pressing dimmed Save shakes Test action without launching or saving");
            var pathInput = NamedInput("Action target or script"); ClickTest(); UpdateLayout();
            CheckView(pathInput.RenderTransform is TranslateTransform && NamedInput("Label").RenderTransform is not TranslateTransform && launchCount == 0, "Missing action path shakes the path field and prevents launch");
            ClickTest(); UpdateLayout();
            CheckView(!Descendants<TextBlock>(Body).Any(t => t.Text == "Add a destination or script." && t.IsVisible), "First two field failures show animation without inline error text");
            ClickTest(); UpdateLayout();
            CheckView(Descendants<TextBlock>(Body).Any(t => t.Text == "Add a destination or script." && t.IsVisible), "Third field failure explains the problem under the field");
            Descendants<Button>(Body).Single(b => b.Content as string == "Choose application…").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle); UpdateLayout();
            CheckView(closeChoicePicker is not null && modalDepth == 1 && NamedInput("Find an application").IsKeyboardFocused, "Application picker is highlighted and focuses its fixed search field");
            CheckView(Descendants<Image>(Body).Any(i => i.IsVisible && i.Source is not null), "Application choices display extracted small application icons");
            CheckView(Descendants<ScrollViewer>(Body).Where(s => !s.IsVisible).All(s => (System.Windows.Documents.AdornerLayer.GetAdornerLayer(s)?.GetAdorners(s) ?? []).OfType<ScrollEdgeOverlay>().All(e => !e.HasAbove && !e.HasBelow)), "Covered editor scroll cues stay hidden behind the picker");
            await Render("43-application-picker");
            CheckView(Descendants<Button>(Body).Any(b => System.Windows.Automation.AutomationProperties.GetName(b) == "Fixture application") && Descendants<Button>(Body).Any(b => b.Content as string == "Browse…"), "Application picker offers detected apps and a separate Browse fallback");
            Descendants<Button>(Body).Single(b => System.Windows.Automation.AutomationProperties.GetName(b) == "Fixture application").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            CheckView(pathInput.Text == Environment.ProcessPath, "Selecting an application fills its executable path");
            CheckView(closeChoicePicker is null && modalDepth == 0, "Selecting an app closes the overlay and resumes the unchanged editor");
            LogicalDescendants(Body).OfType<ComboBox>().Single().SelectedItem = "Windows & Control Panel"; UpdateLayout();

            await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle); UpdateLayout();
            CheckView(closeChoicePicker is not null && NamedInput("Find a setting").IsKeyboardFocused, "Selecting Windows and Control Panel opens the combined picker immediately");
            CheckView(Descendants<Button>(Body).Count(b => System.Windows.Automation.AutomationProperties.GetName(b).Contains(" · ")) == 6, "Combined picker starts with six useful destinations instead of the full catalog");
            NamedInput("Find a setting").Text = "Sound"; UpdateLayout();
            CheckView(Descendants<Button>(Body).Any(b => System.Windows.Automation.AutomationProperties.GetName(b) == "Sound · Windows Settings") && Descendants<Button>(Body).Any(b => System.Windows.Automation.AutomationProperties.GetName(b) == "Sound · Control Panel"), "Combined search distinguishes both sound destinations by source");
            await Render("45-settings-search");
            Descendants<Button>(Body).Single(b => System.Windows.Automation.AutomationProperties.GetName(b) == "Sound · Control Panel").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            CheckView(pathInput.Text == "Microsoft.Sound" && closeChoicePicker is null && modalDepth == 0, "Control Panel picker searches friendly names and fills the selected destination");
            LogicalDescendants(Body).OfType<ComboBox>().Single().SelectedItem = "Application"; UpdateLayout();
            Descendants<Button>(Body).Single(b => b.Content as string == "Choose application…").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle); UpdateLayout();
            Descendants<Button>(Body).Single(b => b.Content as string == "Cancel").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            CheckView(closeChoicePicker is null && modalDepth == 0 && screen == "editor" && pathInput.Text.Length == 0, "Cancel closes the app picker without selecting or changing the draft");
            var actionSelect = LogicalDescendants(Body).OfType<ComboBox>().Single();
            var beforeWheel = actionSelect.SelectedItem;
            var wheel = new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, -120) { RoutedEvent = Mouse.PreviewMouseWheelEvent, Source = actionSelect };
            actionSelect.RaiseEvent(wheel);
            CheckView(wheel.Handled && Equals(beforeWheel, actionSelect.SelectedItem) && closeChoicePicker is null, "Mouse wheel over a closed dropdown scrolls without changing the action or opening a picker");
            actionSelect.IsDropDownOpen = true; UpdateLayout();
            wheel = new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, -120) { RoutedEvent = Mouse.PreviewMouseWheelEvent, Source = actionSelect }; actionSelect.RaiseEvent(wheel);
            CheckView(wheel.Handled && Equals(beforeWheel, actionSelect.SelectedItem), "Mouse wheel over an open action menu does not select another action");
            actionSelect.IsDropDownOpen = false;
            NamedInput("Arguments · optional").Text = "old args"; NamedInput("Working folder · optional").Text = "old folder";
            LogicalDescendants(Body).OfType<ComboBox>().Single().SelectedItem = "PowerShell";
            CheckView(pathInput.Text.Length == 0 && NamedInput("Arguments · optional").Text.Length == 0 && NamedInput("Working folder · optional").Text.Length == 0, "Changing action type clears target, arguments and working folder");
            CheckView(!LogicalDescendants(Body).OfType<TextBox>().Any(b => System.Windows.Automation.AutomationProperties.GetName(b) == "Button tooltip"), "Action labels are fixed to Run without a tooltip input");
            NamedInput("Action target or script").Text = "Write-Output 'fictional-action'";
            UpdateLayout(); var advancedScroll = Descendants<ScrollViewer>(Body).First(); advancedScroll.ScrollToEnd(); await Render("39-advanced-editor");
            CheckView(pageSubmit!.IsVisible && FindParent<ScrollViewer>(pageSubmit) is null, "Advanced entry Save remains fixed outside the scrolling options");
            ShowEditor(null, "sable.login"); UpdateLayout();
            CheckView(NamedInput("Action target or script").Text == "Write-Output 'fictional-action'", "Changing content type preserves advanced color and action drafts");
            ShowEditor(null, "sable.secret"); UpdateLayout();
            CheckView(NamedSecret().Password == "copy only this value", "Changing type back preserves the text draft");
            previewActionLaunch = _ => throw new System.ComponentModel.Win32Exception("Fixture launch failed.");
            ClickTest();
            CheckView(pageSubmit!.Opacity < .5 && launchCount == 0 && NamedInput("Action target or script").RenderTransform is TranslateTransform, "A failed launch keeps Save dimmed and marks the action field");
            previewActionLaunch = _ => launchCount++;
            ClickTest();
            CheckView(launchCount == 1 && screen == "editor" && pageSubmit!.Content as string == "Save entry" && pageSubmit.Opacity == 1, "Testing enables Save entry without renaming either button");
            NamedInput("Action target or script").Text += " ";
            CheckView(pageSubmit!.Opacity < .5 && pageSubmit.Content as string == "Save entry", "Changing a tested script dims Save again");
            NamedInput("Action target or script").Text = "Write-Output 'fictional-action'";
            CheckView(pageSubmit.Opacity == 1, "Unchanged tested action does not require a redundant test");
            CheckView(PressEnter(NamedSecret()), "Enter saves the tested advanced entry");
            var custom = vault.Document.Items.Single(i => i.Label == "Custom note");
            CheckView(custom.Advanced is { Color: "sage", Action.Kind: "powershell" } && custom.FolderId == folder, "Advanced save persists color, action and current folder");
            entryList!.ScrollIntoView(entryList.Items.Cast<RowModel>().Single(r => r.Item.Id == custom.Id)); await Render("40-advanced-row");
            var customRow = entryList.Items.Cast<RowModel>().Single(r => r.Item.Id == custom.Id);
            var customContainer = (ListBoxItem)entryList.ItemContainerGenerator.ContainerFromItem(customRow);
            CheckView(Descendants<Button>(customContainer).Any(b => b.Tag as string == "entry-action" && b.IsVisible), "Custom row has a separate action button beside Edit");
            vault.Mutate(d => d.Settings.CloseAfterCopy = false);
            await CopyEntry(custom, "Copy", Descendants<Button>(customContainer).Single(b => b.Tag as string == "copy"));
            CheckView(((PreviewClipboard)clipboard).LastText == "copy only this value" && screen == "list", "Copying an advanced entry copies only its payload and never opens the action");
            ReviewEntryAction(custom);
            CheckView(launchCount == 2 && screen == "list", "Verify off launches directly without a destination page");
            vault.Mutate(d => d.Items.Single(i => i.Id == custom.Id).Advanced!.Action!.VerifyEachTime = true);
            custom = vault.Document.Items.Single(i => i.Id == custom.Id);
            ReviewEntryAction(custom); await Render("41-action-review");
            CheckView(pageSubmit is null && !PressEnter(Body) && screen == "entry-action", "Action review requires an explicit Run button instead of form Enter");
            GoBack(); CheckView(screen == "list", "Backing out of an action review returns without executing");
            var transferred = Codec.Clone(custom); transferred.Id = Guid.NewGuid(); transferred.Label = "Transferred action"; transferred.Advanced!.Action!.VerifyEachTime = false;
            vault.Mutate(d => d.Items.Add(transferred)); var beforeReview = launchCount;
            ReviewEntryAction(transferred); UpdateLayout();
            CheckView(screen == "entry-action" && launchCount == beforeReview && Descendants<TextBlock>(Body).Any(t => t.Text == "First run on this PC"), "Unapproved transferred action shows first-run review before executing");
            await Render("46-first-run-review");
            var cancelledRun = Descendants<Button>(Body).Single(b => b.Content as string == "Run action");
            GoBack(); cancelledRun.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            CheckView(launchCount == beforeReview, "A queued click on a cancelled review cannot execute the action");
            CheckView(!actionApprovals.Contains(transferred.Id, transferred.Advanced.Action), "Cancelling first-run review does not grant execution consent");
            ReviewEntryAction(transferred); UpdateLayout();
            previewActionLaunch = _ => throw new System.ComponentModel.Win32Exception("Fixture launch failed");
            Descendants<Button>(Body).Single(b => b.Content as string == "Run action").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            CheckView(!actionApprovals.Contains(transferred.Id, transferred.Advanced.Action) && screen == "entry-action", "Failed first launch never records local consent");
            previewActionLaunch = _ => launchCount++;
            Descendants<Button>(Body).Single(b => b.Content as string == "Run action").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            CheckView(launchCount == beforeReview + 1 && screen == "list" && actionApprovals.Contains(transferred.Id, transferred.Advanced.Action), "Explicit first-run confirmation records consent after successful launch");
            ReviewEntryAction(transferred);
            CheckView(launchCount == beforeReview + 2 && screen == "list", "A second unchanged run on this device no longer asks for verification");
            vault.Mutate(d => d.Items.Single(i => i.Id == transferred.Id).Advanced!.Action!.Target += " changed");
            transferred = vault.Document.Items.Single(i => i.Id == transferred.Id);
            ReviewEntryAction(transferred);
            CheckView(screen == "entry-action" && launchCount == beforeReview + 2, "Changing an approved command requires review again");
            GoBack(); ShowEditor(transferred); UpdateLayout();
            ClickTest(); UpdateLayout();
            CheckView(closeChoicePicker is not null && modalDepth == 1 && launchCount == beforeReview + 2, "Testing an unapproved existing entry also requires first-run review");
            var cancelledTest = Descendants<Button>(Body).Single(b => b.IsVisible && b.Content as string == "Test action");
            closeChoicePicker!(); UpdateLayout(); cancelledTest.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            CheckView(launchCount == beforeReview + 2, "A queued click on a cancelled test review cannot execute the action");
            CheckView(screen == "editor" && !actionApprovals.Contains(transferred.Id, transferred.Advanced!.Action!), "Cancelling test review preserves the editor without consent");
            ClickTest(); UpdateLayout();
            Descendants<Button>(Body).Single(b => b.IsVisible && b.Content as string == "Test action").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            CheckView(screen == "editor" && closeChoicePicker is null && modalDepth == 0 && actionApprovals.Contains(transferred.Id, transferred.Advanced!.Action!), "Confirmed test returns to the editor and grants local consent");
            ShowList();
            var catalog = WindowsSettingsCatalog.Read();
            CheckView(catalog.Count > 180 && WindowsSettingsCatalog.Search(catalog, "credential").Any(c => c.Target == "Microsoft.CredentialManager"), "Search includes uncommon Control Panel items in a broad compact catalog");
            CheckView(WindowsSettingsCatalog.Search(catalog, "microphone privacy").Any(c => c.Target == "ms-settings:privacy-microphone") && WindowsSettingsCatalog.Search(catalog, "wifi").Any(c => c.Target == "ms-settings:network-wifi"), "Settings search accepts multiword and alternate keyword queries");
            CheckView(catalog.Select(c => c.Target).Distinct().Count() == catalog.Count && catalog.All(c => EntryActions.Prepare(new EntryAction { Kind = "windows", Target = c.Target }) is not null), "Every built-in destination has a unique valid Windows launch plan");
            ShowEditor(advanced: false); UpdateLayout();
            NamedInput("Label").Text = "Colored secret";
            NamedSecret().Password = "ordinary colored text";
            Descendants<Button>(Body).Single(b => System.Windows.Automation.AutomationProperties.GetName(b) == "Entry color blue").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            PressEnter(NamedSecret());
            var colored = vault.Document.Items.Single(i => i.Field("text") == "ordinary colored text");
            CheckView(colored.Advanced is { Color: "blue", Action: null }, "Ordinary entries save their color without enabling Advanced");
            ShowEditor(colored); UpdateLayout();
            CheckView(!advancedEditor, "A color-only entry reopens with Advanced off");
            ShowList(); ShowEditor(null, "sable.secret", false); UpdateLayout();
            NamedInput("Label").Text = "Secret action fixture";
            var secretBox = LogicalDescendants(Body).OfType<MaskedSecretBox>().Single(b => System.Windows.Automation.AutomationProperties.GetName(b) == "Secret value");
            secretBox.Password = "copy-secret-value-canary";
            var eye = Descendants<Button>(Body).Single(b => System.Windows.Automation.AutomationProperties.GetName(b) == "Reveal Secret value");
            CheckView(eye.Parent is Grid && !LogicalDescendants(Body).OfType<CheckBox>().Any(c => c.Content is TextBlock { Text: "Reveal while editing" }), "Secret reveal is an eye inside the value box without a checkbox row");
            eye.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent)); UpdateLayout();
            var revealed = NamedInput("Secret value revealed");
            CheckView(revealed.IsVisible && revealed.Text == "copy-secret-value-canary" && secretBox.Password.Length == 0, "Eye reveals the value and clears the hidden password control");
            await Render("54-eye-revealed");
            eye.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent)); UpdateLayout();
            CheckView(secretBox.IsVisible && secretBox.Password == "copy-secret-value-canary" && revealed.Text.Length == 0, "Eye hides the value and clears the plaintext editor");
            await Render("47-secret-eye");
            secretBox.Password = "first\nsecond"; secretBox.Select(5, 0); secretBox.ReplaceSelection("\r\ninserted");
            CheckView(secretBox.Password == "first\r\ninserted\nsecond" && secretBox.Text.All(c => c is '●' or '\r' or '\n'), "Masked multiline editing preserves mixed line endings without exposing text");
            secretBox.SelectAll();
            var pasteData = new DataObject(DataFormats.UnicodeText, "pasted-one\r\npasted-two");
            secretBox.RaiseEvent(new DataObjectPastingEventArgs(pasteData, false, DataFormats.UnicodeText));
            CheckView(secretBox.Password == "pasted-one\r\npasted-two" && !secretBox.CanUndo && !ApplicationCommands.Copy.CanExecute(null, secretBox), "Multiline paste stays masked and cannot be copied or recovered through undo");
            var secretPeer = System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(secretBox)!;
            CheckView(secretPeer.IsPassword() && secretPeer.GetPattern(System.Windows.Automation.Peers.PatternInterface.Value) is null && secretPeer.GetPattern(System.Windows.Automation.Peers.PatternInterface.Text) is null, "Masked editor automation exposes no value or text pattern");
            eye.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent)); UpdateLayout();
            CheckView(revealed.Text == "pasted-one\r\npasted-two", "Eye reveal preserves every pasted secret line");
            eye.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent)); UpdateLayout();
            await Render("50-multiline-secret");
            secretBox.Password = "copy-secret-value-canary";
            var secretAdvanced = LogicalDescendants(Body).OfType<CheckBox>().Single(c => System.Windows.Automation.AutomationProperties.GetName(c) == "Advanced options");
            secretAdvanced.IsChecked = true; secretAdvanced.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle); UpdateLayout();
            var trackInk = (Border)secretAdvanced.Template.FindName("Track", secretAdvanced);
            CheckView(((SolidColorBrush)trackInk.Background).Color == ((SolidColorBrush)FindResource("Accent")).Color, "Enabled Advanced switch uses the active theme accent");
            var secretKind = LogicalDescendants(Body).OfType<ComboBox>().Single(); secretKind.SelectedItem = "PowerShell"; secretKind.IsDropDownOpen = false; UpdateLayout();
            CheckView(LogicalDescendants(Body).OfType<CheckBox>().Single(c => c.Content is TextBlock { Text: "Keep terminal open when finished" }).IsChecked == true, "New PowerShell actions keep their terminal open by default");
            NamedInput("Action target or script").Text = "Write-Output 'secret-action-fixture'";
            LogicalDescendants(Body).OfType<RadioButton>().Single(b => System.Windows.Automation.AutomationProperties.GetName(b) == "Action mode Run and copy").IsChecked = true;
            Descendants<Button>(Body).Single(b => System.Windows.Automation.AutomationProperties.GetName(b) == "Entry color violet").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            var clipboardBeforeTest = ((PreviewClipboard)clipboard).LastText;
            ClickTest();
            CheckView(((PreviewClipboard)clipboard).LastText == clipboardBeforeTest, "Testing an action does not copy the secret being edited");
            PressEnter(NamedInput("Label"));
            var secretAction = vault.Document.Items.Single(i => i.Label == "Secret action fixture");
            CheckView(secretAction.Advanced!.Action!.CopyOnRun, "Run and copy choice persists on the secret entry");
            entryList!.ScrollIntoView(entryList.Items.Cast<RowModel>().Single(r => r.Item.Id == secretAction.Id)); await Render("48-run-copy-row");
            var secretRow = entryList.Items.Cast<RowModel>().Single(r => r.Item.Id == secretAction.Id);
            var secretContainer = (ListBoxItem)entryList.ItemContainerGenerator.ContainerFromItem(secretRow);
            var actionButton = Descendants<Button>(secretContainer).Single(b => b.Tag as string == "entry-action");
            CheckView(secretRow.ActionLabel == "Run & copy" && secretRow.ActionCopyVisibility == Visibility.Visible && actionButton.ActualWidth == 28 && !Descendants<Button>(secretContainer).Any(b => b.Tag as string == "edit"), "Run and copy uses a small badge without increasing the action button width");
            ReviewEntryAction(secretAction); await Task.Delay(800);
            CheckView(((PreviewClipboard)clipboard).LastText == "copy-secret-value-canary" && ((PreviewClipboard)clipboard).LastSensitive, "Run and copy copies the actual secret with sensitive clipboard handling");
            var protectedClipboard = ((PreviewClipboard)clipboard).LastText;
            previewActionLaunch = _ => throw new System.ComponentModel.Win32Exception("Fixture failed launch");
            ReviewEntryAction(secretAction);
            CheckView(((PreviewClipboard)clipboard).LastText == protectedClipboard, "A failed action launch leaves the clipboard unchanged");
            previewActionLaunch = _ => launchCount++;
            var loginAction = Codec.Clone(secretAction); loginAction.Id = Guid.NewGuid(); loginAction.ContentType = "sable.login"; loginAction.Label = "Login action fixture"; loginAction.Payload = JsonSerializer.SerializeToElement(new { username = "fixture-user", password = "login-copy-password-canary" });
            vault.Mutate(d => d.Items.Add(loginAction)); ShowList(); ReviewEntryAction(loginAction); UpdateLayout();
            CheckView(screen == "entry-action" && !Descendants<TextBox>(Body).Any(b => b.Text.Contains("login-copy-password-canary")) && ((PreviewClipboard)clipboard).LastText == protectedClipboard, "First-run copy review reveals no secret and copies nothing before confirmation");
            GoBack(); CheckView(((PreviewClipboard)clipboard).LastText == protectedClipboard, "Cancelling Run and copy leaves the clipboard unchanged");
            ReviewEntryAction(loginAction); UpdateLayout();
            Descendants<Button>(Body).Single(b => b.Content as string == "Run action").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent)); await Task.Delay(800);
            CheckView(((PreviewClipboard)clipboard).LastText == "fixture-user" && pendingLogin == loginAction.Id && holdForPassword && Topmost, "Login Run and copy starts with username and holds the unpinned panel for the password");
            session.IsPinned = false; vault.Mutate(d => d.Settings.CloseAfterCopy = true); Show();
            var loginRunRow = entryList!.Items.Cast<RowModel>().Single(r => r.Item.Id == loginAction.Id);
            var beforeSecondCopy = launchCount;
            RowClick(this, new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent, new Button { Tag = "copy", DataContext = loginRunRow })); await Task.Delay(800);
            CheckView(((PreviewClipboard)clipboard).LastText == "login-copy-password-canary" && ((PreviewClipboard)clipboard).LastSensitive && !holdForPassword && !IsVisible && launchCount == beforeSecondCopy, "Second login click copies the password and closes the unpinned panel without relaunching");
            Show(); vault.Mutate(d => d.Settings.CloseAfterCopy = false);
            var clipboardBeforeRunOnly = ((PreviewClipboard)clipboard).LastText;
            ShowEditor(secretAction); UpdateLayout();
            LogicalDescendants(Body).OfType<RadioButton>().Single(b => System.Windows.Automation.AutomationProperties.GetName(b) == "Action mode Run").IsChecked = true;
            ClickTest(); UpdateLayout();
            Descendants<Button>(Body).Single(b => b.IsVisible && b.Content as string == "Test action").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            PressEnter(NamedInput("Label"));
            var runOnlySecret = vault.Document.Items.Single(i => i.Id == secretAction.Id); ReviewEntryAction(runOnlySecret);
            CheckView(!runOnlySecret.Advanced!.Action!.CopyOnRun && ((PreviewClipboard)clipboard).LastText == clipboardBeforeRunOnly, "Selecting Run disables copying while preserving the secret action");
            ShowList(); ShowEditor(null, "sable.secret", true); UpdateLayout();
            NamedInput("Label").Text = "Text run and copy fixture"; NamedSecret().Password = "ordinary-copy-canary";
            var textKind = LogicalDescendants(Body).OfType<ComboBox>().Single(); textKind.SelectedItem = "CMD";
            NamedInput("Action target or script").Text = "echo terminal-fixture";
            var keepTerminal = LogicalDescendants(Body).OfType<CheckBox>().Single(c => c.Content is TextBlock { Text: "Keep terminal open when finished" });
            CheckView(keepTerminal.IsVisible && keepTerminal.IsChecked == true, "New CMD actions keep their terminal open by default");
            keepTerminal.IsChecked = true;
            LogicalDescendants(Body).OfType<RadioButton>().Single(b => System.Windows.Automation.AutomationProperties.GetName(b) == "Action mode Run and copy").IsChecked = true;
            ClickTest(); UpdateLayout();
            var testFooter = Descendants<Button>(Body).Single(b => b.Content as string == "Test action");
            CheckView(testFooter.ActualHeight == pageSubmit!.ActualHeight && Math.Abs(testFooter.ActualWidth * 2 - pageSubmit.ActualWidth) <= 2 && Math.Abs(testFooter.TranslatePoint(new Point(), Body).Y - pageSubmit.TranslatePoint(new Point(), Body).Y) < .1, "Test action uses one third and Save two thirds while sharing height and vertical alignment");
            await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle); UpdateLayout();
            var editorScroll = FindParent<ScrollViewer>(NamedSecret())!; editorScroll.ScrollToEnd(); await Render("51-action-options");
            keepTerminal.IsChecked = false; CheckView(pageSubmit!.Opacity < .5, "Changing terminal lifetime invalidates the tested action"); keepTerminal.IsChecked = true;
            PressEnter(NamedSecret());
            var textAction = vault.Document.Items.Single(i => i.Label == "Text run and copy fixture");
            CheckView(textAction.Advanced!.Action is { CopyOnRun: true, KeepTerminalOpen: true }, "Text entries save Run and copy and keep-terminal settings");
            var textRow = entryList!.Items.Cast<RowModel>().Single(r => r.Item.Id == textAction.Id);
            var actionMenu = BuildEntryContext(textRow); actionMenu.PlacementTarget = Body; actionMenu.IsOpen = true;
            CheckView(actionMenu.Items.OfType<MenuItem>().Select(m => m.Header as string).SequenceEqual(new[] { textRow.ActionLabel, "Edit", "Duplicate", "Move to folder…", "Delete…" }), "Advanced Secret menu has its action and the shared commands without an Advanced shortcut");
            await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle); UpdateLayout();
            var contextSource = (System.Windows.Interop.HwndSource)PresentationSource.FromVisual(actionMenu);
            CheckView(Native.GetWindowDisplayAffinity(contextSource.Handle, out var contextAffinity) && contextAffinity == CaptureProtection.RequestedAffinity, "Entry context menus have native capture exclusion");
            await Render("52-context-action", actionMenu);
            var contextAction = actionMenu.Items.OfType<MenuItem>().Single(i => i.Header as string == "Run & copy"); actionMenu.IsOpen = false;
            contextAction.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); await Task.Delay(800);
            CheckView(((PreviewClipboard)clipboard).LastText == "ordinary-copy-canary" && ((PreviewClipboard)clipboard).LastSensitive, "Right-click Run and copy keeps the unified secret clipboard policy");
            ShowEditor(textAction); UpdateLayout(); textKind = LogicalDescendants(Body).OfType<ComboBox>().Single(); textKind.IsDropDownOpen = true;
            await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle); UpdateLayout();
            var actionPopup = (System.Windows.Controls.Primitives.Popup)textKind.Template.FindName("PART_Popup", textKind);
            var popupSource = (System.Windows.Interop.HwndSource)PresentationSource.FromVisual(actionPopup.Child);
            CheckView(Native.GetWindowDisplayAffinity(popupSource.Handle, out var popupAffinity) && popupAffinity == CaptureProtection.RequestedAffinity, "Action dropdowns have native capture exclusion"); textKind.IsDropDownOpen = false;
            textKind.SelectedItem = "Run"; UpdateLayout();
            CheckView(!LogicalDescendants(Body).OfType<CheckBox>().Single(c => c.Content is TextBlock { Text: "Keep terminal open when finished" }).IsVisible && captureEditorDraft!().Advanced!.Action!.KeepTerminalOpen == false, "Switching away from a script clears and hides keep-terminal settings");
            var tooltip = new ToolTip { Content = "Test action", PlacementTarget = Body, IsOpen = true };
            await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle); UpdateLayout();
            CheckView(tooltip.Background is SolidColorBrush { Color.R: < 65, Color.G: < 65, Color.B: < 65 }, "Tooltips use the shared dark theme");
            var tipSource = (System.Windows.Interop.HwndSource)PresentationSource.FromVisual(tooltip);
            CheckView(Native.GetWindowDisplayAffinity(tipSource.Handle, out var tipAffinity) && tipAffinity == CaptureProtection.RequestedAffinity, "Tooltips have native capture exclusion"); await Render("53-dark-tooltip", tooltip); tooltip.IsOpen = false;
            CheckView(!CaptureProtection.HasFailure, "Capture protection reported no failures for the windows opened in this fixture");
            ShowSettings(); UpdateLayout();
            var quitButton = Descendants<Button>(Body).Single(b => b.Content as string == "Quit");
            var aboutButton = Descendants<Button>(Body).Single(b => b.Content as string == "ⓘ  About Sable");
            CheckView(FindParent<ScrollViewer>(quitButton) is null && quitButton.TranslatePoint(new Point(), Body).X > aboutButton.TranslatePoint(new Point(), Body).X, "Quit sits in the fixed Settings footer to the right of About");
            await Render("49-settings-quit");
            quitButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            CheckView(!quitting && quitButton.Content as string == "Confirm quit", "First Quit asks for confirmation without closing the vault");
            await Render("55-confirm-quit");
            busy = true; quitButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent)); CheckView(!quitting, "Settings Quit respects the existing busy-operation guard"); busy = false;
            ShowList(); ShowSettings(); UpdateLayout();
            CheckView(Descendants<Button>(Body).Any(b => b.Content as string == "Quit") && !Descendants<Button>(Body).Any(b => b.Content as string == "Confirm quit"), "Leaving settings cancels pending Quit confirmation");
            ShowList();
            var psAction = EntryActions.Prepare(custom.Advanced!.Action!);
            CheckView(!psAction.UseShellExecute && psAction.FileName.EndsWith(@"WindowsPowerShell\v1.0\powershell.exe") && psAction.ArgumentList.Contains("-NoProfile") && System.Text.Encoding.Unicode.GetString(Convert.FromBase64String(psAction.ArgumentList.Last())) == custom.Advanced!.Action!.Target, "PowerShell uses a fixed system executable and exact encoded script without a temporary file");
            var appAction = EntryActions.Prepare(new() { Target = Environment.ProcessPath!, Arguments = "--help" });
            CheckView(!appAction.UseShellExecute && appAction.FileName == Environment.ProcessPath && appAction.Arguments == "--help", "Application action retains an explicit executable and separate arguments");
            var winAction = EntryActions.Prepare(new() { Kind = "windows", Target = "Microsoft.Mouse" });
            CheckView(winAction.ArgumentList.SequenceEqual(new[] { "/name", "Microsoft.Mouse" }), "Control Panel action passes a canonical name as one argument");
            var settingsAction = EntryActions.Prepare(new() { Kind = "windows", Target = "ms-settings:display" });
            CheckView(settingsAction.UseShellExecute && settingsAction.FileName == "ms-settings:display", "Windows Settings action accepts the settings scheme");
            var controlAction = EntryActions.Prepare(new() { Kind = "control-panel", Target = "control" });
            CheckView(controlAction.FileName.EndsWith("control.exe") && controlAction.ArgumentList.Count == 0, "Control Panel action can open the main panel");
            CheckView(WindowsSettingsCatalog.Read().Any(c => c.Name == "Sound" && c.Target == "Microsoft.Sound"), "Control Panel picker exposes readable names for canonical destinations");
            var runCommand = EntryActions.Prepare(new() { Kind = "run", Target = "control printers" });
            CheckView(runCommand.UseShellExecute && runCommand.FileName == "control" && runCommand.Arguments == "printers", "Run action uses Windows shell resolution with separate arguments");
            var runQuoted = EntryActions.Prepare(new() { Kind = "run", Target = "\"C:\\Program Files\\Example\\app.exe\" --flag" });
            CheckView(runQuoted.FileName == @"C:\Program Files\Example\app.exe" && runQuoted.Arguments == "--flag", "Run preserves quoted application paths and their arguments");
            var runFolder = EntryActions.Prepare(new() { Kind = "run", Target = "%USERPROFILE%" });
            CheckView(runFolder.FileName == Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Run expands environment variables for folder destinations");
            CheckView(runFolder.WorkingDirectory == Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Blank starting folder defaults to the Windows user folder");
            var cmdAction = EntryActions.Prepare(new() { Kind = "cmd", Target = "echo fixture" });
            CheckView(EntryActions.Prepare(new() { Kind = "cmd", Target = "echo fixture", KeepTerminalOpen = true }).Arguments.StartsWith("/d /s /k "), "CMD keep-open uses /k while retaining disabled AutoRun");
            CheckView(EntryActions.Prepare(new() { Kind = "powershell", Target = "Write-Output 'fixture'", KeepTerminalOpen = true }).ArgumentList.Contains("-NoExit") && !EntryActions.Prepare(new() { Kind = "powershell", Target = "Write-Output 'fixture'", KeepTerminalOpen = false }).ArgumentList.Contains("-NoExit"), "PowerShell keep-open uses NoExit only when requested");
            CheckView(cmdAction.FileName.EndsWith("cmd.exe") && cmdAction.Arguments.StartsWith("/d /s /c "), "CMD action disables AutoRun and prepares only explicit command text");
            async Task<string> RunBenignFixture(EntryAction fixtureAction)
            {
                // Only the hard-coded no-write fixtures below run; user-defined actions remain blocked in preview mode.
                var start = EntryActions.Prepare(fixtureAction); start.CreateNoWindow = true; start.RedirectStandardOutput = true; start.RedirectStandardError = true;
                using var process = System.Diagnostics.Process.Start(start)!;
                var outputTask = process.StandardOutput.ReadToEndAsync(); var errorTask = process.StandardError.ReadToEndAsync();
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                try { await process.WaitForExitAsync(timeout.Token); }
                catch { if (!process.HasExited) process.Kill(); throw; }
                if (process.ExitCode != 0) throw new InvalidOperationException("Benign process fixture failed: " + await errorTask);
                return (await outputTask).Trim();
            }
            CheckView(await RunBenignFixture(new() { Kind = "powershell", Target = "Write-Output 'quoted & literal'\nWrite-Output 'second line'" }) == "quoted & literal\r\nsecond line", "Actual PowerShell launch preserves multiline script and quoted metacharacters");
            CheckView(await RunBenignFixture(new() { Kind = "cmd", Target = "echo \"quoted & literal\"" }) == "\"quoted & literal\"", "Actual CMD launch preserves quoted metacharacters");
            CheckView(await RunBenignFixture(new() { Target = EntryActions.SystemFile("cmd.exe"), Arguments = "/d /c echo application-fixture" }) == "application-fixture", "Application handler launches the selected executable with its configured arguments");
            async Task<bool> KeepsBenignTerminalOpen(string kind, string command)
            {
                var start = EntryActions.Prepare(new() { Kind = kind, Target = command, KeepTerminalOpen = true });
                start.CreateNoWindow = true; start.RedirectStandardInput = true; start.RedirectStandardOutput = true; start.RedirectStandardError = true;
                using var process = new System.Diagnostics.Process { StartInfo = start };
                var ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                process.OutputDataReceived += (_, e) => { if (e.Data?.Contains("keepalive-fixture") == true) ready.TrySetResult(true); };
                process.Start(); process.BeginOutputReadLine(); process.BeginErrorReadLine();
                try
                {
                    if (await Task.WhenAny(ready.Task, Task.Delay(8000)) != ready.Task) return false;
                    await Task.Delay(250); return !process.HasExited;
                }
                finally
                {
                    if (!process.HasExited) { try { await process.StandardInput.WriteLineAsync("exit"); await process.StandardInput.FlushAsync(); } catch (IOException) { } }
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                    try { await process.WaitForExitAsync(timeout.Token); } catch (OperationCanceledException) { if (!process.HasExited) process.Kill(); await process.WaitForExitAsync(); }
                }
            }
            CheckView(await KeepsBenignTerminalOpen("cmd", "echo keepalive-fixture"), "Actual CMD remains alive after its fixture command until explicitly closed");
            // PowerShell NoExit is checked as a launch plan; redirected stdin changes its interactive-host behavior.
            ShowAppearanceSettings(); await Render("42-app-preferences");
            CheckView(LogicalDescendants(Body).OfType<ComboBox>().Any(c => System.Windows.Automation.AutomationProperties.GetName(c) == "Taskbar & Alt+Tab" && c.Items.Count == 3), "App preferences expose all three taskbar modes");
            foreach (var invalid in new EntryAction[] { new() { Target = "notepad.exe" }, new() { Kind = "windows", Target = "file:///bad.exe" }, new() { Kind = "windows", Target = "Microsoft.Mouse & bad" }, new() { Kind = "unknown", Target = "anything" }, new() { Kind = "cmd", Target = "echo first\necho second" }, new() { Kind = "powershell", Target = "echo disabled", Enabled = false } })
            {
                var rejected = false; try { EntryActions.Prepare(invalid); } catch (InvalidOperationException) { rejected = true; }
                CheckView(rejected, "Execution rejects invalid or unsupported action: " + invalid.Kind + " / " + invalid.Target);
            }
            folder = null; vault.Mutate(d => d.Settings.CloseAfterCopy = true); ShowList();
            var detectedApps = await ApplicationCatalog.ReadAsync();
            CheckView(detectedApps.Count <= 2000 && detectedApps.All(a => Path.IsPathFullyQualified(a.Path) && File.Exists(a.Path) && a.Path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)), $"On-demand app discovery returns {detectedApps.Count} bounded existing executable paths");
            previewActionLaunch = null;
            var fixedTop = Top; var fixedHeight = Height;
            folder = vault.Document!.Folders.First().Id; ShowList(); ShowSettings(); ShowAppearanceSettings(); ShowEditor(); UpdateLayout();
            CheckView(Math.Abs(Height - 411) < 1 && Math.Abs(fixedHeight - Height) < 1 && Math.Abs(Top - fixedTop) < 1, $"Folders, settings and editor keep fixed size and position (height {fixedHeight} to {Height}, top {fixedTop} to {Top})");
            ShowSettings(); UpdateLayout();
            CheckView(Descendants<Button>(Body).Any(b => b.Content as string == "Plugins & modules  ›") && Descendants<Button>(Body).Any(b => b.Content as string == "ⓘ  About Sable"), "Main Settings includes Plugins after preferences and About in its footer");
            ShowAppearanceSettings(); UpdateLayout();
            CheckView(!LogicalDescendants(Body).OfType<ComboBox>().Any(c => System.Windows.Automation.AutomationProperties.GetName(c) == "Entry layout"), "App preferences omit the entry-layout selector");
            ShowModules(); UpdateLayout();
            CheckView(!LogicalDescendants(Body).OfType<ComboBox>().Any(c => System.Windows.Automation.AutomationProperties.GetName(c) == "Entry layout"), "Plugin layout choices stay hidden until another layout is registered");
            GoBack(); UpdateLayout(); CheckView(Descendants<Button>(Body).Any(b => b.Content as string == "App preferences  ›"), "Plugin settings Back returns to the main Settings page");
            var officialModule = ModulePackages.Read(ModuleTrust.Resource("putty.zip"), ModuleTrust.Verify);
            ShowModuleCatalog(); await Render("60-module-catalog");
            ReviewModule(officialModule); await Render("61-module-install");
            CheckView(pageSubmit is null, "Module installation does not accept a queued Enter as consent");
            Descendants<Button>(Body).Single(b => b.Content as string == "Install").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            CheckView(installedModules.Count == 1 && content.Find(officialModule.Manifest.ContentType) is DeclarativeProvider, "Installing signed ZIP registers its host-owned entry type");
            ReviewModule(officialModule); UpdateLayout();
            CheckView(Descendants<TextBlock>(Body).Any(t => t.Text == "✓  Already installed") && !Descendants<Button>(Body).Any(b => b.Content as string == "Install"), "Already installed module does not offer duplicate installation");
            ShowModuleCatalog(); await Render("68-module-installed");
            CheckView(Descendants<Button>(Body).Any(b => b.Content as string == "PuTTY SSH  ✓"), "Catalog marks PuTTY installed");
            ShowModules(); UpdateLayout();
            CheckView(Descendants<Button>(Body).Any(b => System.Windows.Automation.AutomationProperties.GetName(b) == "PuTTY SSH installed"), "Plugin manager marks PuTTY installed");
            ShowEditor(selectedType: officialModule.Manifest.ContentType); UpdateLayout();
            TextBox ModuleInput(string name) => Descendants<TextBox>(Body).Single(b => System.Windows.Automation.AutomationProperties.GetName(b) == name);
            ModuleInput("Name").Text = "Test server"; ModuleInput("Host").Text = "127.0.0.1"; ModuleInput("Username").Text = "fixture";
            Descendants<PasswordBox>(Body).Single().Password = "fictional-ssh-secret";
            await Render("62-putty-editor");
            CheckView(!Descendants<TextBlock>(Body).Any(t => t.Text.Contains("fictional-ssh-secret")), "PuTTY editor has no plaintext password label");
            var advancedToggle = Descendants<CheckBox>(Body).Single(c => System.Windows.Automation.AutomationProperties.GetName(c) == "Advanced options");
            advancedToggle.IsChecked = true; advancedToggle.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            ModuleInput("Port").Text = "70000"; PressEnter();
            CheckView(screen == "editor", "Invalid SSH port prevents saving");
            ModuleInput("Port").Text = "2222"; await Render("63-putty-advanced"); PressEnter();
            var sshEntry = vault.Document!.Items.Single(i => i.ContentType == officialModule.Manifest.ContentType);
            CheckView(sshEntry.IsSensitive && sshEntry.ModuleSchema == officialModule.Manifest.SchemaFingerprint() && sshEntry.Field("password") == "fictional-ssh-secret", "PuTTY fields are saved with secret classification and schema binding");
            var clipboardBeforeDetails = ((PreviewClipboard)clipboard).LastText;
            ShowModuleDetails(sshEntry); await Render("64-putty-details");
            CheckView(screen == "module-details" && ((PreviewClipboard)clipboard).LastText == clipboardBeforeDetails && !moduleConnecting, "Opening SSH details neither copies a credential nor starts PuTTY");
            CheckView(pageSubmit is null, "SSH details do not connect via queued Enter");
            RunPutty(sshEntry); await Render("65-putty-consent");
            CheckView(screen == "module-permission" && !moduleConnecting && pageSubmit is null, "First SSH action reviews destination before launching");
            GoBack(); CheckView(screen == "module-details" && !moduleConnecting, "Cancelling SSH review does not launch anything");
            ShowModuleSettings(officialModule); await Render("66-module-settings");
            vault.Mutate(d => d.Settings.DisabledModules.Add(sshEntry.ContentType)); ShowList();
            CheckView(!entryList!.Items.Cast<RowModel>().Single(r => r.Item.Id == sshEntry.Id).Available, "Disabling module makes its preserved SSH entry unavailable");
            vault.Mutate(d => d.Settings.DisabledModules.Remove(sshEntry.ContentType));
            modules.Remove(officialModule); ReloadModules(); ShowList();
            CheckView(!entryList!.Items.Cast<RowModel>().Single(r => r.Item.Id == sshEntry.Id).Available && vault.Document.Items.Any(i => i.Id == sshEntry.Id), "Uninstall preserves encrypted SSH entry and marks module unavailable");
            modules.Install(officialModule); ReloadModules(); ShowList();
            CheckView(entryList!.Items.Cast<RowModel>().Single(r => r.Item.Id == sshEntry.Id).Available, "Reinstalling matching module restores existing entries");
            ShowMoreTypes(); await Render("67-more-types");
            CheckView(Descendants<Button>(Body).Any(b => b.Content as string == "PuTTY SSH  ›"), "More types lists the installed PuTTY module");
            ShowEditor(null, "sable.login", true); UpdateLayout();
            NamedInput("Label").Text = "Name across module types";
            ShowMoreTypes(); GoBack(); UpdateLayout();
            CheckView(Descendants<RadioButton>(Body).Single(r => r.IsChecked == true && r.GroupName.StartsWith("entry-type-")).Content as string == "Login" && NamedInput("Label").Text == "Name across module types", "Back from More types restores the selected type and name");
            ShowMoreTypes(); ShowEditor(selectedType: officialModule.Manifest.ContentType); UpdateLayout();
            CheckView(ModuleInput("Name").Text == "Name across module types", "Switching to a module preserves the shared entry name");
            search = "Test server"; ShowList(); await Render("70-ssh-row");
            CheckView(BuildEntryContext(entryList!.Items.Cast<RowModel>().Single(r => r.Item.Id == sshEntry.Id)).Items.OfType<MenuItem>().Select(m => m.Header as string).SequenceEqual(new[] { "Run", "Edit", "Duplicate", "Move to folder…", "Delete…" }), "SSH uses the same shared context commands with Run at the top");
            CheckView(Descendants<System.Windows.Shapes.Path>(Body).Any(p => p.Name == "SshIcon" && p.IsVisible), "PuTTY rows use the terminal vector icon");
            var rdpModule = ModulePackages.Read(ModuleTrust.Resource("rdp.zip"), ModuleTrust.Verify);
            modules.Install(rdpModule); ReloadModules(); search = ""; ShowEditor(selectedType: rdpModule.Manifest.ContentType); UpdateLayout();
            ModuleInput("Name").Text = "RDP test server"; ModuleInput("Host").Text = "server.example.test"; ModuleInput("Username").Text = "DOMAIN\\fixture";
            Descendants<PasswordBox>(Body).Single().Password = "fictional-rdp-secret";
            await Render("77-rdp-editor");
            CheckView(!Descendants<TextBlock>(Body).Any(t => t.Text.Contains("fictional-rdp-secret")) && pageSubmit?.Content as string == "Save entry" && FindParent<ScrollViewer>(pageSubmit) is null, "RDP editor masks credentials and keeps Save in the fixed footer");
            var rdpAdvanced = Descendants<CheckBox>(Body).Single(c => System.Windows.Automation.AutomationProperties.GetName(c) == "Advanced options");
            rdpAdvanced.IsChecked = true; rdpAdvanced.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            UpdateLayout();
            CheckView(LogicalDescendants(Body).OfType<CheckBox>().Single(c => c.Content is TextBlock { Text: "Start in full screen" }).IsChecked == true && !Descendants<TextBlock>(Body).Any(t => t.Text is "Desktop width" or "Desktop height"), "RDP editor defaults to native full screen without fixed dimension fields");
            ModuleInput("Port").Text = "invalid"; PressEnter(); CheckView(screen == "editor", "RDP invalid port cannot save");
            ModuleInput("Port").Text = "3389"; await Render("78-rdp-advanced"); PressEnter();
            var rdpEntry = vault.Document!.Items.Single(i => i.ContentType == rdpModule.Manifest.ContentType);
            CheckView(rdpEntry.IsSensitive && RdpConnectionFile.Create(RdpProfile.From(rdpEntry), false).Contains("redirectclipboard:i:1") && rdpEntry.Field("password") == "fictional-rdp-secret", "RDP entry retains encrypted-vault secret fields with remote copy/paste enabled");
            search = "RDP test server"; ShowList(); UpdateLayout();
            var rdpRow = entryList!.Items.Cast<RowModel>().Single();
            RowClick(entryList, new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent, new Button { Tag = "copy", DataContext = rdpRow }));
            await Task.Delay(800); Show();
            CheckView(screen == "module-permission" && !moduleConnecting, "RDP shortcut row starts the connection consent flow"); GoBack(); ShowList();
            var rdpMenu = BuildEntryContext(rdpRow);
            CheckView(rdpMenu.Items.OfType<MenuItem>().Select(m => m.Header as string).Contains("Launch & copy") && rdpMenu.Items.OfType<MenuItem>().Any(m => m.Header as string == "Launch"), "RDP context menu offers both launch modes");
            CheckView(rdpMenu.Items.OfType<MenuItem>().Select(m => m.Header as string).SequenceEqual(new[] { "Launch", "Launch & copy", "Edit", "Duplicate", "Move to folder…", "Delete…" }), "RDP menu has only its launch actions and the shared entry commands");
            RunRdp(rdpEntry, false); await Render("79-rdp-consent");
            CheckView(screen == "module-permission" && !moduleConnecting && pageSubmit is null, "RDP launch requires explicit native-file consent and ignores queued Enter");
            GoBack(); CheckView(screen == "module-details" && !moduleConnecting, "RDP review can be cancelled without starting a connection");
            var rdpLaunches = 0; previewRdpLaunch = _ => { rdpLaunches++; return Task.CompletedTask; };
            clipboard.ClearOwned(); RunRdp(rdpEntry, false); UpdateLayout();
            Descendants<Button>(Body).Single(b => b.Content as string == "Launch").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            await Task.Delay(900); Show();
            CheckView(rdpLaunches == 1 && ((PreviewClipboard)clipboard).LastText == "", "RDP Launch starts only the connection without copying");
            RunRdp(rdpEntry, true); UpdateLayout();
            CheckView(screen == "module-permission", "Launch and copy requires its own clipboard-aware first-use review");
            Descendants<Button>(Body).Single(b => b.Content as string == "Launch & copy").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            await Task.Delay(900); Show();
            CheckView(rdpLaunches == 2 && ((PreviewClipboard)clipboard).LastText == "fictional-rdp-secret" && ((PreviewClipboard)clipboard).LastSensitive, "RDP Launch and copy uses sensitive password clipboard handling");
            for (var wait = 0; wait < 40 && moduleConnecting; wait++) await Task.Delay(100);
            previewRdpLaunch = null;
            ShowEditor(rdpEntry); UpdateLayout();
            LogicalDescendants(Body).OfType<CheckBox>().Single(c => c.Content is TextBlock { Text: "Start in full screen" }).IsChecked = false;
            Descendants<RadioButton>(Body).Single(b => b.Content as string == "Launch & copy").IsChecked = true;
            PressEnter(); search = "RDP test server"; ShowList(); UpdateLayout();
            var configuredRdpRow = entryList!.Items.Cast<RowModel>().Single();
            CheckView(configuredRdpRow.ActionLabel == "Launch & copy" && configuredRdpRow.ActionCopyVisibility == Visibility.Visible && configuredRdpRow.Item.Field("copyOnLaunch") == "true", $"RDP launch preference saves and updates the row icon and tooltip ({screen}, {modalDepth}, {configuredRdpRow.ActionLabel}, {configuredRdpRow.Item.Field("copyOnLaunch")})");
            ShowEditor(configuredRdpRow.Item); UpdateLayout();
            CheckView(!RdpProfile.From(configuredRdpRow.Item).FullScreen && LogicalDescendants(Body).OfType<CheckBox>().Single(c => c.Content is TextBlock { Text: "Start in full screen" }).IsChecked == false, "RDP windowed startup preference saves and reopens correctly");
            modules.Remove(rdpModule); ReloadModules(); ShowList();
            CheckView(!entryList!.Items.Cast<RowModel>().Single().Available && vault.Document.Items.Any(i => i.Id == rdpEntry.Id), "Uninstalling RDP preserves its encrypted entries");
            modules.Install(rdpModule); ReloadModules(); ShowList();
            CheckView(entryList!.Items.Cast<RowModel>().Single().Available, "Reinstalling RDP restores its entries");
            ShowModuleCatalog(); await Render("80-rdp-catalog");
            CheckView(Descendants<Button>(Body).Any(b => b.Content as string == "Remote Desktop  ✓"), "Catalog marks the installed RDP module");
            search = ""; ShowList(); ShowEditor(null, "sable.login", true); UpdateLayout();
            var smoothPage = Descendants<ScrollViewer>(Body).First();
            BrandTitle.Focus(); smoothPage.ScrollToHome(); UpdateLayout();
            SmoothScrolling.Wheel(smoothPage, -120);
            CheckView(!SystemParameters.ClientAreaAnimation || SmoothScrolling.IsAnimating(smoothPage), "Editor wheel starts a bounded animation when Windows animations are enabled");
            async Task FinishWheel(ScrollViewer scroll)
            {
                for (var wait = 0; wait < 100 && SmoothScrolling.IsAnimating(scroll); wait++) await Task.Delay(25);
                UpdateLayout(); CheckView(!SmoothScrolling.IsAnimating(scroll), "Wheel animation completes without an idle animation loop");
            }
            await FinishWheel(smoothPage);
            CheckView(smoothPage.VerticalOffset > 0, "Editor wheel scrolling reaches its destination");
            var endOffset = smoothPage.VerticalOffset;
            SmoothScrolling.Wheel(smoothPage, -120); SmoothScrolling.Wheel(smoothPage, 120);
            await FinishWheel(smoothPage);
            CheckView(smoothPage.VerticalOffset < endOffset, "Reversing the wheel reverses smoothly without a queued downward jump");
            ShowList(); ShowEditor(null, "sable.secret"); UpdateLayout();
            var multilineField = NamedSecret(); multilineField.Password = string.Join("\n", Enumerable.Range(0, 60).Select(i => "Scrollable fixture line " + i));
            await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle); UpdateLayout();
            var outerScroller = Descendants<ScrollViewer>(Body).First();
            var innerScroller = Descendants<ScrollViewer>(multilineField).First();
            innerScroller.ScrollToHome(); outerScroller.ScrollToHome(); UpdateLayout();
            var outerBefore = outerScroller.VerticalOffset;
            innerScroller.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, -120) { RoutedEvent = Mouse.PreviewMouseWheelEvent, Source = innerScroller });
            await FinishWheel(innerScroller);
            CheckView(innerScroller.VerticalOffset > 0 && outerScroller.VerticalOffset == outerBefore, "Wheel scrolls the multiline field before its enclosing page");
            innerScroller.ScrollToEnd(); UpdateLayout();
            innerScroller.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, -120) { RoutedEvent = Mouse.PreviewMouseWheelEvent, Source = innerScroller });
            await FinishWheel(outerScroller);
            CheckView(outerScroller.VerticalOffset > outerBefore, $"Wheel continues on the editor page after a multiline field reaches its edge (outer={outerScroller.VerticalOffset:0.0}/{outerScroller.ScrollableHeight:0.0}, inner={innerScroller.VerticalOffset:0.0}/{innerScroller.ScrollableHeight:0.0})");
            SmoothScrolling.Wheel(outerScroller, -120); ShowList(); await Task.Delay(30);
            var unloadedOffset = outerScroller.VerticalOffset; await Task.Delay(220);
            CheckView(outerScroller.VerticalOffset == unloadedOffset, "Leaving a page stops its scroll animation");
            var menu = new ContextMenu();
            foreach (var label in new[] { "Edit", "Move to folder…", "Delete…" }) menu.Items.Add(new MenuItem { Header = label });
            menu.ApplyTemplate(); menu.Measure(new Size(190, double.PositiveInfinity)); menu.Arrange(new Rect(0, 0, 190, menu.DesiredSize.Height)); menu.UpdateLayout();
            CheckView(Descendants<TextBlock>(menu).Where(t => t.Name == "Check").All(t => t.Visibility == Visibility.Collapsed), "Ordinary context actions have no checkbox gutter");
            await Render("21-context-menu", menu);
            // Local clipboard fixture: no access to the user's actual clipboard.
            ShowList(); ShowEditor(null, "sable.secret"); UpdateLayout();
            NamedInput("Label").Text = "Formatted email fixture";
            var formattedBox = NamedSecret();
            var richData = new DataObject(); richData.SetText("Hello café\nCell one\tCell two", TextDataFormat.UnicodeText);
            richData.SetData(DataFormats.Html, FormattedText.ClipboardHtml("<b>Hello café</b><table><tr><td>Cell one</td><td><i>Cell two</i></td></tr></table><script>alert(1)</script><img src='https://invalid.example/tracker'><span onclick='bad()' style='font-weight:bold;background-image:url(https://invalid.example/x)'>end</span>"), false);
            formattedBox.SelectAll(); formattedBox.RaiseEvent(new DataObjectPastingEventArgs(richData, false, DataFormats.Html));
            var richDraft = captureEditorDraft!();
            CheckView(System.Net.WebUtility.HtmlDecode(richDraft.Field("html")).Contains("<b>Hello café</b>") && richDraft.Field("html").Contains("<table>") && formattedBox.Password.StartsWith("Hello café") && !formattedBox.Text.Contains("café"), "Formatted secret paste retains bold, Unicode and tables while the editor stays masked");
            CheckView(!richDraft.Field("html").Contains("script") && !richDraft.Field("html").Contains("onclick") && !richDraft.Field("html").Contains("invalid.example"), "Formatted paste strips scripts, event handlers, tracking images and CSS URLs");
            PressEnter(formattedBox);
            var richSaved = vault.Document!.Items.Single(i => i.Label == "Formatted email fixture");
            var formattedCopy = content.Find("sable.secret")!.Copy(richSaved, "Copy");
            var outputData = new DataObject(); new FormattedClipboardWriter().Write(outputData, formattedCopy.Data);
            CheckView(outputData.GetDataPresent(DataFormats.Html, false) && outputData.GetText().Contains("café") && System.Net.WebUtility.HtmlDecode(FormattedText.ReadClipboardHtml((string)outputData.GetData(DataFormats.Html, false)!)).Contains("<b>Hello café</b>"), "Saved Text entry copies both CF_HTML and Unicode text with correct byte offsets");
            CheckView(formattedCopy.Sensitive, "Formatted secret copying retains secret clipboard protection");
            ShowEditor(richSaved); UpdateLayout(); NamedSecret().Password = "Changed plain text";
            CheckView(captureEditorDraft!().Field("html") == "", "Editing plain text removes stale formatting rather than copying outdated content");
            var selectionHtml = FormattedText.ClipboardHtml("<b>excluded-before selected-value excluded-after</b>");
            var selectionStart = System.Text.Encoding.UTF8.GetByteCount(selectionHtml[..selectionHtml.IndexOf("selected-value", StringComparison.Ordinal)]);
            selectionHtml = System.Text.RegularExpressions.Regex.Replace(selectionHtml, "StartFragment:[0-9]+", "StartFragment:" + selectionStart.ToString("D10"));
            selectionHtml = System.Text.RegularExpressions.Regex.Replace(selectionHtml, "EndFragment:[0-9]+", "EndFragment:" + (selectionStart + "selected-value".Length).ToString("D10"));
            var selectedOnly = FormattedText.ReadClipboardHtml(selectionHtml);
            CheckView(selectedOnly == "<b>selected-value</b>", "HTML selection retains ancestor bold formatting without including unselected context");
            var hugeRejected = false; try { FormattedText.Clean(new string('x', 100001)); } catch (InvalidDataException) { hugeRejected = true; }
            CheckView(hugeRejected, "HTML storage enforces a bounded input size");
            var malformedRejected = false; try { FormattedText.ReadClipboardHtml("Version:1.0\r\nStartFragment:99999999\r\nEndFragment:99999999\r\n<b>bad</b>"); } catch (InvalidDataException) { malformedRejected = true; }
            CheckView(malformedRejected, "Invalid HTML clipboard offsets are rejected");
            folder = null; search = ""; ShowList(); UpdateLayout();
            CheckView(!Descendants<Button>(Header).Any(b => b.ToolTip as string == "Rearrange entries"), "Header has no arrange-mode button");
            var createAligned = Descendants<Button>(Body).Single(b => System.Windows.Automation.AutomationProperties.GetName(b) == "Create entry or folder");
            var placement = createAligned.ContextMenu.CustomPopupPlacementCallback(new Size(160, 80), new Size(34, 32), new Point()).Single();
            CheckView(placement.Point.X + 160 == 34 && placement.Point.Y == 32, "Create menu aligns its right edge with the plus button");
            var moveItem = vault.Document.Items.First(i => i.DeletedAt is null && i.FolderId is null); var destinationFolder = vault.Document.Folders.First();
            var moveData = new DataObject("SableLatch/item-id", moveItem.Id.ToString());
            CheckView(!OwnDrag(moveData, out _), "External item-ID drag data cannot move vault entries");
            activeDragItem = moveItem.Id;
            CheckView(OwnDrag(moveData, out _), "Only the active in-app drag is accepted");
            var chipTarget = folderChips!.Children.OfType<Button>().Single(b => b.Tag is Guid id && id == destinationFolder.Id);
            CheckView(MoveIntoFolder(moveItem.Id, destinationFolder.Id) && vault.Document.Items.Single(i => i.Id == moveItem.Id).FolderId == destinationFolder.Id, "Dragging into a folder persists the destination and removes the source row");
            UpdateLayout(); var folderContent = chipTarget.Content;
            var chipBounds = folderChips!.Children.OfType<Button>().ToDictionary(b => b, b => new Rect(b.TranslatePoint(new Point(), folderChips), b.RenderSize));
            bool ChipsUnchanged() { UpdateLayout(); return ReferenceEquals(chipTarget.Content, folderContent) && chipBounds.All(pair => pair.Value == new Rect(pair.Key.TranslatePoint(new Point(), folderChips), pair.Key.RenderSize)); }
            var flashTask = FlashFolder(chipTarget); await Task.Delay(70);
            CheckView(ChipsUnchanged(), "Folder label fade-out preserves exact chip sizes and sibling positions");
            FolderConfirmationAdorner? feedback = null;
            for (var wait = 0; wait < 50 && !flashTask.IsCompleted; wait++)
            {
                feedback = System.Windows.Documents.AdornerLayer.GetAdornerLayer(chipTarget)?.GetAdorners(chipTarget)?.OfType<FolderConfirmationAdorner>().SingleOrDefault();
                if (feedback?.Opacity > .9 && ((UIElement)folderContent).Opacity < .1) break;
                await Task.Delay(20);
            }
            CheckView(feedback is not null && feedback.Opacity > .9 && ((UIElement)folderContent).Opacity < .1 && ChipsUnchanged(), "Centered folder check is a non-layout overlay with the original label still in place");
            await Render("71-folder-drop");
            await flashTask;
            CheckView(ChipsUnchanged() && ((UIElement)folderContent).Opacity == 1 && !folderConfirmations.Contains(chipTarget), "Folder fade-in restores the original label without resizing or leftover overlay state");
            CheckView(!MoveIntoFolder(moveItem.Id, Guid.NewGuid()), "Dropping into a nonexistent folder is rejected");
            CheckView(MoveIntoFolder(moveItem.Id, null), "Folder entries can move back to the root"); activeDragItem = null;
            var folderA = new VaultFolder { Name = "Projects", Order = 100 }; var folderB = new VaultFolder { Name = "Personal", Order = 101 }; var folderC = new VaultFolder { Name = "Archive", Order = 102 };
            var folderChild = new VaultFolder { Name = "Child", ParentId = folderA.Id };
            Change(d => d.Folders.AddRange([folderA, folderB, folderC, folderChild])); ShowList(); UpdateLayout();
            var folderData = new DataObject("SableLatch/folder-id", folderA.Id.ToString());
            CheckView(!OwnFolderDrag(folderData, out _), "External folder-ID drags cannot move vault folders");
            var gestureChip = folderChips!.Children.OfType<Button>().Single(b => b.Tag is Guid id && id == folderA.Id);
            var pointer = new Point(); var pressed = true; var dragStarts = 0; var initialModalDepth = modalDepth;
            previewFolderPointer = _ => pointer; previewFolderPressed = _ => pressed;
            previewFolderDrag = (source, data) =>
            {
                dragStarts++;
                CheckView(ReferenceEquals(source, gestureChip) && OwnFolderDrag(data, out var dragged) && dragged == folderA.Id
                    && modalDepth == initialModalDepth + 1 && Mouse.Captured is null,
                    "Routed folder gesture starts an owned modal drag and releases button capture");
            };
            void FolderDown()
            {
                pointer = new Point();
                gestureChip.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                    { RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent });
            }
            void FolderMove(double distance)
            {
                pointer = new Point(distance, distance);
                // This is the event state produced by ButtonBase while the button is pressed.
                gestureChip.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount)
                    { RoutedEvent = Mouse.MouseMoveEvent, Handled = true });
            }
            var threshold = SystemParameters.MinimumHorizontalDragDistance + 2;
            try
            {
                FolderDown(); FolderMove(1);
                CheckView(dragStarts == 0, "Folder movement below the system drag threshold remains a click");
                gestureChip.CaptureMouse(); FolderMove(threshold);
                CheckView(dragStarts == 1 && activeDragFolder is null && modalDepth == initialModalDepth,
                    "Handled button movement starts a folder drag and resets modal ownership afterward");
                FolderMove(threshold + 5);
                CheckView(dragStarts == 1, "One held folder gesture cannot start two drag loops");
                FolderDown(); pressed = false; FolderMove(threshold); pressed = true;
                CheckView(dragStarts == 1, "Released mouse movement cannot start a folder drag");
                FolderDown(); gestureChip.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                    { RoutedEvent = UIElement.PreviewMouseLeftButtonUpEvent }); FolderMove(threshold);
                CheckView(dragStarts == 1, "Mouse-up cancels the pending folder gesture");
                FolderDown(); gestureChip.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount)
                    { RoutedEvent = Mouse.LostMouseCaptureEvent }); FolderMove(threshold);
                CheckView(dragStarts == 1, "Lost capture cancels the pending folder gesture");
                FolderDown(); busy = true; FolderMove(threshold); busy = false;
                CheckView(dragStarts == 1, "Busy state prevents starting a pending folder drag");
                previewFolderDrag = (_, data) => { CheckView(OwnFolderDrag(data, out var dragged) && PlaceFolder(dragged, 0), "Routed folder drag can reorder siblings"); };
                FolderDown(); FolderMove(threshold);
                CheckView(vault.Document.Folders.Where(f => f.ParentId is null).OrderBy(f => f.Order).First().Id == folderA.Id,
                    "Folder gesture reorder persists the new sibling order");
                gestureChip = folderChips!.Children.OfType<Button>().Single(b => b.Tag is Guid id && id == folderA.Id);
                previewFolderDrag = (_, data) => { CheckView(OwnFolderDrag(data, out var dragged) && MoveFolderInto(dragged, folderB.Id), "Routed folder drag can nest into another folder"); };
                FolderDown(); FolderMove(threshold);
                CheckView(vault.Document.Folders.Single(f => f.Id == folderA.Id).ParentId == folderB.Id
                    && vault.Document.Folders.Single(f => f.Id == folderChild.Id).ParentId == folderA.Id,
                    "Folder gesture nesting preserves descendants");
                MoveFolderInto(folderA.Id, null); UpdateLayout();
            }
            finally { previewFolderPointer = null; previewFolderPressed = null; previewFolderDrag = null; busy = false; Mouse.Capture(null); }
            activeDragFolder = folderA.Id;
            CheckView(OwnFolderDrag(folderData, out _) && !OwnFolderDrag(new DataObject("SableLatch/folder-id", folderB.Id.ToString()), out _), "Folder dragging accepts only the active source");
            var folderChip = folderChips!.Children.OfType<Button>().Single(b => b.Tag is Guid id && id == folderB.Id);
            CheckView(folderChip.ContextMenu.Items.OfType<MenuItem>().Any(m => m.Header as string == "Move folder…"), "Folder context menu offers Move folder");
            CheckView(FolderDropEdge(1, 100) == -1 && FolderDropEdge(50, 100) == 0 && FolderDropEdge(99, 100) == 1, "Folder edges reorder while its center selects nesting");
            ShowFolderMarker(folderChip, false); await Render("81-folder-insertion");
            CheckView(folderMarker is not null && folderMarker.LineHeight > 0, "Folder reorder has a visible insertion marker"); ClearFolderMarker();
            CheckView(PlaceFolder(folderC.Id, 0) && vault.Document.Folders.Where(f => f.ParentId is null).OrderBy(f => f.Order).First().Id == folderC.Id, "Folder drag reorders persisted siblings");
            CheckView(!MoveFolderInto(folderA.Id, folderChild.Id) && !MoveFolderInto(folderA.Id, folderA.Id), "Folder drag rejects nesting into itself or a descendant");
            CheckView(MoveFolderInto(folderA.Id, folderB.Id) && vault.Document.Folders.Single(f => f.Id == folderChild.Id).ParentId == folderA.Id, "Folder drop nests the whole subtree");
            folder = folderB.Id; ShowList();
            CheckView(MoveFolderInto(folderA.Id, null), "Folder drag can move a subtree to the root"); activeDragFolder = null; folder = null; ShowList();
            ShowMoveFolder(vault.Document.Folders.Single(f => f.Id == folderA.Id)); UpdateLayout();
            var folderPicker = Descendants<ComboBox>(Body).Single();
            CheckView(folderPicker.Items.Cast<string>().All(s => !s.Contains("Projects")), "Folder move picker hides self and descendants");
            folderPicker.IsDropDownOpen = false; folderPicker.SelectedItem = folderPicker.Items.Cast<string>().Single(s => s.EndsWith(folderB.Id.ToString()[..4])); PressEnter();
            CheckView(vault.Document.Folders.Single(f => f.Id == folderA.Id).ParentId == folderB.Id, "Move folder form saves the selected destination");
            ShowFolderEditor(vault.Document.Folders.Single(f => f.Id == folderA.Id)); UpdateLayout();
            Descendants<ComboBox>(Body).Single().SelectedItem = "All items (root)"; PressEnter();
            CheckView(vault.Document.Folders.Single(f => f.Id == folderA.Id).ParentId is null, "Edit folder can change its parent");
            var originalEntry = vault.Document.Items.First(i => i.ContentType == "sable.secret" && i.DeletedAt is null && i.Advanced?.Action?.Enabled != true);
            var originalPayload = originalEntry.Payload.GetRawText(); var beforeDuplicates = vault.Document.Items.Count;
            DuplicateEntry(originalEntry); UpdateLayout(); var draftId = captureEditorDraft!().Id;
            CheckView(screen == "editor" && editorIsDuplicate && draftId != originalEntry.Id && vault.Document.Items.Count == beforeDuplicates, "Duplicate opens an independent unsaved editor immediately");
            GoBack(); CheckView(vault.Document.Items.Count == beforeDuplicates, "Cancelling a duplicate leaves no extra entry");
            ShowList(); DuplicateEntry(originalEntry); UpdateLayout();
            Descendants<TextBox>(Body).Single(t => System.Windows.Automation.AutomationProperties.GetName(t).StartsWith("Label")).Text = "Edited duplicate";
            await Render("82-duplicate-editor"); PressEnter();
            var savedDuplicate = vault.Document.Items.Single(i => i.Label == "Edited duplicate");
            CheckView(vault.Document.Items.Count == beforeDuplicates + 1 && savedDuplicate.Id != originalEntry.Id && savedDuplicate.CreatedAt is not null && vault.Document.Items.Single(i => i.Id == originalEntry.Id).Payload.GetRawText() == originalPayload, "Saving a duplicate creates a separate entry and leaves its original intact");
            var duplicateRow = new RowModel { Item = savedDuplicate, Title = savedDuplicate.Label, Subtitle = "", Symbol = "", Available = true };
            CheckView(BuildEntryContext(duplicateRow).Items.OfType<MenuItem>().Any(m => m.Header as string == "Duplicate"), "Entry context menu includes Duplicate");
            var duplicateRdp = vault.Document.Items.Single(i => i.ContentType == rdpModule.Manifest.ContentType);
            DuplicateEntry(duplicateRdp); UpdateLayout();
            CheckView(captureEditorDraft!().Field("password") == "fictional-rdp-secret" && Descendants<PasswordBox>(Body).Single().Password == "fictional-rdp-secret" && vault.Document.Items.Count == beforeDuplicates + 1, "RDP duplication preserves masked credentials without saving or launching");
            GoBack();
            ShowSettings(); UpdateLayout();
            await CheckSableFeatures(CheckView, Render); ShowSettings(); UpdateLayout();
            var finalQuit = Descendants<Button>(Body).Single(b => b.Content as string == "Quit");
            finalQuit.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            finalQuit.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            CheckView(quitting && !vault.IsUnlocked && !IsVisible, "Confirmed second Quit closes the app and releases the unlocked vault");
            File.WriteAllLines(Path.Combine(output, "interaction-checks.txt"), checks);
            File.WriteAllText(Path.Combine(output, "ui-checks.txt"), "PASS: setup, list, login editor, settings, clipboard settings, rearrange, recovery and lock render.\nPASS: secret canaries absent from list text controls.\nPASS: editor Save persists a multiline text item.\nPASS: search filters the actual list.\nPASS: disabling a content module makes its rows unavailable.\nPASS: pin sets both session policy and the native topmost property.\nPASS: lock drops the document and list references even when pinned.\n");
            File.WriteAllText(Path.Combine(output, "complete.txt"), "complete");
            async Task Render(string name, FrameworkElement? element = null)
            {
                await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                if (screen is "setup" or "recovery-key" or "onboarding-ready") await Task.Delay(300);
                UpdateLayout();
                var target = element ?? this;
                var bitmap = new RenderTargetBitmap(Math.Max(1, (int)target.ActualWidth), Math.Max(1, (int)target.ActualHeight), 96, 96, PixelFormats.Pbgra32); bitmap.Render(target);
                var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using var stream = File.Create(Path.Combine(output, name + ".png")); encoder.Save(stream);
            }
        }
        catch (Exception ex) { Directory.CreateDirectory(App.DataDirectory); File.WriteAllText(Path.Combine(App.DataDirectory, "preview-error.txt"), ex.ToString()); }
        finally { if (!quitting) { quitting = true; Close(); } Application.Current.Shutdown(); }
#else
        await Task.CompletedTask;
#endif
    }
}
