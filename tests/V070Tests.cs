using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace PairDesk {
    partial class Tests {
        static async Task V070Tests(){
            Pass(Util.Json.Deserialize<TestReport>("{\"Command\":\"legacy\"}").ResultLabel()=="未验证",
                "A legacy command without an execution status is not a passing test");
            string data=Path.Combine(dir,"navigation-"+Util.Id());
            string project=Path.Combine(dir,"导航迁移-"+Util.Id());
            Directory.CreateDirectory(project);
            var ctl=new Controller(data);
            ctl.Settings.Agents.Clear();
            await ctl.Open(project);
            Pass(ctl.State.Page=="home"&&ctl.Members().Count==0&&!ctl.AnyBusy&&ctl.State.Usage.Count==0,
                "A new code workspace opens the task home with no assistant and no calls");
            var active=ctl.Active;
            active.Mode=2;active.Level=2;active.Draft="本机草稿";
            active.Messages.Add(new Message{Text="原始引用",Sender="user"});
            active.QuoteId=active.Messages[0].Id;
            ctl.State.Page="report";
            var report=new ReviewReport{Root=project,RoomId=active.Id,Status="running"};
            var prior=new ReviewTurn{Name="先完成",AgentId="one",Verdict="reject",Status="反对",Round=1};
            report.Turns.Add(prior);report.Turns.Add(new ReviewTurn{Name="未完成",AgentId="two",Round=1});
            ctl.State.ReportId=report.Id;ctl.State.Reviews.Add(report);
            ctl.Save();ctl.SaveSettings();
            var restored=new Controller(data);await restored.Open(project);
            var interrupted=restored.State.Reviews.Single();
            Pass(interrupted.Status=="incomplete"&&interrupted.Turns.First().Verdict=="reject"&&interrupted.Turns.Last().Verdict=="stopped"&&
                !interrupted.HasEvidence&&!restored.AnyBusy&&restored.State.Usage.Count==0,
                "Interrupted reviews reopen without retry, retaining earlier objections and no execution claim");
            Pass(restored.State.Page=="report"&&restored.State.ReportId==report.Id&&restored.Active.Id==active.Id&&
                restored.Active.Level==2&&restored.Active.Mode==2&&restored.Active.Draft==active.Draft&&restored.Active.QuoteId==active.QuoteId,
                "Review location persists independently of room, level, quote and draft");
            var work=restored.Store.WorkFile(project);
            var legacy=Util.Obj(Util.Json.DeserializeObject(Util.Json.Serialize(restored.State)));
            foreach(var key in new[]{"Page","ReportId","ReviewScope","Reviews"})legacy.Remove(key);
            restored.Store.Save(work,legacy);
            var migrated=new Controller(data);await migrated.Open(project);
            Pass(migrated.State.Page=="chat"&&migrated.State.Reviews.Count==0&&migrated.Active.Id==active.Id&&
                migrated.Active.Draft==active.Draft&&migrated.Active.Mode==2&&migrated.Active.Level==2,
                "Pre-0.7 JSON reopens the last group with original composer and no invented report");
            migrated.State.Page="report";migrated.State.ReportId="no-report";migrated.Save();
            await migrated.Open(project);
            Pass(migrated.State.Page=="overview","A removed report cannot leave a workspace on an inaccessible page");
            string personal=Path.Combine(data,"ChatOnly");Directory.CreateDirectory(personal);
            await migrated.Open(personal);
            Pass(migrated.Project.Personal&&migrated.State.Page=="chat"&&migrated.State.Usage.Count==0,
                "Free chat bypasses the Git overview and preserves zero-call startup");
            string summary=MainWindow.UsageText(new[]{new UsageEntry{Subscription=true},new UsageEntry{Currency="CNY",Cost=0.11m},new UsageEntry{Currency="USD",Cost=1m},new UsageEntry()});
            Pass(summary.Contains("1 次使用订阅额度")&&summary.Contains("CNY")&&summary.Contains("USD")&&summary.Contains("1 次"),
                "Usage summaries keep subscriptions, unpriced calls and both billed currencies distinguishable");
            if(GitHistory.FindGit()!=null)await CheckLongSnapshot();
        }
        static async Task CheckLongSnapshot(){
            string folder=Path.Combine(dir,"long-checkpoint");
            Directory.CreateDirectory(folder);
            string data=Path.Combine(dir,new string('z',Math.Max(8,166-dir.Length)));
            var c=new Controller(data);
            c.Settings.Agents=new List<Agent>{
                new Agent{Name="本地主笔",Provider="OpenAI 兼容",Model="fixture",Endpoint="http://127.0.0.1:1/v1"},
                new Agent{Name="本地复核",Provider="OpenAI 兼容",Model="fixture",Endpoint="http://127.0.0.1:1/v1",FinalApprover=true}};
            string file=Path.Combine(folder,"Line.cs");
            File.WriteAllText(file,"class Line { int x = 1; }\r\n",Util.Utf);
            await c.Open(folder);c.State.GitCheckpoints=true;c.Active.Mode=2;c.Attach("Line.cs",1,1);
            Script(c,Util.Json.Serialize(new{summary="调整常量",edits=new[]{new{before="x = 1",after="x = 2"}}}),"结论：通过");
            await c.Ask("修改常量并核对");
            var message=c.Active.Messages.Single(m=>m.Proposal!=null);
            c.Decide(message,true,true);
            var point=c.State.Checkpoints.Single();
            string blob=point.Files.Single().Blob;
            string objectName=Path.Combine(data,"Snapshots",Path.GetFileNameWithoutExtension(c.Store.WorkFile(folder))+".git",
                "objects",blob.Substring(0,2),blob.Substring(2));
            Pass(objectName.Length>260&&GitHistory.Read(c,point.Files.Single())=="class Line { int x = 1; }\r\n",
                "A recovery object beyond MAX_PATH can be created and verified without a global Git setting");
            c.RestoreCheckpoint(point,true);
            Pass(File.ReadAllText(file,Util.Utf)=="class Line { int x = 1; }\r\n"&&point.Restored,
                "Deep data folders retain byte-checked recovery and rollback");
        }
    }
}
