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
                    report = new TestReport {
                        Command = command, ExitCode = cap.ExitCode, Milliseconds = sw.ElapsedMilliseconds,
                        Output = Tail(cap.Output + (String.IsNullOrWhiteSpace(cap.Error) ? "" : "\n" + cap.Error), 5000),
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
                bool shouldAuto = autoRepair && report.Status == "failed" && !cts.IsCancellationRequested
                    && source.Proposal.RepairDepth < 1 && State.AutoRepair;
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
                } else if (report.Status == "failed" && autoRepair && source.Proposal.RepairDepth >= 1) {
                    Active.Messages.Add(new Message { Sender = "system", Kind = "notice",
                        Text = "这轮已是自动修复后的再次写入，不再自动循环；如仍失败，可手动点击「让主笔修复报错」。" });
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
            var p = source.Proposal;
            var members = Members().Where(a => a.Configured()).ToList();
            var lead = members.FirstOrDefault(a => a.Name == p.Author && a.CanModify) ?? members.FirstOrDefault(a => a.CanModify);
            Util.Require(lead != null, "当前群没有有「改代码」权限的可用助手。");
            var reviewers = members.Where(a => a.Id != lead.Id && a.CanReview).ToList();
            Util.Require(reviewers.Count >= 1 && reviewers.Count <= 7, "测试修复需要主笔加至少一位复核助手（共 2 位以上）。");
            await Refresh(true);
            var attachments = new List<Attachment>();
            foreach (var part in p.Parts()) {
                var f = Project.Read(part.File, true);
                int totalLines = f.LineCount;
                int first = 1, last = totalLines;
                if (f.Text.Length > Clients.Context[1]) {
                    last = Math.Min(totalLines, 400);
                }
                string text = f.Range(first, last);
                attachments.Add(new Attachment { Path = part.File, Hash = f.Hash, First = first, Last = last, Text = text });
            }
            string originalQuestion = Active.Messages.FirstOrDefault(m => m.Id == source.Request && m.Sender == "user") != null
                ? Active.Messages.First(m => m.Id == source.Request && m.Sender == "user").Text : p.Summary;
            var all = new List<Agent>(); all.Add(lead); all.AddRange(reviewers);
            CurrentRound = all.Select(a => new RoundMember { AgentId = a.Id, Name = a.Name }).ToList();
            for (int i = 0; i < CurrentRound.Count; i++) CurrentRound[i].Status = i == 0 ? "拟改中" : "排队中";
            Proposal plan = null;
            var prior = new List<string>();
            for (int idx = 0; idx < all.Count; idx++) {
                token.ThrowIfCancellationRequested();
                var a = all[idx];
                string stage = idx == 0 ? "propose" : "review";
                CurrentRound[idx].Status = idx == 0 ? "拟改中" : "复核中";
                ActiveAgent = a.Id; StartTime = DateTime.UtcNow;
                Progress = a.Name + (stage == "propose" ? " 正在根据报错拟修" : " 正在复核修复");
                ProgressChanged();
                string extra = idx == 0
                    ? "\n这是一次针对写入后测试失败的修复提议。原工作要求：" + Util.Clip(originalQuestion, 3000)
                      + "\n测试命令：" + report.Command + "\n退出码：" + report.ExitCode
                      + "\n失败输出（可能不完整）：\n" + Util.Clip(report.Output, 12000)
                      + "\n请根据当前附件内容（已包含上次写入结果）给出最小修复。"
                    : "\n背景：这是对测试失败后的修复提议的独立复核。测试命令 " + report.Command + " 上次退出码 " + report.ExitCode + "。";
                try {
                    string payload = Clients.ContextPayload(new Room { Messages = Active.Messages.ToList() }, "修复测试失败：" + p.Summary + extra,
                        attachments, "", prior, plan, 1, null, SharedNotes(), BoardContext());
                    string system = Clients.SystemPrompt(a, 2, 1, stage, attachments.Count);
                    var answer = await InvokeMember(a, system, payload, 1, stage, token);
                    token.ThrowIfCancellationRequested();
                    var msg = new Message { Sender = a.Id, Name = a.Name, Color = a.Color, Text = answer.Text,
                        Model = answer.Model, Tokens = answer.Tokens, Request = source.Request };
                    if (stage == "propose") {
                        plan = ParseProposal(attachments, answer.Text, a.Name, reviewers.Count);
                        plan.RepairDepth = p.RepairDepth + 1;
                        plan.FinalNeed = reviewers.Count(r => r.FinalApprover);
                        msg.Text = plan.Summary; msg.Kind = plan.Edits.Count > 0 ? "proposal" : "notice";
                        if (plan.Edits.Count > 0) { msg.Proposal = plan; msg.File = plan.File; } else { msg.Proposal = null; msg.Kind = "notice"; msg.Text = "主笔判断当前代码无需再改：" + plan.Summary; }
                    } else {
                        msg.Kind = "review";
                        if (plan != null) { plan.AddReview(a.Name, answer.Text, a.FinalApprover, a.Id); if (plan.Reviewed == plan.Need) plan.Status = "pending"; }
                    }
                    Active.Messages.Add(msg);
                    if (msg.Proposal != null || stage != "propose") prior.Add(msg.Id);
                    CurrentRound[idx].ReplyId = msg.Id;
                    CurrentRound[idx].Status = stage == "review" ? "已复核" : (plan != null && plan.Edits.Count > 0 ? "已提议" : "无改动");
                    Active.Log("测试修复 · " + a.Name, (answer.Milliseconds / 1000.0).ToString("0.0") + " 秒", "success");
                    Save(); Updated();
                    if (stage == "propose" && plan.Edits.Count == 0) break;
                } catch (OperationCanceledException) { throw; }
                catch (Exception ex) {
                    string err = Util.Message(ex);
                    CurrentRound[idx].Status = "失败";
                    Active.Messages.Add(new Message { Sender = "system", Kind = "error", Name = a.Name, Text = a.Name + " · " + err });
                    Active.Log("测试修复未完成 · " + a.Name, err, "error");
                    Save(); Updated();
                    if (stage == "propose") break;
                }
            }
            if (plan != null && plan.Diff != null) {
                if (plan.Reviewed != plan.Need) plan.Status = "incomplete";
            }
            foreach (var m in CurrentRound) if (m.Status == "拟改中" || m.Status == "复核中" || m.Status == "排队中") m.Status = "已跳过";
            CurrentRound = null;
            Save(); Updated();
            var found = Active.Messages.LastOrDefault(m => m.Request == source.Request && m.Proposal == plan && plan != null && plan.Edits.Count > 0);
            return found;
        }
    }
}
