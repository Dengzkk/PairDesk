using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using System.Collections.Generic;

namespace PairDesk {
    partial class Tests {
        static string[] OrderAnswers(){
            string data="[["+String.Join(",",Enumerable.Repeat("1",199))+",2]]";
            return new[]{
                RevisionAnswer(MidpointOld,"return Math.Round(pos.Average(), 2);"),
                "结论：通过\n"+FirstReviewerMarker,
                "结论：反对\n199 笔 1 元和 1 笔 2 元的均值是 1.005。保留两位小数应得到 1.01，当前计算可能少一分。\n反例 | 中点舍入 | CalcService.AveragePositive | "+data+" | 1.01",
                Util.Json.Serialize(new{summary="平均金额恰好在两分钱之间时，按约定向上舍入。",edits=new[]{new{before=MidpointOld,after=MidpointNew}}}),
                "结论：通过\n"+FirstReviewerMarker,"结论：通过\n中点舍入已使用十进制计算，仍需运行反例。"
            };
        }
        static async Task ProjectTests(){
            var demo=new OfflineOrders(dir);
            await RejectTask(()=>demo.Run(false,System.Threading.CancellationToken.None),"Offline comparison rejects missing consent");
            Pass(!Directory.Exists(demo.Folder)&&demo.Details.Contains("OrderAmounts.cs")&&demo.Details.Contains("PairDeskChecks.cs"),
                "Previewing the offline example discloses its code and driver without creating an execution folder");
            var observed=await demo.Run(true,System.Threading.CancellationToken.None);
            Pass(observed.Passed&&observed.BeforeExitCode==1&&observed.AfterExitCode==0&&observed.Cases.Count==3&&
                observed.Cases.Single(x=>x.Outcome=="修复").Before=="1.00"&&observed.Cases.Single(x=>x.Outcome=="修复").After=="1.01"&&
                !Directory.Exists(demo.Folder),"Both offline builds use the restricted comparison engine and leave no sample files");
            await RejectTask(()=>demo.Run(true,System.Threading.CancellationToken.None),"The offline sample rejects a reused authorization");
            await ProjectWire();
            await StoppedProjectReview();
            Pass(ClientLogin.Interpret("Codex CLI",new Capture{ExitCode=1,Error="Not logged in"})=="待登录"&&
                ClientLogin.Interpret("Codex CLI",new Capture{ExitCode=1,Error="Error checking login status"})=="状态未知"&&
                ClientLogin.Interpret("Codex CLI",new Capture{ExitCode=0,Output="unknown client"})=="状态未知"&&
                ClientLogin.Interpret("Codex CLI",new Capture{ExitCode=0,Error="Not logged in"})=="待登录"&&
                ClientLogin.Interpret("Codex CLI",new Capture{ExitCode=0,Error="Logged in using ChatGPT"})=="已连接"&&
                ClientLogin.Interpret("Claude Code",new Capture{ExitCode=0,Output="{\"loggedIn\":true}"})=="已连接"&&
                ClientLogin.Interpret("Claude Code",new Capture{ExitCode=0,Output="not-json"})=="状态未知",
                "Missing authorization, malformed CLI output and a valid local login have distinct states");
            var links=new Controller(Path.Combine(dir,"client-profile"));
            var local=links.Settings.Agents.Single(x=>x.Provider=="Codex CLI");
            local.Model="chosen-model";links.Settings.LinkedClients.Add(local.Id);
            links.Settings.Agents.Add(new Agent{Name="其他角色",Provider=local.Provider});
            Pass(links.ClientProfile(local.Provider)==local&&local.Model=="chosen-model",
                "Rechecking an already linked client preserves its chosen model and identity instead of switching profiles");
            Reject(()=>links.LinkClient(local.Provider,"状态未知"),"An inconclusive login probe cannot enable another connection");
            string file,root=Path.Combine(dir,"任务服务");
            var c=OrderFixture(root,out file);
            var original=File.ReadAllBytes(file);
            var calls=Script(c,OrderAnswers());
            await c.Open(root);
            Pass(c.State.Page=="home"&&c.State.Usage.Count==0,"Open a project directly in the task composer without generating a reply");
            var old=c.Active;old.Draft="原来的会话草稿";
            var plan=await c.PlanProject(OrderGoal,false,null);
            Pass(!plan.ReadOnly&&plan.Files.Count==1&&plan.Files[0].Path=="OrderAmounts.cs"&&plan.Agents.Count==3&&
                plan.Agents[0].Name=="松墨"&&plan.Agents.Last().FinalApprover&&calls.Count==0,
                "Natural language ranks order calculations, assigns a writer, two reviewers and all finals locally");
            await RejectTask(()=>c.StartProject(plan,false),"An unconfirmed preview cannot consume a call");
            var priced=await c.PlanProject(OrderGoal,false,null);
            c.State.RunTokenBudget+=1000;
            await RejectTask(()=>c.StartProject(priced,true),"Changing the task budget invalidates an old preview even if the new limit is higher");
            c.State.RunTokenBudget-=1000;
            var changed=await c.PlanProject(OrderGoal,false,null);
            c.Settings.Agents[2].Model="new-model";
            await RejectTask(()=>c.StartProject(changed,true),"A changed model invalidates the approved scope");
            c.Settings.Agents[2].Model="fixture-final";
            var stale=await c.PlanProject(OrderGoal,false,null);
            File.AppendAllText(file,"\n// changed",Util.Utf);
            await RejectTask(()=>c.StartProject(stale,true),"Permission is bound to the file bytes shown in preview");
            File.WriteAllBytes(file,original);
            Pass(calls.Count==0&&c.State.ProjectTasks.Count==0&&c.Active==old,"Invalid previews cannot create ghost tasks or generate requests");
            c.Settings.DailyCny=0;
            await RejectTask(()=>c.PlanProject(OrderGoal,false,null),"A zero daily budget stops planning before a billable request");
            c.Settings.DailyCny=null;
            var task=await c.StartProject(plan,true);
            var first=c.Active.Messages.Single(m=>m.Proposal!=null);
            Pass(calls.Count==3&&calls[0]==plan.Payload&&calls.All(s=>!s.Contains("PRIVATE_UNRELATED")&&!s.Contains(FirstReviewerMarker))&&
                c.State.ProjectTasks.Single()==task&&old.Draft=="原来的会话草稿"&&first.Proposal.FinalNeed==1&&!first.Proposal.FinalReady&&
                File.ReadAllBytes(file).SequenceEqual(original),"One task creates an isolated proposal. No prior chat, extra source or same-round review leaks");
            await RejectTask(()=>c.StartProject(plan,true),"A used plan cannot dispatch again");
            Reject(()=>c.Decide(first,true,true),"A dissenting final reviewer prevents adoption even outside the UI");
            var earlier=await c.TaskRevision(task,first);
            c.State.RunTokenBudget+=1000;
            await RejectTask(()=>c.SendRevision(earlier,true),"A revision cannot spend under a budget that changed after preview");
            c.State.RunTokenBudget-=1000;
            var preview=await c.TaskRevision(task,first);
            Pass(calls.Count==3&&preview.Payload.Contains("1.005")&&!preview.Payload.Contains(FirstReviewerMarker)&&
                preview.Files.Single().Hash==plan.Files.Single().Hash,"Review comments and unchanged selection are ready locally before a single revision click");
            var next=await c.SendRevision(preview,true);
            Pass(calls.Count==6&&next.Proposal.Version==2&&first.Proposal.Status=="superseded"&&next.Proposal.Candidate==null&&
                next.Proposal.Reviewed==2&&next.Proposal.Approved==2&&next.Proposal.FinalReady&&
                calls.Skip(3).All(x=>!x.Contains(FirstReviewerMarker))&&File.ReadAllBytes(file).SequenceEqual(original),
                "Explicit revision gets fresh independent votes, no run consent and no write");
            c.State.CandidateStrict=true;
            Reject(()=>c.Decide(next,true,true),"The new path cannot bypass strict verification");
            c.Save();c.SaveSettings();
            var loaded=new Controller(c.Store.Folder);
            var noCalls=Script(loaded);await loaded.Open(root);
            Pass(loaded.State.Page=="task"&&loaded.State.CurrentTask==task.Id&&loaded.Active.Id==task.RoomId&&noCalls.Count==0&&
                loaded.State.Rooms.Single(x=>x.Id==old.Id).Draft==old.Draft,"Reopen preserves task identity and legacy drafts without resending");
            var q=await loaded.PlanProject("为什么平均金额偶尔少一分？",false,null);
            Pass(q.ReadOnly&&q.Agents.Count==1,"Questions take a read-only route");
            foreach(var question in new[]{"能不能帮我修复平均金额","说明一下修复的代价","只给建议，别改代码","这个修复方案安全吗","不要修改任何文件，分析订单少一分的原因",
                "先别修复订单金额，列出影响范围","不要自动修复平均金额","只提供修复思路","修复平均金额值得么","Do not fix the order total yet","Don't implement a fix, list options only"}){
                var answerPlan=await loaded.PlanProject(question,false,null);
                Pass(answerPlan.ReadOnly&&answerPlan.Files.Count==0&&answerPlan.Agents.Count==1,
                    "A question or explicit no-write request does not send automatically selected code: "+question);
            }
            var textOnly=await loaded.PlanProject("帮我把订单页面改成黑白配色",false,null);
            Pass(!textOnly.ReadOnly,"An explicit UI change remains a candidate request");
            var single=loaded.Settings.Agents.Single(a=>a.CanModify);loaded.Settings.Agents=new List<Agent>{single};
            await RejectTask(()=>loaded.PlanProject(OrderGoal,false,null),"A lone writer is never promoted to approve its own work");
            var discuss=await loaded.PlanProject(OrderGoal,true,null);var readCalls=Script(loaded,"建议先核对中点舍入规则。");
            await loaded.StartProject(discuss,true);
            Pass(readCalls.Count==1&&loaded.Active.Messages.All(m=>m.Proposal==null)&&File.ReadAllBytes(file).SequenceEqual(original),
                "One connection can discuss without creating an executable proposal");
            loaded.Settings.Agents.Clear();
            await RejectTask(()=>loaded.PlanProject(OrderGoal,false,null),"Zero connections cannot silently fall back to a paid provider");
        }
        static async Task StoppedProjectReview(){
            string file;
            string root=Path.Combine(dir,"停止后继续独立复核");
            var c=OrderFixture(root,out file);await c.Open(root);c.SaveSettings();
            var bytes=File.ReadAllBytes(file);
            var hold=new TaskCompletionSource<Answer>();var arrived=new TaskCompletionSource<bool>();
            var payloads=new List<string>();var answers=OrderAnswers();
            c.Send=(a,s,p,l,t,token)=>{
                payloads.Add(p);
                if(payloads.Count==2){arrived.TrySetResult(true);return hold.Task;}
                return Task.FromResult(new Answer{Text=answers[0],Tokens=60});
            };
            var preview=await c.PlanProject(OrderGoal,false,null);
            var run=c.StartProject(preview,true);
            await Task.WhenAny(run,arrived.Task,Task.Delay(8000));
            Pass(c.Busy&&payloads.Count==2,"An independent review is in flight before stopping");
            c.Stop();hold.TrySetResult(new Answer{Text=answers[1],Tokens=31});
            var task=await run;var proposal=c.TaskProposal(task);
            var pending=c.Active.Messages.Where(x=>x.Retry!=null&&x.Request==proposal.Request).ToList();
            Pass(proposal.Proposal.Status=="incomplete"&&proposal.Proposal.Reviewed==0&&payloads.Count==2&&
                pending.Count==2&&pending.All(x=>x.Retry.Stage=="review"&&x.Retry.Earlier.Count==0&&
                    x.Retry.Selections.All(f=>f.Text==""))&&pending.First().Text.Contains("可能已计费"),
                "Stopping creates explicit retry choices for the interrupted and queued reviewers without accepting the late vote");
            Reject(()=>c.Decide(proposal,true,true),"The interrupted review cannot be applied");
            var reopened=new Controller(c.Store.Folder);
            var sent=Script(reopened,answers[1],answers[2]);await reopened.Open(root);
            var restored=reopened.State.ProjectTasks.Single();var m=reopened.TaskProposal(restored);
            var missing=reopened.Active.Messages.Where(x=>x.Retry!=null&&x.Request==m.Request).ToList();
            Pass(missing.Count==2&&sent.Count==0&&m.Proposal.Reviewed==0,"Reopening never automatically resends an interrupted review");
            var consent=await reopened.PreviewMissingReview(restored,m,missing[0]);
            await RejectTask(()=>reopened.ResumeReview(restored,m,missing[0],consent,false),"Resuming requires a distinct confirmation");
            reopened.State.RunTokenBudget+=1000;
            await RejectTask(()=>reopened.ResumeReview(restored,m,missing[0],consent,true),"The interrupted reviewer cannot run under changed budget settings");
            reopened.State.RunTokenBudget-=1000;
            await RejectTask(()=>reopened.ResumeReview(restored,m,missing[0],consent,true),"A stale review confirmation cannot be replayed");
            var newAttempt=await reopened.PreviewMissingReview(restored,m,missing[0]);
            await RejectTask(()=>reopened.ResumeReview(restored,m,missing[1],newAttempt,true),"One reviewer's confirmation cannot authorize a different recipient");
            Pass(sent.Count==0&&m.Proposal.Reviewed==0,"Rechecking rejected confirmations costs no model calls or votes");
            File.AppendAllText(file,"\r\n// new version",Util.Utf);
            await RejectTask(()=>reopened.RetryOne(missing[0]),"A changed selection also blocks resuming an interrupted review");
            File.WriteAllBytes(file,bytes);
            var retry=await reopened.PreviewMissingReview(restored,m,missing[0]);
            await reopened.ResumeReview(restored,m,missing[0],retry,true);
            Pass(sent.Count==1&&sent[0]==payloads[1]&&m.Proposal.Reviewed==1&&m.Proposal.Status=="incomplete",
                "Only the requested independent reviewer runs on resume, using the original material");
            await RejectTask(()=>reopened.RetryOne(missing[0]),"A completed review cannot be resumed twice");
            await reopened.RetryOne(missing[1]);
            Pass(sent.Count==2&&sent[1]==sent[0]&&!sent[1].Contains(FirstReviewerMarker)&&m.Proposal.Reviewed==2&&
                m.Proposal.Rejected==1&&!m.Proposal.FinalReady&&reopened.TaskStatus(restored)=="有异议"&&
                reopened.TaskVersions(restored).Count()==1&&File.ReadAllBytes(file).SequenceEqual(bytes),
                "The queued final reviewer sees no previous vote, keeps a veto and does not regenerate the candidate");
        }
        static async Task ProjectWire(){
            string file;
            var c=OrderFixture(Path.Combine(dir,"订单接口验收"),out file);
            var bytes=File.ReadAllBytes(file);
            var socket=new TcpListener(IPAddress.Loopback,0);socket.Start();
            try{
                c.Settings.Streaming=false;
                foreach(var a in c.Settings.Agents)a.Endpoint="http://127.0.0.1:"+((IPEndPoint)socket.LocalEndpoint).Port+"/orders/v1";
                await c.Open(Path.GetDirectoryName(file));
                c.Active.Messages.Add(new Message{Sender="user",Text="LEGACY_CHAT_PRIVATE"});
                c.SaveBoardItem(null,"目标","限制","SHARED_BUT_NOT_SELECTED","",true);
                var incoming=new List<string>();
                var service=Task.Run(async()=>{
                    foreach(string answer in OrderAnswers()){
                        string body=Util.Json.Serialize(new{choices=new[]{new{message=new{content=answer},finish_reason="stop"}},usage=new{total_tokens=44}});
                        incoming.Add(await ServeOne(socket,200,body));
                    }
                });
                var plan=await c.PlanProject(OrderGoal,false,null);
                var task=await c.StartProject(plan,true);
                var first=c.TaskProposal(task);
                var revision=await c.TaskRevision(task,first);
                var second=await c.SendRevision(revision,true);await service;
                var data=incoming.Select(x=>Util.Json.DeserializeObject(x.Substring(x.IndexOf("\r\n\r\n",StringComparison.Ordinal)+4).Trim())).ToArray();
                var materials=data.Select(x=>Util.ArrayOf(Util.Get(x,"messages")).Last()).Select(x=>Util.Str(x,"content")).ToArray();
                Pass(incoming.Count==6&&incoming.All(x=>x.StartsWith("POST /orders/v1/chat/completions ")&&!x.Contains("PRIVATE_UNRELATED")
                    &&!x.Contains("SHARED_BUT_NOT_SELECTED")&&!x.Contains("LEGACY_CHAT_PRIVATE"))&&materials[0]==plan.Payload&&materials[3]==revision.Payload,
                    "Six real loopback requests match both writer previews and exclude unrelated, historical and unselected project content");
                Pass(materials[1]==materials[2]&&materials[4]==materials[5]&&materials[3].Contains("1.005")&&
                    materials.All(x=>!x.Contains(FirstReviewerMarker))&&second.Proposal.FinalReady&&c.State.Usage.Count==6&&
                    c.State.Usage.All(x=>x.Status=="ok")&&File.ReadAllBytes(file).SequenceEqual(bytes),
                    "Both HTTP review rounds are independent and the prior counterexample only returns after explicit revision");
            }finally{socket.Stop();}
        }
    }
}
