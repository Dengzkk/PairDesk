using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace PairDesk {
    public partial class Controller {
        internal void RestoreReviews(){
            if(State.Reviews==null)State.Reviews=new List<ReviewReport>();
            foreach(var report in State.Reviews.Where(r=>r.Status=="running")){
                report.Status="incomplete";report.Error="上次审查已中断，未自动重试。";
                foreach(var step in report.Turns.Where(t=>String.IsNullOrEmpty(t.Verdict))){
                    step.Verdict="stopped";step.Status="已中断";
                }
            }
        }
        public void MarkIssue(ReviewReport report,ReviewIssue issue,bool handled){
            Util.Require(report!=null&&State.Reviews.Contains(report)&&report.Status!="running"&&report.Issues.Contains(issue),
                "请先等待审查结束，再处理本项目的问题。");
            bool before=issue.Handled;issue.Handled=handled;
            try{Save();}catch{issue.Handled=before;throw;}
            Updated();
        }
        public async Task<ReviewReport> RunReview(ReviewPreview preview,bool confirmed){
            Util.Require(confirmed,"请先核对接收人、选区、共享材料和预算，再确认独立审查。");
            Util.Require(preview!=null,"请重新预览本次审查。");
            Util.Require(String.IsNullOrEmpty(preview.Error),preview.Error);
            var intent=preview.Intent;
            Util.Require(intent!=null&&intent.State==State&&intent.DisplayHash==ReviewDisplayHash(preview)&&
                intent.OptionsHash==HashReviewData(intent.Original),"发送范围或预览内容已变化，请重新预览。");
            var room=State.Rooms.FirstOrDefault(r=>r.Id==intent.Snapshot.RoomId);
            Util.Require(room!=null&&(intent.Existing!=null||room==Active),"发起群已变化，请从当前群重新预览。");
            if(intent.Existing!=null)
                Util.Require(State.Reviews.Contains(intent.Existing)&&intent.PriorHash==HashReviewData(intent.Existing),
                    "原报告已更新，请重新核对本次调用。");
            Util.Require(RoomState(room).Running==null,"该群已有运行中的任务，请等它完成或先停止。");
            Util.Require(ActiveCount<Settings.MaxParallel,"已达到同时运行的群聊上限。");
            Util.Require(Interlocked.Exchange(ref intent.Used,1)==0,"本次预览已确认过，不能重复调用。");
            // Start from exactly the room that prepared this intent. As in Ask, the bound
            // controller owns the cancellation source, partial output and progress of this run.
            var bound=room==Active?Bind():new Controller(Owner,room);
            return await bound.PerformReview(preview,intent);
        }
        List<ReviewPart> VerifyReview(ReviewIntent intent,GitScan scan,ReviewPreview view,List<Agent> team){
            string changed=ReviewChanges(intent.Snapshot,scan);
            Util.Require(changed=="",changed);
            var settings=intent.Snapshot;
            Util.Require(settings.RoundLimit<=Active.DiscussionRounds&&settings.CallLimit<=Active.DiscussionBudget&&
                settings.TokenLimit==SmallerTokenLimit(settings.TokenLimit,State.RunTokenBudget),
                "审查预算或调用上限已变化，请重新预览。");
            var current=new ReviewReport{BoardIds=settings.BoardIds,MemoryIds=settings.MemoryIds};
            var parts=ReviewParts(scan,settings.Options(),current);
            var body=ReviewBody(settings,parts,ReviewBoard(current),ReviewMemory(current),intent.Existing,intent.Disputes);
            Util.Require(view.Payload==body&&ReviewDisplayHash(view)==intent.DisplayHash,"选区或外发内容已变化，请重新预览。");
            var agents=ReviewAgents(settings.AgentIds,true);
            Util.Require(ReviewCredentialHash(agents)==intent.CredentialsHash,"助手连接配置已变化，请重新预览。");
            team.AddRange(agents.Where(a=>intent.Retry==null||a.Id==intent.Retry.AgentId));
            var checkedView=new ReviewPreview{Id=view.Id,Action=view.Action,Payload=body};
            ReviewBudget(checkedView,settings,team);
            Util.Require(ReviewDisplayHash(checkedView)==intent.DisplayHash,"接收助手或预算已变化，请重新预览。");
            return parts;
        }
        static void FinishReview(ReviewReport report){
            var turns=report.Latest();
            if(turns.All(t=>t.Verdict=="failed")){
                report.Status="failed";
                report.Error="复核者均未完成请求，请核对下方原因。";
                return;
            }
            var missing=new List<string>();
            if(turns.Count!=report.AgentIds.Count||turns.Any(t=>!t.Valid()))missing.Add("部分回复缺失或需要人工判断");
            if(turns.Any(t=>t.Verdict=="abstain"))missing.Add("有复核者弃权");
            if(report.Uncovered.Count>0)missing.Add("本次有未覆盖内容");
            if(report.Issues.Any(i=>i.LocationError!=""))missing.Add("有定位需要人工核对");
            report.Error=String.Join("，",missing);report.Status=missing.Count==0?"complete":"incomplete";
        }
        static void StoppedTurns(IEnumerable<ReviewTurn> turns){
            foreach(var t in turns.Where(t=>String.IsNullOrEmpty(t.Verdict))){
                t.Verdict="stopped";t.Status=t.Status=="排队中"?"已跳过":"已停止";
            }
        }
        static void SetReviewStale(ReviewReport report,string message){
            if(String.IsNullOrEmpty(message))return;
            report.Stale=true;report.StaleReason=message;
        }
        async Task<ReviewReport> PerformReview(ReviewPreview view,ReviewIntent intent){
            var elapsed=Stopwatch.StartNew();
            var original=intent.Snapshot;
            var project=Project;
            var report=intent.Existing??Util.Json.Deserialize<ReviewReport>(Util.Json.Serialize(original));
            bool start=intent.Existing==null,admitted=false;
            long finished=report.Finished;
            string previousStatus=report.Status,previousError=report.Error;
            var turns=view.Recipients.Select(a=>new ReviewTurn{AgentId=a.AgentId,Name=a.Name,
                Model=a.Model,Provider=a.Provider,Round=intent.Round,Final=a.Final,Disputes=intent.Disputes.ToList(),
                Currency=a.Currency,Cli=a.Cli}).ToList();
            var cts=Running=new CancellationTokenSource();
            var token=cts.Token;
            budgetRun=cts;runTokensSpent=original.UsedTokens;
            CurrentRound=turns.Cast<RoundMember>().ToList();
            StartTime=DateTime.UtcNow;Progress="正在核对 Git 版本与共享范围";
            if(start){report.At=StartTime.Ticks;State.Reviews.Insert(0,report);}
            report.Status="running";report.Error="";report.Finished=0;
            try{
                Save();Updated();ProgressChanged();
                var scan=await Task.Run(()=>GitReview.Scan(project,token),token);
                token.ThrowIfCancellationRequested();
                var team=new List<Agent>();
                var parts=VerifyReview(intent,scan,view,team);
                // The original view is owned by WPF. Do not consult mutable UI data again
                // after admission, even if it is reused by a later selection or navigation.
                string body=view.Payload;
                var systems=view.Recipients.Select(a=>a.System).ToArray();
                report.Round=intent.Round;report.Turns.AddRange(turns);admitted=true;
                Active.Log(intent.Action=="retry"?"单独重试复核":intent.Action=="challenge"?"挑战当前方案":"独立审查",
                    report.Files.Count+" 个文件 · "+String.Join("、",team.Select(a=>a.Name))+" · 仅静态复核");
                for(int n=0;n<team.Count;n++){
                    token.ThrowIfCancellationRequested();
                    if(n>0){
                        Progress="正在核对下一位复核者的发送范围";ProgressChanged();
                        scan=await Task.Run(()=>GitReview.Scan(project,token),token);
                        token.ThrowIfCancellationRequested();
                        string delta=ReviewChanges(original,scan);
                        if(delta!=""){SetReviewStale(report,delta);throw new UserError(delta);}
                        Util.Require(ReviewCredentialHash(ReviewAgents(original.AgentIds,true))==intent.CredentialsHash,
                            "助手连接配置已变化，未继续调用。");
                    }
                    var turn=turns[n];var agent=team[n];
                    Util.Require(original.TokenLimit==0||report.UsedTokens<original.TokenLimit,
                        "已达到本轮 token 预算，未继续调用。请在重新审查时缩小范围或调整预算。");
                    Util.Require(report.Calls<original.CallLimit,"审查调用次数已达上限。");
                    turn.Status="复核中";ActiveAgent=agent.Id;StartTime=DateTime.UtcNow;
                    Progress=agent.Name+" · 独立复核 "+(n+1)+" / "+team.Count+" · 第 "+intent.Round+" 轮";
                    token.ThrowIfCancellationRequested();
                    report.Calls++;Save();ProgressChanged();Updated();
                    var watch=Stopwatch.StartNew();
                    var usage=new UsageEntry{ReviewId=report.Id};
                    try{
                        var answer=await InvokeMember(agent,systems[n],body,original.Level,
                            intent.Round>1?"分歧复核":"Git 审查",token,usage);
                        token.ThrowIfCancellationRequested();
                        turn.Tokens=usage.Tokens;turn.Cost=usage.Cost;turn.Model=usage.Model;
                        report.UsedTokens=runTokensSpent;
                        ReviewProtocol.Read(report,turn,parts,answer.Text);
                    }catch(OperationCanceledException){throw;}
                    catch(Exception ex){
                        turn.Verdict="failed";turn.Status="失败";turn.Error=Util.Message(ex);
                    }finally{
                        if(!usage.Admitted)report.Calls--;
                        turn.Milliseconds=watch.ElapsedMilliseconds;ActiveAgent="";
                    }
                    Active.Log("独立复核 · "+agent.Name,turn.Status+(turn.Error==""?"":" · "+turn.Error),
                        turn.Valid()?"info":"error");
                    Save();Updated();
                }
                try{
                    var latest=await Task.Run(()=>GitReview.Scan(project,token),token);
                    token.ThrowIfCancellationRequested();
                    SetReviewStale(report,ReviewChanges(original,latest));
                }catch(OperationCanceledException){throw;}
                catch(Exception ex){SetReviewStale(report,"当前版本无法核对。"+Util.Message(ex));}
                FinishReview(report);
                return report;
            }catch(OperationCanceledException){
                if(!admitted&&start)report.Turns.AddRange(turns);
                report.Status="cancelled";report.Error="已取消，保留已收到的复核结果。";
                return report;
            }catch(Exception ex){
                if(!admitted){
                    if(start)State.Reviews.Remove(report);
                    else{report.Status=previousStatus;report.Error=previousError;report.Finished=finished;}
                    throw new UserError(Util.Message(ex));
                }
                report.Status="incomplete";report.Error=Util.Message(ex);
                return report;
            }finally{
                StoppedTurns(turns);
                if(admitted||report.Status=="cancelled"){
                    report.Finished=DateTime.UtcNow.Ticks;report.Milliseconds+=elapsed.ElapsedMilliseconds;
                    Active.Log("Git 审查 · "+report.Heading(),report.Files.Count+" 个文件 · "+report.Issues.Count+
                        " 个问题 · 仅静态复核","info");
                }
                CurrentRound=null;Progress=ProgressNote=ActiveAgent="";Running=null;cts.Dispose();Save();Updated();
            }
        }
    }
}
