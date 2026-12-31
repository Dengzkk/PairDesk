using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace PairDesk {
    partial class Tests {
        const string FirstReviewerMarker="PD_FIRST_ONLY_75832";
        static string RevisionAnswer(string before,string after){
            return Util.Json.Serialize(new{summary="修正计算顺序",edits=new[]{new{before=before,after=after}}});
        }
        static async Task<Controller> RevisionRoom(){
            var c=await DiscussionRoom();
            var folder=Path.Combine(dir,"修订样例 "+Util.Id());
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder,"订单.cs"),"// NEVER_SHARE_BEFORE\nint sum = 1;\n// NEVER_SHARE_AFTER\n",Util.Utf);
            File.WriteAllText(Path.Combine(folder,"说明.md"),"附加约定\n未选中区域",Util.Utf);
            await c.Open(folder);
            c.Active.Mode=2;
            var agents=c.Members();
            agents[2].FinalApprover=true;agents[2].CanModify=false;
            return c;
        }
        static async Task RevisionTests(){
            await RevisionWireTests();
            await RevisionBoundaries();
            await RevisionRepairIsolation();
            await RevisionAutoRepairLimit();
            await RevisionGitTests();
        }
        static async Task RevisionWireTests(){
            var c=await RevisionRoom();
            var server=new TcpListener(IPAddress.Loopback,0);server.Start();
            c.Settings.Streaming=false;c.Settings.Timeout=7;
            foreach(var a in c.Members())a.Endpoint="http://127.0.0.1:"+((IPEndPoint)server.LocalEndpoint).Port+"/v1";
            c.Attach("订单.cs",2,2);
            var requests=new List<string>();
            var fixture=Task.Run(async()=>{
                var bodies=new[]{RevisionAnswer("sum = 1","sum = 2"),"结论：反对\n"+FirstReviewerMarker,"","结论：通过\n已复核候选。"};
                for(int i=0;i<bodies.Length;i++){
                    string json=Util.Json.Serialize(new{choices=new[]{new{message=new{content=bodies[i]},finish_reason="stop"}},usage=new{total_tokens=52}});
                    requests.Add(await ServeOne(server,i==2?503:200,json));
                }
            });
            try{
                await c.Ask("请修正计算顺序。");
                var error=c.Active.Messages.Last(m=>m.Retry!=null);
                var proposal=c.Active.Messages.Single(m=>m.Proposal!=null);
                var retry=error.Retry;
                Pass(retry.Earlier.Count==0&&retry.Selections.Single().Text==""&&!Util.Json.Serialize(retry).Contains(FirstReviewerMarker),
                    "Reviewer retry records hold only scoped references, never a prior verdict or source body");
                // Simulate an old ticket carrying earlier response IDs. The current review
                // policy must ignore those IDs, even after reopening the workspace.
                retry.Earlier.Add(c.Active.Messages.Single(m=>m.Kind=="review").Id);
                c.Save();c.SaveSettings();var reloaded=new Controller(c.Store.Folder);await reloaded.Open(c.Project.Root);
                await reloaded.RetryOne(reloaded.Active.Messages.First(m=>m.Id==error.Id));
                await fixture;
                var p=reloaded.Active.Messages.Single(m=>m.Id==proposal.Id).Proposal;
                Pass(requests.Count==4&&requests.Skip(1).All(x=>x.Contains("sum = 2")&&!x.Contains(FirstReviewerMarker)&&
                    !x.Contains("NEVER_SHARE")),"Captured HTTP requests isolate initial and retried reviewers and omit surrounding code");
                Pass(p.Rejected==1&&p.Approved==1&&p.Review.Contains(FirstReviewerMarker)&&p.FinalReady&&p.FinalIds.Single()==reloaded.Members()[2].Id,
                    "Ordinary opposition and explicit final approval both survive the isolated retry");
                reloaded.Decide(reloaded.Active.Messages.Single(m=>m.Id==proposal.Id),true,true);
                Pass(File.ReadAllText(Path.Combine(c.Project.Root,"订单.cs")).Contains("sum = 2"),
                    "Explicit owner decision may resolve an ordinary objection after final approval");
            }finally{server.Stop();}
            c=await RevisionRoom();c.Active.Mode=1;
            var sent=Script(c,FirstReviewerMarker,null,"最后一位判断");await c.Ask("请独立核对。");
            Pass(sent.Count==3&&sent[0]==sent[1]&&sent[1]==sent[2],"Review-only agents receive the same initial material");
            var failed=c.Active.Messages.First(m=>m.Retry!=null);
            var again=Script(c,"独立意见");await c.RetryOne(failed);
            Pass(again.Single()==sent[1]&&!again.Single().Contains(FirstReviewerMarker),"Review-only retry uses the original question without other answers");
            c=await RevisionRoom();c.Active.Mode=0;
            sent=Script(c,FirstReviewerMarker,"我补充","最后总结");await c.Ask("相互讨论。");
            Pass(sent[1].Contains(FirstReviewerMarker)&&sent[2].Contains("我补充"),"Ordinary group chat retains deliberate peer context");
        }
        static async Task RevisionBoundaries(){
            var c=await RevisionRoom();
            var board=c.SaveBoardItem(null,"契约","金额舍入","中点远离零。","",true);
            c.State.UseMemory=true;var note=c.SaveMemory(null,"分页","页码从 1 开始。",true);
            c.Attach("订单.cs",2,2);c.Attach("说明.md",1,1);
            var json=Util.Json.Serialize(new{summary="调整计算顺序",files=new[]{new{path="订单.cs",
                edits=new[]{new{before="int sum = 1;",after="int value = 1;\nint sum = value;"}}}}});
            var first=Script(c,json,"结论：通过\n首位通过。","结论：反对\n边界输入未覆盖。");
            await c.Ask("修正订单计算。");
            var parent=c.Active.Messages.Single(m=>m.Proposal!=null);
            var original=c.Active.Messages.First(m=>m.Id==parent.Request);
            Pass(first.Count==3&&first[1]==first[2]&&parent.Proposal.SelectionLast==3&&
                original.ChangeScope.Selections.Count==2&&original.ChangeScope.Selections.All(f=>f.Text==""),
                "The request references every original selection, including unchanged files and a newline-changing edit");
            var legacy=original.ChangeScope;original.ChangeScope=null;
            var recovered=await c.PrepareRevision(parent);
            Pass(recovered.Files.Single().First==2&&recovered.Files.Single().Last==2,"A v0.6 proposal recovers its pre-edit range by reversing the line delta");
            original.ChangeScope=legacy;
            c.Active.Draft="保留原草稿";c.Active.QuoteId=original.Id;c.Attach("说明.md",1,1);
            var draft=await c.PrepareRevision(parent);
            Pass(draft.Files.Count==2&&draft.Files.All(f=>f.Selected)&&draft.LeadId==c.Members()[0].Id&&
                draft.ReviewerIds.SequenceEqual(c.Members().Skip(1).Select(a=>a.Id))&&draft.Opinions.Single(o=>o.Selected).Text.Contains("边界输入"),
                "Revision restores every selection, author, reviewers and the selected final objection");
            var noCall=Script(c);
            var view=c.PreviewRevision(draft);
            Pass(view.Payload.Contains("int sum = value")&&view.Payload.Contains("边界输入")&&!view.Payload.Contains("首位通过")&&
                !view.Payload.Contains("NEVER_SHARE")&&!view.Payload.Contains("保留原草稿")&&view.Payload.Contains("页码从 1 开始"),
                "Revision preview shares only selected objections, prior edits and authorized project rules");
            await RejectTask(()=>c.SendRevision(view,false),"Creating or dismissing a revision never authorizes a model call");
            draft.Files[0].First=1;
            await RejectTask(()=>c.SendRevision(view,true),"Altering the range after preview invalidates authorization");draft.Files[0].First=2;
            view=c.PreviewRevision(draft);c.Members()[0].Model="other";
            await RejectTask(()=>c.SendRevision(view,true),"A changed model cannot receive the prior confirmed material");
            var changed=await c.PrepareRevision(parent);Pass(changed.Warnings.Any(s=>s.Contains("模型")),"The revision identifies the assistant whose model changed");
            c.Members()[0].Model="local";
            view=c.PreviewRevision(draft);c.SaveBoardItem(board,"契约","金额舍入","更新约定。","",true);
            await RejectTask(()=>c.SendRevision(view,true),"A changed board version invalidates the revision preview");
            view=c.PreviewRevision(draft);c.SaveMemory(note,"分页","改为从 0 开始。",true);
            await RejectTask(()=>c.SendRevision(view,true),"A changed project memory invalidates the revision preview");
            view=c.PreviewRevision(draft);c.Members()[2].FinalApprover=false;
            await RejectTask(()=>c.SendRevision(view,true),"Removing a required final role cannot silently downgrade the revision");
            Reject(()=>c.PreviewRevision(draft),"Original final reviewer remains required even after editing group permissions");
            c.Members()[2].FinalApprover=true;
            view=c.PreviewRevision(draft);
            string path=Path.Combine(c.Project.Root,"说明.md"),before=File.ReadAllText(path);
            File.AppendAllText(path,"\nchanged");
            await RejectTask(()=>c.SendRevision(view,true),"Changing even a non-edited attachment stops dispatch before billing");
            changed=await c.PrepareRevision(parent);
            Pass(changed.Files.Single(f=>f.Path=="说明.md").Reselect&&!changed.Files.Single(f=>f.Path=="说明.md").Selected&&noCall.Count==0,
                "Changed files require an explicit new range and invalid previews spend no calls");
            File.WriteAllText(path,before,Util.Utf);
            draft.Text="只修正选中的订单代码。";c.SaveRevision(draft);
            var reopened=await c.PrepareRevision(parent);
            Pass(reopened.Text==draft.Text&&c.Active.Draft=="保留原草稿"&&c.Files.Single().Path=="说明.md"&&c.Active.QuoteId==original.Id,
                "Saved independent revisions preserve the chat draft, attachments and quote");
            var next=Script(c,json,"结论：反对\n仍有普通异议","未确认");
            view=c.PreviewRevision(reopened);
            var result=await c.SendRevision(view,true);
            Pass(next.Count==3&&next[0]==view.Payload&&next[1]==next[2]&&result.Proposal.PreviousId==parent.Id&&
                result.Proposal.Version==2&&result.Proposal.Approved==0&&!result.Proposal.FinalReady&&parent.Proposal.Status=="superseded"&&
                parent.Proposal.Review.Contains("边界输入"),"A new version links its parent, clears votes and preserves prior dissent");
            await RejectTask(()=>c.SendRevision(view,true),"Double-clicking the same revision preview does not resubmit");
            Reject(()=>c.Decide(parent,true,true),"A superseded proposal cannot be written");
            Reject(()=>c.Decide(result,true,true),"An abstaining final reviewer blocks the revised proposal");
            Pass(c.Active.Draft=="保留原草稿"&&c.Files.Single().Path=="说明.md"&&c.Active.QuoteId==original.Id&&next.Count==3,
                "Revision sending preserves the original composer and makes exactly one set of calls");
            draft=await c.PrepareRevision(result);Script(c,json,"结论：通过","结论：通过");
            result=await c.SendRevision(c.PreviewRevision(draft),true);
            var final=c.Members()[2];c.Active.Members.Remove(final.Id);
            Pass(!c.FinalGate(result.Proposal),"The frontend gate detects a missing original final approver");
            Reject(()=>c.Decide(result,true,true),"A missing original final approver invalidates a previously unanimous proposal");
            c.Active.Members.Add(final.Id);c.ToggleBoardItem(board,false);
            Reject(()=>c.Decide(result,true,true),"An approved proposal cannot be applied under changed shared rules");
            c.ToggleBoardItem(board,true);File.AppendAllText(path,"\nchanged again");
            Reject(()=>c.Decide(result,true,true),"An omitted but originally authorized context file is rechecked at write time");
        }
        static async Task RevisionRepairIsolation(){
            var c=await RevisionRoom();
            c.Attach("订单.cs",2,2);Script(c,RevisionAnswer("sum = 1","sum = 2"),"结论：通过","结论：通过");
            await c.Ask("修正求和。");var original=c.Active.Messages.Single(m=>m.Proposal!=null);c.Decide(original,true,true);
            c.State.TestCommand="echo simulated";var test=new Message{Sender="system",Kind="test",Request=original.Id,
                Test=new TestReport{Command=c.State.TestCommand,Status="failed",Output="SIMULATED_FAILURE",ExitCode=2}};
            c.Active.Messages.Add(test);
            var calls=Script(c,RevisionAnswer("sum = 2","sum = 3"),"结论：反对\n"+FirstReviewerMarker,null);
            var revised=await c.RepairTestFailure(test);
            var failure=c.Active.Messages.Last(m=>m.Retry!=null);
            var retry=Script(c,"结论：通过");await c.RetryOne(failure);
            Pass(calls.Count==3&&calls[1]==calls[2]&&retry.Single()==calls[2]&&calls.All(p=>p.Contains("SIMULATED_FAILURE")&&
                !p.Contains("NEVER_SHARE")&&!p.Contains(FirstReviewerMarker)),"Post-write repair and its retry use identical selected evidence without leaking earlier votes");
            Pass(revised.Request!=original.Request&&revised.Proposal.PreviousId==original.Id&&revised.Proposal.RepairDepth==1&&
                revised.Proposal.FinalReady&&revised.Proposal.Rejected==1&&File.ReadAllText(Path.Combine(c.Project.Root,"订单.cs")).Contains("sum = 2"),
                "Repair uses its own request ID and fresh final decision, never auto-writing its proposal");
        }
        static async Task RevisionAutoRepairLimit(){
            var c=await RevisionRoom();
            c.Attach("订单.cs",2,2);Script(c,RevisionAnswer("sum = 1","sum = 2"),"结论：通过","结论：通过");
            await c.Ask("修正求和。");var source=c.Active.Messages.Single(m=>m.Proposal!=null);
            c.Decide(source,true,true);
            c.State.TestCommand="echo FIXTURE_FAILURE & exit 2";c.State.AutoRepair=true;
            var first=Script(c,Util.Json.Serialize(new{summary="没有可靠修复",edits=new object[0]}));
            await c.VerifyWrite(source,true);
            Pass(first.Count==1&&source.Proposal.AutoRepairStarted,"Even an automatic repair with no edits consumes the one allowed automatic round");
            c.SaveSettings();var reopened=new Controller(c.Store.Folder);await reopened.Open(c.Project.Root);
            var replay=Script(reopened);await reopened.VerifyWrite(reopened.Active.Messages.First(m=>m.Id==source.Id),true);
            Pass(replay.Count==0&&reopened.Active.Messages.Last().Text.Contains("不再自动循环"),
                "Rerunning a failed test after restart never starts a second automatic repair for the same write");
        }
        static async Task RevisionGitTests(){
            if(GitHistory.FindGit()==null){Console.WriteLine("SKIP revision Git fixture, no Git executable");return;}
            var c=await RevisionRoom();
            var root=c.Project.Root;var file=Path.Combine(root,"订单.cs");
            for(int i=0;i<4;i++)File.WriteAllText(Path.Combine(root,"补充"+i+".cs"),"int value = "+i+";",Util.Utf);
            File.WriteAllText(Path.Combine(root,"规则Tests.cs"),"class SafetyTests {}",Util.Utf);
            await c.Refresh(true);
            Func<string[],string> git=args=>{
                var result=ProcessTree.Run(GitHistory.FindGit(),args,root,"",10000,CancellationToken.None);
                if(result.ExitCode!=0)throw new Exception("Revision Git fixture failed at "+args[0]);return result.Output;
            };
            git(new[]{"init","-q","-b","main"});git(new[]{"add","--","."});
            File.WriteAllText(file,"// LOCAL_ONLY_NEW_LINE\n// NEVER_SHARE_BEFORE\nint sum = 8;\n// NEVER_SHARE_AFTER\n",Util.Utf);
            await c.Refresh(true);
            var scan=await Task.Run(()=>GitReview.Scan(c.Project,CancellationToken.None));
            var options=new ReviewOptions{Scope="staged",AgentIds=new List<string>{c.Members()[2].Id},
                Files=scan.Files.Where(f=>f.Scope=="staged"&&f.Skip=="").Select(f=>new ReviewSelection{Path=f.Path,Scope=f.Scope}).ToList()};
            Script(c,Util.Json.Serialize(new{verdict="reject",summary="请核对加法。",issues=new[]{new{severity="风险",path="订单.cs",side="new",
                line=2,cause="初始值错误",trigger="空订单",expected="零",basis="初始值不是零",test="核对空订单合计",rule=""}}}));
            var report=await c.RunReview(c.PreviewReview(scan,options),true);
            var none=await c.PrepareRevision(null,report,scan,new ReviewIssue[0]);
            Pass(none.Opinions.All(i=>!i.Selected)&&none.Files.All(f=>!f.Selected),
                "Explicitly clearing report issues never reselects all findings or files");
            var draft=await c.PrepareRevision(null,report,scan);
            var order=draft.Files.Single(f=>f.Path=="订单.cs");
            Pass(order.Reselect&&!order.Selected&&order.First==0&&order.Last==0&&order.Comparison.Rows.Any(r=>r.Text.Contains("sum = 8"))&&
                draft.Files.Single(f=>f.Path=="规则Tests.cs").Current==null,"Staged/worktree divergence requires fresh lines, while protected files are never writable attachments");
            foreach(var f in draft.Files)f.Selected=f.Current!=null;
            Reject(()=>c.PreviewRevision(draft),"More than four files requires an explicit batch");
            foreach(var f in draft.Files)f.Selected=f==order;
            Reject(()=>c.PreviewRevision(draft),"Remaining files cannot be silently dropped");
            draft.Split=true;Reject(()=>c.PreviewRevision(draft),"A staged line number is never applied to a different working file");
            order.First=order.Last=3;
            var view=c.PreviewRevision(draft);
            Pass(view.Payload.Contains("sum = 8")&&!view.Payload.Contains("sum = 1")&&!view.Payload.Contains("LOCAL_ONLY")&&
                !view.Payload.Contains("NEVER_SHARE")&&view.Payload.Contains("初始值错误"),"Only manually reselected working lines and the chosen issue enter the revision payload");
            var range=report.Files[0];int end=range.LastRow;range.LastRow++;
            await RejectTask(()=>c.SendRevision(view,true),"Changing the stored reviewed range before revision dispatch cannot expand access");
            range.LastRow=end;
            view=c.PreviewRevision(draft);
            var calls=Script(c,RevisionAnswer("sum = 8","sum = 0"),"结论：通过");
            var source=draft.Room;var other=c.NewRoom("另一个群",source.Members.ToList());other.Draft="其他群草稿";
            var proposed=await c.SendRevision(view,true);
            Pass(c.Active==other&&other.Messages.Count==0&&other.Draft=="其他群草稿"&&source.Messages.Contains(proposed)&&
                proposed.Proposal.ReviewId==report.Id&&report.RevisionIds.Contains(proposed.Id)&&calls.Count==2&&File.ReadAllText(file).Contains("sum = 8"),
                "External revision stays linked to the reviewed room and opens a normal unwritten proposal");
        }
    }
}
