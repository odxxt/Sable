using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace SableLatch.Desktop.Downloads;

internal static class DownloadVideoProcess
{
    private const int MaximumOutputLine = 8 * 1024 * 1024;

    internal static async Task RunAsync(string executable, IEnumerable<string> arguments, string workspace,
        TimeSpan limit, Action<string> onStdout, CancellationToken ct)
    {
        DownloadVideoTools.RejectLinkedPath(workspace);
        var temp = Path.Combine(workspace, "runtime");
        DownloadVideoTools.RejectLinkedPath(temp);
        Directory.CreateDirectory(temp);
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = workspace
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        start.Environment.Clear();
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        start.Environment["SystemRoot"] = start.Environment["WINDIR"] = windows;
        start.Environment["SystemDrive"] = Path.GetPathRoot(windows)?.TrimEnd(Path.DirectorySeparatorChar);
        start.Environment["ComSpec"] = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        start.Environment["PATH"] = Path.GetDirectoryName(executable) + Path.PathSeparator + Environment.SystemDirectory;
        start.Environment["TEMP"] = temp;
        start.Environment["TMP"] = temp;
        start.Environment["DENO_DIR"] = temp;
        start.Environment["DENO_NO_UPDATE_CHECK"] = "1";
        start.Environment["PYTHONUTF8"] = "1";

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(limit);
        using var job = SafeDownloadJob.Create();
        timeout.Token.ThrowIfCancellationRequested();
        using var process = Process.Start(start) ?? throw new IOException("Could not start the video tool.");
        try
        {
            job.Assign(process);
            process.StandardInput.Close();
            var stderr = ReadAsync(process.StandardError, null, timeout.Token);
            await ReadAsync(process.StandardOutput, onStdout, timeout.Token).ConfigureAwait(false);
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            await stderr.ConfigureAwait(false);
            if (process.ExitCode != 0)
                throw new IOException("The video tool could not complete the operation. Check the source and temporarily available disk space.");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new IOException("The video tool timed out.");
        }
        finally
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (Exception error) when (error is InvalidOperationException or Win32Exception) { }
        }
    }

    private static async Task ReadAsync(TextReader reader, Action<string>? sink, CancellationToken ct)
    {
        var buffer = new char[8192];
        var line = sink == null ? null : new StringBuilder();
        while (true)
        {
            var count = await reader.ReadAsync(buffer.AsMemory(), ct).ConfigureAwait(false);
            if (count == 0) break;
            if (line == null) continue;
            var start = 0;
            for (var i = 0; i < count; i++)
            {
                if (buffer[i] != '\n') continue;
                Append(start, i - start);
                sink!(line.ToString().TrimEnd('\r'));
                line.Clear();
                start = i + 1;
            }
            Append(start, count - start);
        }
        if (line is { Length: > 0 }) sink!(line.ToString());
        return;

        void Append(int start, int count)
        {
            if (line!.Length + count > MaximumOutputLine) throw new InvalidDataException("The video service returned too much information.");
            line.Append(buffer, start, count);
        }
    }

    private sealed class SafeDownloadJob : SafeHandleZeroOrMinusOneIsInvalid
    {
        private const uint KillOnClose = 0x2000;

        private SafeDownloadJob() : base(true) { }

        internal static SafeDownloadJob Create()
        {
            var job = CreateJobObject(IntPtr.Zero, null);
            if (job.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
            var limits = new ExtendedLimits { Basic = new BasicLimits { LimitFlags = KillOnClose } };
            if (SetInformationJobObject(job, 9, ref limits, (uint)Marshal.SizeOf<ExtendedLimits>())) return job;
            var error = Marshal.GetLastWin32Error();
            job.Dispose();
            throw new Win32Exception(error);
        }

        internal void Assign(Process process)
        {
            if (!AssignProcessToJobObject(this, process.SafeHandle))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not contain the video tool process.");
        }

        protected override bool ReleaseHandle() => CloseHandle(handle);

        [StructLayout(LayoutKind.Sequential)]
        private struct BasicLimits
        {
            internal long PerProcessUserTimeLimit;
            internal long PerJobUserTimeLimit;
            internal uint LimitFlags;
            internal nuint MinimumWorkingSetSize;
            internal nuint MaximumWorkingSetSize;
            internal uint ActiveProcessLimit;
            internal nuint Affinity;
            internal uint PriorityClass;
            internal uint SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct IoCounters
        {
            internal ulong ReadOperationCount, WriteOperationCount, OtherOperationCount;
            internal ulong ReadTransferCount, WriteTransferCount, OtherTransferCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ExtendedLimits
        {
            internal BasicLimits Basic;
            internal IoCounters Io;
            internal nuint ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
        }

        [DllImport("kernel32.dll", EntryPoint = "CreateJobObjectW", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeDownloadJob CreateJobObject(IntPtr attributes, string? name);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetInformationJobObject(SafeDownloadJob job, int informationClass,
            ref ExtendedLimits information, uint informationLength);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool AssignProcessToJobObject(SafeDownloadJob job, SafeProcessHandle process);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(IntPtr handle);
    }
}
