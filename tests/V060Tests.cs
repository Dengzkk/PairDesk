using System;
using System.IO;
using System.Text;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace PairDesk {
    partial class Tests {
        static async Task V060Tests(){
            var c=await DiscussionRoom();
            var item=c.SaveBoardItem(null,"目标","第一次标题","内容保持不变。","初稿",true);
            c.SaveBoardItem(item,"决策","定稿","内容保持不变。","拍板",false);
            var difference=c.BoardItemDiff(item,1,2);
            Pass(difference.Added>0&&difference.Removed>0&&difference.Rows.Any(row=>row.Text.Contains("第一次标题")),"Board history shows title-only changes in the diff");
            c.RollbackBoard(item,1,true);
            Pass(item.Title=="第一次标题"&&item.Kind=="目标"&&!item.Enabled&&item.Version==3&&item.History[1].Version==2,"Restoring a board snapshot retains intervening versions and current sharing preference");
            c.SaveBoardItem(item,"问题",item.Title,item.Content,"分类调整",false);
            Pass(item.Version==4,"A category-only edit receives a new version");
            item.History.Add(new BoardRevision{Version=5,Content="旧版记录"});
            c.RollbackBoard(item,5,true);
            Pass(item.Title=="第一次标题"&&item.Content=="旧版记录"&&item.Kind=="问题","Legacy snapshots without titles restore only available data");
            await ParallelRooms();
            await ParallelOperations();
            await ReviewRouting();
            await SearchAndRoles();
            await DailyBudgetTests();
            await SnapshotTests();
            await RepairSafetyTests();
        }
        static async Task RepairSafetyTests(){
            var c=await DiscussionRoom();c.Active.Mode=2;
            string file=Path.Combine(c.Project.Root,"Partial.cs");File.WriteAllText(file,"// unrelated local line\nclass Partial {}\n// more local context");
            await c.Refresh(true);c.Attach("Partial.cs",2,2);
            var raw=Util.Json.Serialize(new{summary="更新类名",edits=new[]{new{before="class Partial {}",after="class Edited {}"}}});
            Script(c,raw,"结论：通过");await c.Ask("@主笔 @审稿 更新名称");
            var source=c.Active.Messages.First(x=>x.Proposal!=null);
            c.Decide(source,true,true);
            c.State.TestCommand="echo EXPECTED_FAILURE & exit 2";c.State.AutoRepair=true;
            var log=Script(c,Util.Json.Serialize(new{summary="无需修改",edits=new object[0]}));
            await c.VerifyWrite(source,true);
            Pass(log.Count==1&&log[0].Contains("class Edited {}")&&!log[0].Contains("unrelated local line")&&!log[0].Contains("more local context"),"Automatic repair only resends the updated selected lines");
            string marker="sk-"+new string('v',26);
            var privateFile=Path.Combine(c.Project.Root,"private-output.txt");File.WriteAllText(privateFile,marker);
            c.State.TestCommand="type private-output.txt & exit 3";log=Script(c,"未发送");var report=await c.VerifyWrite(source,true);
            Pass(log.Count==0&&!report.Output.Contains(marker)&&!Util.Json.Serialize(c.State).Contains(marker),"Test output with likely credentials is not logged, shared or included in a repair");
            File.AppendAllText(file,"\n// external draft");
            c.State.TestCommand="echo ERR & exit 1";log=Script(c,"不应发出");await c.VerifyWrite(source,true);
            Pass(log.Count==0,"A post-write manual edit prevents unapproved repair context from reaching an assistant");
        }
        static async Task SnapshotTests(){
            var c=await DiscussionRoom();
            Pass(Util.Json.Serialize(c.State).Contains("GitCheckpoints"),"Git checkpoints are an explicit per-workspace preference");
            var project=Path.Combine(dir,"Git 版本 & 回退");Directory.CreateDirectory(project);
            var f=Path.Combine(project,"价格.cs");var original=Util.Utf.GetBytes("\uFEFFclass Price { int n = 1; }\r\n");
            File.WriteAllBytes(f,original);File.WriteAllText(Path.Combine(project,"private-note.txt"),"不得暂存此文件。");
            await c.Open(project);c.Active.Mode=2;c.Active.Members=c.Active.Members.Take(2).ToList();
            Pass(!c.State.GitCheckpoints,"Checkpoint storage is off until the owner opts in");
            if(GitHistory.FindGit()==null){Console.WriteLine("SKIP Git executable not available");return;}
            string git=GitHistory.FindGit();
            Func<string[],string> run=args=>{
                var result=ProcessTree.Run(git,args,project,"",10000,CancellationToken.None);
                if(result.ExitCode!=0)throw new Exception("Git fixture failed at "+args[0]);
                return result.Output.Trim();
            };
            run(new[]{"init","-q","-b","main"});run(new[]{"add","--","价格.cs"});
            run(new[]{"-c","user.name=Fixture","-c","user.email=fixture@localhost","-c","commit.gpgSign=false","commit","-qm","initial"});
            run(new[]{"add","--","private-note.txt"});
            string index=run(new[]{"write-tree"}),head=run(new[]{"rev-parse","HEAD"});
            Reject(()=>c.CreateLocalBranch("../bad",true),"Invalid branch names never reach Git");
            Reject(()=>c.CreateLocalBranch("feature/price",false),"Local branch creation requires direct confirmation");
            c.CreateLocalBranch("feature/price",true);
            Pass(run(new[]{"rev-parse","feature/price"})==head&&GitHistory.Branch(project)=="main","Creating a branch preserves checked-out HEAD and staged work");
            c.State.GitCheckpoints=true;await c.Refresh(true);
            for(int n=1;n<=2;n++){
                c.Attach("价格.cs",1,1);
                Script(c,Util.Json.Serialize(new{summary="更新价格",edits=new[]{new{before="int n = "+n,after="int n = "+(n+1)}}}),"结论：通过\n可复核。");
                await c.Ask("调整数值。");var msg=c.Active.Messages.Last(m=>m.Proposal!=null);
                Reject(()=>c.Decide(msg,true,false),"Unconfirmed proposals create no recovery point");
                Pass(c.State.Checkpoints.Count==n-1,"No snapshots are created before write consent");
                c.Decide(msg,true,true);
            }
            var points=c.State.Checkpoints;
            Pass(points.Count==2&&points[0].Branch=="main"&&points[1].Files.Single().Path=="价格.cs","Each write backs up only its selected file on the current branch");
            Pass(index==run(new[]{"write-tree"})&&head==run(new[]{"rev-parse","HEAD"}),"Checkpoints never modify the project's index or branch");
            var diff=c.CompareCheckpoint(points[1],points[0],"价格.cs");
            Pass(diff.Added==1&&diff.Removed==1&&diff.Rows.Any(r=>r.Text.Contains("n = 2")),"Two local Git snapshots can be compared directly");
            var current=c.CompareCheckpoint(points[0],null,"价格.cs");
            Pass(current.Rows.Any(r=>r.Text.Contains("n = 3")),"Snapshot comparison shows the working copy");
            var latest=File.ReadAllBytes(f);File.AppendAllText(f,"// user edit");
            Reject(()=>c.RestoreCheckpoint(points[0],true),"Recovery refuses to overwrite a later manual edit");
            File.WriteAllBytes(f,latest);Reject(()=>c.RestoreCheckpoint(points[0],false),"Restoring a Git point requires consent");
            var reloaded=new Controller(c.Store.Folder);await reloaded.Open(project);
            reloaded.RestoreCheckpoint(reloaded.State.Checkpoints[0],true);
            reloaded.RestoreCheckpoint(reloaded.State.Checkpoints[1],true);
            Pass(File.ReadAllBytes(f).SequenceEqual(original)&&reloaded.State.Checkpoints.All(p=>p.Restored),"Local recovery survives restart and restores BOM and line endings byte-for-byte");
            Reject(()=>reloaded.RestoreCheckpoint(reloaded.State.Checkpoints[0],true),"A restored point cannot be replayed");
        }
        static async Task DailyBudgetTests(){
            var c=await DiscussionRoom();c.Active.Mode=0;
            var agent=c.Members()[0];
            agent.InputPrice=0m;agent.OutputPrice=1000m;agent.Currency="CNY";
            var settings=Util.Json.Serialize(c.Settings);
            Pass(settings.Contains("DailyCny")&&settings.Contains("DailyUsd"),"Settings offer separate opt-in CNY and USD daily ceilings");
            c.Settings.DailyCny=5m;c.Settings.DailyUsd=0m;
            var first=c.Active;var second=c.NewRoom("费用第二群",first.Members.ToList());c.Choose(first.Id);
            var wait=new TaskCompletionSource<Answer>();int calls=0;
            c.Send=(a,s,p,l,t,k)=>{calls++;return wait.Task;};
            var one=c.Ask("@主笔 第一笔");
            Pass(c.BudgetFor("CNY").Held==4.096m,"Full per-call output allowance is held before contacting the service");
            c.Choose(second.Id);await c.Ask("@主笔 第二笔");
            Pass(calls==1&&second.Messages.Last().Text.Contains("每日")&&c.State.Usage.Count==1,"Concurrent rooms cannot both spend the remaining daily allowance");
            wait.SetResult(new Answer{Text="已处理",InputTokens=70,OutputTokens=200,Tokens=270});await one;
            Pass(c.BudgetFor("CNY").Spent==0.2m&&c.BudgetFor("CNY").Held==0,"Reported input and output settle the estimate and release surplus");
            var incomplete=Script(c,"无明细");await c.Ask("@主笔 无明细");
            Pass(incomplete.Count==1&&c.BudgetFor("CNY").Held==4.096m,"Missing usage retains the conservative reservation");
            c.SaveSettings();
            var again=new Controller(c.Store.Folder);await again.Open(c.Project.Root);
            var denied=Script(again,"不应发出");
            await again.Ask("@主笔 重启后的第二群");
            Pass(denied.Count==0&&again.BudgetFor("CNY").Spent==0.2m,"Restart does not reset the daily cap");
            var another=Path.Combine(dir,"费用跨项目");Directory.CreateDirectory(another);await again.Open(another);
            await again.Ask("@主笔 新项目");
            Pass(denied.Count==0&&again.BudgetFor("CNY").Held==4.096m,"Day ledger covers all local workspaces");
            agent=again.Members()[0];agent.Currency="USD";
            await again.Ask("@主笔 美元预算");
            Pass(denied.Count==0&&again.BudgetFor("USD").Spent==0,"A zero USD cap pauses USD requests independently");
            agent.OutputPrice=null;again.Settings.DailyUsd=20;
            await again.Ask("@主笔 无单价");
            Pass(denied.Count==0&&again.Active.Messages.Last().Text.Contains("单价"),"An enabled limit requires complete prices before any request");
            again.Settings.DailyUsd=null;
            await again.Ask("@主笔 无限制");
            Pass(denied.Count==1,"An unconfigured currency cap does not invent usage prices");
            again.BudgetFor("CNY").Day="2000-01-01";
            Pass(again.BudgetFor("CNY").Held==0&&again.BudgetFor("CNY").Spent==0,"The ledger resets on a new local day");
            agent.Currency="CNY";agent.InputPrice=1000;agent.OutputPrice=0;again.Settings.DailyCny=0.1m;
            var silent=Script(again,"不应触发");await again.Ask("@主笔 输入也占用预算");
            Pass(silent.Count==0,"Conservative input allowance includes system and serialized context");
        }
        static async Task SearchAndRoles(){
            var c=await DiscussionRoom();
            var home=Path.Combine(dir,"中文资料");Directory.CreateDirectory(home);
            var hidden=Path.Combine(home,"profile");Directory.CreateDirectory(hidden);
            Workspace.RegisterDataDirectory(hidden);
            File.WriteAllText(Path.Combine(hidden,"memory.txt"),"不应展示的私人库存说明");
            Directory.CreateDirectory(Path.Combine(home,"LocalData.migrated-backup-1"));
            File.WriteAllText(Path.Combine(home,"LocalData.migrated-backup-1","chat.txt"),"备份私人库存");
            File.WriteAllText(Path.Combine(home,"报价说明.md"),"# 交易\n第一章\n城市库存归零时，暂停报价。\n补货后重新计算价格。\n结束");
            File.WriteAllText(Path.Combine(home,"Order.cs"),"class Order {\n  public int AvailableStock;\n}\n");
            File.WriteAllText(Path.Combine(home,"credentials.json"),"库存报价");
            await c.Open(home);
            Pass(c.Project.Index.Count==2,"Project search excludes private data roots and migrated profile backups even when their parent is selected");
            Reject(()=>new Workspace(Path.Combine(home,"LocalData.migrated-backup-1")),"Opening a migrated profile directly is refused");
            var hits=Knowledge.Find(c.Project.Index.Values.ToArray(),"库存  报价",0,CancellationToken.None);
            Pass(hits.Count==1&&hits[0].Path=="报价说明.md"&&hits[0].Line==3&&hits[0].Snippet.Contains("暂停报价"),"Local multi-keyword search returns the exact matching Chinese line");
            var code=Knowledge.Find(c.Project.Index.Values.ToArray(),"availablestock",1,CancellationToken.None);
            Pass(code.Count==1&&code[0].Line==2&&!c.Files.Any(),"Code-only search ignores case and never auto-attaches results");
            Pass(Knowledge.Find(c.Project.Index.Values.ToArray(),"AvailableStock",2,CancellationToken.None).Count==0,"Document filter excludes source code");
            Pass(Knowledge.Find(c.Project.Index.Values.ToArray(),"报价说明.md",0,CancellationToken.None).Count==1,"A filename hit returns one result even when text does not contain that name");
            File.AppendAllText(Path.Combine(home,"Order.cs"),"// 修改了文件");
            Reject(()=>c.AttachHit(code[0]),"A modified file cannot be attached through a stale search result");
            c.AttachHit(hits[0]);
            Pass(c.Files.Single().Path=="报价说明.md"&&c.Files[0].Text.Contains("暂停报价")&&c.State.Usage.Count==0,"Explicit attach from search selects local lines without model traffic");
            var agent=c.Members().First();agent.SetKey("private-session-stub",false);
            var reviewer=RoleLibrary.BuiltIn.Single(x=>x.Title=="终审员");
            var role=reviewer.Apply(agent);
            Pass(role.FinalApprover&&role.CanReview&&!role.CanModify&&role.Endpoint==agent.Endpoint&&role.Model==agent.Model&&role.Secret()==agent.Secret(),"Applying a reviewer template changes role and rights only");
            Pass(!agent.FinalApprover&&agent.CanModify&&agent.Role!=role.Role,"Template preview never mutates the saved assistant");
            var custom=c.SaveTemplate("审计复核",role);
            Pass(!Util.Json.Serialize(custom).Contains("private-session-stub")&&!Util.Json.Serialize(custom).Contains("127.0.0.1"),"Custom templates exclude provider addresses and credentials");
            Reject(()=>c.SaveTemplate("审计复核",role),"Custom role titles must be unique");
            Reject(()=>c.SaveTemplate("终审员",role),"Built-in templates cannot be shadowed");
            var restored=new Controller(c.Store.Folder);
            Pass(restored.Settings.Templates.Single().Title=="审计复核","Custom role templates survive restart");
            c.RemoveTemplate(custom);
            Pass(c.Settings.Templates.Count==0&&!agent.FinalApprover,"Removing a custom template leaves live members untouched");
        }
        static async Task ParallelOperations(){
            var c=await DiscussionRoom();var first=c.Active;
            var other=c.NewRoom("第二组",first.Members.ToList());other.Mode=0;
            var third=c.NewRoom("第三组",first.Members.ToList());c.Settings.MaxParallel=2;
            c.Choose(first.Id);
            var release=new TaskCompletionSource<Answer>();
            int count=0;
            c.Send=(a,s,p,l,t,k)=>{
                ++count;
                if(p.Contains("第一组议题"))return count==1?release.Task:Task.FromResult(new Answer{Text=Vote()});
                return Task.FromResult(new Answer{Text="明白"});
            };
            var task=c.Ask("@主笔 @审稿 第一组议题");
            c.Choose(other.Id);
            var reply=new TaskCompletionSource<Answer>();
            c.Send=(a,s,p,l,t,k)=>reply.Task;
            var second=c.Ask("@审稿 第二组消息");
            c.Choose(third.Id);
            await RejectTask(()=>c.Ask("@主笔 @审稿 第三组消息"),"Parallel room cap rejects excess work before dispatch");
            Reject(()=>c.SaveBoardItem(null,"决策","临时","测试","",true),"Shared board cannot change under a background reviewer");
            release.SetResult(new Answer{Text=Plan("各群隔离")});await task;
            Pass(first.Messages.Last().Discussion.Outcome=="agreed"&&first.Messages.Last().Discussion.Calls==2&&third.Messages.Count==0,"A background multi-step discussion keeps its original team and provider");
            c.StopAll();reply.SetResult(new Answer{Text="不要保留"});await second;
            Pass(!c.AnyBusy&&other.Messages.Last().Kind=="notice"&&c.RoomState(first).Unread,"Stop all drains remaining work and marks background results unread");
            c.Choose(first.Id);Pass(!c.RoomState(first).Unread,"Opening a completed background room clears its unread status");
        }
        static async Task ReviewRouting(){
            var c=await DiscussionRoom();c.Active.Mode=2;
            string path=Path.Combine(c.Project.Root,"Gate.cs");File.WriteAllText(path,"class Gate {}");
            await c.Refresh(true);c.Attach("Gate.cs",1,1);
            var peers=c.Members();peers[2].FinalApprover=true;peers[2].CanModify=false;
            var calls=Script(c,"不应调用");
            await RejectTask(()=>c.Ask("@主笔 @审稿 修改类名"),"Mentioning two non-final members cannot bypass a required final reviewer");
            Pass(calls.Count==0&&c.Files.Count==1,"Invalid reviewer combination neither sends nor consumes the selected file");
            var raw=Util.Json.Serialize(new{summary="改名",edits=new[]{new{before="class Gate {}",after="class UpdatedGate {}"}}});
            Script(c,(string)null);await c.Ask("执行改名");
            var failed=c.Active.Messages.Last();
            Script(c,raw);await c.RetryOne(failed);
            var proposal=c.Active.Messages.Last(m=>m.Proposal!=null);
            Pass(proposal.Proposal.FinalNeed==1&&!proposal.Proposal.FinalReady,"Retrying an author preserves the final approval requirement");
            Script(c,"结论：通过\n普通复核通过","结论：反对\n不能改名");
            foreach(var m in c.Active.Messages.Where(m=>m.Retry!=null).ToList())await c.RetryOne(m);
            Reject(()=>c.Decide(proposal,true,true),"A rejected final verdict after an author retry prevents the write");
            Pass(File.ReadAllText(path)=="class Gate {}","Final approval failure leaves the file unchanged");
            Reject(()=>c.Project.Batch(proposal.Proposal,false,true),"Workspace batch API independently enforces the blocked final decision");
            c.Active.Mode=0;
            var fail=Script(c,(string)null);await c.Ask("@主笔 请求上下文");
            var failedReply=c.Active.Messages.Last();
            c.SaveBoardItem(null,"契约","测试后变更","不能悄悄加入旧请求","",true);
            await RejectTask(()=>c.RetryOne(failedReply),"A new shared board entry invalidates a stale retry");
            Pass(fail.Count==1,"A blocked retry does not spend a call");
            c.Active.Mode=1;peers[0].CanReview=false;
            var inspect=Script(c,"这次只复核");await c.Ask("各自复核");
            Pass(inspect.Count==2&&!c.Active.Messages.Last(m=>m.Round!=null).Round.Any(m=>m.AgentId==peers[0].Id),"Review-only mode excludes members lacking review permission");
            c.Active.Mode=Discussion.Mode;
            peers[0].CanReview=true;peers[0].CanPropose=false;string routing;
            var list=c.Route("直接讨论",out routing);
            Pass(list.First()==peers[1]&&list.Count==3,"Discussion preview routes the first eligible proposer before review-only colleagues");
        }
        static async Task ParallelRooms(){
            var c=await DiscussionRoom();
            var first=c.Active;first.Mode=0;
            var other=c.NewRoom("后台评审",first.Members.ToList());other.Mode=1;
            c.Choose(first.Id);
            File.WriteAllText(Path.Combine(c.Project.Root,"first.txt"),"alpha only");
            File.WriteAllText(Path.Combine(c.Project.Root,"other.txt"),"beta only");
            await c.Refresh(true);
            var one=new TaskCompletionSource<Answer>();
            var two=new TaskCompletionSource<Answer>();
            var prompts=new List<string>();
            c.Send=(a,s,p,l,t,ct)=>{prompts.Add(p);return prompts.Count==1?one.Task:two.Task;};
            c.Attach("first.txt",1,1);
            var task=c.Ask("@主笔 第一组");
            await RejectTask(()=>c.Ask("@审稿 重复发送"),"An active room refuses an overlapping second request");
            c.Choose(other.Id);c.Attach("other.txt",1,1);
            Pass(!c.Busy&&c.Active.Id==other.Id&&c.Active.Messages.Count==0,"Switching away from a running room leaves the next room usable");
            var job=c.Ask("@审稿 第二组");
            Pass(prompts.Count==2&&prompts[0].Contains("alpha only")&&!prompts[1].Contains("alpha only")&&prompts[1].Contains("beta only"),"Parallel rooms get separate file selections and history");
            c.Choose(first.Id);c.Stop();
            one.SetResult(new Answer{Text="不应显示"});await task;
            Pass(!c.Busy&&first.Messages.Last().Kind=="notice"&&!first.Messages.Any(m=>m.Text=="不应显示"),"Stopping a room only cancels that room");
            await RejectTask(()=>c.Open(c.Project.Root),"Workspace switch is blocked while another room is running");
            two.SetResult(new Answer{Text="已核对第二组",Tokens=450});await job;
            Pass(other.Messages.Last().Text=="已核对第二组"&&!first.Messages.Any(m=>m.Text.Contains("已核对第二组"))&&c.Active==first,"A background reply stays in its originating room");
            Pass(c.State.Usage.Any(u=>u.RoomId==first.Id&&u.Status=="stopped")&&c.State.Usage.Any(u=>u.RoomId==other.Id&&u.Tokens==450),"Usage and cancellation stay attributed to the correct room");
            c.Attach("first.txt",1,1);c.Choose(other.Id);c.Attach("other.txt",1,1);c.Choose(first.Id);
            Pass(c.Files.Single().Path=="first.txt","Unsent attachments follow the selected room");
        }
    }
}
