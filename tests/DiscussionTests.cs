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
        static async Task DiscussionWireTest(){
            var c=await DiscussionRoom();
            var server=new TcpListener(IPAddress.Loopback,0);
            server.Start();
            string endpoint="http://127.0.0.1:"+((IPEndPoint)server.LocalEndpoint).Port+"/v1";
            var members=c.Members();
            members[1].Provider="Anthropic Messages";members[2].Provider="OpenAI Responses";
            foreach(var a in members)a.Endpoint=endpoint;
            c.Settings.Timeout=5;
            c.Active.Messages.Add(new Message{Source="import",Text="EXCLUDED_PRIOR_CHAT",Sender="user"});
            var requests=new List<string>();
            var serverTask=Task.Run(async ()=>{
                string[] script={"\x60\x60\x60json\n"+Plan("按库存报价。")+"\n\x60\x60\x60",Vote("缺货时如何报价？"),Vote(),
                    Plan("缺货即暂停报价。"),Vote(),Vote()};
                for(int i=0;i<script.Length;i++){
                    string text=script[i],body;
                    if(i%3==0)body=Util.Json.Serialize(new{choices=new[]{new{message=new{content=text},finish_reason="stop"}},usage=new{total_tokens=52}});
                    else if(i%3==1)body=Util.Json.Serialize(new{content=new[]{new{type="text",text=text}},usage=new{input_tokens=100,output_tokens=30}});
                    else body=Util.Json.Serialize(new{status="completed",output=new[]{new{type="message",content=new[]{new{type="output_text",text=text}}}},usage=new{total_tokens=41}});
                    requests.Add(await ServeOne(server,200,body));
                }
            });
            try{
                await c.Ask("请讨论跨城库存。");
                var d=c.Active.Messages.Last().Discussion;
                Pass(d.Outcome=="agreed"&&d.Calls==6&&d.Rounds[1].Turns.Sum(t=>t.Tokens)==223,"Three adapters exchange structured proposals and votes over loopback HTTP");
                await serverTask;
                Pass(requests.Count==6&&requests[0].StartsWith("POST /v1/chat/completions ")&&requests[1].StartsWith("POST /v1/messages ")&&requests[2].StartsWith("POST /v1/responses "),"Each discussion member uses the configured API protocol");
                Pass(requests[3].Contains("缺货时如何报价")&&requests[4].Contains("缺货即暂停报价")&&requests.All(r=>!r.Contains("EXCLUDED_PRIOR_CHAT")),"Live protocol handoff propagates feedback, never implicitly imported history");
            }finally{server.Stop();}
        }
        static async Task<Controller> DiscussionRoom() {
            var root=Path.Combine(dir,"讨论示例");
            Directory.CreateDirectory(root);
            var c=new Controller(Path.Combine(dir,"discussions-"+Util.Id()));
            c.Settings.Agents=new List<Agent>();
            foreach(var name in new[]{"主笔","审稿","旁听"})
                c.Settings.Agents.Add(new Agent{Name=name,Provider="OpenAI 兼容",Endpoint="http://127.0.0.1:1/v1",Model="local"});
            await c.Open(root);
            c.Active.Mode=Array.IndexOf(Clients.Modes,"自主讨论");
            return c;
        }
        static List<string> Script(Controller c,params string[] script){
            var prompts=new List<string>();
            c.Send=(a,s,p,l,t,k)=>{
                prompts.Add(p);
                if(prompts.Count>script.Length)throw new Exception("Unexpected extra invocation");
                string answer=script[prompts.Count-1];
                if(answer==null)throw new UserError("服务暂不可用");
                return Task.FromResult(new Answer{Text=answer,Model="local",Tokens=83});
            };
            return prompts;
        }
        static string Plan(string text,string question=""){
            return Util.Json.Serialize(new{plan=text,checks="核对成功和失败两条路径。",open=question});
        }
        static string Vote(string issue=""){
            return Util.Json.Serialize(new{vote=issue==""?"agree":"revise",comment=issue==""?"失败时不会显示成功提示。":"仍有遗漏。",issue=issue});
        }
        static async Task DiscussionTests(){
            var c=await DiscussionRoom();
            var order=new List<string>();var payloads=new List<string>();
            var answers=new Queue<string>(new[]{Plan("提交后提示成功。"),Vote("需要等服务确认。"),Plan("仅当服务确认后提示成功。"),Vote()});
            c.Send=(a,system,prompt,level,seconds,token)=>{
                order.Add(a.Name);payloads.Add(prompt);
                return Task.FromResult(new Answer{Text=answers.Dequeue(),Model="mock",Tokens=60});
            };
            await c.Ask("@主笔 @审稿 讨论如何处理提交反馈。");
            Pass(order.SequenceEqual(new[]{"主笔","审稿","主笔","审稿"}),"Objection triggers a second cycle with only the two named members");
            Pass(payloads[1].Contains("提交后提示成功")&&payloads[2].Contains("需要等服务确认")&&payloads[3].Contains("仅当服务确认后提示成功"),"Review sees proposal and revision sees objection");
            var result=c.Active.Messages.Last();
            Pass(result.Kind=="discussion"&&result.Text.Contains("已达成共识")&&result.Text.Contains("仅当服务确认后提示成功")&&!result.Text.Contains("需要等服务确认"),"Only the agreed revision appears in the final decision");
            Pass(!c.Busy&&c.Active.Messages.All(m=>m.Proposal==null)&&c.State.Changes.Count==0,"Discussion is read-only and releases the busy state");
            await LimitsAndVotes();
            await FailedDiscussions();
            await DiscussionPersistence();
            await DiscussionHandoff();
        }
        static async Task LimitsAndVotes(){
            var c=await DiscussionRoom();
            var log=Script(c,Plan("仅更新反馈文案。"),Vote(),Vote());
            c.Active.Draft="待发送";
            await RejectTask(()=>c.Ask("@审稿 不要发给别人"),"One mention cannot silently add extra recipients");
            c.Active.DiscussionBudget=2;
            await RejectTask(()=>c.Ask("超过预算"),"Not enough budget for one full cycle");
            c.Active.DiscussionRounds=6;c.Active.DiscussionBudget=24;
            await RejectTask(()=>c.Ask("轮数过多"),"Reject excessive round limits before sending");
            c.Active.DiscussionRounds=3;c.Active.DiscussionBudget=25;
            await RejectTask(()=>c.Ask("预算过多"),"Reject excessive call limits before sending");
            Pass(c.Active.Draft=="待发送"&&log.Count==0&&c.Active.Messages.Count==0,"Preflight leaves the draft and history untouched");
            c.Active.DiscussionBudget=8;
            await c.Ask("全员评估界面。");
            var result=c.Active.Messages.Last().Discussion;
            Pass(result.Outcome=="agreed"&&log.Count==3&&result.Calls==3&&result.Rounds.Count==1,"Unanimous first cycle stops without another model call");
            Pass(log[1]==log[2]&&!log[2].Contains("失败时不会显示成功提示"),"Reviewers judge the same candidate without seeing each other's current vote");
            c.Active.DiscussionRounds=2;
            log=Script(c,Plan("初稿"),Vote(),Vote("请给出回归测试。"),Plan("修订稿"),Vote("还有时序问题。"),Vote());
            await c.Ask("修订两轮。");
            var report=c.Active.Messages.Last();
            Pass(report.Discussion.Outcome=="limit"&&log.Count==6&&report.Text.Contains("还有时序问题")&&!report.Text.Contains("已达成共识"),"A single objection on the last round blocks consensus");
            c.Active.DiscussionRounds=4;c.Active.DiscussionBudget=5;
            log=Script(c,Plan("处理消息。","需决定离线状态。"),Vote(),Vote());
            await c.Ask("预算只够一轮。");
            report=c.Active.Messages.Last();
            Pass(report.Discussion.Outcome=="budget"&&log.Count==3&&report.Text.Contains("需决定离线状态"),"No partial next cycle or agreement when the author has an outstanding issue");
            c.Active.DiscussionRounds=5;c.Active.DiscussionBudget=24;
            log=Script(c,Enumerable.Range(1,5).SelectMany(i=>new[]{Plan("版本 "+i),Vote("需要补充信息。")}).ToArray());
            await c.Ask("@主笔 @旁听 持续有分歧。");
            Pass(c.Active.Messages.Last().Discussion.Outcome=="limit"&&log.Count==10,"Persistent disagreement ends at the selected five rounds");
        }
        static async Task FailedDiscussions(){
            var c=await DiscussionRoom();
            var log=Script(c,Plan("先提交订单。"),null,Vote());
            await c.Ask("失败一位。");
            var result=c.Active.Messages.Last();
            Pass(result.Discussion.Outcome=="failed"&&result.Discussion.Calls==3&&log.Count==3&&result.Text.Contains("服务暂不可用"),"Reviewer failure is counted, others can finish, no silent retry");
            log=Script(c,(string)null);
            await c.Ask("主笔不可用。");
            result=c.Active.Messages.Last();
            Pass(log.Count==1&&result.Discussion.Rounds[0].Turns.Skip(1).All(t=>t.Status=="已跳过"),"Missing candidate skips reviewers without cost");
            log=Script(c,Plan("方案"),"我同意，没有问题。",Vote());
            await c.Ask("自然语言回复测试。");
            Pass(c.Active.Messages.Last().Discussion.Outcome=="invalid"&&log.Count==3,"Plain text approval is never treated as consensus");
            log=Script(c,Plan("方案"),"{\"vote\":\"agree\",\"comment\":\"可以\",\"issue\":\"仍要改\"}",Vote());
            await c.Ask("矛盾回复测试。");
            Pass(c.Active.Messages.Last().Discussion.Outcome=="invalid","An explicit unresolved issue overrides a contradictory yes");
            log=Script(c,"~~~json\n"+Plan("标点与换行。")+"\n~~~",Vote(),Vote());
            await c.Ask("带围栏的结果。");
            Pass(c.Active.Messages.Last().Discussion.Outcome=="agreed","A single fenced JSON result works");
            log=Script(c,Plan("候选"),"{\"vote\":\"revise\",\"vote\":\"agree\",\"comment\":\"可行\",\"issue\":\"\"}",Vote());
            await c.Ask("重复表态测试。");
            Pass(c.Active.Messages.Last().Discussion.Outcome=="invalid","Duplicate vote keys cannot turn an objection into consensus");
            log=Script(c,Plan("前一轮"),Vote("未解决的问题"),Vote(),null);
            await c.Ask("下一轮主笔失败。");
            result=c.Active.Messages.Last();
            Pass(result.Text.Contains("前一轮")&&result.Text.Contains("未解决的问题")&&result.Discussion.Outcome=="failed","Last candidate and open points survive a failed revision");
            int calls=0;
            var pending=new TaskCompletionSource<Answer>();
            c.Send=(a,s,p,l,t,k)=>++calls==1?Task.FromResult(new Answer{Text=Plan("只显示成功反馈。")}):pending.Task;
            var task=c.Ask("停止讨论");
            Pass(c.Busy&&c.ActiveAgent==c.Members()[1].Id&&c.CurrentRound[0].Status=="已提案","Live roster follows the current reviewer");
            c.Stop();pending.SetResult(new Answer{Text=Vote()});await task;
            result=c.Active.Messages.Last();
            Pass(!c.Busy&&c.CurrentRound==null&&calls==2&&result.Discussion.Outcome=="stopped"&&result.Discussion.Rounds[0].Turns.Select(t=>t.Status).SequenceEqual(new[]{"已提案","已停止","已跳过"}),"Stop suppresses a late vote and all subsequent calls");
        }
        static async Task DiscussionPersistence(){
            var c=await DiscussionRoom();
            c.Active.DiscussionRounds=4;c.Active.DiscussionBudget=9;
            var log=Script(c,Plan("本机验证"),Vote(),Vote());
            await c.Ask("这次无需写入。");
            var reloaded=new Controller(c.Store.Folder);await reloaded.Open(c.Project.Root);
            var report=reloaded.Active.Messages.Last();
            Pass(reloaded.Active.DiscussionRounds==4&&reloaded.Active.DiscussionBudget==9&&report.Discussion.Outcome=="agreed"&&report.Discussion.Rounds[0].Turns[1].Text=="失败时不会显示成功提示。","Round details and per-room limits survive reopening");
            var pending=new TaskCompletionSource<Answer>();
            c.Send=(a,s,p,l,t,k)=>pending.Task;
            var task=c.Ask("模拟中断");
            var restored=new Controller(c.Store.Folder);
            await restored.Open(c.Project.Root);
            var last=restored.Active.Messages.Last();
            Pass(!restored.Busy&&last.Discussion.Outcome=="interrupted"&&last.Text.Contains("中断")&&last.Discussion.Rounds[0].Turns[0].Status=="已中断"&&log.Count==3,"Restart labels interrupted work and never resumes paid calls");
            c.Stop();pending.SetResult(new Answer{Text=Plan("迟到的回答")});await task;
        }
        static async Task DiscussionHandoff(){
            var c=await DiscussionRoom();
            var file=Path.Combine(c.Project.Root,"Trade.cs");
            File.WriteAllText(file,"// private local example\nclass Trade {}\n");
            await c.Refresh(true);
            c.Attach("Trade.cs",1,2);
            var calls=Script(c,Plan("缺货时暂停报价。"),Vote());
            await c.Ask("@主笔 @审稿 讨论订单超时回滚。");
            var report=c.Active.Messages.Last();
            var onDisk=c.Store.Load<WorkspaceState>(c.Store.WorkFile(c.Project.Root));
            Pass(calls.Count==2&&calls.All(p=>p.Contains("private local example"))&&!Util.Json.Serialize(onDisk.Rooms).Contains("private local example"),"Selected source is sent to both participants without duplicating the source in discussion history");
            Reject(()=>c.PrepareFromDiscussion(report,true),"Cannot prepare a change before adoption");
            c.Adopt(report,true);
            var reload=new Controller(c.Store.Folder);await reload.Open(c.Project.Root);
            Pass(reload.Active.Messages.Last().Discussion.Adopted,"Local adoption survives restart");
            File.AppendAllText(file,"// edited while reviewing");
            c.PrepareFromDiscussion(report,true);
            Pass(c.Files.Count==0&&c.Recipients(c.Active.Draft).Select(a=>a.Name).SequenceEqual(new[]{"主笔","审稿"}),"A changed file is not reattached and an unmentioned teammate stays excluded");
            c.Adopt(report,false);
            c.Attach("Trade.cs",1,2);
            await RejectTask(()=>c.Ask(c.Active.Draft),"Revoking adoption invalidates an already prepared change");
            Pass(calls.Count==2&&c.Files.Count==1&&c.Active.Draft.Length>0,"Rejected handoff spends nothing and preserves the draft");
            c.Active.QuoteId="";c.Active.Draft="";c.Files.Clear();
            for(int i=0;i<25;i++)c.Active.Messages.Add(new Message{Name="我",Text="新话题 "+i,Sender="user"});
            c.PrepareFromDiscussion(report,false);
            calls=Script(c,Plan("增加库存锁。"),Vote());
            await c.Ask(c.Active.Draft);
            Pass(calls.Count==2&&calls.All(p=>p.Contains("订单超时回滚")&&p.Contains("缺货时暂停报价")),"Continue includes the original topic even when it has left recent history");
            c.Active.Members.RemoveAt(1);
            Reject(()=>c.PrepareFromDiscussion(report,false),"Removing an original member stops handoff instead of substituting someone else");
            c.NewRoom("单独讨论",c.Active.Members.ToList());
            Reject(()=>c.Adopt(report,true),"A report in a different room cannot be approved here");
            Reject(()=>c.PrepareFromDiscussion(report,false),"A report cannot cross room boundaries");
        }
    }
}
