using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace PairDesk {
    partial class Tests {
        // The same public signatures and double path as LiveDemo, compiled in isolation
        // without using LiveDemo's subscription entry point. The helper is untracked.
        const string CandidateSource=@"using System;
using System.Collections.Generic;
using System.Linq;
public static class CalcService {
    public static double AveragePositive(List<int> values) {
        var pos = values.Where(v => v > LocalRule.Minimum).ToList();
        if (pos.Count == 0) return 0;
        return Math.Round(pos.Average(), 2, MidpointRounding.AwayFromZero);
    }
    public static int DiscountedPrice(int priceCents, int percent) {
        return (int)Math.Round(priceCents * (100 - percent) / 100.0, MidpointRounding.AwayFromZero);
    }
    public static List<T> Page<T>(List<T> source, int page, int size) {
        return source.Skip((page - 1) * size).Take(size).ToList();
    }
}";
        const string CandidatePath="订单 计算.cs";
        const string CandidateHelper="本地 规则/LocalRule.cs";
        const string CandidateLocalRule="internal static class LocalRule { public const int Minimum = 0; }";
        static string DecimalSource(){
            return CandidateSource.Replace("Math.Round(pos.Average(), 2","(double)Math.Round(pos.Average(v => (decimal)v), 2")
                .Replace("priceCents * (100 - percent)","(long)priceCents * (100 - percent)")
                .Replace("return source.Skip((page - 1) * size).Take(size).ToList();",
                    "long n = (long)(page - 1) * size; return n >= source.Count ? new List<T>() : source.Skip((int)n).Take(size).ToList();");
        }
        static async Task<Controller> CandidateRoom(string src=CandidateSource){
            var c=await DiscussionRoom();
            string project=Path.Combine(dir,"写入前验证 "+Util.Id());
            Directory.CreateDirectory(Path.Combine(project,"本地 规则"));
            File.WriteAllText(Path.Combine(project,CandidatePath),src,Util.Utf);
            File.WriteAllText(Path.Combine(project,CandidateHelper),CandidateLocalRule,Util.Utf);
            await c.Open(project);
            c.Active.Mode=2;
            c.State.TestCommand="echo POST_WRITE_ONLY";
            c.State.TestTimeout=30;
            c.Attach(CandidatePath,1,c.Project.Read(CandidatePath).LineCount);
            return c;
        }
        static async Task<Message> CandidateMessage(Controller c,string next,bool reject=false){
            string old=c.Project.Read(CandidatePath).Text;
            var prompts=Script(c,RevisionAnswer(old,next),reject?"结论：反对\n请核实边界。":"结论：通过","结论：通过");
            await c.Ask("验证订单边界。");
            var message=c.Active.Messages.Last(m=>m.Proposal!=null);
            Pass(prompts.Count==3&&prompts.All(x=>!x.Contains("public const int Minimum")&&!x.Contains("POST_WRITE_ONLY"))&&
                message.Proposal.Baseline.Files.Any(x=>x.Path==CandidateHelper),
                "The local worktree stamp includes an untracked C# helper without sharing it with reviewers");
            return message;
        }
        static void CandidateProtocolTests(){
            var sources=new[]{CandidateSource};
            var suggestion=CandidateSuggestion.Parse("反例 | 零折扣 | CalcService.DiscountedPrice | [2147483647,0] | 2147483647","甲",sources);
            Pass(suggestion!=null&&suggestion.Line.EndsWith("CalcService.DiscountedPrice(2147483647, 0)"),
                "A structured counterexample becomes an inspectable call with host-generated C# literals");
            string sample="反例 | 中点反例 | CalcService.AveragePositive | [["+String.Join(",",Enumerable.Repeat("1",199))+",2]] | 1.01";
            var midpointCase=CandidateSuggestion.Parse(sample,"乙",sources);
            Pass(midpointCase!=null&&midpointCase.Line.Contains("Enumerable.Repeat(1,199)")&&midpointCase.Line.EndsWith(".ToList())"),
                "A long numeric counterexample survives conversion to an equivalent compact list input");
            foreach(string value in new[]{"System.IO.File.Delete | [1]","CalcService.Absent | [2]","CalcService.Page | [SomeCode()]",
                "CalcService.Page | [1]; System.Console.WriteLine(1)","CalcService.Page | [{\"type\":\"x\"}]","CalcService.Page() | []"})
                Pass(CandidateSuggestion.Parse("反例 | 边界 | "+value+" | 0","乙",sources)==null,
                    "Only bounded literal data for a known project member can be converted from an assistant suggestion");
            var checks=CandidateChecks.Parse("正数 | 一 | 1 | Calc.F(1)\n零 | 零 | 0 | Calc.F(0)");
            var empty=new CandidateRun{Status="completed",ExitCode=0};
            Pass(!CandidateChecks.Read(empty,checks,"a").Complete,"Exit code zero without case records is unverified");
            string complete="PD8|a|start|2\nPD8|a|0|V|MQ==\nPD8|a|1|V|MA==\nPD8|a|done|2\n";
            foreach(string bad in new[]{complete.Replace("PD8|a|1|V|MA==\n",""),complete.Replace("1|V|","0|V|"),
                complete.Replace("done|2","done|1"),complete.Replace("PD8|a|","PD8|b|"),complete+"PASS\n",
                complete.Replace("MQ==","MA=="),complete.Replace("MA==","!")})
                Pass(!CandidateChecks.Read(new CandidateRun{Status="completed",Output=bad,ExitCode=0},checks,"a").Complete,
                    "Incomplete, forged, duplicate or inconsistent case output is never trusted");
            foreach(string status in new[]{"compile","timeout","cancelled","environment","truncated"}){
                var run=CandidateChecks.Read(new CandidateRun{Status=status,Output=complete,ExitCode=0},checks,"a");
                Pass(run.Status==status&&!run.Complete,"A non-completing runner preserves its failure type: "+status);
            }
            var original=CandidateChecks.Read(new CandidateRun{Status="completed",Output=complete.Replace("MA==","MQ=="),ExitCode=1},checks,"a");
            var changed=CandidateChecks.Read(new CandidateRun{Status="completed",Output=complete.Replace("MQ==","MA==").Replace("1|V|MA==","1|V|MQ=="),ExitCode=1},checks,"a");
            var report=new CandidateReport();CandidateChecks.Compare(report,checks,original,changed);
            Pass(!report.Passed&&report.Cases.Select(x=>x.Outcome).SequenceEqual(new[]{"引入回归","原有失败"}),
                "A regression and a pre-existing failure are separate outcomes");
            foreach(string spec in new[]{"// 没有用例","a|1|1|F()\na|1|1|F()","a|1|1|F())); return 0; //","a|1|1|F()/*","a|1|1|PairDeskChecks.Main()"})
                Reject(()=>CandidateChecks.Parse(spec),"A missing, duplicated or escaping expression cannot authorize a driver");
        }
        static async Task CandidateBoundaries(){
            var c=await CandidateRoom();var m=await CandidateMessage(c,DecimalSource());var p=m.Proposal;
            var spec=c.CandidateTemplate(m);
            Pass(!c.State.CandidateStrict&&p.Candidate==null&&!c.AnyBusy,"Old workspaces start in optional mode without fabricated evidence");
            c.SetCandidateStrict(true);
            Reject(()=>c.Decide(m,true,true),"Strict mode blocks an unverified write in the controller");
            Pass((await c.CheckProposalVersion(m)).Contains("未验证"),"Strict consent checks also block an unverified write in the UI");
            await RejectTask(()=>c.VerifyWrite(m,false),"Post-write testing still rejects a pending proposal");
            var preview=await c.PreviewCandidate(m,spec,false);
            Pass(preview.Block==""&&preview.Count==5&&preview.Command.Contains("/main:PairDeskChecks")&&
                !preview.Command.Contains(c.State.TestCommand)&&preview.Files.Contains(CandidateHelper)&&
                preview.Driver.Contains("AveragePositive")&&!Directory.Exists(preview.Folder)&&p.Candidate==null,
                "Five inspectable counterexamples, exact commands and file stamps are previewed without execution: "+preview.Block);
            await RejectTask(()=>c.RunCandidate(m,preview,false),"A preview never implies execution consent");
            preview.Driver+="\n// modified";
            await RejectTask(()=>c.RunCandidate(m,preview,true),"A modified driver cannot reuse consent");
            preview=await c.PreviewCandidate(m,spec,false);
            var task=c.RunCandidate(m,preview,true);
            await RejectTask(()=>c.RunCandidate(m,preview,true),"A double click cannot launch a second copy");
            var result=await task;
            string details=result.Status+" "+result.BeforeOutput+" / "+result.AfterOutput+" "+result.StaleReason;
            Pass(result.Passed&&result.BeforeStatus=="failed"&&result.AfterStatus=="passed"&&result.Cases.Count==5,
                "The real restricted C# compiler and driver ran the same tests on both versions. "+details);
            Pass(result.Cases.Take(2).All(x=>x.Outcome=="持续通过")&&result.Cases[0].Before=="2.50"&&result.Cases[1].After=="0.00",
                "Both ordinary LiveDemo average inputs pass on double and decimal paths");
            var midpoint=result.Cases[2];
            Pass(midpoint.Before=="1.00"&&midpoint.After=="1.01"&&midpoint.Expected=="1.01"&&midpoint.Outcome=="修复",
                "199 ones plus one two reproduces 1.00 with double and 1.01 with decimal");
            Pass(result.Cases[3].Before=="-1"&&result.Cases[3].After==Int32.MaxValue.ToString()&&
                result.Cases[4].Before=="2"&&result.Cases[4].After=="0"&&result.Cases.Skip(3).All(x=>x.Outcome=="修复"),
                "Actual large-discount and overflowing page computations are both fixed");
            Pass(c.CandidateBlock(p,true)==""&&await c.CheckProposalVersion(m)==""&&!Directory.Exists(result.Folder)&&
                File.ReadAllText(Path.Combine(c.Project.Root,CandidatePath))==CandidateSource&&!c.AnyBusy&&p.Status=="pending",
                "A clean verified run releases the gate but never applies the proposal");
            await RejectTask(()=>c.RunCandidate(m,preview,true),"An execution preview is one-use even after success");
            string helper=Path.Combine(c.Project.Root,CandidateHelper);
            File.WriteAllText(helper,CandidateLocalRule.Replace("= 0","= 1"),Util.Utf);
            Pass((await c.CheckProposalVersion(m)).Contains("过期"),"A changed untracked dependency invalidates UI consent on disk");
            Reject(()=>c.Decide(m,true,true),"Strict apply rechecks untracked source bytes despite a stale workspace index");
            File.WriteAllText(helper,CandidateLocalRule,Util.Utf);
            string added=Path.Combine(c.Project.Root,"Added.cs");
            File.WriteAllText(added,"class Added {}",Util.Utf);
            Pass(c.CandidateBlock(p,true).Contains("过期"),"A new helper invalidates the full C# manifest");
            File.Delete(added);
            string command=c.State.TestCommand;c.State.TestCommand="echo NOT_APPROVED";
            Pass(c.CandidateBlock(p).Contains("过期"),"A command setting change cannot keep a previous green result");
            c.State.TestCommand=command;int timeout=c.State.TestTimeout;c.State.TestTimeout++;
            Pass(c.CandidateBlock(p).Contains("过期"),"A timeout change invalidates evidence");c.State.TestTimeout=timeout;
            string edit=p.Edits[0].After;p.Edits[0].After=edit+" ";
            Reject(()=>c.Decide(m,true,true),"A changed patch invalidates a successful run");p.Edits[0].After=edit;
            string label=result.Cases[0].After;result.Cases[0].After="fake";
            Pass(c.CandidateBlock(p).Contains("过期"),"Changing a recorded actual value is detected");result.Cases[0].After=label;
            c.EditCandidateSpec(m,spec+"\n// changed",false);
            Reject(()=>c.Decide(m,true,true),"Edited tests cannot keep a previous green result");c.EditCandidateSpec(m,spec,false);
            var board=c.SaveBoardItem(null,"契约","舍入规则","两位小数。","",true);
            Pass(c.CandidateBlock(p).Contains("过期"),"Project rule changes invalidate evidence");c.DeleteBoardItem(board);
            var keep=c.PreviewRegression(m);
            Pass(keep.Block==""&&keep.Content==spec&&!File.Exists(keep.Path),"Regression preview presents all text without writing");
            await RejectTask(()=>c.KeepRegression(m,keep,false),"Test execution is not permission to add a regression file");
            string expectedPath=keep.Path;keep.Path=Path.Combine(c.Project.Root,"Other.pairdeskcase");
            await RejectTask(()=>c.KeepRegression(m,keep,true),"A changed regression destination cannot reuse its preview");
            keep=c.PreviewRegression(m);
            File.WriteAllText(keep.Path,"owner content",Util.Utf);
            await RejectTask(()=>c.KeepRegression(m,keep,true),"A regression file appearing after preview is never overwritten");
            Pass(File.ReadAllText(expectedPath)=="owner content","Existing regression content remains unchanged");
            File.Delete(expectedPath);keep=c.PreviewRegression(m);
            await c.KeepRegression(m,keep,true);
            Pass(File.ReadAllText(expectedPath)==spec&&await c.LoadCandidateSpec(m,expectedPath)==spec&&c.CandidateBlock(p,true)==""&&
                c.PreviewRegression(m).Block!=""&&p.Status=="pending","A separate explicit save creates reusable tests without invalidating the C# baseline");
            File.AppendAllText(expectedPath,"\n// edited");
            Reject(()=>c.Decide(m,true,true),"Modifying the retained tests invalidates strict consent");
            File.WriteAllText(expectedPath,spec,Util.Utf);
            c.SaveSettings();c.Save();var reopened=new Controller(c.Store.Folder);await reopened.Open(c.Project.Root);
            m=reopened.Active.Messages.Single(x=>x.Id==m.Id);p=m.Proposal;
            Pass(reopened.State.CandidateStrict&&p.Candidate.Passed&&reopened.CandidateBlock(p,true)=="",
                "Fresh evidence and strict mode survive reopening the project");
            Reject(()=>reopened.Decide(m,true,false),"Passed checks are not permission to write code");
            reopened.Decide(m,true,true);
            Pass(File.ReadAllText(Path.Combine(c.Project.Root,CandidatePath))==DecimalSource()&&reopened.CandidateBlock(p,true)=="",
                "An explicitly confirmed batch matches the already tested candidate bytes");
            reopened.Undo(m,true);
            Pass(File.ReadAllText(Path.Combine(c.Project.Root,CandidatePath))==CandidateSource&&File.Exists(expectedPath),
                "Batch undo restores the original source and preserves the separately confirmed tests");
        }
        static async Task CandidateNegativeCases(){
            const string source="public static class Counter { public static int Read(){ return 1; } }";
            const string spec="读取计数 | 默认计数 | 1 | Counter.Read()";
            var c=await CandidateRoom(source);var m=await CandidateMessage(c,source.Replace("return 1","return 2"));
            c.SetCandidateStrict(true);
            var preview=await c.PreviewCandidate(m,spec,false);
            var failed=await c.RunCandidate(m,preview,true);
            Pass(!failed.Passed&&failed.Status=="failed"&&failed.Cases.Single().Outcome=="引入回归",
                "A real candidate assertion failure is reported as an introduced regression");
            Reject(()=>c.Decide(m,true,true),"Strict mode blocks a real assertion failure");
            preview=await c.PreviewCandidate(m,"常量 | 跳过 | 1 | 1\n短路 | 跳过 | 1 | int.Parse(\"0\") == 0 ? 1 : Counter.Read()",false);
            var skipped=await c.RunCandidate(m,preview,true);
            Pass(!skipped.Passed&&skipped.Cases.Count==2&&skipped.Cases.All(x=>x.Outcome=="未验证"&&x.After.Contains("未执行项目")),
                "Constants and short-circuited calls never pass without an executed project member");
            preview=await c.PreviewCandidate(m,spec,false);
            string sentinel=Path.Combine(preview.Folder,"owner.txt");
            if(!CandidateRunner.CreateDirectory(preview.Folder,IntPtr.Zero))throw new Exception("Could not create isolated collision fixture");
            try{
                File.WriteAllText(sentinel,"keep this entry",Util.Utf);
                var collision=await c.RunCandidate(m,preview,true);
                Pass(!collision.Passed&&collision.Status=="environment"&&File.ReadAllText(sentinel)=="keep this entry",
                    "An occupied preview directory is neither reused nor recursively cleaned");
            }finally{File.Delete(sentinel);Directory.Delete(preview.Folder,false);}
            foreach(string next in new[]{"throw new System.Exception()","System.Environment.Exit(0); return 1","return unknown_symbol"}){
                c=await CandidateRoom(source);m=await CandidateMessage(c,source.Replace("return 1",next));
                preview=await c.PreviewCandidate(m,spec,false);
                var report=await c.RunCandidate(m,preview,true);
                string status=next.StartsWith("throw")?"exception":next.StartsWith("System")?"incomplete":"compile";
                Pass(!report.Passed&&report.AfterStatus==status&&report.Cases.Single().Outcome=="未验证"&&!Directory.Exists(preview.Folder),
                    "Real "+status+" cannot be counted as a passing assertion, even with a zero exit code");
            }
            c=await CandidateRoom(source);m=await CandidateMessage(c,source.Replace("return 1","return 0"),true);
            var first=m;
            var draft=await c.PrepareRevision(first);
            draft.Text="计数应为 2，请按意见修订。";
            Script(c,RevisionAnswer("return 1","return 2"),"结论：通过","结论：通过");
            m=await c.SendRevision(c.PreviewRevision(draft),true);
            Pass(c.CanComparePrevious(m)&&m.Proposal.Candidate==null&&first.Proposal.Status=="superseded",
                "Revisions retain the rejected candidate as a comparison without inheriting evidence");
            preview=await c.PreviewCandidate(m,spec.Replace("| 1 |","| 2 |"),true);
            var compared=await c.RunCandidate(m,preview,true);
            Pass(compared.Passed&&compared.Previous&&compared.BeforeLabel.Contains("v1")&&compared.AfterLabel.Contains("v2")&&
                compared.Cases[0].Before=="0"&&compared.Cases[0].After=="2"&&compared.BeforeTree!=compared.Tree,
                "A rejected v1 and revised v2 are independently overlaid on the same unchanged worktree");
            preview=await c.PreviewCandidate(m,spec,false);
            var origin=c.Active;var pending=c.RunCandidate(m,preview,true);
            var other=c.NewRoom("其他群",origin.Members);
            c.Stop();
            Pass(!c.Busy&&c.RoomState(origin).Running!=null&&other.Messages.Count==0,
                "Switching groups keeps the original validation process and stop token isolated");
            c.RoomState(origin).Running.Cancel();
            var cancelled=await pending;
            Pass(!cancelled.Passed&&cancelled.Status=="cancelled"&&!Directory.Exists(preview.Folder)&&!c.AnyBusy&&
                other.Messages.Count==0&&m.Proposal.Candidate==cancelled,"Cancelling the original room cleans copies and cannot publish to a new room");
            c.Choose(origin.Id);
            string helper=Path.Combine(c.Project.Root,CandidateHelper);
            File.AppendAllText(helper,"\n// different");
            Pass((await c.PreviewCandidate(m,spec,false)).Block.Contains("过期"),
                "A changed dependency cannot silently rebase an existing proposal");
            m.Proposal.Baseline=null;
            Pass((await c.PreviewCandidate(m,spec,false)).Block.Contains("基线"),"Legacy proposals cannot fabricate a historical baseline");
        }
        static async Task CandidateTimingTests(){
            const string source="public static class Counter { public static int Read(){ return 1 + LocalRule.Minimum; } }";
            const string spec="读取计数 | 加本地偏移 | 4 | Counter.Read()";
            var c=await CandidateRoom(source);
            string helper=Path.Combine(c.Project.Root,CandidateHelper);
            string originalHash=Util.Digest(File.ReadAllBytes(helper));
            string newer=CandidateLocalRule.Replace("= 0","= 2");
            string proposal=RevisionAnswer("return 1","return 2");
            int calls=0;
            c.Send=(a,s,p,l,t,k)=>{
                if(++calls==1)File.WriteAllText(helper,newer,Util.Utf);
                return Task.FromResult(new Answer{Text=calls==1?proposal:"结论：通过"});
            };
            await c.Ask("调用期间修改未选中的依赖。");
            var m=c.Active.Messages.Single(x=>x.Proposal!=null);
            Pass(m.Proposal.Baseline.Files.Single(x=>x.Path==CandidateHelper).Hash==originalHash&&
                (await c.PreviewCandidate(m,spec,false)).Block.Contains("过期"),
                "The baseline is fixed before the author runs, not when the model replies or the user opens validation");
            c.Attach(CandidatePath,1,1);
            Script(c,(string)null);await c.Ask("主笔失败后重试。");
            var failure=c.Active.Messages.Last(x=>x.Retry!=null);
            File.WriteAllText(helper,CandidateLocalRule,Util.Utf);
            Script(c,proposal);await c.RetryOne(failure);
            m=c.Active.Messages.Last(x=>x.Proposal!=null);
            Pass(m.Proposal.Baseline.Files.Single(x=>x.Path==CandidateHelper).Hash==Util.Digest(newer)&&
                (await c.PreviewCandidate(m,spec,false)).Block.Contains("过期"),
                "A retried author retains the original dirty worktree fingerprint");
            File.WriteAllText(helper,newer,Util.Utf);
            c.Attach(CandidatePath,1,1);m=await CandidateMessage(c,source.Replace("return 1","return 2"));
            var preview=await c.PreviewCandidate(m,spec,false);
            File.WriteAllText(helper,CandidateLocalRule,Util.Utf);
            var stale=await c.RunCandidate(m,preview,true);
            Pass(stale.Status=="stale"&&!stale.Passed&&!Directory.Exists(preview.Folder)&&stale.BeforeExitCode==-1&&stale.AfterExitCode==-1,
                "A post-preview file change invalidates execution before either compiler is started");
            File.WriteAllText(helper,newer,Util.Utf);c.SetCandidateStrict(true);
            preview=await c.PreviewCandidate(m,spec,false);
            var current=await c.RunCandidate(m,preview,true);
            Pass(current.Passed&&current.Cases.Single().Before=="3"&&current.Cases.Single().After=="4"&&
                c.CandidateBlock(m.Proposal)==""&&await c.CheckProposalVersion(m)=="",
                "Both compiler inputs use the real uncommitted helper even when the periodic file index lags behind it");
            var during=await c.PreviewCandidate(m,spec,false);
            bool touched=false;
            c.ProgressChanged=()=>{
                if(!touched&&c.Progress.Contains("正在验证 · ")){
                    File.WriteAllText(helper,CandidateLocalRule,Util.Utf);touched=true;
                }
            };
            var changedDuringRun=await c.RunCandidate(m,during,true);
            Pass(touched&&changedDuringRun.Status=="stale"&&!changedDuringRun.Passed&&changedDuringRun.AfterStatus=="passed"&&
                c.CandidateBlock(m.Proposal,true).Contains("过期")&&!Directory.Exists(during.Folder),
                "A passing run is historical only when the real project changes during execution");
            Reject(()=>c.Decide(m,true,true),"A project change during execution blocks strict apply");
        }
        static async Task CandidateTests(){
            CandidateProtocolTests();
            await CandidateBoundaries();
            await CandidateNegativeCases();
            await CandidateTimingTests();
        }
    }
}
