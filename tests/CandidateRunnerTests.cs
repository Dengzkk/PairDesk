using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace PairDesk {
    partial class Tests {
        [DllImport("kernel32.dll", EntryPoint="CreateHardLinkW", ExactSpelling=true, CharSet=CharSet.Unicode, SetLastError=true)]
        static extern bool LinkRunnerFixture(string alias, string target, IntPtr reserved);

        static async Task CandidateRunnerTests() {
            string folder = Path.Combine(dir, "受限 编译 & 运行");
            string[] sources = { "代码 空格/@示例.cs" };
            const string driver = "PairDeskChecks.cs";
            string stage = Path.Combine(folder, ".pairdesk-run");
            string source = Path.Combine(folder, sources[0]);
            string checks = Path.Combine(folder, driver);
            string outside = Path.Combine(dir, "candidate-runner-sentinel.txt");
            Directory.CreateDirectory(Path.GetDirectoryName(source));
            File.WriteAllText(source, "class Subject { public static int Value = 37; public static int Main() { return 99; } }");
            File.WriteAllText(Path.Combine(folder, "NotSelected.cs"), "#error This source was not selected.");
            File.WriteAllText(Path.Combine(folder, "csc.rsp"), "/unsafe+");
            File.WriteAllText(outside, "original");
            File.WriteAllText(checks, "class PairDeskChecks { public static int Main() { return Subject.Value; } }");
            string command = CandidateRunner.Describe(sources, driver);
            Pass(command.Contains("/noconfig") && command.Contains("/main:PairDeskChecks") && command.Contains("/unsafe-") &&
                command.Contains("/warnaserror:0436") && command.Contains(@"src\代码 空格\@示例.cs") && command.Contains(driver) &&
                !command.Contains("NotSelected") && !command.Contains("cmd.exe"), "Candidate preview names only the approved C# inputs and fixed entry point");
            bool blocked = true;
            foreach (string name in new[] { "../escape.cs", "/unsafe+.cs", "A.cs:more.cs", "CON.cs", "x*/File.cs",
                "A.cs\" /unsafe+ \"b.cs", "A.cs\nb.cs", "x. /file.cs", driver.ToUpperInvariant(), source, "wrong.txt" }) {
                var rejected = CandidateRunner.Run(folder, new[] { name }, driver, 5, CancellationToken.None);
                blocked &= rejected.Status == "environment" && rejected.ExitCode == -1 && !Directory.Exists(stage);
            }
            Pass(blocked, "Candidate runner rejects path escapes, switch injection, devices, aliases and duplicate driver");
            Directory.CreateDirectory(stage);
            string sentinel = Path.Combine(stage, "existing.txt");
            File.WriteAllText(sentinel, "keep");
            var occupied = CandidateRunner.Run(folder, sources, driver, 5, CancellationToken.None);
            Pass(occupied.Status == "environment" && File.ReadAllText(sentinel) == "keep",
                "Candidate runner will not reuse or clean a pre-existing directory");
            File.Delete(sentinel);
            Directory.Delete(stage);
            // Windows can release a mapped executable slightly after the process exits.
            // A sharing violation should only retry cleanup, never rerun user code.
            Directory.CreateDirectory(Path.Combine(stage,"bin"));
            string held=Path.Combine(stage,"bin","PairDeskChecks.exe");
            File.WriteAllText(held,"temporary test artifact");
            using(var handle=new FileStream(held,FileMode.Open,FileAccess.Read,FileShare.Read)){
                var release=Task.Run(()=>{Thread.Sleep(140);handle.Dispose();});
                await Task.Run(()=>CandidateRunner.CleanStage(folder));
                await release;
            }
            Pass(!Directory.Exists(stage)&&File.ReadAllText(outside)=="original",
                "A momentary executable lock is retried during isolated stage cleanup only");
            Directory.CreateDirectory(Path.Combine(stage,"bin"));
            File.WriteAllText(held,"delayed delete permission");
            File.SetAttributes(held,FileAttributes.ReadOnly);
            var restorePermission=Task.Run(()=>{Thread.Sleep(140);File.SetAttributes(held,FileAttributes.Normal);});
            await Task.Run(()=>CandidateRunner.CleanStage(folder));
            await restorePermission;
            Pass(!Directory.Exists(stage)&&File.ReadAllText(outside)=="original",
                "Temporary access denial on a child image is retried without changing ACLs or weakening the container");
            var stopped = CandidateRunner.Run(folder, sources, driver, 5, new CancellationToken(true));
            Pass(stopped.Status == "cancelled" && !Directory.Exists(stage), "Pre-cancelled checks do not launch a compiler");
            string unavailable = CandidateRunner.Availability();
            if (unavailable.Length > 0) {
                var disabled = CandidateRunner.Run(folder, sources, driver, 5, CancellationToken.None);
                Pass(disabled.Status == "environment" && disabled.ExitCode == -1 && !Directory.Exists(stage),
                    "Unavailable AppContainer fails closed");
                Console.WriteLine("SKIP Windows AppContainer execution: " + unavailable);
                return;
            }
            if (new DriveInfo(Path.GetPathRoot(folder)).DriveFormat == "NTFS") {
                string alias = Path.Combine(folder, "Linked.cs");
                if (!LinkRunnerFixture(alias, source, IntPtr.Zero))
                    throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                try {
                    using (var input = File.OpenRead(source))
                        Pass(!CandidateRunner.IsSingleFile(input, source), "A second NTFS hard link invalidates an otherwise canonical source handle");
                    var linked = await Task.Run(() => CandidateRunner.Run(folder, new[] { "Linked.cs" }, driver, 15, CancellationToken.None));
                    Pass(linked.Status == "environment" && linked.Error.Contains("硬链接") && !Directory.Exists(stage),
                        "A hard-linked input is rejected before the compiler starts");
                } finally { File.Delete(alias); }
            }
            string program = @"using System;
using System.Diagnostics;
using System.IO;
class PairDeskChecks {
    public static int Main(string[] args) {
        if (args.Length != 0) return 0;
        if (Environment.GetEnvironmentVariable(""PAIRDESK_PROBE_VALUE"") != null) return 11;
        if (Environment.GetEnvironmentVariable(""PATH"") != null) return 12;
        try { File.WriteAllText(@""" + outside.Replace("\"", "\"\"") + @""", ""changed""); return 13; }
        catch (UnauthorizedAccessException) { }
        try { File.WriteAllText(@""src\PairDeskChecks.cs"", ""changed""); return 14; }
        catch (UnauthorizedAccessException) { }
        try { File.ReadAllText(@""src\PairDeskChecks.cs""); return 16; }
        catch (UnauthorizedAccessException) { }
        try {
            var info = new ProcessStartInfo(typeof(PairDeskChecks).Assembly.Location, ""child"") { UseShellExecute = false };
            using (var child = Process.Start(info)) { return 15; }
        } catch (System.ComponentModel.Win32Exception) { }
        Console.WriteLine(""limited "" + Subject.Value);
        Console.Error.Write(""diagnostic"");
        return 37;
    }
}";
            File.WriteAllText(checks, program);
            string previous = Environment.GetEnvironmentVariable("PAIRDESK_PROBE_VALUE");
            CandidateRun result;
            try {
                Environment.SetEnvironmentVariable("PAIRDESK_PROBE_VALUE", "fixture");
                result = await Task.Run(() => CandidateRunner.Run(folder, sources, driver, 15, CancellationToken.None));
            } finally { Environment.SetEnvironmentVariable("PAIRDESK_PROBE_VALUE", previous); }
            if (result.Status != "completed" || result.ExitCode != 37)
                throw new Exception("AppContainer probe failed (" + result.Status + ", " + result.ExitCode + "): " + result.Error);
            Pass(result.Output.Trim() == "limited 37" && result.Error == "diagnostic" && result.Milliseconds > 0,
                "Real AppContainer runs only the requested entry, strips host environment, blocks source reads, writes and child launch, preserves both streams and nonzero exit");
            Pass(File.ReadAllText(outside) == "original" && File.ReadAllText(checks) == program &&
                File.ReadAllText(source).Contains("Value = 37") && !Directory.Exists(stage),
                "Caller files remain unchanged and the private run directory is reclaimed");

            File.WriteAllText(checks, "class PairDeskChecks { public static unsafe void Main() { } }");
            result = await Task.Run(() => CandidateRunner.Run(folder, sources, driver, 15, CancellationToken.None));
            Pass(result.Status == "compile" && result.ExitCode != 0 && result.Error.Contains("CS0227") &&
                result.Output == "" && !Directory.Exists(stage), "Unsafe C# fails compilation without loading project response files");
            string saved = File.ReadAllText(source);
            try {
                File.WriteAllText(source, "namespace System { public static class Console { public static void Write(string value) {} } }");
                File.WriteAllText(checks, "class PairDeskChecks { static void Main() { global::System.Console.Write(\"sample\"); } }");
                result = await Task.Run(() => CandidateRunner.Run(folder, sources, driver, 15, CancellationToken.None));
                Pass(result.Status == "compile" && result.Error.Contains("CS0436") && !Directory.Exists(stage),
                    "Code shadowing the driver's framework types cannot silently replace Console");
            } finally { File.WriteAllText(source, saved); }
            File.WriteAllText(checks, "class PairDeskChecks { static void Main() { System.Console.Write(new string('x', 150000)); } }");
            result = await Task.Run(() => CandidateRunner.Run(folder, sources, driver, 15, CancellationToken.None));
            Pass(result.Status == "truncated" && result.Output.Length == 128 * 1024 && !Directory.Exists(stage),
                "Excess stdout is bounded, flagged and stopped");
            File.WriteAllText(checks, "class PairDeskChecks { static void Main() { while(true) System.Console.Error.WriteLine(new string('e', 4096)); } }");
            result = await Task.Run(() => CandidateRunner.Run(folder, sources, driver, 15, CancellationToken.None));
            if(result.Status!="truncated"||result.Error.Length!=128*1024)
                Console.WriteLine("Runner diagnostic: "+result.Status+" "+result.Error.Length+" "+Util.Compact(result.Error,290));
            Pass(result.Status == "truncated" && result.Error.Length == 128 * 1024 && !Directory.Exists(stage),
                "Continuous stderr cannot outlive the output limit");
            File.WriteAllText(checks, "class PairDeskChecks { static void Main() { System.Threading.Thread.Sleep(30000); } }");
            var watch = Stopwatch.StartNew();
            result = await Task.Run(() => CandidateRunner.Run(folder, sources, driver, 1, CancellationToken.None));
            Pass(result.Status == "timeout" && watch.ElapsedMilliseconds < 12000 && !Directory.Exists(stage),
                "Timeout stops the job, closes the executable and reclaims the temporary files");
            using (var stop = new CancellationTokenSource()) {
                stop.CancelAfter(800);
                watch.Restart();
                result = await Task.Run(() => CandidateRunner.Run(folder, sources, driver, 15, stop.Token));
                Pass(result.Status == "cancelled" && watch.ElapsedMilliseconds < 10000 && !Directory.Exists(stage),
                    "Cancellation interrupts the running check and reclaims its files");
            }
            File.WriteAllText(checks, "class PairDeskChecks { static void Main() { System.Console.Write(\"fresh\"); } }");
            result = await Task.Run(() => CandidateRunner.Run(folder, sources, driver, 15, CancellationToken.None));
            Pass(result.Status == "completed" && result.ExitCode == 0 && result.Output == "fresh" &&
                !Directory.Exists(stage), "A new run after cancellation cannot inherit an old result or executable");
        }
    }
}
