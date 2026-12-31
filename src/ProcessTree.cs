// Windows PowerShell 5.1 / .NET Framework. No shell or command string evaluation.
// Assign the suspended process to a kill-on-close job before it can start children.
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Threading;

namespace PairDesk {
    public sealed class Capture {
        public int ExitCode;
        public string Output;
        public string Error;
        public bool Truncated;
        // Git's cat-file --batch uses byte lengths. Never split or re-encode binary records as text.
        internal byte[] Bytes;
    }

    public static partial class ProcessTree {
        const uint Suspended = 4, NoWindow = 0x08000000, KillOnClose = 0x2000;
        const int LimitInfo = 9, AccountingInfo = 1;
        const uint Timeout = 258;
        const int MaxStream = 2 * 1024 * 1024;
        static readonly Encoding Utf8 = new UTF8Encoding(false);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct StartupInfo {
            public int size;
            public string reserved, desktop, title;
            public int x, y, width, height, charsX, charsY, fill, flags;
            public short show, reservedSize;
            public IntPtr reservedData, input, output, error;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct ProcessInfo {
            public IntPtr process, thread;
            public uint pid, tid;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct JobLimits {
            public long userTime, jobTime;
            public uint flags;
            public UIntPtr minSet, maxSet;
            public uint activeLimit;
            public UIntPtr affinity;
            public uint priority, schedule;
            public ulong readOps, writeOps, otherOps, readBytes, writeBytes, otherBytes;
            public UIntPtr processMemory, jobMemory, peakProcess, peakJob;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct Accounting {
            public long totalUser, totalKernel, periodUser, periodKernel;
            public uint faults, total, active, terminated;
        }
        [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
        static extern IntPtr CreateJobObject(IntPtr security, string name);
        [DllImport("kernel32.dll", SetLastError=true)]
        static extern bool SetInformationJobObject(IntPtr job, int type, ref JobLimits data, int size);
        [DllImport("kernel32.dll", SetLastError=true)]
        static extern bool QueryInformationJobObject(IntPtr job, int type, out Accounting data, int size, IntPtr length);
        [DllImport("kernel32.dll", SetLastError=true)]
        static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
        [DllImport("kernel32.dll", SetLastError=true)]
        static extern bool TerminateJobObject(IntPtr job, uint code);
        [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
        static extern bool CreateProcessW(string application, StringBuilder command, IntPtr processSecurity,
            IntPtr threadSecurity, bool inherit, uint flags, IntPtr environment, string cwd,
            ref StartupInfo startup, out ProcessInfo process);
        [DllImport("kernel32.dll", SetLastError=true)]
        static extern bool TerminateProcess(IntPtr process, uint code);
        [DllImport("kernel32.dll", SetLastError=true)]
        static extern uint ResumeThread(IntPtr thread);
        [DllImport("kernel32.dll", SetLastError=true)]
        static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
        [DllImport("kernel32.dll", SetLastError=true)]
        static extern bool GetExitCodeProcess(IntPtr process, out int code);
        [DllImport("kernel32.dll")]
        static extern bool CloseHandle(IntPtr handle);

        static void Check(bool ok) {
            if (!ok) throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        // Quote for Windows argv, including empty arguments and trailing backslashes.
        static string Quote(string text) {
            var result = new StringBuilder("\"");
            int slashes = 0;
            foreach (char c in text) {
                if (c == '\\') { slashes++; continue; }
                result.Append('\\', c == '"' ? slashes * 2 + 1 : slashes);
                result.Append(c);
                slashes = 0;
            }
            return result.Append('\\', slashes * 2).Append('"').ToString();
        }

        static Task<string> Drain(Stream stream, Capture result, int limit, bool binary) {
            return Task.Factory.StartNew(delegate {
                using (var data = new MemoryStream()) {
                    var buffer = new byte[8192];
                    int length;
                    while ((length = stream.Read(buffer, 0, buffer.Length)) > 0) {
                        int keep = Math.Min(length, limit - (int)data.Length);
                        if (keep < length) result.Truncated = true;
                        data.Write(buffer, 0, keep);
                    }
                    if(binary){result.Bytes=data.ToArray();return "";}
                    return Utf8.GetString(data.GetBuffer(), 0, (int)data.Length);
                }
            }, TaskCreationOptions.LongRunning);
        }

        static void StopJob(IntPtr job) {
            Check(TerminateJobObject(job, 124));
            var wait = Stopwatch.StartNew();
            while (wait.ElapsedMilliseconds < 5000) {
                Accounting status;
                Check(QueryInformationJobObject(job, AccountingInfo, out status,
                    Marshal.SizeOf(typeof(Accounting)), IntPtr.Zero));
                if (status.active == 0) return;
                System.Threading.Thread.Sleep(20);
            }
            throw new TimeoutException("Could not confirm process-tree termination.");
        }

        public static Capture Run(string exe, string[] args, string cwd, string input, int milliseconds, CancellationToken cancel) {
            return Run(exe,args,cwd,input,milliseconds,cancel,MaxStream,false);
        }

        internal static Capture Run(string exe, string[] args, string cwd, string input, int milliseconds, CancellationToken cancel, int limit, bool binary) {
            cancel.ThrowIfCancellationRequested();
            if (milliseconds < 1) throw new TimeoutException("Peer timed out before start.");
            var command = new StringBuilder(Quote(exe));
            foreach (string arg in args) command.Append(' ').Append(Quote(arg));
            if (command.Length >= 32766) throw new ArgumentException("Command line too long.");
            var output = new Capture();
            using (var stdin = new AnonymousPipeServerStream(PipeDirection.Out, HandleInheritability.Inheritable))
            using (var stdout = new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.Inheritable))
            using (var stderr = new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.Inheritable)) {
                IntPtr job = CreateJobObject(IntPtr.Zero, null);
                Check(job != IntPtr.Zero);
                ProcessInfo pi = new ProcessInfo();
                bool assigned = false;
                try {
                    JobLimits limits = new JobLimits { flags = KillOnClose };
                    Check(SetInformationJobObject(job, LimitInfo, ref limits, Marshal.SizeOf(typeof(JobLimits))));
                    StartupInfo startup = new StartupInfo {
                        size = Marshal.SizeOf(typeof(StartupInfo)), flags = 0x100,
                        input = stdin.ClientSafePipeHandle.DangerousGetHandle(),
                        output = stdout.ClientSafePipeHandle.DangerousGetHandle(),
                        error = stderr.ClientSafePipeHandle.DangerousGetHandle()
                    };
                    Check(CreateProcessW(exe, command, IntPtr.Zero, IntPtr.Zero, true,
                        Suspended | NoWindow, IntPtr.Zero, cwd, ref startup, out pi));
                    Check(AssignProcessToJobObject(job, pi.process));
                    assigned = true;
                    stdin.DisposeLocalCopyOfClientHandle();
                    stdout.DisposeLocalCopyOfClientHandle();
                    stderr.DisposeLocalCopyOfClientHandle();
                    var outTask = Drain(stdout, output,limit,binary);
                    var errTask = Drain(stderr, output,MaxStream,false);
                    Check(ResumeThread(pi.thread) != UInt32.MaxValue);
                    var writer = Task.Factory.StartNew(delegate {
                        try {
                            byte[] bytes = Utf8.GetBytes(input);
                            stdin.Write(bytes, 0, bytes.Length);
                        } catch (IOException) {
                            // A CLI can fail early, e.g. when login is required.
                        } finally { stdin.Dispose(); }
                    }, TaskCreationOptions.LongRunning);
                    var timer = Stopwatch.StartNew();
                    uint wait;
                    while ((wait = WaitForSingleObject(pi.process, 100)) == Timeout) {
                        if (!cancel.IsCancellationRequested && timer.ElapsedMilliseconds < milliseconds) continue;
                        StopJob(job);
                        cancel.ThrowIfCancellationRequested();
                        throw new TimeoutException("Peer timed out. Its process tree was stopped.");
                    }
                    Check(wait == 0);
                    Check(GetExitCodeProcess(pi.process, out output.ExitCode));
                    StopJob(job); // A CLI that exits first cannot leave a worker holding the pipes.
                    if (!Task.WaitAll(new Task[] { outTask, errTask, writer }, 5000))
                        throw new TimeoutException("Timed out while closing CLI pipes.");
                    output.Output = outTask.Result;
                    output.Error = errTask.Result;
                    return output;
                } finally {
                    if (!assigned && pi.process != IntPtr.Zero) TerminateProcess(pi.process, 125);
                    CloseHandle(job);
                    if (pi.thread != IntPtr.Zero) CloseHandle(pi.thread);
                    if (pi.process != IntPtr.Zero) CloseHandle(pi.process);
                }
            }
        }
    }
}
