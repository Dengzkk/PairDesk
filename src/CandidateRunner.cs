// Pre-write checks: no shell, inherited user environment, project build files or shared test host.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace PairDesk {
    internal sealed class CandidateRun {
        internal string Status = "environment", Output = "", Error = "";
        internal int ExitCode = -1;
        internal long Milliseconds;
    }

    // Keep restricted execution separate from the existing CLI and Git launch path.
    public static partial class ProcessTree {
        const int StreamLimit = 128 * 1024;
        const int HandleList = 0x20002, SecurityCapabilities = 0x20009, ChildPolicy = 0x2000E;
        const int TokenIsAppContainer = 29, TokenCapabilities = 30, TokenAppContainerSid = 31;
        const uint DetachedProcess = 8, UnicodeEnv = 0x400, ExtendedStartup = 0x80000;
        const uint ActiveProcess = 8, ProcessMemory = 0x100, DieOnException = 0x400;
        [StructLayout(LayoutKind.Sequential)]
        struct ExtendedInfo {
            public StartupInfo startup;
            public IntPtr attributes;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct Capabilities {
            public IntPtr sid, entries;
            public uint count, reserved;
        }
        [DllImport("kernel32.dll", SetLastError=true)]
        static extern bool InitializeProcThreadAttributeList(IntPtr list, int count, int flags, ref IntPtr size);
        [DllImport("kernel32.dll", SetLastError=true)]
        static extern bool UpdateProcThreadAttribute(IntPtr list, uint flags, IntPtr key, IntPtr value,
            IntPtr size, IntPtr previous, IntPtr returned);
        [DllImport("kernel32.dll")]
        static extern void DeleteProcThreadAttributeList(IntPtr list);
        [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true, EntryPoint="CreateProcessW", ExactSpelling=true)]
        static extern bool CreateRestrictedProcess(string exe, StringBuilder args, IntPtr processSecurity,
            IntPtr threadSecurity, bool inherit, uint flags, IntPtr env, string cwd,
            ref ExtendedInfo startup, out ProcessInfo result);
        [DllImport("advapi32.dll", SetLastError=true)]
        static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
        [DllImport("advapi32.dll", SetLastError=true)]
        static extern bool GetTokenInformation(IntPtr token, int type, IntPtr data, int size, out int written);
        [DllImport("advapi32.dll")]
        static extern bool EqualSid(IntPtr left, IntPtr right);
        [DllImport("kernel32.dll", SetLastError=true, EntryPoint="SetInformationJobObject")]
        static extern bool SetUiRestrictions(IntPtr job, int type, ref uint options, int size);
        [DllImport("kernel32.dll", SetLastError=true)]
        static extern bool PeekNamedPipe(SafePipeHandle pipe, IntPtr buffer, int bufferSize,
            IntPtr read, out int available, IntPtr remaining);

        // Values must remain alive until DeleteProcThreadAttributeList.
        sealed class LaunchAttributes : IDisposable {
            internal IntPtr Pointer;
            readonly List<IntPtr> buffers = new List<IntPtr>();
            bool initialized;
            IntPtr Allocate(int bytes) {
                var address = Marshal.AllocHGlobal(bytes);
                buffers.Add(address);
                return address;
            }
            void Add(int key, IntPtr address, int bytes) {
                Check(UpdateProcThreadAttribute(Pointer, 0, new IntPtr(key), address, new IntPtr(bytes),
                    IntPtr.Zero, IntPtr.Zero));
            }
            internal void Prepare(IntPtr sid, StartupInfo io, bool compiling) {
                int count = compiling ? 2 : 3;
                IntPtr bytes = IntPtr.Zero;
                InitializeProcThreadAttributeList(IntPtr.Zero, count, 0, ref bytes);
                Check(bytes != IntPtr.Zero);
                Pointer = Allocate(bytes.ToInt32());
                Check(InitializeProcThreadAttributeList(Pointer, count, 0, ref bytes));
                initialized = true;
                int size = Marshal.SizeOf(typeof(Capabilities));
                var caps = Allocate(size);
                Marshal.StructureToPtr(new Capabilities { sid = sid }, caps, false);
                Add(SecurityCapabilities, caps, size);
                var handles = Allocate(3 * IntPtr.Size);
                Marshal.Copy(new[] { io.input, io.output, io.error }, 0, handles, 3);
                Add(HandleList, handles, 3 * IntPtr.Size);
                // Framework csc invokes CVTRES.EXE. Only the compiler job permits one child.
                if (compiling) return;
                var policy = Allocate(4);
                Marshal.WriteInt32(policy, 1); // PROCESS_CREATION_CHILD_PROCESS_RESTRICTED
                Add(ChildPolicy, policy, 4);
            }
            public void Dispose() {
                if (initialized) DeleteProcThreadAttributeList(Pointer);
                foreach (var address in buffers) Marshal.FreeHGlobal(address);
            }
        }

        // Verify what Windows actually created while the primary thread is still suspended.
        static void VerifyContainer(IntPtr process, IntPtr sid) {
            IntPtr token;
            Check(OpenProcessToken(process, 8, out token)); // TOKEN_QUERY
            try {
                var data = Marshal.AllocHGlobal(512);
                try {
                    int size;
                    Check(GetTokenInformation(token, TokenIsAppContainer, data, 512, out size));
                    bool verified = Marshal.ReadInt32(data) == 1;
                    Check(GetTokenInformation(token, TokenCapabilities, data, 512, out size));
                    int count = Marshal.ReadInt32(data);
                    // A packaged host may get a child package SID. Windows then adds exactly
                    // the matching parent-package identity; never accept other capabilities.
                    if (count == 1) {
                        string[] package = new SecurityIdentifier(sid).Value.Split('-');
                        IntPtr entry = Marshal.ReadIntPtr(data, IntPtr.Size);
                        verified &= package.Length == 15 && entry != IntPtr.Zero &&
                            new SecurityIdentifier(entry).Value == "S-1-15-3-" + String.Join("-", package, 4, 7);
                    } else verified &= count == 0;
                    Check(GetTokenInformation(token, TokenAppContainerSid, data, 512, out size));
                    IntPtr actual = Marshal.ReadIntPtr(data);
                    if (!verified || actual == IntPtr.Zero || !EqualSid(sid, actual))
                        throw new InvalidOperationException("无法核实 Windows 容器身份或权限，已阻止执行。");
                } finally { Marshal.FreeHGlobal(data); }
            } finally { CloseHandle(token); }
        }

        // A bounded nonblocking read cannot wait for a stray writer after the job ends.
        static bool ReadAvailable(AnonymousPipeServerStream pipe, MemoryStream bytes, byte[] buffer) {
            int pending;
            while (PeekNamedPipe(pipe.SafePipeHandle, IntPtr.Zero, 0, IntPtr.Zero, out pending, IntPtr.Zero)) {
                if (pending == 0) return true;
                int room = StreamLimit - (int)bytes.Length;
                if (room == 0) return false;
                int n = pipe.Read(buffer, 0, Math.Min(Math.Min(pending, room), buffer.Length));
                if (n == 0) return true;
                bytes.Write(buffer, 0, n);
            }
            int error = Marshal.GetLastWin32Error();
            if (error == 109) return true; // ERROR_BROKEN_PIPE: writer has exited.
            throw new Win32Exception(error);
        }

        internal static CandidateRun RunInContainer(string exe, string command, string cwd, IntPtr sid,
            bool compiling, Stopwatch timer, long budget, CancellationToken cancel) {
            cancel.ThrowIfCancellationRequested();
            if (timer.ElapsedMilliseconds >= budget) return new CandidateRun { Status = "timeout" };
            if (command.Length >= 32766) throw new ArgumentException("编译命令过长，请减少本次验证的文件。");
            var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            var temporary = Path.Combine(cwd, "bin");
            string block = "LOCALAPPDATA=" + Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) +
                "\0SystemRoot=" + windows + "\0TEMP=" + temporary + "\0TMP=" + temporary +
                "\0windir=" + windows + "\0\0";
            using (var input = new AnonymousPipeServerStream(PipeDirection.Out, HandleInheritability.Inheritable))
            using (var stdout = new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.Inheritable))
            using (var stderr = new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.Inheritable))
            using (var output = new MemoryStream())
            using (var errors = new MemoryStream())
            using (var attrs = new LaunchAttributes()) {
                var info = new ExtendedInfo { startup = new StartupInfo {
                    size = Marshal.SizeOf(typeof(ExtendedInfo)), flags = 0x100,
                    input = input.ClientSafePipeHandle.DangerousGetHandle(),
                    output = stdout.ClientSafePipeHandle.DangerousGetHandle(),
                    error = stderr.ClientSafePipeHandle.DangerousGetHandle()
                }};
                attrs.Prepare(sid, info.startup, compiling);
                info.attributes = attrs.Pointer;
                IntPtr job = CreateJobObject(IntPtr.Zero, null);
                Check(job != IntPtr.Zero);
                var pi = new ProcessInfo();
                bool assigned = false, stopped = false;
                try {
                    var limits = new JobLimits {
                        flags = KillOnClose | ActiveProcess | ProcessMemory | DieOnException, activeLimit = compiling ? 2u : 1u,
                        processMemory = new UIntPtr(512u * 1024u * 1024u)
                    };
                    Check(SetInformationJobObject(job, LimitInfo, ref limits, Marshal.SizeOf(typeof(JobLimits))));
                    var env = Marshal.StringToHGlobalUni(block);
                    try {
                        Check(CreateRestrictedProcess(exe, new StringBuilder(command), IntPtr.Zero, IntPtr.Zero, true,
                            Suspended | DetachedProcess | ExtendedStartup | UnicodeEnv, env, cwd, ref info, out pi));
                    } finally { Marshal.FreeHGlobal(env); }
                    Check(AssignProcessToJobObject(job, pi.process));
                    assigned = true;
                    // JobObjectBasicUIRestrictions: clipboard, foreign USER handles, desktops,
                    // global atoms, display/system settings and shutting down the session.
                    uint uiLimits = 0xff;
                    Check(SetUiRestrictions(job, 4, ref uiLimits, sizeof(uint)));
                    VerifyContainer(pi.process, sid);
                    input.DisposeLocalCopyOfClientHandle();
                    input.Dispose();
                    stdout.DisposeLocalCopyOfClientHandle();
                    stderr.DisposeLocalCopyOfClientHandle();
                    cancel.ThrowIfCancellationRequested();
                    if (timer.ElapsedMilliseconds >= budget) return new CandidateRun { Status = "timeout" };
                    Check(ResumeThread(pi.thread) != UInt32.MaxValue);
                    var result = new CandidateRun();
                    var buffer = new byte[8192];
                    while (true) {
                        cancel.ThrowIfCancellationRequested();
                        if (timer.ElapsedMilliseconds >= budget) { result.Status = "timeout"; break; }
                        if (!ReadAvailable(stdout, output, buffer) || !ReadAvailable(stderr, errors, buffer)) {
                            result.Status = "truncated"; break;
                        }
                        uint wait = WaitForSingleObject(pi.process, (uint)Math.Min(10, Math.Max(1, budget - timer.ElapsedMilliseconds)));
                        if (wait == Timeout) continue;
                        Check(wait == 0);
                        Check(GetExitCodeProcess(pi.process, out result.ExitCode));
                        result.Status = timer.ElapsedMilliseconds > budget ? "timeout" : "completed";
                        break;
                    }
                    StopJob(job);
                    stopped = true;
                    cancel.ThrowIfCancellationRequested();
                    bool complete = ReadAvailable(stdout, output, buffer) & ReadAvailable(stderr, errors, buffer);
                    if (!complete && result.Status == "completed") result.Status = "truncated";
                    result.Output = Utf8.GetString(output.GetBuffer(), 0, (int)output.Length);
                    result.Error = Utf8.GetString(errors.GetBuffer(), 0, (int)errors.Length);
                    // Windows may create the process but fail to load its dependencies
                    // before Main. Do not present that as a C# error or an assertion.
                    uint exit = unchecked((uint)result.ExitCode);
                    if (result.Status == "completed" && result.Output.Length == 0 && result.Error.Length == 0 &&
                        (exit == 0xc0000142 || exit == 0xc0000135 || exit == 0xc000007b || exit == 0xc0000022)) {
                        result.Status = "environment";
                        result.Error = "Windows 无法初始化隔离进程（0x" + exit.ToString("X8") + "）。请检查运行环境。";
                    }
                    return result;
                } finally {
                    try {
                        if (assigned && !stopped) StopJob(job);
                        if (!assigned && pi.process != IntPtr.Zero) {
                            TerminateProcess(pi.process, 125);
                            WaitForSingleObject(pi.process, 5000);
                        }
                    } finally {
                        CloseHandle(job);
                        if (pi.thread != IntPtr.Zero) CloseHandle(pi.thread);
                        if (pi.process != IntPtr.Zero) CloseHandle(pi.process);
                    }
                }
            }
        }
    }

    internal static class CandidateRunner {
        const string Stage = ".pairdesk-run", Program = @"bin\PairDeskChecks.exe";
        static readonly string Framework = RuntimeEnvironment.GetRuntimeDirectory();
        static readonly string Compiler = Path.Combine(Framework, "csc.exe");
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("userenv.dll", CharSet=CharSet.Unicode, ExactSpelling=true)]
        static extern int DeriveAppContainerSidFromAppContainerName(string name, out IntPtr sid);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("userenv.dll", CharSet=CharSet.Unicode, ExactSpelling=true)]
        static extern int CreateAppContainerProfile(string name, string display, string description,
            IntPtr capabilities, int count, out IntPtr sid);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("userenv.dll", CharSet=CharSet.Unicode, ExactSpelling=true)]
        static extern int DeleteAppContainerProfile(string name);
        [DllImport("advapi32.dll")]
        static extern IntPtr FreeSid(IntPtr sid);
        [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
        internal static extern bool CreateDirectory(string path, IntPtr security);
        [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
        static extern uint GetFinalPathNameByHandle(SafeFileHandle file, StringBuilder buffer, uint chars, uint flags);
        [DllImport("kernel32.dll", SetLastError=true)]
        static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileInfoNative info);
        [StructLayout(LayoutKind.Sequential)]
        struct FileInfoNative {
            public uint attributes, createdLo, createdHi, accessedLo, accessedHi, writtenLo, writtenHi,
                volume, sizeHi, sizeLo, links, indexHi, indexLo;
        }

        // Do not reuse a previous run's package identity, profile storage or registry state.
        sealed class Container : IDisposable {
            internal readonly IntPtr Sid;
            readonly string name;
            internal Container(bool probeOnly = false) {
                string unique = "PairDeskCheck-" + Guid.NewGuid().ToString("N");
                int hr = probeOnly ? DeriveAppContainerSidFromAppContainerName(unique, out Sid) :
                    CreateAppContainerProfile(unique, "PairDesk", "PairDesk temporary checks", IntPtr.Zero, 0, out Sid);
                if (hr < 0) throw new InvalidOperationException("Windows 无法创建 AppContainer 配置（0x" + hr.ToString("X8") + "）。");
                if (!probeOnly) name = unique;
                if (Sid == IntPtr.Zero) throw new InvalidOperationException("无法分配 Windows 容器身份。");
            }
            public void Dispose() {
                FreeSid(Sid);
                if (name != null) {
                    int hr = DeleteAppContainerProfile(name);
                    if (hr < 0) throw new InvalidOperationException("Windows 无法清除临时容器 " + name + "（0x" + hr.ToString("X8") + "）。");
                }
            }
        }

        internal static string Availability() {
            if (Environment.OSVersion.Platform != PlatformID.Win32NT)
                return "需要 Windows 10 或更新版本的 AppContainer 隔离。";
            if (!File.Exists(Compiler) || !File.Exists(Path.Combine(Framework, "System.dll")) ||
                !File.Exists(Path.Combine(Framework, "System.Core.dll")))
                return "未找到 .NET Framework 4.8 编译器或标准引用，请检查本机安装。";
            try { using (new Container(true)) return ""; }
            catch (Exception) { return "本机不支持创建 Windows AppContainer 身份，只能静态复核。"; }
        }

        static string[] Inputs(string[] sources, string driver) {
            if (sources == null || sources.Length < 1 || sources.Length > 64)
                throw new ArgumentException("请选择 1–64 份 C# 源文件和一份独立验收驱动。");
            var inputs = new string[sources.Length + 1];
            Array.Copy(sources, inputs, sources.Length);
            inputs[sources.Length] = driver;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < inputs.Length; i++) {
                string path = (inputs[i] ?? "").Replace('/', '\\');
                if (Path.IsPathRooted(path) || !path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) ||
                    !seen.Add(path)) throw new ArgumentException("验证文件须为不重复的相对 .cs 路径。");
                foreach (string part in path.Split('\\')) {
                    if (part.Length == 0 || part.TrimEnd(' ', '.') != part || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                        System.Text.RegularExpressions.Regex.IsMatch(part, @"^(CON|PRN|AUX|NUL|COM[0-9¹²³]|LPT[0-9¹²³]) *(?:\.|$)",
                            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant))
                        throw new ArgumentException("验证路径包含无效目录或设备名称。");
                }
                inputs[i] = path;
            }
            return inputs;
        }

        static string CompileCommand(string[] inputs) {
            var cmd = new StringBuilder("\"" + Compiler + "\" /noconfig /nologo /target:exe /langversion:5 /unsafe- /warnaserror:0436 " +
                "/utf8output /codepage:65001 /main:PairDeskChecks /reference:\"" + Path.Combine(Framework, "System.dll") +
                "\" /reference:\"" + Path.Combine(Framework, "System.Core.dll") + "\" /out:\"" + Program + "\"");
            foreach (string path in inputs) cmd.Append(" \"src\\").Append(path).Append('"');
            return cmd.ToString();
        }

        internal static string Describe(string[] sources, string driver) {
            return "工作目录为副本内的 " + Stage + " 子目录\r\n" + CompileCommand(Inputs(sources, driver)) +
                "\r\n\"" + Program + "\"";
        }

        static void CheckPath(string path) {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("副本路径中含有链接或重解析点。");
        }

        internal static bool IsSingleFile(FileStream input, string absolutePath) {
            FileInfoNative info;
            var resolved = new StringBuilder(512);
            uint n = GetFinalPathNameByHandle(input.SafeFileHandle, resolved, (uint)resolved.Capacity, 0);
            return n > 0 && n < resolved.Capacity &&
                String.Equals(resolved.ToString(), @"\\?\" + absolutePath, StringComparison.OrdinalIgnoreCase) &&
                GetFileInformationByHandle(input.SafeFileHandle, out info) && info.links == 1;
        }

        static void CopySource(string root, string stage, string name, ref long total) {
            string src = Path.Combine(root, name), dest = Path.Combine(stage, "src", name);
            if (dest.Length >= 248) throw new IOException("副本绝对路径过长，请缩短文件或目录名。");
            string path = root;
            foreach (string part in name.Split('\\')) { path = Path.Combine(path, part); CheckPath(path); }
            using (var input = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.Read)) {
                if (!IsSingleFile(input, src))
                    throw new IOException("验证副本含有别名、硬链接或越界文件。");
                if (input.Length > 16 * 1024 * 1024 - total) throw new IOException("验证源文件总量超过 16 MiB。");
                total += input.Length;
                Directory.CreateDirectory(Path.GetDirectoryName(dest));
                using (var output = new FileStream(dest, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    input.CopyTo(output);
            }
        }

        static FileSystemAccessRule Grant(SecurityIdentifier sid, FileSystemRights rights) {
            return new FileSystemAccessRule(sid, rights, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None, AccessControlType.Allow);
        }

        static void Configure(string stage, Container compiler, Container program) {
            var security = new DirectorySecurity();
            security.SetAccessRuleProtection(true, false);
            using (var user = WindowsIdentity.GetCurrent())
                security.AddAccessRule(Grant(user.User, FileSystemRights.FullControl));
            security.AddAccessRule(Grant(new SecurityIdentifier(compiler.Sid), FileSystemRights.ReadAndExecute));
            // The running check needs the working directory and binary, never the source
            // or the acceptance driver stored in src. Do not inherit its grant into src.
            var runtime = new SecurityIdentifier(program.Sid);
            security.AddAccessRule(new FileSystemAccessRule(runtime, FileSystemRights.ReadAndExecute, AccessControlType.Allow));
            Directory.SetAccessControl(stage, security);
            string bin = Path.Combine(stage, "bin");
            Directory.CreateDirectory(bin);
            var acl = Directory.GetAccessControl(bin);
            acl.AddAccessRule(Grant(new SecurityIdentifier(compiler.Sid), FileSystemRights.Modify));
            acl.AddAccessRule(Grant(runtime, FileSystemRights.ReadAndExecute));
            Directory.SetAccessControl(bin, acl);
        }

        internal static void CleanStage(string root) {
            // An exited image can still be mapped or being scanned. The caller has
            // exclusively created this stage. Windows can report either access
            // denied or sharing/lock violations while releasing the image.
            string stage=Path.Combine(root,Stage);
            for(int attempt=0;;attempt++){
                for(var dir=new DirectoryInfo(stage);dir!=null;dir=dir.Parent)CheckPath(dir.FullName);
                try{Directory.Delete(stage,true);return;}
                catch(IOException ex){
                    int code=ex.HResult&65535;
                    if((code!=5&&code!=32&&code!=33&&code!=145)||attempt>=10)throw;
                }
                catch(UnauthorizedAccessException){if(attempt>=10)throw;}
                Thread.Sleep(Math.Min(400,25<<attempt));
            }
        }

        internal static CandidateRun Run(string folder, string[] sources, string driver, int timeoutSeconds, CancellationToken cancel) {
            var timer = Stopwatch.StartNew();
            CandidateRun result;
            try {
                cancel.ThrowIfCancellationRequested();
                string[] inputs = Inputs(sources, driver);
                string reason = Availability();
                if (reason.Length != 0) throw new InvalidOperationException(reason);
                if (timeoutSeconds <= 0) return new CandidateRun { Status = "timeout" };
                if (String.IsNullOrWhiteSpace(folder) || folder.Length < 3 || folder[1] != ':' ||
                    (folder[2] != '\\' && folder[2] != '/'))
                    throw new ArgumentException("只接受独立的本地验证副本。");
                string root = Path.GetFullPath(folder).TrimEnd('\\');
                if (root.Length < 3 || root[1] != ':' || root[2] != '\\' ||
                    new DriveInfo(Path.GetPathRoot(root)).DriveType != DriveType.Fixed)
                    throw new IOException("只接受本地固定磁盘上的验证副本。");
                for (var d = new DirectoryInfo(root); d != null; d = d.Parent) CheckPath(d.FullName);
                string stage = Path.Combine(root, Stage);
                if (!CreateDirectory(stage, IntPtr.Zero))
                    throw new IOException("无法独占创建验证目录，请检查权限或已有同名目录。");
                try {
                    using (var compiler = new Container())
                    using (var program = new Container()) {
                        Configure(stage, compiler, program);
                        long total = 0;
                        foreach (string path in inputs) {
                            cancel.ThrowIfCancellationRequested();
                            CopySource(root, stage, path, ref total);
                        }
                        long budget = 1000L * timeoutSeconds;
                        result = ProcessTree.RunInContainer(Compiler, CompileCommand(inputs), stage, compiler.Sid,
                            true, timer, budget, cancel);
                        if (result.Status == "completed" && result.ExitCode == 0) {
                            string exe = Path.Combine(stage, Program);
                            CheckPath(exe);
                            using (var binary = new FileStream(exe, FileMode.Open, FileAccess.Read, FileShare.Read)) {
                                if (!IsSingleFile(binary, exe)) throw new IOException("编译产物包含链接或已移出验证目录。");
                                result = ProcessTree.RunInContainer(exe, "\"" + Program + "\"", stage, program.Sid,
                                    false, timer, budget, cancel);
                            }
                        } else {
                            result.Error = (result.Output + "\r\n" + result.Error).Trim();
                            result.Output = "";
                            if (result.Status == "completed") {
                                bool failedToStart = result.ExitCode < 0 || result.Error.Length == 0;
                                result.Status = failedToStart ? "environment" : "compile";
                                if (failedToStart && result.Error.Length == 0)
                                    result.Error = "隔离编译器异常退出（0x" + result.ExitCode.ToString("X8") + "）。";
                            }
                        }
                    }
                } finally { CleanStage(root); }
            } catch (OperationCanceledException) {
                result = new CandidateRun { Status = "cancelled" };
            } catch (Exception ex) {
                result = new CandidateRun { Error = "无法完成 Windows 隔离验证，请保留静态复核。" + ex.Message };
            }
            result.Milliseconds = timer.ElapsedMilliseconds;
            return result;
        }
    }
}
