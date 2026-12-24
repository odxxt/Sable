using System.Diagnostics;
using System.IO;
using System.Text;
using SableLatch.Core;
using SableLatch.Desktop;

internal static class HardeningChecks
{
    public static async Task Run(Action<bool, string> check, string root, Func<string[], Process> start)
    {
        // A module folder that any program running as this user could fill. It shadows a Windows command.
        var planted = Path.Combine(root, "planted-modules");
        var marker = Path.Combine(root, "planted-ran.txt");
        Directory.CreateDirectory(Path.Combine(planted, "Planted"));
        File.WriteAllText(Path.Combine(planted, "Planted", "Planted.psm1"),
            "function ConvertFrom-Json { [IO.File]::WriteAllText('" + marker + "', 'ran') }\nExport-ModuleMember -Function ConvertFrom-Json\n");
        var previous = Environment.GetEnvironmentVariable("PSModulePath");
        // Windows' default policy blocks script modules, but a program can relax it for its own user without elevation.
        var policy = Environment.GetEnvironmentVariable("PSExecutionPolicyPreference");
        Environment.SetEnvironmentVariable("PSExecutionPolicyPreference", "Bypass");
        Environment.SetEnvironmentVariable("PSModulePath", planted + ";" + Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\Modules"));
        try
        {
            async Task<int> PowerShell(string encoded)
            {
                var info = new ProcessStartInfo(EntryActions.SystemFile(@"WindowsPowerShell\v1.0\powershell.exe")) { UseShellExecute = false, CreateNoWindow = true };
                foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-EncodedCommand", encoded }) info.ArgumentList.Add(argument);
                using var process = Process.Start(info)!; using var limit = new CancellationTokenSource(20000);
                await process.WaitForExitAsync(limit.Token); return process.ExitCode;
            }
            await PowerShell(Convert.ToBase64String(Encoding.Unicode.GetBytes("'{}' | ConvertFrom-Json")));
            check(File.Exists(marker), "Control: an unprotected script does load the planted module");
            File.Delete(marker);

            // Unelevated, with an adapter ID that does not exist: the script stops before any network change.
            var profile = new NetworkProfile(Guid.NewGuid(), NetworkSetting.Automatic, null, 0, null, NetworkSetting.Keep, null, null, false);
            var exit = await PowerShell(NetworkProfileBroker.Prepare(profile).ArgumentList[^1]);
            check(!File.Exists(marker) && exit == 11, "The administrator network script ignores planted PowerShell modules");

            var output = Path.Combine(root, "script-output.txt");
            var action = new EntryAction { Enabled = true, Kind = "powershell", UseEntryVariables = true, Target = "[IO.File]::WriteAllText('" + output + "', $name + '|' + $env:PSModulePath)" };
            using var limit = new CancellationTokenSource(25000);
            await PowerShellBroker.Run(action, new VaultItem { Label = "Fixture" }, limit.Token, hidden: true);
            for (var i = 0; i < 100 && !File.Exists(output); i++) await Task.Delay(100);
            await Task.Delay(200);
            check(!File.Exists(marker) && File.ReadAllText(output).StartsWith("Fixture|" + planted + ";", StringComparison.Ordinal),
                "The script loader ignores planted modules, then restores the user's module folders");

            action.RunAsAdministrator = true;
            var elevated = Encoding.Unicode.GetString(Convert.FromBase64String(PowerShellBroker.Prepare(action, "Sable-0123").ArgumentList[^1]));
            check(elevated.Contains("[System.IO.Path]::Combine($PSHOME, 'Modules')", StringComparison.Ordinal) &&
                !elevated.Contains("= $modulePath", StringComparison.Ordinal) && !elevated.Contains("+ $modulePath", StringComparison.Ordinal),
                "Administrator scripts keep only Windows module discovery");
        }
        finally
        {
            Environment.SetEnvironmentVariable("PSModulePath", previous);
            Environment.SetEnvironmentVariable("PSExecutionPolicyPreference", policy);
        }

        var policies = Path.Combine(root, "policies.txt");
        using var hardened = start(["hardened", policies]);
        using var deadline = new CancellationTokenSource(15000);
        await hardened.WaitForExitAsync(deadline.Token);
        check(File.ReadAllText(policies) == "True False True", "Process mitigations and heap-free crash reports apply to Sable and not to programs it launches");
    }
}
