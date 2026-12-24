using System.Runtime.InteropServices;

namespace SableLatch.Desktop;

// Best-effort Windows mitigations for this process. They reduce incidental exposure;
// they do not stop malware that already runs as the same Windows user.
internal static class ProcessHardening
{
    private const int ExtensionPointDisable = 6;

    internal static void Apply()
    {
        // A Windows version without one of these must still start Sable.
        try { ApplyPolicies(); } catch (EntryPointNotFoundException) { }
    }

    private static void ApplyPolicies()
    {
        // Keep heap contents, which can include opened entries, out of Windows crash reports.
        _ = WerSetFlags(1);
        // Block AppInit DLLs, legacy IMEs and other in-process extension points. Programs that
        // Sable launches do not inherit this policy; check that before adding another one.
        uint extensionPoints = 1;
        _ = SetProcessMitigationPolicy(ExtensionPointDisable, ref extensionPoints, sizeof(uint));
    }

    internal static bool BlocksExtensionPoints(IntPtr process) =>
        GetProcessMitigationPolicy(process, ExtensionPointDisable, out var flags, sizeof(uint)) && (flags & 1) != 0;

    internal static bool CrashReportsOmitHeap() => WerGetFlags(GetCurrentProcess(), out var flags) == 0 && (flags & 1) != 0;

    [DllImport("kernel32")] private static extern int WerSetFlags(uint flags);
    [DllImport("kernel32")] private static extern int WerGetFlags(IntPtr process, out uint flags);
    [DllImport("kernel32")] private static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32", SetLastError = true)] private static extern bool SetProcessMitigationPolicy(int policy, ref uint value, nint length);
    [DllImport("kernel32", SetLastError = true)] private static extern bool GetProcessMitigationPolicy(IntPtr process, int policy, out uint value, nint length);
}
