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
        const string ReviewPath="金额 规则.cs";
        static object Finding(string cause,int line=2,string side="new",string severity="风险",string path=ReviewPath){
            return new{cause,line,side,severity,path,trigger="分页大小超过 1",expected="不应回到首页",
                basis="偏移量使用 int 计算",test="第二页与极大页码",rule="分页契约 v1"};
        }
        static string ReviewReply(string verdict,string summary,params object[] issues){
            return Util.Json.Serialize(new{verdict,summary,issues});
        }
        static async Task ReviewEngineTests(){
            if(GitHistory.FindGit()==null){Console.WriteLine("SKIP independent Git review: Git not installed");return;}
            var repo=Path.Combine(dir,"审查回环 "+Util.Id());Directory.CreateDirectory(repo);
            var storage=Path.Combine(dir,"review-state-"+Util.Id());
            var c=new Controller(storage);
            var server=new TcpListener(IPAddress.Loopback,0);server.Start();
            try{
                string address="http://127.0.0.1:"+((IPEndPoint)server.LocalEndpoint).Port+"/v1";
                c.Settings.Streaming=false;c.Settings.Timeout=8;
                var first=new Agent{Name="独立甲",Provider="OpenAI 兼容",Model="local-a",Endpoint=address,Role="核对数学边界"};
                var second=new Agent{Name="终审乙",Provider="OpenAI 兼容",Model="local-b",Endpoint=address,FinalApprover=true,Role="检查分页"};
                var path=Path.Combine(repo,ReviewPath);
                Action<string[]> git=args=>{
                    var cap=ProcessTree.Run(GitHistory.FindGit(),args,repo,"",15000,CancellationToken.None);
                    if(cap.ExitCode!=0)throw new Exception("Review repository fixture failed: "+args[0]);
                };
                git(new[]{"init","-q","-b","main"});
                File.WriteAllText(path,"// EXCLUDED_CONTEXT\nint value = BASE_LINE;\n// UI_ONLY\n",Util.Utf);
                git(new[]{"add","--",ReviewPath});
                git(new[]{"-c","user.name=Fixture","-c","user.email=fixture@localhost","-c","commit.gpgSign=false","-c","core.hooksPath=NUL","commit","-qm","initial"});
                File.WriteAllText(path,"// EXCLUDED_CONTEXT\nint value = INDEX_VERSION;\n// UI_ONLY\n",Util.Utf);
                git(new[]{"add","--",ReviewPath});
                string work="// EXCLUDED_CONTEXT\nint value = WORK_VERSION;\n// UI_ONLY\n";
                File.WriteAllText(path,work,Util.Utf);
                File.WriteAllText(Path.Combine(repo,"忽略我.cs"),"UNSELECTED_FILE",Util.Utf);
                var index=File.ReadAllBytes(Path.Combine(repo,".git","index"));
                c.Settings.Agents.Clear();await c.Open(repo);
                var scan=await Task.Run(()=>GitReview.Scan(c.Project,CancellationToken.None));
                Pass(scan.Error==""&&scan.Files.Any(f=>f.Path==ReviewPath&&f.Scope=="staged")&&
                    scan.Files.Any(f=>f.Path==ReviewPath&&f.Scope=="unstaged"),"Review reads both versions before adding any assistants");
                var staged=scan.Files.Single(f=>f.Path==ReviewPath&&f.Scope=="staged");
                var selection=new ReviewSelection{Path=staged.Path,Scope="staged"};
                var options=new ReviewOptions{Scope="staged",Files=new List<ReviewSelection>{selection}};
                var noAgent=c.PreviewReview(scan,options);
                Pass(noAgent.Error.Contains("复核权限")&&c.State.Usage.Count==0,"No reviewer allows local inspection without usage");
                c.Settings.Agents.AddRange(new[]{first,second});
                c.Active.Messages.Add(new Message{Sender="user",Text="QUOTED_MEMORY_MUST_STAY_HERE"});
                c.Active.QuoteId=c.Active.Messages.Last().Id;c.Active.Draft="ORIGINAL_DRAFT";
                var originalRoom=c.Active;
                var board=c.SaveBoardItem(null,"契约","分页契约","SELECTED_BOARD","",true);
                var privateBoard=c.SaveBoardItem(null,"目标","本地","HIDDEN_BOARD","",false);
                c.SaveBoardItem(null,"目标","未选","OTHER_BOARD","",true);
                var note=c.SaveMemory(null,"记忆","SELECTED_NOTE",true);
                c.SaveMemory(null,"其他记忆","OTHER_NOTE",true);c.State.UseMemory=true;
                options.AgentIds.Add(first.Id);options.MemoryIds.Add(note.Id);options.BoardIds.Add(board.Id);
                var one=c.PreviewReview(scan,options);
                Pass(one.Error==""&&one.Budget.Contains("费用未知")&&one.Recipients.Count==1&&one.Payload.Contains("INDEX_VERSION")&&
                    !one.Payload.Contains("WORK_VERSION")&&one.Payload.Contains("BASE_LINE")&&one.Payload.Contains("SELECTED_BOARD")&&
                    one.Payload.Contains("SELECTED_NOTE")&&!one.Payload.Contains("OTHER_NOTE")&&!one.Payload.Contains("OTHER_BOARD")&&
                    !one.Payload.Contains("HIDDEN_BOARD")&&c.Active.Members.Count==0,
                    "One configured non-member can review without changing the group or broadening authorized rules");
                await RejectTask(()=>c.RunReview(one,false),"A preview alone is not consent");
                options.BoardIds.Add(privateBoard.Id);
                Pass(c.PreviewReview(scan,options).Error.Contains("停止共享"),"A disabled board entry cannot be forced into a review");
                await RejectTask(()=>c.RunReview(one,true),"A changed selection invalidates the previous confirmation");
                options.BoardIds.Remove(privateBoard.Id);
                var edited=c.PreviewReview(scan,options);edited.Payload+=" INJECTED";
                await RejectTask(()=>c.RunReview(edited,true),"An edited preview body cannot be submitted");
                int selectedIndex=staged.Diff.Rows.FindIndex(r=>r.Op=="+"&&r.New==2)+1;
                selection.FirstRow=selection.LastRow=selectedIndex;
                options.AgentIds.Add(second.Id);
                var two=c.PreviewReview(scan,options);
                Pass(selectedIndex>0&&two.Error==""&&two.Payload.Contains("INDEX_VERSION")&&!two.Payload.Contains("BASE_LINE")&&
                    !two.Payload.Contains("EXCLUDED_CONTEXT")&&!two.Payload.Contains("WORK_VERSION")&&
                    !two.Payload.Contains("UNSELECTED_FILE")&&!two.Payload.Contains("QUOTED_MEMORY_MUST_STAY_HERE")&&
                    two.Recipients[1].Final&&two.Recipients[1].System.Contains("检查分页")&&c.State.Usage.Count==0,
                    "A narrowed preview shares exactly the selected diff rows with separate role instructions");
                string objection=ReviewReply("reject","FIRST_REVIEW_ONLY_SENTINEL",Finding("偏移量溢出",2,"new","阻断"));
                string consent=ReviewReply("approve","模型称测试已通过");
                var requests=new List<string>();
                var responder=Task.Run(async ()=>{
                    foreach(string reply in new[]{objection,null,consent}){
                        string body=reply==null?"{}":Util.Json.Serialize(new{choices=new[]{new{message=new{content=reply},finish_reason="stop"}},
                            usage=new{prompt_tokens=27,completion_tokens=13,total_tokens=40}});
                        requests.Add(await ServeOne(server,reply==null?503:200,body));
                    }
                });
                var started=c.RunReview(two,true);
                Pass(c.Busy&&c.State.Reviews.Count==1&&c.State.Reviews[0].Id==two.Id,"Review ID and initiating room are bound before Git revalidation");
                await RejectTask(()=>c.RunReview(two,true),"Double-clicking while running creates no second task");
                var report=await started;
                Pass(report.Status=="incomplete"&&report.Turns.Count==2&&report.Turns[0].Verdict=="reject"&&
                    report.Turns[1].Final&&report.Turns[1].Verdict=="failed"&&report.Issues.Count==1&&
                    report.Issues[0].LocationError==""&&report.Uncovered.Single().Reason.Contains("未覆盖")&&
                    report.Calls==2&&report.UsedTokens==40&&!report.HasEvidence,
                    "A failed final reviewer leaves the objection and explicit partial coverage intact");
                await RejectTask(()=>c.RunReview(two,true),"A consumed preview cannot be replayed after completion");
                var retry=c.PreviewRetry(scan,report,report.Turns[1]);
                Pass(retry.Error==""&&retry.Recipients.Count==1&&retry.Recipients[0].Final&&retry.Payload==two.Payload,
                    "Retry previews exactly the selected reviewer and original candidate");
                await c.RunReview(retry,true);
                if(await Task.WhenAny(responder,Task.Delay(3000))!=responder)throw new Exception("Incomplete loopback review exchange");
                await responder;
                var bodies=requests.Select(request=>Util.Json.DeserializeObject(request.Substring(request.IndexOf("\r\n\r\n",StringComparison.Ordinal)+4).Trim())).ToList();
                var messages=bodies.Select(b=>Util.ArrayOf(Util.Get(b,"messages")).ToList()).ToList();
                Pass(requests.Count==3&&messages.All(m=>m.Count==2&&Util.Str(m[1],"content")==two.Payload)&&
                    requests.All(r=>!r.Contains("FIRST_REVIEW_ONLY_SENTINEL")&&!r.Contains("QUOTED_MEMORY_MUST_STAY_HERE"))&&
                    Util.Str(messages[0][0],"content")==two.Recipients[0].System&&Util.Str(messages[2][0],"content")==two.Recipients[1].System,
                    "Captured HTTP requests keep first-round verdicts, prior quotes and failures out of both initial and retry traffic");
                Pass(report.Calls==3&&report.Turns.Count==3&&report.Turns[2].Final&&report.Latest().Last().Verdict=="approve"&&
                    report.CanChallenge()&&!report.CanRetry(report.Turns[1])&&!report.HasEvidence&&report.UsedTokens==80&&
                    c.State.Usage.Count==3&&c.State.Usage.Count(u=>u.Status=="ok")==2&&
                    c.Active.Draft=="ORIGINAL_DRAFT"&&c.Active.QuoteId!=""&&originalRoom.Messages.Count==1,
                    "Retry preserves previous rejection, failed attempt, final identity, draft and independent usage");
                var serialized=Util.Json.Serialize(report);
                Pass(!serialized.Contains("INDEX_VERSION")&&!serialized.Contains("WORK_VERSION")&&!serialized.Contains("SELECTED_BOARD")&&
                    !serialized.Contains("SELECTED_NOTE")&&!serialized.Contains(address)&&report.Rules.Count==2&&
                    c.ReviewRuleText(report,report.Rules.First())=="SELECTED_BOARD","Persisted report contains fingerprints and references, no source or copied request body");
                var issue=report.Issues.Single();
                c.MarkIssue(report,issue,true);
                Pass(!report.CanChallenge()&&c.PreviewChallenge(scan,report).Error!="","A handled objection is not a reason for another paid call");
                c.MarkIssue(report,issue,false);
                var challenge=c.PreviewChallenge(scan,report);
                Pass(challenge.Error==""&&challenge.Payload.Contains("偏移量溢出")&&!challenge.Payload.Contains("FIRST_REVIEW_ONLY_SENTINEL")&&
                    !challenge.Payload.Contains("模型称测试已通过")&&challenge.Budget.Contains("2 次调用"),
                    "A challenge previews the concrete disputed conditions and both charges, excluding transcripts");
                var challengeLog=Script(c,ReviewReply("reject","反例仍在",Finding("偏移量溢出"),Finding("空集行为")),
                    ReviewReply("abstain","缺少项目约定"));
                await c.RunReview(challenge,true);
                Pass(report.Round==2&&report.Calls==5&&challengeLog.Count==2&&challengeLog.All(p=>p==challenge.Payload)&&
                    report.Issues.Count==2&&issue.Evidence.Count==2&&issue.Severity=="阻断"&&
                    report.Turns.Last().Verdict=="abstain"&&report.Status=="incomplete"&&!report.CanChallenge(),
                    "Dispute rounds preserve abstention and merge only equal causes on the same verified side and line");
                var changedPreview=c.PreviewReview(scan,options);
                first.Role="新职责";
                await RejectTask(()=>c.RunReview(changedPreview,true),"Role change aborts before the first invocation");
                Pass(c.State.Reviews.Count==1&&challengeLog.Count==2&&c.ReviewChanges(report,scan).Contains("配置"),
                    "A stale confirmation neither bills nor creates an empty report");
                first.Role="核对数学边界";
                var snapshot=c.PreviewReview(scan,options);
                c.SaveBoardItem(board,"契约",board.Title,"更新契约","",true);
                await RejectTask(()=>c.RunReview(snapshot,true),"A new board version must be previewed before sending");
                Pass(c.ReviewRulesChanged(report).Contains("黑板")&&c.ReviewRuleText(report,report.Rules.First())=="SELECTED_BOARD",
                    "Rule history links resolve the reviewed version, not the replacement");
                await ReviewFailures(c,scan,options,originalRoom,path,work);
                await ReviewIntegrity(c,scan,path,work);
                Pass(index.SequenceEqual(File.ReadAllBytes(Path.Combine(repo,".git","index")))&&
                    File.ReadAllText(path,Util.Utf)==work&&GitHistory.Branch(repo)=="main"&&c.State.Changes.Count==0,
                    "Read-only Git reviews preserve branch, index, source and PairDesk write history");
                var interrupted=new ReviewReport{RoomId=c.Active.Id,Status="running"};
                interrupted.Turns.Add(new ReviewTurn{Status="复核中",Round=1});
                c.State.Reviews.Add(interrupted);
                c.Save();c.SaveSettings();
                var reloaded=new Controller(storage);await reloaded.Open(repo);
                var old=reloaded.State.Reviews.Single(r=>r.Id==report.Id);
                var recovered=reloaded.State.Reviews.Single(r=>r.Id==interrupted.Id);
                Pass(recovered.Status=="incomplete"&&recovered.Turns.Single().Verdict=="stopped"&&!reloaded.AnyBusy&&
                    reloaded.State.Usage.Count==c.State.Usage.Count,"Interrupted review reopens without auto-retry or invented votes");
                Pass(old.Issues.Count==2&&old.Turns.Count==5&&!old.HasEvidence&&old.Turns[1].Final&&
                    old.Issues[0].Evidence.Count==2&&old.Files.Single().FirstRow==selectedIndex,
                    "Report attribution, range, statuses and missing execution evidence survive relaunch");
            }finally{server.Stop();}
        }
        static async Task ReviewFailures(Controller c,GitScan scan,ReviewOptions options,Room originalRoom,string path,string work){
            var first=c.Settings.Agents[0];var second=c.Settings.Agents[1];
            var full=new ReviewOptions{Scope="staged",Files=new List<ReviewSelection>{new ReviewSelection{Path=ReviewPath}},
                AgentIds=options.AgentIds.ToList()};
            c.Settings.DailyCny=0;
            Pass(c.PreviewReview(scan,full).Error.Contains("预算为 0"),"A paused currency blocks even the preview from starting");
            c.Settings.DailyCny=1;
            Pass(c.PreviewReview(scan,full).Error.Contains("单价"),"Budgeted assistants with unknown prices must be configured");
            first.InputPrice=second.InputPrice=1m;first.OutputPrice=second.OutputPrice=150m;
            Pass(c.PreviewReview(scan,full).Error.Contains("预算不足")&&c.BudgetFor("CNY").Held==0,
                "The combined reservation must fit the daily limit before contacting either reviewer");
            second.Currency="USD";c.Settings.DailyUsd=1;
            var paid=c.PreviewReview(scan,full);
            Pass(paid.Error==""&&paid.Budget.Contains("USD")&&paid.Budget.Contains("CNY"),"Currency estimates are separate");
            int paidCalls=0;
            c.Send=(a,s,p,l,t,k)=>{
                paidCalls++;
                return Task.FromResult(new Answer{Text=ReviewReply("approve","未发现阻断"),InputTokens=50,OutputTokens=20,Tokens=70});
            };
            var complete=await c.RunReview(paid,true);
            Pass(paidCalls==2&&complete.Status=="complete"&&!complete.HasEvidence&&complete.Turns.All(t=>t.Cost==0.00305m)&&
                c.BudgetFor("CNY").Spent==0.00305m&&c.BudgetFor("USD").Spent==0.00305m&&
                c.BudgetFor("CNY").Held==0&&c.BudgetFor("USD").Held==0,"Actual reported usage settles both currencies independently");
            c.Settings.DailyUsd=c.Settings.DailyCny=null;
            c.State.RunTokenBudget=1;
            Pass(c.PreviewReview(scan,full).Error.Contains("token"),"Insufficient token allowance is visible before dispatch");
            c.State.RunTokenBudget=200000;
            var invalid=Script(c,"格式异常，需保留原文",ReviewReply("reject","找不到行",Finding("无效定位",8000)));
            var malformed=await c.RunReview(c.PreviewReview(scan,full),true);
            Pass(invalid.Count==2&&malformed.Status=="incomplete"&&malformed.Turns[0].Verdict=="invalid"&&
                malformed.Turns[0].Text.Contains("需保留原文")&&malformed.Turns[0].Status=="需人工判断"&&
                malformed.Issues.Single().LocationError.Contains("共享差异"),"Invalid model text remains readable and out-of-range lines fall back to file diff");
            var notSent=Script(c,"不得调用");
            var changed=c.PreviewReview(scan,full);second.CanReview=false;
            await RejectTask(()=>c.RunReview(changed,true),"Revoking review permission invalidates a preview");
            second.CanReview=true;
            var memoryChanged=c.PreviewReview(scan,options);c.State.UseMemory=false;
            await RejectTask(()=>c.RunReview(memoryChanged,true),"Shared memory disabling is checked on confirmation");
            c.State.UseMemory=true;
            var local=new ReviewOptions{Scope="unstaged",AgentIds=new List<string>{first.Id},
                Files=new List<ReviewSelection>{new ReviewSelection{Path=ReviewPath}}};
            var localPreview=c.PreviewReview(scan,local);
            Pass(localPreview.Error==""&&localPreview.Payload.Contains("WORK_VERSION")&&localPreview.Payload.Contains("INDEX_VERSION")&&
                !localPreview.Payload.Contains("BASE_LINE")&&!localPreview.Payload.Contains("UNSELECTED_FILE"),
                "Unstaged review compares only index and working copy, leaving untracked files private by default");
            File.AppendAllText(path,"// work changed",Util.Utf);
            await RejectTask(()=>c.RunReview(localPreview,true),"File change after preview prevents sending newly changed code");
            File.WriteAllText(path,work,Util.Utf);
            Pass(notSent.Count==0&&!c.Busy,"Invalidated submissions make no requests and release the room");
            var secondRoom=c.NewRoom("后台切换",new List<string>{first.Id});
            secondRoom.Draft="SECOND_ROOM_DRAFT";c.Choose(originalRoom.Id);
            var pending=new TaskCompletionSource<Answer>();
            var inFlight=new TaskCompletionSource<bool>();int attempts=0;
            c.Send=(a,s,p,l,t,k)=>{
                attempts++;
                if(attempts==1)return Task.FromResult(new Answer{Text=ReviewReply("reject","生效的异议",Finding("偏移量溢出")),Tokens=50});
                inFlight.TrySetResult(true);return pending.Task;
            };
            var operation=c.RunReview(c.PreviewReview(scan,full),true);
            c.Choose(secondRoom.Id);
            if(await Task.WhenAny(inFlight.Task,operation,Task.Delay(20000))!=inFlight.Task)throw new Exception("Expected second review call");
            Pass(!c.Busy&&c.AnyBusy&&c.State.Reviews[0].RoomId==originalRoom.Id&&c.Active.Draft=="SECOND_ROOM_DRAFT",
                "Switching rooms during preflight keeps review ownership and progress separate");
            c.RoomState(originalRoom).Running.Cancel();
            pending.SetResult(new Answer{Text=ReviewReply("approve","LATE_VERDICT"),Tokens=100});
            var cancelled=await operation;
            Pass(cancelled.Status=="cancelled"&&cancelled.Turns.First().Verdict=="reject"&&cancelled.Turns.Last().Verdict=="stopped"&&
                !Util.Json.Serialize(cancelled).Contains("LATE_VERDICT")&&!c.AnyBusy&&c.Active==secondRoom&&
                originalRoom.Draft=="ORIGINAL_DRAFT"&&c.RoomState(originalRoom).Unread,
                "A cancelled background report keeps completed evidence and suppresses a late verdict");
            var retryLog=Script(c,ReviewReply("approve","已核对"));
            var retry=c.PreviewRetry(scan,cancelled,cancelled.Turns.Last());
            await c.RunReview(retry,true);
            Pass(retryLog.Count==1&&c.Active==secondRoom&&c.State.Usage.Last().RoomId==originalRoom.Id&&
                cancelled.Status=="complete"&&cancelled.Turns.Count==3&&cancelled.Turns.Last().Final,
                "Retry opened from another room uses the initiating room's ledger and approval identity");
            c.Choose(originalRoom.Id);
        }
        static async Task ReviewIntegrity(Controller c,GitScan scan,string path,string work){
            var a=c.Settings.Agents[0];var b=c.Settings.Agents[1];
            var both=new ReviewOptions{Scope="staged",Files=new List<ReviewSelection>{new ReviewSelection{Path=ReviewPath}},
                AgentIds=new List<string>{a.Id,b.Id}};
            var cli=a.Copy();cli.Provider="Codex CLI";
            var meter=new UsageEntry();meter.Account(cli,new Answer{InputTokens=120,OutputTokens=40,Tokens=160});
            Pass(meter.Subscription&&!meter.Cost.HasValue&&meter.Tokens==160,
                "CLI usage stays on subscription even if the profile retained API prices");
            both.Files[0].Fingerprint="obsolete";
            Pass(c.PreviewReview(scan,both).Error.Contains("已更新"),"Stale row selections cannot silently shift to a different diff");
            both.Files[0].Fingerprint="";
            var synthetic=new GitScan{Root=scan.Root,Head=scan.Head,Branch=scan.Branch};
            var copied=new GitReviewFile{Path=ReviewPath,Scope="staged",Fingerprint="fixture"};
            synthetic.Files.Add(copied);
            copied.Diff.Rows.Add(new DeltaRow{New=1,Op="+",Text=new string('x',50000)});
            Pass(c.PreviewReview(synthetic,both).Error.Contains("档位"),"Oversized outbound text is blocked rather than truncated or silently clipped");
            copied.Diff.Rows[0].Text="sk-"+new string('e',26);
            Pass(c.PreviewReview(synthetic,both).Error.Contains("密钥"),"Review previews recheck raw selected rows independently of Git collection");
            string ok=ReviewReply("approve","仅静态复核");
            string repeated="{\"verdict\":\"reject\",\"summary\":\"重复字段\",\"verdict\":\"approve\",\"issues\":[]}";
            string secret="{\"verdict\":\"approve\",\"summary\":\"\\u0073k-"+new string('a',26)+"\",\"issues\":[]}";
            var malformedLocation=new ReviewReport();
            var malformedTurn=new ReviewTurn{AgentId=a.Id,Name=a.Name};
            var selection=new ReviewPart{File=both.Files.Single(),Lines=scan.Files.First(f=>f.Scope=="staged").Diff.Rows};
            string noLine=ReviewReply("reject","行号不明确",Finding("仍保留依据")).Replace("\"line\":2","\"line\":null");
            ReviewProtocol.Read(malformedLocation,malformedTurn,new List<ReviewPart>{selection},noLine);
            Pass(malformedTurn.Verdict=="reject"&&malformedLocation.Issues.Single().LocationError!=""&&
                malformedLocation.Issues.Single().Evidence.Single().Basis=="偏移量使用 int 计算",
                "A null line number falls back to the reviewed file without discarding the underlying objection");
            Script(c,repeated,secret);
            var bad=await c.RunReview(c.PreviewReview(scan,both),true);
            Pass(bad.Turns.First().Verdict=="invalid"&&bad.Turns.Last().Verdict=="failed"&&bad.Status=="incomplete"&&
                !Util.Json.Serialize(bad).Contains(new string('a',26)),"Ambiguous verdicts require judgment and escaped credentials are not retained");
            int requests=0;int usage=c.State.Usage.Count;
            c.Settings.DailyUsd=1;
            c.Send=(agent,system,prompt,level,timeout,token)=>{
                requests++;c.BudgetFor("USD").Held=1m;
                return Task.FromResult(new Answer{Text=ok,Tokens=120});
            };
            var raced=await c.RunReview(c.PreviewReview(scan,both),true);
            Pass(raced.Calls==1&&raced.Turns.Last().Error.Contains("预算不足")&&requests==1&&
                c.State.Usage.Count==usage+1&&c.State.Usage.Last().ReviewId==raced.Id,
                "A concurrent reservation can deny a later call without recording phantom usage or losing the first review");
            c.BudgetFor("USD").Held=0m;c.Settings.DailyUsd=null;
            c.State.RunTokenBudget=15000;requests=0;
            c.Send=(agent,system,prompt,level,timeout,token)=>{
                requests++;return Task.FromResult(new Answer{Text=ok,Tokens=15000});
            };
            var limited=await c.RunReview(c.PreviewReview(scan,both),true);
            Pass(limited.Status=="incomplete"&&limited.UsedTokens==15000&&limited.Calls==1&&requests==1&&
                limited.Turns.Last().Verdict=="stopped"&&!limited.CanRetry(limited.Turns.Last()),
                "A token cap exhausted by the first answer stops the queue and cannot be reset by retrying");
            c.State.RunTokenBudget=200000;requests=0;
            var local=new ReviewOptions{Scope="unstaged",Files=new List<ReviewSelection>{new ReviewSelection{Path=ReviewPath}},
                AgentIds=both.AgentIds.ToList()};
            c.Send=(agent,system,prompt,level,timeout,token)=>{
                requests++;File.AppendAllText(path,"// different version mid-review",Util.Utf);
                return Task.FromResult(new Answer{Text=ok,Tokens=52});
            };
            try{
                var stale=await c.RunReview(c.PreviewReview(scan,local),true);
                Pass(requests==1&&stale.Stale&&stale.Status=="incomplete"&&stale.Turns.Last().Verdict=="stopped"&&
                    !stale.CanRetry(stale.Turns.Last())&&stale.StaleReason.Contains(ReviewPath),
                    "Editing a working file between independent calls stops dispatch and marks the reviewed version stale");
            }finally{File.WriteAllText(path,work,Util.Utf);}
            var round=Script(c,ReviewReply("reject","未解决的错误",Finding("偏移量溢出")),ok);
            var report=await c.RunReview(c.PreviewReview(scan,both),true);
            Pass(round.Count==2&&report.CanChallenge()&&report.Milliseconds>0&&c.ReviewChanges(report,scan)=="",
                "A fresh, complete disagreement has a reviewable immutable scope and measured duration");
            report.Files[0].FirstRow=2;
            Pass(c.PreviewChallenge(scan,report).Error.Contains("选区"),"An edited historical range cannot be used for follow-up calls");
            report.Files[0].FirstRow=0;
            var follow=Script(c,null,ok);
            await c.RunReview(c.PreviewChallenge(scan,report),true);
            var failed=report.Latest().First(t=>t.Verdict=="failed");
            Pass(follow.Count==2&&report.CanRetry(failed),"An unsuccessful challenge can be retried while its disagreement remains open");
            c.MarkIssue(report,report.Issues.Single(),true);
            Pass(!report.CanRetry(failed)&&c.PreviewRetry(scan,report,failed).Error!="",
                "Handling the disagreement disables further requests against that resolved evidence");
        }
    }
}
