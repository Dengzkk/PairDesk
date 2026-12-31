using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace PairDesk {
    // Post-write test execution and one automatic repair proposal. Nothing is auto-written:
    // every repair proposal still goes through normal review and explicit user confirmation.
    public partial class Controller {
        public static void ValidateTestCommand(string command) {
            if (command == null) return;
            Util.Require(command.Length <= 300 && command.IndexOf('\0') < 0 && command.IndexOf('\r') < 0 && command.IndexOf('\n') < 0,
                "测试命令请写一行，不超过 300 字。");
            if (command.Trim().Length == 0) return;
            Util.CheckShare(command);
        }
        static string CleanShellOutput(string text) {
            var lines = (text ?? "").Replace("\r\n", "\n").Split('\n');
            var keep = new List<string>();
            foreach (var raw in lines) {
                string line = raw.TrimEnd();
                if (line.StartsWith("Microsoft Windows [", StringComparison.Ordinal)) continue;
                if (line.StartsWith("(c) ", StringComparison.Ordinal)) continue;
                line = Regex.Replace(line, @"^[A-Za-z]:\\[^\r\n>]*>\s*", "");
                if (line.Trim().Length == 0) continue;
                keep.Add(line);
            }
            return String.Join("\n", keep).Trim();
        }
        internal static Capture RunShellCommand(string folder, string command, int seconds, CancellationToken token) {
            string windir = Environment.GetEnvironmentVariable("windir") ?? Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            string comspec = Environment.GetEnvironmentVariable("ComSpec");
            string exe = !String.IsNullOrEmpty(comspec) && File.Exists(comspec) ? comspec : Path.Combine(windir, "System32", "cmd.exe");
            string script = "@echo off\r\nchcp 65001>nul\r\n" + command + "\r\nexit %ERRORLEVEL%\r\n";
            Capture result = ProcessTree.Run(exe, new[] { "/d", "/q" }, folder, script, seconds * 1000, token);
            result.Output = CleanShellOutput(result.Output);
            result.Error = CleanShellOutput(result.Error);
            return result;
        }
        public async Task<TestReport> VerifyWrite(Message source, bool autoRepair) {
            if(boundRoom==null)return await Bind().VerifyWrite(source,autoRepair);
            EnsureFree();
            Util.Require(!Scanning, "工作区正在更新，请稍后运行测试。");
            Util.Require(!Project.Personal, "自由聊天没有绑定项目目录，不能运行项目测试。");
            string command = (State.TestCommand ?? "").Trim();
            ValidateTestCommand(command);
            Util.Require(command.Length > 0, "请先在设置里填写项目测试命令。");
            Util.Require(source != null && Active.Messages.Contains(source) && source.Proposal != null && source.Proposal.Status == "applied",
                "只能对已经确认写入的提议运行测试。");
            int timeout = Math.Max(10, Math.Min(900, State.TestTimeout));
            string folder = Project.Root;
            var cts = Running = new CancellationTokenSource();
            ActiveAgent = ""; StartTime = DateTime.UtcNow; Progress = "正在运行项目测试"; ProgressNote = command;
            Active.Log("开始运行项目测试", command);
            ProgressChanged(); Save(); Updated();
            TestReport report;
            try {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                try {
                    Capture cap = await Task.Run(() => RunShellCommand(folder, command, timeout, cts.Token));
                    sw.Stop();
                    string combined=cap.Output+(String.IsNullOrWhiteSpace(cap.Error)?"":"\n"+cap.Error);
                    bool redacted=Util.Sensitive(combined);
                    report = new TestReport {
                        Command = command, ExitCode = cap.ExitCode, Milliseconds = sw.ElapsedMilliseconds,
                        Redacted=redacted,Output=redacted?"输出疑似含有凭据，已隐藏并阻止回传。":Tail(combined,5000),
                        Status = cap.ExitCode == 0 && !cap.Truncated ? "passed" : "failed"
                    };
                    if (cap.Truncated && cap.ExitCode == 0) report.Status = "failed";
                } catch (OperationCanceledException) {
                    report = new TestReport { Command = command, Status = "stopped", Summary = "测试已停止", Output = "" };
                } catch (TimeoutException) {
                    report = new TestReport { Command = command, Status = "failed", ExitCode = -1,
                        Summary = "测试超时已终止 · " + timeout + " 秒", Output = "进程超时，已终止整棵进程树。" };
                }
                if (String.IsNullOrEmpty(report.Summary)) {
                    double secs = report.Milliseconds / 1000.0;
                    report.Summary = report.Status == "passed"
                        ? "测试通过 · 退出码 0 · " + secs.ToString("0.0") + " 秒"
                        : "测试未通过 · 退出码 " + report.ExitCode + " · " + secs.ToString("0.0") + " 秒";
                }
                string detail = report.Output.Trim();
                string text = report.Summary + "    " + command +
                    (detail.Length > 0 ? "\n" + Tail(detail, report.Status == "passed" ? 800 : 2200) : "");
                room_Log("测试结果", report.Summary, report.Status == "passed" ? "success" : "error");
                Active.Messages.Add(new Message { Sender = "system", Name = "自动测试", Kind = "test",
                    Text = text, Test = report, Request = source.Id });
                Save(); Updated();
                bool shouldAuto = autoRepair && !report.Redacted && report.Status == "failed" && !cts.IsCancellationRequested
                    && source.Proposal.RepairDepth < 1 && !source.Proposal.AutoRepairStarted && State.AutoRepair;
                if (shouldAuto) {
                    try {
                        await RepairCore(source, report, cts.Token, true);
                    } catch (OperationCanceledException) { throw; }
                    catch (Exception ex) {
                        string msg = "自动拟修未发起 · " + Util.Message(ex);
                        Active.Log("测试自动拟修失败", Util.Message(ex), "error");
                        Active.Messages.Add(new Message { Sender = "system", Kind = "error", Name = "自动测试", Text = msg });
                        Save(); Updated();
                    }
                } else if (report.Status == "failed" && !report.Redacted && autoRepair &&
                    (source.Proposal.RepairDepth >= 1 || source.Proposal.AutoRepairStarted)) {
                    Active.Messages.Add(new Message { Sender = "system", Kind = "notice",
                        Text = "此提议链已发起过拟修，不再自动循环。如仍失败，可手动点击「让主笔修复报错」。" });
                    Save(); Updated();
                }
            } finally {
                Progress = ProgressNote = ActiveAgent = "";
                Running = null; CurrentRound = null; cts.Dispose();
                Save(); Updated();
            }
            return report;
        }
        void room_Log(string title, string detail, string kind) { Active.Log(title, detail, kind); }
        static string Tail(string text, int max) {
            text = (text ?? "").Trim();
            if (text.Length <= max) return text;
            string cut = text.Substring(text.Length - max);
            int nl = cut.IndexOf('\n');
            if (nl >= 0 && nl < max / 4) cut = cut.Substring(nl + 1);
            return "…（只保留末尾输出）…\n" + cut;
        }
        public async Task<Message> RepairTestFailure(Message testMessage) {
            if(boundRoom==null)return await Bind().RepairTestFailure(testMessage);
            EnsureFree();
            Util.Require(testMessage != null && Active.Messages.Contains(testMessage) && testMessage.Kind == "test"
                && testMessage.Test != null && testMessage.Test.Status == "failed", "只能针对失败的测试记录发起修复。");
            var source = Active.Messages.FirstOrDefault(m => m.Id == testMessage.Request && m.Proposal != null);
            Util.Require(source != null && source.Proposal.Status == "applied", "找不到对应的已写入提议，无法在原改动基础上拟修。");
            string command = (State.TestCommand ?? "").Trim();
            Util.Require(command.Length > 0, "请先在设置里填写项目测试命令。");
            var cts = Running = new CancellationTokenSource();
            StartTime = DateTime.UtcNow; Progress = "主笔正在根据测试报错拟修"; ProgressNote = "";
            ActiveAgent = ""; CurrentRound = null;
            ProgressChanged(); Save(); Updated();
            try {
                return await RepairCore(source, testMessage.Test, cts.Token, false);
            } catch (OperationCanceledException) {
                Active.Messages.Add(new Message { Sender = "system", Kind = "notice", Text = "修复已停止，没有写入新提议。" });
                Save(); Updated(); return null;
            } catch (Exception ex) {
                string msg = "测试修复未完成 · " + Util.Message(ex);
                Active.Log("测试修复失败", Util.Message(ex), "error");
                Active.Messages.Add(new Message { Sender = "system", Kind = "error", Name = "自动测试", Text = msg });
                Save(); Updated(); return null;
            } finally {
                Progress = ProgressNote = ActiveAgent = "";
                Running = null; CurrentRound = null; cts.Dispose();
                Save(); Updated();
            }
        }
        async Task<Message> RepairCore(Message source, TestReport report, CancellationToken token, bool countedRound) {
            Util.Require(!report.Redacted,"测试输出疑似含有凭据，不能回传。请清理后重新测试。");
            var p = source.Proposal;
            var members = Members().Where(a => a.Configured()).ToList();
            var request=Active.Messages.FirstOrDefault(m=>m.Id==source.Request);
            var test=Active.Messages.LastOrDefault(m=>m.Request==source.Id&&m.Test==report);
            Util.Require(request!=null&&request.Round!=null&&test!=null,"缺少原任务或测试记录，请重新核对。");
            var original=request.ChangeScope;
            if(original!=null){
                string changed=ScopeChanges(original,Active).FirstOrDefault();
                Util.Require(changed==null,changed+"，请重新核对后发起修订。");
            }
            var lead=members.FirstOrDefault(a=>a.Id==source.Sender&&a.CanModify&&!a.FinalApprover);
            Util.Require(lead!=null,"原主笔不可用或已无改码权限，请手动重新发起。");
            var reviewers=request.Round.Skip(1).Select(t=>members.FirstOrDefault(a=>a.Id==t.AgentId&&a.CanReview)).ToList();
            Util.Require(reviewers.All(a=>a!=null)&&RequiredFinals(Active).All(a=>reviewers.Contains(a))&&
                p.FinalIds.All(id=>reviewers.Any(a=>a.Id==id&&a.FinalApprover)),"原复核或终审人员已变化，请重新发起修改。");
            Util.Require(reviewers.Count>=1&&reviewers.Count<=7,"测试修复需要主笔加至少一位复核助手（共 2 位以上）。");
            await Refresh(true);
            var workspace=Project;
            var attachments=await Task.Run(()=>{
                var files=new List<Attachment>();
                foreach(var part in p.Parts()){
                    token.ThrowIfCancellationRequested();
                    var f=workspace.Read(part.File,true);
                    Util.Require(f.Hash==part.AfterHash,"写入后文件又有变化，请重新选择待修复范围。");
                    int first=part.SelectionFirst,last=part.SelectionLast;
                    Util.Require(first>=1&&last>=first&&last<=f.LineCount,"原提议没有可用选区，请手动重新选择。");
                    string text=f.Range(first,last);
                    Util.Require(files.Sum(x=>x.Text.Length)+text.Length<=Clients.Context[1],"原选区超出修复上限，请手动缩小选区。");
                    files.Add(new Attachment{Path=part.File,Hash=f.Hash,First=first,Last=last,Text=text});
                }
                return files;
            },token);
            token.ThrowIfCancellationRequested();
            var projectTask=State.ProjectTasks.FirstOrDefault(t=>t.RoomId==Active.Id);
            if(projectTask!=null)await Task.Run(()=>ProjectScope.CheckReuse(workspace,projectTask,attachments,token),token);
            var all=new List<Agent>{lead};all.AddRange(reviewers);
            var scope=CaptureScope(all,attachments,1,original==null?null:original.BoardIds,original==null?null:original.MemoryIds,original!=null&&original.FullBoard);
            scope.TestId=test.Id;scope.PreviousId=source.Id;scope.Version=p.Version+1;
            scope.ReviewId=p.ReviewId;scope.RepairDepth=p.RepairDepth+1;
            var repair=new Message{Sender="system",Name=countedRound?"自动拟修":"手动拟修",Kind="notice",
                Mode="写入后拟修 · 标准",Text="修复测试失败："+p.Summary+"。根据失败记录与当前附件给出最小修复，仍需独立复核和用户确认。",ChangeScope=scope};
            // The test record and selected post-write lines are the complete evidence here.
            // A fresh request ID prevents old reviews from being attached to this candidate.
            // Exchange persists this admission together with the repair request before
            // the first invocation. Re-running a test, including after restart, is free
            // of further automatic model calls for the same write.
            if(countedRound)p.AutoRepairStarted=true;
            return await Exchange(repair,new Room(),all,attachments,2,1,"",Running);
        }
    }
}
