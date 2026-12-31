using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace PairDesk {
    partial class Tests {
        static async Task TeamFeatures(){
            var c=await DiscussionRoom();
            var config=Util.Obj(Util.Json.DeserializeObject(Util.Json.Serialize(c.State)));
            Pass(config.ContainsKey("Memory")&&config.ContainsKey("Jobs"),"New workspaces have independent project notes and task boards");
            await TaskBoardTests(c);
            await MemoryAndUsage();
            await RetryTests();
            await MultiFileTests();
            await PrivacyTests();
            ReviewAndCodexGuardTests();
            await V040Tests();
            await V051Tests();
            await V060Tests();
            TestCommunity();
            await LegacyData();
            await NewUserSetup();
        }
        static async Task NewUserSetup(){
            var root=Path.Combine(dir,"fresh-install");
            Directory.CreateDirectory(root);
            var c=new Controller(Path.Combine(dir,"empty-profile"));
            c.Settings.Agents.Clear();
            var pending=new Agent{Name="未配置",Provider="OpenAI 兼容",Endpoint="https://example.invalid/v1",Model="test",Enabled=true};
            var configured=new Agent{Name="已配置",Provider="OpenAI 兼容",Endpoint="http://127.0.0.1:1/v1",Model="local",Enabled=true};
            c.Settings.Agents.Add(pending);c.Settings.Agents.Add(configured);
            await c.Open(root);
            Pass(c.Members().Count==1&&c.Members()[0].Name=="已配置","A fresh workspace selects only ready assistants without deleting unconfigured profiles");
            c.Active.Members.Insert(0,pending.Id);c.Save();await c.Open(root);
            Pass(c.Active.Members.SequenceEqual(new[]{pending.Id,configured.Id}),"Reopening never silently edits an existing roster");
            var before=Script(c,"不应发送");await RejectTask(()=>c.Ask("成员尚未就绪"),"An unavailable explicitly selected member blocks sending instead of silently rerouting");
            Pass(before.Count==0,"Unavailable members cannot incur partial charges");
        }
        static void ReviewAndCodexGuardTests(){
            string sample="apply_patch_freeform                 removed            false\nmulti_agent                          stable             true\nshell_tool                          stable             true\nhooks                                stable             true\n";
            var features=Clients.ParseCodexFeatures(sample);
            Pass(features.Contains("multi_agent")&&features.Contains("shell_tool")&&features.Count==4,"Codex feature list parser keeps only real feature names");
            var opts=Clients.CodexExecOptions("C:\\temp\\pd",features,new[]{"srv_a"},"gpt-test");
            Pass(!opts.Contains("--no-subagents")&&!opts.Contains("--no-read-memories")&&!opts.Contains("--web-search")&&opts.Contains("multi_agent")&&!opts.Contains("apps")&&opts.Contains("mcp_servers.srv_a.enabled=false")&&opts.Last()=="-","Codex options avoid unsupported CLI flags and disable only supported features and MCP servers");
            var fallback=Clients.CodexExecOptions("C:\\temp\\pd",null,new string[0],null);
            Pass(Clients.RemoveUnsupportedCodexOption(fallback,"Error: Unknown feature flag: multi_agent_v2")&&!fallback.Contains("multi_agent_v2")&&fallback.Contains("multi_agent"),"Startup feature rejection prunes only the offending feature flag");
            Pass(Clients.RemoveUnsupportedCodexOption(fallback,"Error loading config.toml: unknown configuration field `web_search` in -c/--config override")&&!fallback.Contains("web_search=\"disabled\""),"Older Codex config rejection removes only the web_search override");
            int count=fallback.Count;
            Pass(!Clients.RemoveUnsupportedCodexOption(fallback,"connection reset by peer")&&fallback.Count==count,"Network failures never trigger blind CLI retries");
            Pass(Util.ReviewVerdict("结论：通过\n边界没问题")=="approve"&&Util.ReviewVerdict("**结论：反对**\n有阻断问题")=="reject"&&Util.ReviewVerdict("我觉得还行")=="","Reviewer verdict recognizes explicit first-line labels only");
            var p=new Proposal();p.AddReview("甲","结论：反对\n不能写");p.AddReview("乙","结论：通过");
            var round=Util.Json.Deserialize<Proposal>(Util.Json.Serialize(p));
            Pass(round.Reviewed==2&&round.Rejected==1&&round.Approved==1&&round.Review.Contains("[反对] 甲"),"Review counts and verdict labels survive JSON persistence");
            Pass(!Workspace.FileNameBlocked("TokenService.cs")&&!Workspace.FileNameBlocked("auth.ts")&&!Workspace.FileNameBlocked("passwordValidator.cs")&&Workspace.FileNameBlocked("appsettings.json")&&Workspace.FileNameBlocked("credentials.json")&&Workspace.FileNameBlocked("token.json")&&Workspace.FileNameBlocked(".env")&&Workspace.FileNameBlocked("api-key.txt")&&Workspace.FileNameBlocked("bundle.min.js"),"Source names with token/auth/password remain readable while credential files stay blocked");
        }
        static async Task LegacyData(){
            string path=Path.Combine(dir,"旧工作区");Directory.CreateDirectory(path);
            var store=new Storage(Path.Combine(dir,"legacy"));
            store.Save("settings.json",new {Size=16,EnterSend=false,Timeout=60,Agents=new[]{new {Id="original",Name="原助手",Provider="OpenAI 兼容",Endpoint="http://127.0.0.1:1/v1",Model="fixture",Enabled=true}}});
            var old=new { Path=path,Current="old",Rooms=new[]{new { Id="old",Title="旧版开发群",Mode=1,Level=1,Draft="尚未发送",Members=new[]{"original"},Messages=new object[]{
                new{Sender="user",Name="我",Text="上周的问题",Id="q",Round=new[]{new{AgentId="original",Name="原助手",Status="已回复",ReplyId="a"}}},
                new{Sender="original",Name="原助手",Text="保留历史内容",Id="a",Request="q"}
            }}}};
            store.Save(store.WorkFile(path),old);
            var c=new Controller(store.Folder);await c.Open(path);
            Pass(c.Active.Messages[0].Round[0].ReplyId=="a"&&c.Active.Messages[1].Text=="保留历史内容"&&c.Active.Draft=="尚未发送"&&c.Settings.Timeout==60&&!c.Settings.EnterSend,"Legacy conversations, links, drafts and preferences survive the upgrade");
            Pass(c.State.Memory.Count==0&&!c.State.UseMemory&&c.State.Jobs.Count==0&&c.State.Usage.Count==0&&c.Active.DiscussionBudget==8&&c.Settings.Streaming&&!c.Settings.CheckUpdates,"An old profile gets safe defaults without a mandatory network request");
            c.Save();var fresh=new Controller(store.Folder);await fresh.Open(path);
            Pass(fresh.Active.Messages.Count==2&&fresh.Members().Single().Id=="original","Migrated workspace opens again with no data loss");
        }
        static void TestCommunity(){
            Pass(Community.Link("bug")=="https://github.com/Dengzkk/PairDesk/issues/new?template=bug.yml"&&
                Community.Link("idea")=="https://github.com/Dengzkk/PairDesk/issues/new?template=feature.yml"&&
                Community.Link("issues")=="https://github.com/Dengzkk/PairDesk/issues","Feedback has fixed public issue form URLs and no user content");
            Reject(()=>Community.Link("https://other.invalid/"),"Unknown website actions are not launched");
            Pass(Community.ParseVersion(Util.Json.DeserializeObject("{\"tag_name\":\"v99.4.0\"}"))>Community.Current,"A newer stable release is recognized");
            Pass(Community.ReleaseRedirect(new Uri("https://github.com/Dengzkk/PairDesk/releases/tag/v1.5.8"))==new Version("1.5.8"),"Public release redirects identify a stable release without consuming REST quota");
            Reject(()=>Community.ReleaseRedirect(new Uri("https://github.com/other/PairDesk/releases/tag/v9.9.9")),"An unrelated repository cannot supply a new version");
            Reject(()=>Community.ReleaseRedirect(new Uri("https://github.com/Dengzkk/PairDesk/releases/tag/v9.9.9-beta")),"An unstable redirect cannot masquerade as a stable release");
            Reject(()=>Community.ParseVersion(Util.Json.DeserializeObject("{\"tag_name\":\"v7.0.0\",\"draft\":true}")),"A private draft is never offered as an upgrade");
            Reject(()=>Community.ParseVersion(Util.Json.DeserializeObject("{\"tag_name\":\"v8.0.0\",\"prerelease\":true}")),"A prerelease is not treated as stable");
            Reject(()=>MainWindow.ReadPrice("-1"),"Negative rates are rejected");
            Reject(()=>MainWindow.ReadPrice("1,200"),"Ambiguous thousands separators are rejected");
            Pass(MainWindow.ReadPrice("0")==0m&&!MainWindow.ReadPrice("").HasValue,"Free and unknown prices stay distinct");
        }
        static async Task PrivacyTests(){
            var c=await DiscussionRoom();c.Active.Mode=2;
            var file=Path.Combine(c.Project.Root,"Selected.cs");File.WriteAllText(file,"// line-before-private\nclass Selected {}\n// line-after-private");
            await c.Refresh(true);c.Attach("Selected.cs",2,2);
            var raw=Util.Json.Serialize(new{summary="只改一个类",edits=new[]{new{before="class Selected {}",after="class Selected { int value; }"}}});
            var sent=Script(c,raw,"复核通过。","建议通过。");
            await c.Ask("检查附件范围。");
            Pass(sent.Count==3&&sent.All(p=>!p.Contains("line-before-private")&&!p.Contains("line-after-private")&&p.Contains("class Selected")),"Local diff context outside the selected lines is never sent to reviewers");
            c.Active.Mode=0;
            c.State.UseMemory=true;c.SaveMemory(null,"约定","每项提交需要复核",true);
            Script(c,(string)null);await c.Ask("@主笔 请复核");
            var error=c.Active.Messages.Last();
            c.State.UseMemory=false;
            await RejectTask(()=>c.RetryOne(error),"Changing project memory sharing blocks stale retries");
            c.State.UseMemory=true;c.Members()[0].Endpoint="http://127.0.0.1:2/v1";
            await RejectTask(()=>c.RetryOne(error),"Changing the destination blocks a stale retry before dispatch");
            c.Members()[0].Endpoint="http://127.0.0.1:1/v1";
            c.Active.Mode=Discussion.Mode;
            var sensitive=Plan("操作 "+new string('q',32)).Replace("操作 ","\\u0073\\u006b-");
            sent=Script(c,sensitive);await c.Ask("确保回复不含敏感信息。");
            Pass(c.Active.Messages.Last().Discussion.Outcome=="failed"&&sent.Count==1&&!Util.Json.Serialize(c.State.Rooms).Contains(new string('q',32)),"Encoded sensitive data is rejected before forwarding, storage and rendering");
        }
        static async Task MultiFileTests(){
            var c=await DiscussionRoom();c.Active.Mode=2;
            string root=c.Project.Root;
            var a=Path.Combine(root,"Price.cs");var b=Path.Combine(root,"Stock.cs");
            var a0=Util.Utf.GetBytes("\uFEFFclass Price {}\r\n");var b0=Util.Utf.GetBytes("class Stock {}\n");
            File.WriteAllBytes(a,a0);File.WriteAllBytes(b,b0);await c.Refresh(true);
            c.Attach("Price.cs",1,1);
            try{c.Attach("Stock.cs",1,1);}catch(UserError){}
            Pass(c.Files.Count==2,"Collaboration accepts two independent editable selections");
            string raw=Util.Json.Serialize(new{summary="给价格和库存各添加一个字段",files=new object[]{
                new{path="Price.cs",edits=new[]{new{before="class Price {}",after="class Price { int number; }"}}},
                new{path="Stock.cs",edits=new[]{new{before="class Stock {}",after="class Stock { int count; }"}}}
            }});
            var calls=Script(c,raw,"第一人复核完毕。","第二人复核完毕。");
            await c.Ask("增加价格和库存。");
            var m=c.Active.Messages.FirstOrDefault(x=>x.Proposal!=null);
            Pass(m!=null&&calls.Count==3&&calls[1].Contains("int number")&&calls[1].Contains("int count"),"Reviewers see the proposed changes to every selected file in a single call");
            Reject(()=>c.Decide(m,true,false),"Multi-file write requires explicit approval");
            using(var locked=new FileStream(b,FileMode.Open,FileAccess.Read,FileShare.Read)){
                bool rollback=false;
                try{c.Decide(m,true,true);}catch(IOException){rollback=true;}catch(UnauthorizedAccessException){rollback=true;}
                Pass(rollback&&File.ReadAllBytes(a).SequenceEqual(a0)&&File.ReadAllBytes(b).SequenceEqual(b0)&&m.Proposal.Status=="pending","A locked second file rolls back the first write without losing the pending proposal");
            }
            File.AppendAllText(b,"// edited");
            Reject(()=>c.Decide(m,true,true),"A stale last file blocks the entire change");
            Pass(File.ReadAllBytes(a).SequenceEqual(a0)&&File.ReadAllText(b).EndsWith("// edited"),"Batch preflight preserves the first file and the external edit");
            File.WriteAllBytes(b,b0);c.Decide(m,true,true);
            Pass(File.ReadAllText(a).Contains("number")&&File.ReadAllText(b).Contains("count")&&m.Proposal.Status=="applied","Explicit approval applies all proposed files");
            c.SaveSettings();var restored=new Controller(c.Store.Folder);await restored.Open(root);
            var message=restored.Active.Messages.First(x=>x.Id==m.Id);
            var b1=File.ReadAllBytes(b);File.AppendAllText(b,"// concurrent");
            Reject(()=>restored.Undo(message,true),"Concurrent changes prevent a partial multi-file undo");
            Pass(File.ReadAllText(a).Contains("number"),"Rejected multi-file undo preserves all unaffected files");
            File.WriteAllBytes(b,b1);restored.Undo(message,true);
            Pass(File.ReadAllBytes(a).SequenceEqual(a0)&&File.ReadAllBytes(b).SequenceEqual(b0),"Batch undo after restart restores original BOM, CRLF and LF bytes");
            foreach(var invalid in new[]{raw.Replace("Stock.cs","Other.cs"),raw.Replace("Stock.cs","Price.cs"),raw.Replace("class Stock {}","unknown substring")}){
                c.Attach("Price.cs",1,1);c.Attach("Stock.cs",1,1);
                calls=Script(c,invalid);await c.Ask("拒绝越界提议。");
                Pass(c.Active.Messages.Last().Kind=="error"&&calls.Count==1&&File.ReadAllBytes(a).SequenceEqual(a0),"Reject unselected, duplicate or mismatched batch entries before review");
            }
        }
        static async Task RetryTests(){
            var c=await DiscussionRoom();c.Active.Mode=0;
            var first=Script(c,"成功的第一条",null,"第三位的补充");
            await c.Ask("分别回答此题。");
            var error=c.Active.Messages.Single(m=>m.Kind=="error");
            Pass(Util.Get(Util.Json.DeserializeObject(Util.Json.Serialize(error)),"Retry")!=null,"Failed member retains a scoped retry with no saved payload");
            c.Active.Draft="正在输入的下一条消息";c.Save();c.SaveSettings();
            string folder=c.Project.Root;
            c=new Controller(c.Store.Folder);await c.Open(folder);
            error=c.Active.Messages.Single(m=>m.Kind=="error");
            var again=Script(c,"第二位已恢复");
            await c.RetryOne(error);
            Pass(again.Count==1&&again.Single()==first[1]&&c.Active.Messages.Last().Name=="审稿"&&c.Active.Draft=="正在输入的下一条消息","Retry across restart contacts only the failed agent with the original scoped context");
            Pass(c.Active.Messages[0].Round[1].ReplyId==c.Active.Messages.Last().Id&&c.Active.Messages[0].Round[1].Status=="已回复","Retry repairs the correct progress link");
            await RejectTask(()=>c.RetryOne(error),"A resolved failure cannot be retried twice");
            string file=Path.Combine(folder,"Retry.cs");
            File.WriteAllText(file,"class Retry {}");await c.Refresh(true);c.Attach("Retry.cs",1,1);
            Script(c,(string)null);await c.Ask("@主笔 阅读选区");
            var broken=c.Active.Messages.Last();File.AppendAllText(file,"// changed");
            again=Script(c,"不应发送");
            await RejectTask(()=>c.RetryOne(broken),"Retry refuses to send a changed source");
            Pass(again.Count==0,"Stale retry does not consume a call");
            c.Active.Mode=2;c.Attach("Retry.cs",1,1);
            string proposal=Util.Json.Serialize(new{summary="添加字段",edits=new[]{new{before="class Retry {}",after="class Retry { int number; }"}}});
            Script(c,proposal,null,"另一位复核完成。");await c.Ask("增加一个字段");
            var incomplete=c.Active.Messages.Last(m=>m.Proposal!=null);
            var failedReview=c.Active.Messages.Last(m=>m.Kind=="error");
            Pass(incomplete.Proposal.Status=="incomplete","A failed review leaves the proposal blocked");
            again=Script(c,"补齐复核。");await c.RetryOne(failedReview);
            Pass(again.Count==1&&incomplete.Proposal.Status=="pending"&&incomplete.Proposal.Reviewed==2&&incomplete.Proposal.Review.Contains("另一位复核完成")&&incomplete.Proposal.Review.Contains("补齐复核"),"Retry completes the missing review without regenerating other opinions");
            Reject(()=>c.Decide(incomplete,true,false),"Recovered reviews do not bypass approval");
            c.Attach("Retry.cs",1,1);Script(c,(string)null);await c.Ask("重试主笔");
            var missed=c.Active.Messages.Last();
            again=Script(c,proposal);await c.RetryOne(missed);
            Pass(again.Count==1&&c.Active.Messages.Last(m=>m.Proposal!=null).Proposal.Status=="incomplete","A retried author creates a blocked proposal without hidden calls");
            var blocked=c.Active.Messages.Last(m=>m.Proposal!=null);
            var skipped=c.Active.Messages.Where(m=>m.Retry!=null&&m.Request==missed.Request).ToList();
            Pass(skipped.Count==2,"Skipped reviewers can be requested individually");
            again=Script(c,"核对一","核对二");foreach(var m in skipped)await c.RetryOne(m);
            Pass(blocked.Proposal.Status=="pending"&&blocked.Proposal.Reviewed==2,"Only complete, manually requested reviews unblock the proposal");
            c.Active.Mode=Discussion.Mode;
            Script(c,Plan("报价方案"),null,Vote());await c.Ask("审核报价");
            var report=c.Active.Messages.Last();var turn=report.Discussion.Rounds.Last().Turns[1];
            again=Script(c,Vote());await c.RetryDiscussion(report,turn);
            Pass(again.Count==1&&report.Discussion.Outcome=="agreed"&&report.Discussion.Calls==4,"A recovered vote counts against budget and only updates the original candidate");
            await RejectTask(()=>c.RetryDiscussion(report,turn),"An agreement cannot be resubmitted");
            c.Active.DiscussionBudget=3;
            Script(c,Plan("报价方案"),null,Vote());await c.Ask("没有余额的讨论");
            report=c.Active.Messages.Last();turn=report.Discussion.Rounds.Last().Turns[1];
            await RejectTask(()=>c.RetryDiscussion(report,turn),"Manual retries cannot exceed the original discussion cap");
        }
        static async Task TaskBoardTests(Controller c){
            var team=c.Members();
            var first=team[0];var second=team[1];
            var order=new List<string>();
            string split=Util.Json.Serialize(new{tasks=new[]{
                new {title="起草规则",owner="主笔",instruction="说明初始报价如何计算。"},
                new {title="核对规则",owner="审稿",instruction="核对异常库存和边界条件。"}
            }});
            var calls=Script(c,split);
            var job=await c.PlanJob("给游戏加城市贸易。",first.Id);
            Pass(job.Items.Count==2&&job.Items[1].Owner==second.Id&&calls.Count==1&&job.Items.All(x=>x.Status=="ready"),"One planner call creates assigned tasks awaiting dispatch");
            Pass(!calls[0].Contains("http://")&&!calls[0].Contains("Vault"),"Planning shares member responsibilities without credentials or service addresses");
            c.EditWork(job,job.Items[1],"核对库存逻辑",second.Id,"查库存为零时的行为。");
            c.Send=(a,s,p,l,t,k)=>{
                order.Add(a.Id);
                if(a==second)throw new UserError("暂时离线");
                return Task.FromResult(new Answer{Text="初始报价为市价。"});
            };
            await c.Dispatch(job,null);
            Pass(order.SequenceEqual(new[]{first.Id,second.Id})&&job.Items[0].Status=="done"&&job.Items[1].Status=="failed","Dispatch respects assignments and records partial progress");
            calls=Script(c,"零库存不报价。");
            await c.Dispatch(job,job.Items[1]);
            Pass(calls.Count==1&&calls[0].Contains("初始报价为市价")&&calls[0].Contains("库存为零")&&job.Items.All(t=>t.Status=="done"),"Retry just the failed assignment with earlier results and edited scope");
            await RejectTask(()=>c.Dispatch(job,null),"Completed jobs cannot be silently executed twice");
            Reject(()=>c.EditWork(job,job.Items[0],"替换",first.Id,"旧结果"),"Completed work is immutable");
            Pass(c.Active.Messages.Any(m=>m.Text=="零库存不报价。"&&m.Sender==second.Id)&&c.State.Changes.Count==0,"Task results go back to chat without project writes");
            c.SaveSettings();var restored=new Controller(c.Store.Folder);await restored.Open(c.Project.Root);
            Pass(restored.State.Jobs.Single().Items.Last().Output=="零库存不报价。","Assignments and output persist across restart");
            calls=Script(c,split.Replace("审稿","不存在"));
            await RejectTask(()=>c.PlanJob("只允许本群成员。",first.Id),"Planner cannot route work to an unknown member");
            Pass(c.State.Jobs.Count==1&&calls.Count==1,"Malformed planning never leaves a partial job");
            var bad=Script(c,split);var stopped=await c.PlanJob("稍后任务",first.Id);
            c.Send=async(a,s,p,l,t,k)=>{await Task.Delay(5000,k);return new Answer{Text="不应收到"};};
            var pending=c.Dispatch(stopped,null);c.Stop();await pending;
            Pass(bad.Count==1&&stopped.Items[0].Status=="stopped"&&stopped.Items[1].Status=="ready"&&!c.Busy,"Stop leaves unstarted assignments queued for manual continuation");
            c.NewRoom("其他小组",team.Select(a=>a.Id).ToList());
            await RejectTask(()=>c.Dispatch(stopped,null),"Tasks stay bound to the original group");
            c.Active.Mode=0;
            calls=Script(c,"我先检查。",null,"这一点可以优化。");
            await c.Ask("请一起核对。");
            Pass(calls.Count==3&&c.Active.Messages.Any(x=>x.Kind=="error"),"A failed turn is available to recover");
        }
        static async Task MemoryAndUsage(){
            var c=await DiscussionRoom();c.Active.Mode=0;
            var note=c.SaveMemory(null,"项目约定","所有价格保留两位小数。",true);
            Reject(()=>c.SaveMemory(null,"配置","sk-"+new string('z',32),true),"Likely credentials cannot be saved as memory");
            var calls=Script(c,"收到。","会遵守。","已停用。");
            await c.Ask("@主笔 首次提问。");
            Pass(!calls[0].Contains("两位小数"),"Project memory stays local until sharing is enabled");
            c.State.UseMemory=true;
            await c.Ask("@主笔 再问一次。");
            Pass(calls[1].Contains("两位小数")&&calls[1].Contains("项目约定"),"Enabled memory is included with a normal request");
            c.SaveMemory(note,"项目约定","所有价格保留两位小数。",false);
            await c.Ask("@主笔 已停用。");
            Pass(!calls[2].Contains("两位小数"),"Disabled notes are not attached");
            c.SaveMemory(note,"价格","所有价格保留两位小数。",true);
            var agent=c.Members().First();agent.InputPrice=2m;agent.OutputPrice=6m;agent.Currency="CNY";
            c.Send=(a,s,p,l,t,k)=>Task.FromResult(new Answer{Text="已处理。",Tokens=1500,InputTokens=1000,OutputTokens=500});
            await c.Ask("@主笔 核对费用。");
            var stat=c.State.Usage.Last();
            Pass(stat.AgentId==agent.Id&&stat.Cost==0.005m&&stat.Currency=="CNY"&&stat.Tokens==1500,"Per-million token prices produce a per-agent cost snapshot");
            agent.InputPrice=999;
            Pass(c.State.Usage[0].Cost==null&&stat.Cost==0.005m,"No price is invented for total-only usage or recomputed for old records");
            c.Active.Mode=Discussion.Mode;calls=Script(c,Plan("同意"),Vote(),Vote());
            await c.Ask("记忆讨论");
            Pass(calls.All(s=>s.Contains("两位小数"))&&c.State.Usage.Count==7,"Every discussion call includes enabled notes and contributes to usage");
            var other=Path.Combine(dir,"新工作区");Directory.CreateDirectory(other);
            string original=c.Project.Root;await c.Open(other);
            Pass(c.State.Memory.Count==0&&!c.State.UseMemory&&c.State.Usage.Count==0,"Project notes and statistics do not leak across workspaces");
            await c.Open(original);
            Pass(c.State.Memory.Single().Title=="价格"&&c.State.UseMemory&&c.State.Usage.Count==7,"Usage and memory survive a workspace round trip");
            c.RemoveMemory(c.State.Memory.Single());
            Pass(c.State.Memory.Count==0,"Deleting a note removes it from future context");
            var provider=Clients.ParseApi(Util.Json.DeserializeObject("{\"usage\":{\"prompt_tokens\":125,\"completion_tokens\":34,\"total_tokens\":159},\"choices\":[{\"message\":{\"content\":\"答复\"}}]}"),agent);
            Pass(Util.Str(Util.Json.DeserializeObject(Util.Json.Serialize(provider)),"Text")=="答复"&&provider.InputTokens==125&&provider.OutputTokens==34,"Provider usage keeps prompt and completion counts separate");
        }
    }
}
