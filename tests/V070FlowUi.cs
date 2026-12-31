using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace PairDesk {
    partial class Tests {
        // Dedicated desktop fixture with two simultaneous reviews. Neither completion
        // may change the foreground page, selection or the other room's cancellation.
        static async Task ReviewFlowUi(){
            if(GitHistory.FindGit()==null){Console.WriteLine("SKIP concurrent desktop reviews require Git");return;}
            string project=Path.Combine(dir,"独立审查与长差异");
            Directory.CreateDirectory(project);
            GitUiFixture(project,"init","-q","-b","main","--template=");
            const string file="Ledger.cs";
            var lines=Enumerable.Range(1,153).Select(n=>"// Row "+n+"  "+new string('a',n==120?420:30)).ToList();
            File.WriteAllText(Path.Combine(project,file),String.Join("\n",lines)+"\n",Util.Utf);
            GitUiFixture(project,"add","--",file);
            var c=new Controller(Path.Combine(dir,"ui-flow-data"));
            c.Settings.CheckUpdates=false;c.Settings.MaxParallel=2;
            var reviewer=new Agent{Name="离线复核",Provider="OpenAI 兼容",Model="local",Endpoint="http://127.0.0.1:1/v1",Role="核对边界"};
            c.Settings.Agents=new List<Agent>{reviewer};
            var w=new MainWindow(c){Width=1366,Height=768,Left=15,Top=15,WindowStartupLocation=WindowStartupLocation.Manual,ShowActivated=false,ShowInTaskbar=false};
            var a=new TaskCompletionSource<Answer>();var b=new TaskCompletionSource<Answer>();int calls=0;
            c.Send=(agent,system,payload,level,seconds,token)=>{
                calls++;return calls==1?a.Task:calls==2?b.Task:Task.FromResult(new Answer{Text=ReviewReply("approve","静态核对完毕。"),Tokens=100});
            };
            bool before=main!=null&&main.C.Settings.DarkMode;
            try{
                w.Show();await w.Start(project);w.Timer.Stop();await w.LastGitRead;await WaitUi();
                Click(ReviewControl<Button>(w,"ProjectOverview"));await w.LastGitRead;await WaitUi();
                var one=c.Active;one.Title="首轮";one.Draft="保留首轮";
                var two=c.NewRoom("次轮",one.Members.ToList());two.Draft="保留次轮";c.Choose(one.Id);w.RefreshAll(false);await WaitUi();
                Click(ReviewControl<Button>(w,"CheckChanges"));await w.LastGitRead;await WaitUi();
                Pass(w.reviewDraft.Options.Scope=="staged"&&w.startReview.IsEnabled&&w.reviewDraft.Options.Files.Count==1,
                    "Staged-only repositories open the non-empty scope on the first click");
                var next=FindBtn(w.centerPane,"下一段");Click(next);await WaitUi();
                var code=w.ReviewCode;code.ScrollToHorizontalOffset(120);code.ScrollToVerticalOffset(160);await WaitUi();
                double x=code.HorizontalOffset,y=code.VerticalOffset;
                Pass(x>50&&y>100&&ReviewText(w.centerPane,"Row 120")&&!ReviewText(w.centerPane,"Row 10  "),
                    "Long diffs page the WPF row tree and permit horizontal and vertical scrolling");
                Click(ReviewControl<Button>(w,"ReadGitAgain"));await w.LastGitRead;await WaitUi();
                Pass(w.reviewDraft.Position.Page==1&&Math.Abs(w.ReviewCode.HorizontalOffset-x)<2&&Math.Abs(w.ReviewCode.VerticalOffset-y)<2,
                    "An unchanged Git refresh keeps the current diff page and both scroll offsets");
                var search=ReviewControl<TextBox>(w,"FilterReviewFiles");
                Pass(!String.IsNullOrEmpty(AutomationProperties.GetName(search))&&!String.IsNullOrEmpty(AutomationProperties.GetName(w.startReview))&&
                    search.IsTabStop&&w.startReview.IsTabStop&&w.ReviewCode.Focusable,
                    "Filter, scrollable code and consent controls supply keyboard and automation metadata");
                Click(w.startReview);await UntilReview(()=>calls==1,"running first foreground review");var first=c.State.Reviews.Single();
                w.SwitchRoom(two.Id);await WaitUi();w.OpenGitReview();await w.LastGitRead;await WaitUi();
                Pass(w.startReview.IsEnabled&&c.ActiveCount==1&&w.reviewDraft.RoomId==two.Id,"A background review does not globally block a second room's read-only review");
                Click(w.startReview);await UntilReview(()=>calls==2,"second room review");
                var second=c.State.Reviews.First();
                Pass(c.ActiveCount==2&&second.RoomId==two.Id&&first.Id!=second.Id&&first.Status=="running"&&second.Status=="running",
                    "Two independent reports are bound to different rooms before asynchronous completion");
                Click(ReviewControl<Button>(w,"CancelGitReview"));await WaitUi();
                Pass(c.RoomState(two).Running.IsCancellationRequested&&!c.RoomState(one).Running.IsCancellationRequested,
                    "Stop in the foreground cancels only the report being viewed");
                w.OpenReport(first);await w.LastGitRead;await WaitUi();
                b.SetResult(new Answer{Text=ReviewReply("approve","LATE_NOT_ALLOWED"),Tokens=25});
                await UntilReview(()=>c.RoomState(two).Running==null,"cancelled late callback");
                Pass(second.Status=="cancelled"&&!Util.Json.Serialize(second).Contains("LATE_NOT_ALLOWED")&&w.currentReport==first&&c.Active==one,
                    "A late result after cancellation cannot overwrite a reopened running report");
                var issue=new{severity="风险",path=file,side="new",line=120,cause="核对字段长度",trigger="长度大于 400",expected="分段处理",basis="行宽超过约定",test="输入 420 字符",rule=""};
                a.SetResult(new Answer{Text=ReviewReply("reject","需要检查长行。",issue),Tokens=200});
                await UntilReview(()=>!c.AnyBusy,"first room review completion");
                Pass(first.Status=="complete"&&first.Issues.Count==1&&w.currentReport==first&&w.currentIssue.Line==120&&
                    Find<Grid>(w.centerPane).Any(g=>g.Name=="LocatedReviewLine")&&w.ReviewCode.VerticalOffset>0&&calls==2,
                    "A finding beyond the first diff page auto-scrolls to its validated snapshot row");
                w.OpenReport(second);await w.LastGitRead;await WaitUi();
                await TestSheet(()=>Click(ReviewControl<Button>(w,"RetryReviewer")),s=>{
                    Pass(ReviewText(s,"费用未知")&&calls==2,"Cancelled reviewer retry displays budget and waits for consent");
                    Click(FindBtn(s,"确认发送"));
                });
                await UntilReview(()=>!c.AnyBusy&&calls==3,"confirmed retry");
                Pass(second.Turns.Count==2&&second.Latest().Single().Verdict=="approve"&&first.Latest().Single().Verdict=="reject"&&
                    one.Draft=="保留首轮"&&two.Draft=="保留次轮","A retry adds a new attempt without disturbing the first room's verdict or either draft");
                string sourcePath=Path.Combine(project,file),source=File.ReadAllText(sourcePath,Util.Utf);
                File.WriteAllText(sourcePath,"// 新工作区行\n"+source,Util.Utf);
                Click(ReviewControl<Button>(w,"ReadGitAgain"));await w.LastGitRead;await WaitUi();
                await TestSheetAsync(()=>Click(ReviewControl<Button>(w,"StartReviewRevision")),async s=>{
                    await UntilReview(()=>Find<TextBox>(s).Any(t=>t.Name=="RevisionComparison0"),"index and worktree comparison");
                    Pass(ReviewControl<TextBox>(s,"RevisionComparison0").Text.Contains("新工作区行")&&
                        ReviewControl<TextBox>(s,"RevisionFirst0").Text==""&&ReviewControl<TextBox>(s,"RevisionLast0").Text==""&&
                        ReviewControl<CheckBox>(s,"RevisionFile0").IsChecked!=true&&calls==3,
                        "Staged revision shows the actual worktree comparison with no inherited line numbers or implicit attachment");
                    Capture(s,"v070-staged-reselect");
                });
                File.WriteAllText(sourcePath,source,Util.Utf);
                var checkedFiles=first.Files.Count;
                File.WriteAllText(Path.Combine(project,"extra.txt"),"metadata changed\n",Util.Utf);
                GitUiFixture(project,"add","--","extra.txt");
                Pass(await w.GitInputsChanged()&&checkedFiles==first.Files.Count,"Independent metadata refresh notices externally staged paths without mutating old reports");
                Click(ReviewControl<Button>(w,"ReadGitAgain"));await w.LastGitRead;await WaitUi();
                Pass(ReviewText(w.ProjectPage,"已过期")&&calls==3,"A changed index invalidates the report without an automatic paid follow-up");
                await ReviewInboxUi(c,w,one,two,file);
            }finally{
                a.TrySetResult(new Answer{Text=ReviewReply("approve","结束")});b.TrySetResult(new Answer{Text=ReviewReply("approve","结束")});
                w.Timer.Stop();if(c.AnyBusy){w.CloseAfterStop=true;c.StopAll();}else w.Close();Ui.SetAppearance(before);
            }
        }
        static async Task ReviewInboxUi(Controller c,MainWindow w,Room one,Room two,string file){
            var writer=new Agent{Name="主笔",Provider="OpenAI 兼容",Model="writer",Endpoint="http://127.0.0.1:1/v1",CanReview=false};
            c.Settings.Agents.Add(writer);c.Settings.Agents[0].FinalApprover=true;
            one.Members.Insert(0,writer.Id);two.Members.Insert(0,writer.Id);
            string answer=Util.Json.Serialize(new{summary="更新首行说明",edits=new[]{new{before="Row 1  ",after="Entry 1  "}}});
            w.SwitchRoom(one.Id);one.Mode=2;c.Attach(file,1,1);
            Script(c,answer,"结论：反对\n不能删除原来的字段名。");await c.Ask("统一字段名称");
            w.SwitchRoom(two.Id);two.Mode=2;c.Attach(file,1,1);
            Script(c,answer,"结论：通过\n本轮只做静态核对。");await c.Ask("改成 Entry");
            Click(w.OverviewButton);await w.LastGitRead;await WaitUi();
            var actions=w.OverviewActions();
            Pass(actions.Any(i=>i.Source==one.Title&&i.Reason=="终审异议"&&!i.CanWrite)&&actions.Count(i=>i.CanWrite)==1&&
                actions.Single(i=>i.CanWrite).Source==two.Title,"Overview counts awaiting final dissent separately from write-ready internal proposals");
            Click(ReviewControl<Button>(w,"OverviewFilter2"));await WaitUi();
            Pass(ReviewText(w.ProjectPage,"待确认提议")&&!ReviewText(w.ProjectPage,"终审异议"),"Write-ready filter excludes blocked proposals and external reports");
            await TestSheet(()=>Click(FindBtn(w.ProjectPage,"核对提议  ›")),s=>{
                Pass(w.ChatVisible&&c.Active==two&&Find<Button>(s).Any(b=>b.Content as string=="确认写入")&&
                    !FindBtn(s,"确认写入").IsEnabled,"Overview deep-links to the correct group and its unchanged consent gate");
            });
            w.Width=850;w.Height=600;Click(w.OverviewButton);await w.LastGitRead;await WaitUi();
            Click(ReviewControl<Button>(w,"OverviewFilter0"));await WaitUi();
            Pass(OnWindow(w,ReviewControl<Button>(w,"CheckChanges"))&&OnWindow(w,ReviewControl<Button>(w,"OverviewChat"))&&w.CompactMenu.IsVisible,
                "Compact overview keeps both review and group navigation in reach");
            Capture(w,"v070-overview-compact");
        }
    }
}
