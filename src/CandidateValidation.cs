using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace PairDesk {
    public sealed class CandidateReport {
        public string Id="",Status="unverified",Summary="",BeforeLabel="",AfterLabel="",Command="",Driver="",Folder="",Scope="",Spec="",Files="";
        public string BeforeStatus="unverified",AfterStatus="unverified",BeforeOutput="",AfterOutput="",RegressionPath="",StaleReason="";
        public string Project="",RoomId="",MessageId="",Tree="",BeforeTree="",AfterTree="",Patch="",PreviousPatch="",Rules="",Evidence="";
        public string IndexAtRun="",IndexAfterWrite="";
        public bool Passed,Previous;
        public long At,BeforeMilliseconds,AfterMilliseconds;
        public int BeforeExitCode=-1,AfterExitCode=-1,TimeoutSeconds;
        public List<CandidateCase> Cases=new List<CandidateCase>();
    }
    internal sealed class CandidatePreview {
        internal string Id=Util.Id(),Spec="",Driver="",Command="",Folder="",Scope="",Files="",Warning="",BeforeLabel="",AfterLabel="",Block="";
        internal int TimeoutSeconds,Count,Used;
        internal string Tree="",BeforeTree="",AfterTree="",Rules="",Patch="",PreviousPatch="",Seal="";
        internal bool Previous;
        internal WorkspaceState State;
        internal Room Room;
        internal Message Message;
        internal Proposal Proposal,Prior;
        internal CandidateReport Report(){
            return new CandidateReport{Id=Id,Project=State.Path,MessageId=Message.Id,RoomId=Room.Id,Previous=Previous,Spec=Spec,
                Driver=Driver,Folder=Folder,Scope=Scope,Files=Files,Command=Command,BeforeLabel=BeforeLabel,AfterLabel=AfterLabel,
                Tree=Tree,BeforeTree=BeforeTree,AfterTree=AfterTree,Rules=Rules,Patch=Patch,PreviousPatch=PreviousPatch,
                TimeoutSeconds=TimeoutSeconds,At=DateTime.UtcNow.Ticks};
        }
    }
    public partial class Controller {
        public static string CandidateStatus(string status){
            switch(status){
                case "passed":return "通过";case "failed":return "断言失败";case "exception":return "用例异常";
                case "compile":return "编译失败";case "timeout":return "超时";case "cancelled":return "已取消";
                case "environment":return "环境故障";case "truncated":return "输出超限";case "incomplete":return "输出不完整";
                case "stale":return "已过期";case "running":return "验证中";default:return "未验证";
            }
        }
        public void SetCandidateStrict(bool value){
            EnsureIdle();
            Util.Require(State!=null&&Project!=null&&!Project.Personal,"请先打开代码项目。");
            bool original=State.CandidateStrict;State.CandidateStrict=value;
            try{Save();}catch{State.CandidateStrict=original;throw;}
            Updated();
        }
        static bool CandidatePending(Proposal p){
            return p!=null&&(p.Status=="pending"||p.Status=="incomplete");
        }
        void CandidateOwner(Message m,bool applied=false){
            Util.Require(m!=null&&Active.Messages.Contains(m)&&m.Proposal!=null,"请回到提议所属群聊。");
            Util.Require(CandidatePending(m.Proposal)||(applied&&m.Proposal.Status=="applied"),"提议已处理，请核对当前版本。");
        }
        static Proposal CandidatePrior(Room room,Proposal p){
            if(p==null||p.Baseline==null||String.IsNullOrEmpty(p.Baseline.Stamp)||String.IsNullOrEmpty(p.PreviousId))return null;
            var prior=room.Messages.FirstOrDefault(m=>m.Id==p.PreviousId&&m.Proposal!=null);
            if(prior==null)return null;
            var old=prior.Proposal;
            return old.Baseline!=null&&old.Baseline.Project==p.Baseline.Project&&old.Baseline.Stamp==p.Baseline.Stamp&&
                old.Version<p.Version&&(old.Status=="superseded"||old.Status=="discarded")?old:null;
        }
        internal bool CanComparePrevious(Message m){
            return m!=null&&Active.Messages.Contains(m)&&CandidatePrior(Active,m.Proposal)!=null;
        }
        internal string CandidateTemplate(Message m){
            var p=m.Proposal;
            if(!String.IsNullOrEmpty(p.CandidateSpec))return p.CandidateSpec;
            var linked=BoundRules(p).Where(x=>x.Spec!="").Select(x=>x.Spec).ToList();
            if(linked.Count>0)return String.Join("\r\n",linked);
            var prior=CandidatePrior(Active,p);
            if(prior!=null&&!String.IsNullOrEmpty(prior.CandidateSpec))return prior.CandidateSpec;
            var lines=new List<string>{CandidateChecks.Help};
            foreach(var part in p.Parts()){
                SourceFile source;
                if(!Project.Index.TryGetValue(part.File,out source)||!source.Text.Contains("class CalcService"))continue;
                if(source.Text.Contains("AveragePositive("))lines.AddRange(CandidateChecks.Example.Take(3));
                if(source.Text.Contains("DiscountedPrice("))lines.Add(CandidateChecks.Example[3]);
                if(source.Text.Contains("Page(")||source.Text.Contains("Page<"))lines.Add(CandidateChecks.Example[4]);
                break;
            }
            if(lines.Count==1)lines.Add("// 示例（按项目接口改写后移除行首 //）  首单折扣 | 101 分，折扣 35% | 66 | CalcService.DiscountedPrice(101,35)");
            return String.Join("\r\n",lines);
        }
        internal void EditCandidateSpec(Message m,string text){EditCandidateSpec(m,text,m.Proposal.CandidatePrevious);}
        internal void EditCandidateSpec(Message m,string text,bool previous){
            EnsureFree();CandidateOwner(m);
            var p=m.Proposal;
            text=text??"";
            if(text.Length>16000||Util.Sensitive(text)){
                // Never leave a green gate behind an unsafe or unpersistable edit.
                p.CandidateSpec="";
                throw new UserError("用例超过 16,000 字或疑似含有敏感信息，请缩短并移除凭据。");
            }
            p.CandidateSpec=text;p.CandidatePrevious=previous;
        }
        string CandidateRules(Proposal p){
            string legacy=FingerprintOf(new{State.TestCommand,State.TestTimeout,State.UseMemory,
                board=State.Board.Where(x=>x.Enabled).Select(x=>new{x.Id,x.Version,x.Title,x.Kind,x.Content}).ToArray(),
                notes=State.Memory.Where(x=>State.UseMemory&&x.Enabled).Select(x=>new{x.Id,x.Title,x.Body,x.Updated}).ToArray()});
            var room=State.Rooms.FirstOrDefault(r=>r.Messages.Any(m=>m.Proposal==p));
            var scope=room==null?null:ScopeOf(p,room);
            if(scope==null||scope.Rules==null)return legacy;
            return FingerprintOf(new{legacy,scope.Rules,scope.DecisionHash,changed=RuleChange(scope)});
        }
        static string CandidateSeal(CandidatePreview v){
            return FingerprintOf(new{v.Id,v.State.Path,room=v.Room.Id,message=v.Message.Id,v.Spec,v.Driver,v.Command,v.Folder,
                v.Scope,v.Files,v.Warning,v.BeforeLabel,v.AfterLabel,v.Block,v.TimeoutSeconds,v.Count,v.Previous,v.Tree,v.BeforeTree,
                v.AfterTree,v.Patch,v.PreviousPatch,v.Rules});
        }
        static string CandidateEvidence(CandidateReport r){
            return FingerprintOf(new{r.Id,r.Project,r.MessageId,r.RoomId,r.At,r.Spec,r.Driver,r.Command,r.Folder,r.Scope,r.Files,
                r.BeforeLabel,r.AfterLabel,r.TimeoutSeconds,r.Previous,r.Tree,r.BeforeTree,r.AfterTree,r.Patch,r.PreviousPatch,r.Rules,
                r.BeforeStatus,r.AfterStatus,r.BeforeOutput,r.AfterOutput,r.BeforeExitCode,r.AfterExitCode,r.BeforeMilliseconds,
                r.AfterMilliseconds,r.Status,r.Passed,r.Cases,r.Summary,r.StaleReason,r.RegressionPath,r.IndexAtRun,r.IndexAfterWrite});
        }
        void CheckCandidatePreview(Message m,CandidatePreview v){
            CandidateOwner(m);
            Util.Require(v!=null&&v.State==State&&v.Room==Active&&v.Message==m&&v.Proposal==m.Proposal&&
                !String.IsNullOrEmpty(v.Seal)&&v.Seal==CandidateSeal(v)&&String.IsNullOrEmpty(v.Block),
                "本次执行预览已失效，请重新核对。");
            var p=m.Proposal;
            Util.Require(p.CandidateSpec==v.Spec&&p.CandidatePrevious==v.Previous&&v.Rules==CandidateRules(p)&&
                p.Baseline!=null&&p.Baseline.Stamp==v.Tree&&v.Patch==CandidateTree.ChangeStamp(p)&&
                (!v.Previous||(v.Prior==CandidatePrior(Active,p)&&v.PreviousPatch==CandidateTree.ChangeStamp(v.Prior))),
                "文件、测试、补丁、项目规则或命令已变化，请重新预览。");
            Util.Require(CandidateRunner.Describe(p.Baseline.Files.Select(x=>x.Path).ToArray(),CandidateTree.DriverName)==v.Command,
                "执行命令已变化，请重新核对。");
        }
        internal static string ExecutionWarning(int seconds){
            return "仅在两个临时副本分别编译并运行本机 C# 代码。使用受限 Windows 容器，不授予网络能力，测试程序禁止创建子进程。"+
                "编译器可调用系统资源工具 CVTRES。单进程内存限 512 MiB，标准输出和错误输出各限 128 KiB。"+
                "会创建临时文件和容器配置，消耗 CPU 与内存，结束后清理。隔离仍有风险，只运行你信任的源码和测试。每版限时 "+seconds+" 秒。";
        }
        internal async Task<CandidatePreview> PreviewCandidate(Message m,string spec,bool previous){
            EnsureFree();CandidateOwner(m);
            var p=m.Proposal;var project=Project;
            var v=new CandidatePreview{State=State,Room=Active,Message=m,Proposal=p,Previous=previous,
                Prior=previous?CandidatePrior(Active,p):null,Spec=spec??"",TimeoutSeconds=Math.Min(180,Math.Max(10,State.TestTimeout))};
            v.AfterLabel="候选版 v"+p.Version;
            v.BeforeLabel=v.Prior==null?"本机原版 · 发起时的工作区":(v.Prior.Rejected>0?"被退回版 v":"上版提议 v")+v.Prior.Version;
            v.Warning=ExecutionWarning(v.TimeoutSeconds);
            try{
                EditCandidateSpec(m,v.Spec,previous);
                var checks=CandidateChecks.Parse(v.Spec);
                CheckRequiredCases(p,checks);
                v.Count=checks.Count;v.Driver=CandidateChecks.Driver(checks,v.Id);
                Util.Require(!previous||v.Prior!=null,"上版提议与当前基线不一致或已不可用，请改用发起时的工作区。");
                Util.Require(p.Baseline!=null,"这份早期提议没有发起时的基线，请重新发起修改。");
                Util.Require(String.IsNullOrEmpty(p.Baseline.Block),p.Baseline.Block);
                v.Patch=CandidateTree.ChangeStamp(p);v.Tree=p.Baseline.Stamp;v.Rules=CandidateRules(p);
                if(previous)v.PreviousPatch=CandidateTree.ChangeStamp(v.Prior);
                v.Folder=CandidateCopies.Folder(v.Id,project.Root);
                await Task.Run(()=>{
                    var tree=CandidateTree.Read(project,CancellationToken.None);
                    tree.RequireSame(p.Baseline);
                    var before=tree.Overlay(v.Prior);var after=tree.Overlay(p);
                    v.BeforeTree=CandidateTree.VersionStamp(before);v.AfterTree=CandidateTree.VersionStamp(after);
                    v.Files=tree.DescribeFiles(before,after);
                    v.Scope=tree.Sources.Count+" 个本地 C# 源文件（含未提交修改） · "+checks.Count+" 项必测"+
                        "。仅编译清单内的 .cs，不运行项目脚本，不载入资源、NuGet 或项目配置。"+
                        "\r\n对照目录 "+Path.Combine(v.Folder,"before",".pairdesk-run")+
                        "\r\n候选目录 "+Path.Combine(v.Folder,"after",".pairdesk-run");
                    v.Command=CandidateRunner.Describe(tree.Sources.Keys.ToArray(),CandidateTree.DriverName);
                    v.Block=CandidateRunner.Availability();
                });
                if(v.Block==""){
                    v.Seal=CandidateSeal(v);
                    CheckCandidatePreview(m,v);
                }
            }catch(Exception ex){v.Seal="";v.Block=Util.Message(ex);}
            return v;
        }
        public string CandidateBlock(Proposal p,bool files=false){
            if(p==null||p.Candidate==null)return "未验证候选改动，请先运行必测用例。";
            var r=p.Candidate;
            try{
                if(!String.IsNullOrEmpty(r.StaleReason))return "验证已过期。"+r.StaleReason;
                var room=State.Rooms.FirstOrDefault(x=>x.Id==r.RoomId);
                if(r.Project!=Project.Root||room==null||!room.Messages.Any(m=>m.Id==r.MessageId&&m.Proposal==p)||
                    p.Baseline==null||p.Baseline.Project!=r.Project||p.Baseline.Stamp!=r.Tree||CandidateTree.Stamp(p.Baseline.Files)!=r.Tree)
                    return "验证已过期，所属项目、群聊或基线已变化。";
                if(p.CandidateSpec!=r.Spec||p.CandidatePrevious!=r.Previous)return "验证已过期，测试内容或对照版本已变化。";
                if(CandidateRules(p)!=r.Rules)return "验证已过期，项目约定、决定、测试命令或超时设置已变化。";
                CheckRequiredCases(p,CandidateChecks.Parse(r.Spec));
                var prior=r.Previous?CandidatePrior(room,p):null;
                if(CandidateTree.ChangeStamp(p)!=r.Patch||(r.Previous&&(prior==null||CandidateTree.ChangeStamp(prior)!=r.PreviousPatch)))
                    return "验证已过期，当前补丁或对照版本已变化。";
                if(r.Status=="running")return "正在验证，请等待结果。";
                if(r.Evidence==""||r.Evidence!=CandidateEvidence(r)||
                    r.Command!=CandidateRunner.Describe(p.Baseline.Files.Select(x=>x.Path).ToArray(),CandidateTree.DriverName)||
                    r.Driver!=CandidateChecks.Driver(CandidateChecks.Parse(r.Spec),r.Id))
                    return "验证已过期，执行命令、测试驱动或结果记录已变化。";
                string actual=files?CandidateTree.Read(Project,CancellationToken.None).Baseline.Stamp:CandidateTree.IndexStamp(Project);
                // The workspace's periodic index may already have lagged the disk when
                // the real snapshot was taken. Never let it overrule a fresh disk check.
                bool applied=p.Status=="applied";
                if(actual!=(applied?r.AfterTree:r.Tree)&&(files||actual!=(applied?r.IndexAfterWrite:r.IndexAtRun)))
                    return "验证已过期，C# 文件内容或清单已变化。";
                if(files&&!String.IsNullOrEmpty(r.RegressionPath)&&!RegressionMatches(r))
                    return "验证已过期，已保留的回归用例发生变化。";
                if(!r.Passed||r.Status!="passed"||r.AfterStatus!="passed"||r.AfterExitCode!=0||
                    (r.BeforeStatus!="passed"&&r.BeforeStatus!="failed")||r.Cases.Count==0||
                    r.Cases.Any(x=>!x.AfterPassed||x.After!=x.Expected||(x.Outcome!="修复"&&x.Outcome!="持续通过")))
                    return "必测项有失败或未验证。"+r.Summary;
                return "";
            }catch(Exception ex){return "验证已过期，无法核验原记录。"+Util.Message(ex);}
        }
#if TESTS
        // Only test fixtures without a model turn can establish their own initial stamp.
        internal async Task CaptureCandidateBaseline(Proposal p){
            var workspace=Project;
            p.Baseline=await Task.Run(()=>CandidateTree.Capture(workspace,
                p.Parts().Select(x=>new Attachment{Path=x.File,Hash=x.BeforeHash}).ToList(),CancellationToken.None));
        }
#endif
    }
}
