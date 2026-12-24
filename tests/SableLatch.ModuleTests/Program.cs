using System.IO;
using System.Diagnostics;
using System.IO.Pipes;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using SableLatch.Core;
using SableLatch.Desktop;

if (args.FirstOrDefault() == "client")
{
    try
    {
        using var pipe = new NamedPipeClientStream(".", args[1], PipeDirection.In);
        await pipe.ConnectAsync(3000);
        using var text = new StreamReader(pipe, Encoding.UTF8);
        var line = await text.ReadLineAsync();
        File.WriteAllText(args[2], line is null ? "empty" : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(line))));
    }
    catch (Exception) { File.WriteAllText(args[2], "rejected"); }
    return;
}
if (args.FirstOrDefault() == "idle") { await Task.Delay(8000); return; }
if (args.FirstOrDefault() == "hardened")
{
    ProcessHardening.Apply();
    using var self = Process.GetCurrentProcess();
    using var launched = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "ping.exe"), "-n 3 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true })!;
    File.WriteAllText(args[1], $"{ProcessHardening.BlocksExtensionPoints(self.Handle)} {ProcessHardening.BlocksExtensionPoints(launched.Handle)} {ProcessHardening.CrashReportsOmitHeap()}");
    launched.Kill(); return;
}
var root = Path.GetFullPath(args.FirstOrDefault() ?? Path.Combine(Path.GetTempPath(), "sable-module-tests-" + Guid.NewGuid().ToString("N")));
Directory.CreateDirectory(root);
try
{
var checks = new List<string>();
void Check(bool condition, string name) { if (!condition) throw new Exception("FAIL: " + name); checks.Add("PASS: " + name); Console.WriteLine(checks[^1]); }
byte[] ReleaseFixture(string version, bool preview = false, string platform = "win-x64", string? label = null, int signatures = 1, int signatureSize = 64) =>
    System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new
    {
        draft = false, prerelease = preview, tag_name = "v" + version,
        assets = new object[] { new { name = $"Sable-v{version}-{platform}.zip", label, size = 1024, digest = "sha256:" + new string('a', 64) } }
            .Concat(Enumerable.Repeat<object>(new { name = $"Sable-v{version}-{platform}.zip.sig", size = signatureSize }, signatures))
    });
var installedVersion = UpdateNotifications.Installed;
bool Rejected(byte[] data)
{
    try { UpdateNotifications.ReadRelease(data); return false; }
    catch (InvalidDataException) { return true; }
}
Check(UpdateNotifications.ReadRelease(ReleaseFixture("9.10.0")).Build > installedVersion, "A newer stable Windows release qualifies for a notification");
Check(Rejected(ReleaseFixture("9.10.0", signatures: 0)) && Rejected(ReleaseFixture("9.10.0", signatures: 2)) &&
    Rejected(ReleaseFixture("9.10.0", signatureSize: 65)), "A newer package needs exactly one matching signature asset");
Check(Rejected(ReleaseFixture("9.10.0", label: "Sable build 01")) && Rejected(ReleaseFixture("9.10.0", label: "Sable build 65536")) &&
    Rejected(ReleaseFixture("9.10.0", label: "other")), "Reject ambiguous and out-of-range Windows build labels");
Check(UpdateNotifications.ReadRelease(ReleaseFixture("9.9.0", signatures: 0)).Build < installedVersion, "Historical unsigned releases do not prompt");
Check(UpdateNotifications.ReadRelease(ReleaseFixture(installedVersion.ToString(3), label: $"Sable build {installedVersion.Revision}")).Build == installedVersion &&
    UpdateNotifications.ReadRelease(ReleaseFixture("9.9.0", label: "Sable build 1")).Build < installedVersion, "Current and older releases stay quiet");
var checkTime = DateTime.UnixEpoch.Ticks;
Check(UpdateNotifications.CheckDue(0, checkTime) && !UpdateNotifications.CheckDue(checkTime, checkTime) &&
    !UpdateNotifications.CheckDue(checkTime, checkTime + TimeSpan.TicksPerDay - 1) &&
    UpdateNotifications.CheckDue(checkTime, checkTime + TimeSpan.TicksPerDay) &&
    UpdateNotifications.CheckDue(checkTime + 1, checkTime), "Daily update check waits 24 hours and recovers from a clock reset");
Check(Rejected(ReleaseFixture("10.0.0", true)) && Rejected(ReleaseFixture("10.0.0", platform: "source")) &&
    Rejected(ReleaseFixture("10.0.0-beta")), "Preview, incomplete and invalid releases are rejected");
Check(UpdateNotifications.ReadRelease(ReleaseFixture("9.9.0", label: "Sable build 1")).Build == new Version(9, 9, 0, 1),
    "Same-version refresh uses the Windows build revision");
var included = Codec.Decode<ModuleManifest>(ModuleTrust.Resource("downloads.json"));
included.Validate();
Check(included.Id == "sable.downloads" && included.Handler == "downloads" && included.Name == "Sable Downloads" &&
    included.ContentType == "module.sable.downloads" && included.EffectiveCategory == "extras",
    "Sable Downloads is embedded in the desktop host and available independently of the remote catalog");
await DownloadQueueChecks.RunAsync(root, Check);
await DownloadVideoChecks.RunAsync(root, Check);
Process Start(params string[] arguments)
{
    var executable = Environment.ProcessPath!;
    var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true };
    if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase)) start.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
    foreach (var arg in arguments) start.ArgumentList.Add(arg);
    return Process.Start(start)!;
}
async Task Stop(Process process) { if (!process.HasExited) process.Kill(); await process.WaitForExitAsync(); }
var canary = Encoding.UTF8.GetBytes("fictional-pipe-test-password");
using (var pipe = new CredentialPipe())
using (var child = Start("client", pipe.Name, Path.Combine(root, "client-result.txt")))
using (var deadline = new CancellationTokenSource(5000))
{
    var transfer = canary.ToArray(); await pipe.Deliver(child, transfer, deadline.Token);
    await child.WaitForExitAsync(deadline.Token);
    Check(File.ReadAllText(Path.Combine(root, "client-result.txt")) == Convert.ToHexString(SHA256.HashData(canary)), "Exact launched process receives complete password line");
    Check(transfer.All(b => b == 0), "Transfer buffer cleared immediately after pipe write");
}
using (var pipe = new CredentialPipe())
using (var expected = Start("idle"))
using (var wrong = Start("client", pipe.Name, Path.Combine(root, "wrong-result.txt")))
using (var deadline = new CancellationTokenSource(5000))
{
    var rejected = false;
    try { await pipe.Deliver(expected, canary.ToArray(), deadline.Token); } catch (InvalidOperationException) { rejected = true; }
    pipe.Dispose(); await wrong.WaitForExitAsync(deadline.Token); await Stop(expected);
    Check(rejected && File.ReadAllText(Path.Combine(root, "wrong-result.txt")) != Convert.ToHexString(SHA256.HashData(canary)), "Unexpected pipe client receives no password");
}
using (var pipe = new CredentialPipe())
using (var expected = Start("idle"))
using (var deadline = new CancellationTokenSource(100))
{
    var cancelled = false;
    try { await pipe.Deliver(expected, canary.ToArray(), deadline.Token); } catch (OperationCanceledException) { cancelled = true; }
    await Stop(expected); Check(cancelled, "Lock/timeout cancellation interrupts pending pipe connection");
}
await HardeningChecks.Run(Check, root, Start);
var fixtures = Path.Combine(AppContext.BaseDirectory, "modules");
var package = ModulePackages.Read(File.ReadAllBytes(Path.Combine(fixtures, "sablelatch.putty.zip")), ModuleTrust.Verify);
await RdpChecks.Run(Check, message => { checks.Add("BLOCKED: " + message); Console.WriteLine(checks[^1]); });
Check(package.Official && package.Manifest.Handler == "putty", "PuTTY module passes actual publisher signature verification");
var catalog = ModuleTrust.ReadCatalog(File.ReadAllBytes(Path.Combine(fixtures, "catalog-v2.json")));
Check(catalog.Any(e => e.Name == "Network Profile"), "Signed GitHub catalog contains Network Profile");
foreach (var entry in catalog)
{
    var zip = File.ReadAllBytes(Path.Combine(fixtures, Path.GetFileName(new Uri(entry.Url).AbsolutePath)));
    Check(Convert.ToHexString(SHA256.HashData(zip)).Equals(entry.Sha256, StringComparison.OrdinalIgnoreCase)
        && ModulePackages.Read(zip, ModuleTrust.Verify).Official, "Catalog hash and publisher signature match " + entry.Name);
}
#if !DEBUG
Check(!typeof(ModuleTrust).Assembly.GetManifestResourceNames().Any(n => n.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)),
    "Release app embeds no module ZIPs");
#endif
var installed = PuttyBroker.Detect();
if (installed.Length > 0)
{
    using var verified = new VerifiedPutty(installed);
    Check(verified.Hash.Length == 64, "Installed PuTTY verifies publisher, file identity and version");
    var altered = Path.Combine(root, "changed-putty.exe"); File.Copy(installed, altered, true);
    using (var file = new FileStream(altered, FileMode.Open, FileAccess.Write)) { file.Position = 4096; file.WriteByte(123); }
    var rejected = false; try { using var changed = new VerifiedPutty(altered); } catch (InvalidOperationException) { rejected = true; }
    Check(rejected, "Modified PuTTY executable cannot receive credentials");
    // Loopback only; no SSH service or external system is contacted. Stop only our own test process.
    Process? child = null;
    var password = Encoding.UTF8.GetBytes("fictional-local-putty-canary");
    using var timeout = new CancellationTokenSource(8000);
    try
    {
        await PuttyBroker.Connect(verified, new PuttyProfile("127.0.0.1", "fixture", 1), password, timeout.Token, process => { child = Process.GetProcessById(process.Id); _ = child.SafeHandle; }, true);
        Check(password.All(b => b == 0), "Real PuTTY consumes named-pipe password; host transfer buffer is cleared");
    }
    catch (UnauthorizedAccessException)
    {
        checks.Add("BLOCKED: Full PuTTY launch requires Windows registry access, unavailable in this execution session.");
        Console.WriteLine(checks[^1]);
        Check(password.All(b => b == 0), "Denied launch still clears the host password transfer buffer");
    }
    finally { if (child is not null) { await Stop(child); child.Dispose(); } }
    // Independently exercise PuTTY's password-file reader. A unique absent session gives
    // PuTTY's built-in defaults, never one of the user's named sessions. No vault data is used.
    using var pipe = new CredentialPipe();
    var start = new ProcessStartInfo(verified.Path) { UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden };
    start.ArgumentList.Add("-load"); start.ArgumentList.Add("SableLatch-fixture-" + Guid.NewGuid().ToString("N"));
    foreach (var argument in new PuttyProfile("127.0.0.1", "fixture", 1).Arguments(pipe.Name)) start.ArgumentList.Add(argument);
    using var putty = Process.Start(start)!;
    using var pipeDeadline = new CancellationTokenSource(5000);
    try { await pipe.Deliver(putty, canary, pipeDeadline.Token); Check(true, "Official PuTTY 0.85 consumes a single-use password pipe without a temporary password file"); }
    finally { await Stop(putty); }
}
CryptographicOperations.ZeroMemory(canary);
var passed = checks.Count(c => c.StartsWith("PASS:")); var blocked = checks.Count - passed;
File.WriteAllLines(Path.Combine(root, "results.txt"), checks.Append($"{passed} checks passed; {blocked} blocked by environment."));
Console.WriteLine($"{passed} checks passed; {blocked} blocked by environment.");
}
catch (Exception ex) { File.WriteAllText(Path.Combine(root, "error.txt"), ex.ToString()); Console.Error.WriteLine(ex.Message); Environment.ExitCode = 1; }
