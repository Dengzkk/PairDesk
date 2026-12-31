using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace PairDesk {
    partial class Tests {
        // Exercise the seam between a read-only Git report and an internal proposal.
        // The AI responses are deterministic. Both binaries are actually compiled and run.
        static async Task CandidateJourney(){
            if(GitHistory.FindGit()==null){Console.WriteLine("SKIP Git-to-evidence journey requires Git");return;}
            var root=Path.Combine(dir,"折扣验收");
            Directory.CreateDirectory(root);
            const string path="Price.cs";
            const string implementation="public static class Price {\n    public static int Discounted(int c,int rate){\n        return c * (100 - rate) / 100;\n    }\n}\n";
            string file=Path.Combine(root,path);
            File.WriteAllText(file,implementation.Replace("c * (100 - rate) / 100","c / 100 * (100 - rate)"),Util.Utf);
            GitUiFixture(root,"init","-q","--template=","-b","main");GitUiFixture(root,"add","--",path);
            File.WriteAllText(file,implementation,Util.Utf);
            var c=new Controller(Path.Combine(dir,"journey-data"));
            var author=new Agent{Name="代码主笔",Provider="OpenAI 兼容",Endpoint="http://127.0.0.1:1/v1",Model="fixture-writer",CanReview=false};
            var approver=new Agent{Name="金额终审",Provider=author.Provider,Endpoint=author.Endpoint,Model="fixture-reviewer",FinalApprover=true,CanModify=false};
            c.Settings.Agents=new List<Agent>{author,approver};c.Settings.CheckUpdates=false;
            await c.Open(root);c.Active.Title="折扣与结算";c.Active.Draft="我还有另一条问题。";c.State.CandidateStrict=true;
            var agreement=c.SaveBoardItem(null,"契约","折扣上限","整数分值不允许溢出，零折扣应原价返回。","",true);
            var scan=await Task.Run(()=>GitReview.Scan(c.Project,CancellationToken.None));
            var options=new ReviewOptions{AgentIds=new List<string>{approver.Id},BoardIds=new List<string>{agreement.Id},
                Files=new List<ReviewSelection>{new ReviewSelection{Path=path,Scope="unstaged"}}};
            var review=ReviewReply("reject","金额可能溢出。",new{path=path,line=3,side="new",severity="阻断",cause="整数乘法溢出",
                trigger="最高金额、零折扣。",expected="保留原价。",basis="两个 int 相乘，结果再除以 100。",
                test="反例 | 零折扣保留原价 | Price.Discounted | [2147483647,0] | 2147483647",rule="折扣上限 v1"});
            var assistant=Script(c,review);
            var report=await c.RunReview(c.PreviewReview(scan,options),true);
            Pass(report.Issues.Count==1&&report.Status=="complete"&&!report.HasEvidence&&assistant.Count==1&&
                c.Active.Draft.Contains("另一条")&&File.ReadAllText(file)==implementation,
                "Git findings are static until the user creates and separately verifies an internal proposal");
            var draft=await c.PrepareRevision(null,report,scan,report.Issues);
            var revision=Script(c,RevisionAnswer("return c * (100 - rate) / 100;","return (int)((long)c * (100 - rate) / 100);"),"结论：通过\n静态核对了新表达式。");
            var message=await c.SendRevision(c.PreviewRevision(draft),true);
            var suggestion=c.SuggestedCases(message).Single();
            Pass(message.Proposal.ReviewId==report.Id&&report.RevisionIds.Contains(message.Id)&&revision.Count==2&&
                suggestion.Author.Contains("Git 审查")&&suggestion.Line.EndsWith("Price.Discounted(2147483647, 0)")&&
                message.Proposal.Candidate==null&&c.ProposalBlock(message.Proposal).Contains("未验证"),
                "Selected review evidence can prepare a real regression draft without inheriting its vote or execution consent");
            var preview=await c.PreviewCandidate(message,suggestion.Line,false);
            var evidence=await c.RunCandidate(message,preview,true);
            Pass(evidence.Passed&&evidence.Cases.Single().Before=="-1"&&evidence.Cases.Single().After=="2147483647"&&
                evidence.Cases[0].Outcome=="修复"&&c.CandidateBlock(message.Proposal,true)==""&&
                !report.HasEvidence&&report.Turns.Single().Verdict=="reject"&&File.ReadAllText(file)==implementation,
                "The same literal input reproduces an actual overflow without rewriting the static Git verdict or applying the patch");
            c.SaveSettings();c.Save();var noCalls=Script(c);
            var priorTheme=main!=null&&main.C.Settings.DarkMode;
            var w=new MainWindow(c){Width=1440,Height=860,ShowActivated=false,ShowInTaskbar=false};
            try{
                w.Show();await w.Start(root);w.Timer.Stop();await w.LastGitRead;await WaitUi();
                report=c.State.Reviews.Single();w.OpenReport(report);await w.LastGitRead;await WaitUi();
                var linked=ReviewControl<Button>(w,"LinkedCandidateEvidence");
                Pass(ReviewText(w.ProjectPage,"仅静态复核")&&linked.Content.ToString().Contains("必测通过")&&File.ReadAllText(file)==implementation,
                    "A reopened static report links the separately tested revision and preserves the original status");
                Capture(w,"v080-report-evidence");
                await TestSheetAsync(()=>Click(linked),async sheet=>{
                    await UntilReview(()=>ReviewText(sheet,"全部必测项通过"),"linked evidence confirmation");
                    Pass(ReviewText(sheet,"零折扣保留原价")&&ReviewText(sheet,"2147483647")&&ReviewText(sheet,"修复")&&
                        !Find<Button>(sheet).Any(b=>b.Content as string=="确认写入"),"Linked report opens the correct actual values without giving external reports a write button");
                    Capture(sheet,"v080-overflow");
                    Click(ReviewControl<Button>(sheet,"CandidateClose"));
                });
                var updated=c.Active.Messages.Single(x=>x.Id==message.Id);
                Pass(w.currentReport==report&&w.CurrentPage=="report"&&c.Active.Draft.Contains("另一条")&&noCalls.Count==0,
                    "Review to evidence and back requires no new paid requests or composer changes");
                w.SwitchRoom(c.Active.Id);await WaitUi();
                Reject(()=>c.Decide(updated,true,false),"A verified revision still needs separate write confirmation");
                c.Decide(updated,true,true);
                Pass(File.ReadAllText(file).Contains("(long)c")&&updated.Proposal.Status=="applied"&&noCalls.Count==0,
                    "Only the verified internal proposal can be confirmed through the ordinary batch writer");
                c.Undo(updated,true);
                Pass(File.ReadAllText(file)==implementation&&updated.Proposal.Status=="reverted"&&noCalls.Count==0,
                    "End-to-end undo restores the original uncommitted working copy, not the staged file");
            }finally{w.Timer.Stop();w.Close();Ui.SetAppearance(priorTheme);}
        }
    }
}
