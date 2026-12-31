using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace PairDesk {
    // This one-use allowance is held by the bound worker only. Checkpoints record
    // past activity and never contain an authority to make another request.
    internal sealed class TaskAllowance {
        internal ProjectTask Task;
        internal string Team,Credentials,Policy,Selection,Sharing;
        internal int Remaining;
        internal bool Automatic;
    }
    public partial class Controller {
        const int AutoRounds=2;
        TaskAllowance allowance;
        internal static string AutoAllowance(List<Agent> team){
            return "\n含首轮最多 "+(team.Count*(1+AutoRounds))+" 次调用。每次修订由原班助手重新复核，按实际用量另计。";
        }
        internal ProjectPlan WithAutomatic(ProjectPlan old,bool value){
            Util.Require(old!=null&&old.State==State&&old.Used==0&&!old.ReadOnly&&old.Stamp==ProjectStamp(old),
                "预览已经变化，请重新核对。");
            var fresh=PreviewProject(old.Goal,false,old.Shared,old.Choices,old.Files,value,old.DecisionId,old.ResumeId,old.StepId);
            return fresh;
        }
        string TaskPolicy(){
            return FingerprintOf(new{State.RunTokenBudget,Settings.DailyCny,Settings.DailyUsd,Settings.Timeout,Settings.Streaming,State.CandidateStrict});
        }
        static string MaterialPaths(List<Attachment> files){
            return FingerprintOf(files.Select(f=>new{f.Path,f.First,f.Last,f.Hash}).ToArray());
        }
        static string SharingStamp(ChangeScope scope){
            return FingerprintOf(new{scope.BoardIds,scope.MemoryIds,scope.BoardHash,scope.MemoryHash,scope.Rules,
                scope.DecisionId,scope.DecisionHash,scope.FullBoard,scope.Level});
        }
        void CheckAllowance(Message request,List<Agent> agents,List<Attachment> files){
            if(allowance==null)return;
            var task=allowance.Task;
            Util.Require(State==Owner.State&&TaskRoom(task)==Active&&IsTaskRequest(task,request)&&
                !task.Checkpoint.Paused&&!task.Checkpoint.Stopped&&allowance.Remaining>0,
                "本次任务已暂停或调用额度已用完。");
            var current=ProjectTeam(task.ReadOnly);
            Util.Require(ReviewAgentHash(current)==allowance.Team&&ReviewAgentHash(agents)==allowance.Team&&
                ReviewCredentialHash(current)==allowance.Credentials&&ReviewCredentialHash(agents)==allowance.Credentials&&
                TaskPolicy()==allowance.Policy&&MaterialPaths(files)==allowance.Selection&&
                SharingStamp(request.ChangeScope)==allowance.Sharing&&!ScopeChanges(request.ChangeScope,Active).Any(),
                "连接、权限、预算、规则或材料范围已变化，已停止自动处理。");
        }
        static readonly Regex ProductRisk=new Regex(@"(?:待决定|需(?:要)?(?:用户|产品|业务)(?:方)?(?:确认|选择|决定|裁决)|业务歧义|产品选择|需求不明确|扩大范围|请求授权|变更预算|调整权限|新增文件|删除文件|发送凭据|先登录|执行命令|远程发布|需要密钥|替换终审|跳过测试)",RegexOptions.CultureInvariant);
        static string TechnicalLines(string text,IEnumerable<string> sources){
            if(String.IsNullOrWhiteSpace(text)||Util.Sensitive(text)||ProductRisk.IsMatch(text))return "";
            var useful=new List<string>();
            foreach(var raw in text.Split('\n')){
                var line=raw.Trim();if(line.Length>1700)continue;
                var pieces=line.Split('|').Select(s=>s.Trim()).ToArray();
                if(pieces.Length==4&&pieces[0]=="技术异议"&&pieces.Skip(1).All(s=>s.Length>=2&&s.Length<=350&&!s.Any(Char.IsControl)))
                    useful.Add(String.Join(" | ",pieces));
                else if(line.StartsWith("反例",StringComparison.Ordinal)&&CandidateSuggestion.Parse(line,"复核",sources)!=null)
                    useful.Add(line);
            }
            return String.Join("\n",useful.Distinct().Take(8));
        }
        bool TechnicalIssue(Message candidate,List<Attachment> files,out string failure,out int blockers){
            failure="";blockers=0;
            var p=candidate.Proposal;
            if(p==null||p.Status!="pending"||p.Reviewed!=p.Need||p.Rejected<1||p.Rejected+p.Approved!=p.Reviewed)return false;
            var reviews=Active.Messages.Where(x=>x.Kind=="review"&&x.Request==candidate.Request).ToList();
            if(reviews.Count!=p.Need||reviews.Select(x=>x.Sender).Distinct().Count()!=p.Need)return false;
            var items=new HashSet<string>(StringComparer.Ordinal);
            foreach(var review in reviews){
                if(ProductRisk.IsMatch(review.Text))return false;
                if(Util.ReviewVerdict(review.Text)=="approve")continue;
                if(Util.ReviewVerdict(review.Text)!="reject")return false;
                var data=TechnicalLines(review.Text,files.Select(f=>f.Text));
                if(data=="")return false;
                foreach(string line in data.Split('\n'))items.Add(line);
            }
            blockers=items.Count;
            failure=FingerprintOf(items.OrderBy(s=>s,StringComparer.Ordinal).ToArray());
            return blockers>0;
        }
        async Task RunAuthorized(ProjectTask task,ProjectPlan plan,CancellationToken token){
            var room=Active;var cp=task.Checkpoint;
            using(var session=CancellationTokenSource.CreateLinkedTokenSource(token)){
                Running=session;
                allowance=new TaskAllowance{Task=task,Automatic=plan.AutoRevise,Team=ReviewAgentHash(plan.Agents),
                    Credentials=ReviewCredentialHash(plan.Agents),Policy=TaskPolicy(),Selection=MaterialPaths(plan.Files),
                    Sharing=SharingStamp(plan.Request.ChangeScope),Remaining=plan.Agents.Count*(plan.AutoRevise?1+AutoRounds:1)};
                cp.Paused=cp.Stopped=cp.Unknown=false;cp.Operation=Util.Id();cp.Request=plan.Request.Id;
                cp.Fingerprint=FingerprintOf(new{allowance.Team,allowance.Selection,allowance.Sharing,allowance.Policy});
                try{
                    Mark(task,"starting","已确认本次材料和分工。",null,false);
                    var candidate=await Exchange(plan.Request,new Room(),plan.Agents,plan.Files,plan.ReadOnly?0:2,1,"",session);
                    int revisions=0;
                    while(true){
                        session.Token.ThrowIfCancellationRequested();
                        if(PendingDecision(task)!=null||cp.Stage=="attention")return;
                        if(candidate==null){
                            bool failed=room.Messages.Any(x=>x.Request==cp.Request&&x.Kind=="error");
                            Mark(task,failed?"attention":task.ReadOnly?"answered":"nochange",
                                failed?"调用未完成，请先查看具体原因。":task.ReadOnly?"已收到只读答复。":"主笔未提出可用的新修改。");
                            return;
                        }
                        var p=candidate.Proposal;
                        if(p.Status!="pending"||p.Reviewed!=p.Need){
                            Mark(task,"attention","复核未完成，请查看缺少的意见。",candidate);return;
                        }
                        if(p.Rejected==0&&p.FinalReady){
                            Mark(task,"candidate","第 "+p.Version+" 版已完成静态复核，等待独立验证和采用。",candidate);return;
                        }
                        string failure;int blockers;
                        if(!plan.AutoRevise||!TechnicalIssue(candidate,plan.Files,out failure,out blockers)){
                            Mark(task,"attention",plan.AutoRevise?"异议缺少明确的技术依据或涉及业务选择，已停止自动修订。":"等待按意见修订。",candidate);return;
                        }
                        cp.Repeated=cp.LastFailure==failure?cp.Repeated+1:1;
                        cp.NoProgress=cp.LastBlockers==0||blockers<cp.LastBlockers?1:cp.NoProgress+1;
                        cp.LastBlockers=blockers;cp.LastFailure=failure;
                        if(cp.NoProgress>=3||cp.Repeated>=3||revisions>=AutoRounds||allowance.Remaining<plan.Agents.Count){
                            cp.Paused=true;
                            Mark(task,"paused",cp.NoProgress>=3||cp.Repeated>=3?
                                "连续三次复核仍有相同或未减少的阻断项。已尝试按反例调整策略，请补充约束或核对业务预期。":
                                "已达到本次授权的修订上限。保留最新版本，请检查剩余异议。",candidate);return;
                        }
                        bool alternate=cp.Repeated>=2||cp.NoProgress>=2;
                        Mark(task,"revising",alternate?"相同问题再次出现，改从最小反例和边界条件定位。":"复核给出了具体反例，正在退回主笔修订。",candidate);
                        Progress=alternate?"正在换一种方法检查反例":"正在按技术异议自动修订";ProgressChanged();
                        var draft=await PrepareRevision(candidate);
                        session.Token.ThrowIfCancellationRequested();
                        Util.Require(draft.Warnings.Count==0&&draft.Files.All(f=>f.Current!=null&&f.Selected&&!f.Reselect)&&
                            TaskProposal(task)==candidate&&p.Status=="pending","范围、原始资料或修订草稿已变化，请重新核对。");
                        draft.TechnicalOnly=true;
                        draft.Text="原任务  "+plan.Goal+"\n仅在已选原文内修复技术异议，保留已确认约定和测试预期。"+
                            (alternate?"不要重复先前方案。先按最小反例追踪各个分支，从边界条件重新设计本次改动。":"请按反例检查并给出完整最小替换。");
                        var revision=PreviewRevision(draft);
                        CheckAllowance(revision.Request,revision.Agents,revision.Files);
                        Util.Require(State.RunTokenBudget==0||runTokensSpent<State.RunTokenBudget,"本次累计用量已达预算，停止修订。");
                        revisions++;cp.Revisions++;
                        candidate=await DispatchRevision(revision,true,null,session);
                    }
                }catch(OperationCanceledException){
                    if(!cp.Paused&&!cp.Stopped)cp.Stopped=true;
                    Mark(task,cp.Paused?"paused":"stopped",cp.Unknown?"已停止，未采用迟到的答复。上次请求可能已计费。":"已停止，保留已有成果。");
                }catch(Exception ex){
                    cp.Paused=true;Mark(task,"paused",Util.Message(ex));
                }finally{
                    allowance=null;Running=null;CurrentRound=null;ActiveAgent=Progress=ProgressNote="";Save();Updated();
                }
            }
        }
    }
}
