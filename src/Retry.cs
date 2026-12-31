using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace PairDesk {
    // References only. Never save the credential, the original request body or the source text.
    public sealed class RetryInfo {
        public int Mode,Level;
        public string AgentId,Stage,Connection,NotesHash,BoardHash,PayloadHash;
        public List<string> Recent,Earlier;
        public List<Attachment> Selections;
    }
    public partial class Controller {
        // An interrupted request may already have been billed. Store references for an
        // explicit, single-recipient retry only. No prior reviewer response is included.
        void KeepStoppedReviews(Message request,Proposal plan,List<Agent> agents,List<Attachment> files,Room history,int level){
            foreach(var member in request.Round.Skip(1).Where(x=>x.ReplyId==null)){
                var agent=agents.First(a=>a.Id==member.AgentId);
                bool queued=member.Status=="排队中";
                string payload=TurnPayload(request,history,files,new List<string>(),plan,level,"review");
                var note=new Message{Kind="error",Sender="system",Name=member.Name,Request=request.Id,
                    Text=member.Name+(queued?" · 已停止，尚未发出这次复核。":" · 复核已停止。上次请求可能已计费，未采纳迟到的回复。"),
                    Retry=Ticket(agent,"review",2,level,history,files,new List<string>(),payload)};
                Active.Messages.Add(note);member.ReplyId=note.Id;member.Status="待复核";
            }
        }
        static string Destination(Agent agent){
            return Util.Digest(Util.Json.Serialize(new {agent.Provider,agent.Endpoint,agent.Model,agent.Role}));
        }
        RetryInfo Ticket(Agent agent,string stage,int mode,int level,Room history,List<Attachment> files,List<string> earlier,string payload=null){
            return new RetryInfo{Mode=mode,Level=level,AgentId=agent.Id,Stage=stage,
                Connection=Destination(agent),NotesHash=Util.Digest(Util.Json.Serialize(SharedNotes())),BoardHash=Util.Digest(Util.Json.Serialize(BoardContext())),
                Recent=Clients.Recent(history,level).Select(m=>m.Id).ToList(),Earlier=Clients.IndependentStage(stage)?new List<string>():earlier.ToList(),
                PayloadHash=payload==null?null:Util.Digest(payload),Selections=SelectionRefs(files)};
        }
        internal Agent RetryAgent(RetryInfo retry){
            Util.Require(retry!=null,"此项没有待重试的请求。");
            var agent=Members().FirstOrDefault(a=>a.Id==retry.AgentId);
            Util.Require(agent!=null&&Destination(agent)==retry.Connection,"原助手、模型、地址或职责已变化，请重新编辑消息。");
            Util.Require(Util.Digest(Util.Json.Serialize(SharedNotes()))==retry.NotesHash,"共享记忆已变化，请重新编辑消息。");
            Util.Require((retry.BoardHash==null&&BoardContext()==null)||retry.BoardHash==Util.Digest(Util.Json.Serialize(BoardContext())),"共享黑板已变化，请重新编辑消息。");
            if(retry.Stage=="propose")Util.Require(agent.CanModify&&!agent.FinalApprover,"主笔权限已变化，请重新发起修改。");
            if(retry.Stage=="review"||retry.Stage=="reviewChat"||retry.Stage=="check")Util.Require(agent.CanReview,"该成员已无复核权限。");
            if(retry.Stage=="draft"||retry.Stage=="revise")Util.Require(agent.CanPropose,"该成员已无提案权限。");
            agent.Validate(true);return agent;
        }
        List<Attachment> RetryFiles(RetryInfo retry,Workspace workspace=null){
            workspace=workspace??Project;
            var files=new List<Attachment>();
            foreach(var f in retry.Selections){
                var src=workspace.Read(f.Path,retry.Mode==2);
                Util.Require(src.Hash==f.Hash,"原附件已变化，请重新选择并发送。");
                files.Add(new Attachment{Path=f.Path,Hash=f.Hash,First=f.First,Last=f.Last,Text=src.Range(f.First,f.Last)});
            }
            return files;
        }
        static object DiscussionContext(Discussion session,string stage){
            int n=session.Rounds.Count;
            return new {round=n,stage=stage,candidate=stage=="check"?session.Rounds.Last().Candidate():null,
                previous=n==1?null:session.Rounds[n-2].Feedback()};
        }
        Room RetryHistory(RetryInfo info){
            var history=new Room{Messages=info.Recent.Select(id=>Active.Messages.FirstOrDefault(m=>m.Id==id)).ToList()};
            Util.Require(history.Messages.All(m=>m!=null),"原对话记录不完整，请重新发送。");return history;
        }
        string RetryPayload(RetryInfo info,Message request,Room history,List<Attachment> files,Proposal plan,object context){
            var earlier=Clients.IndependentStage(info.Stage)?new List<Message>():
                info.Earlier.Select(id=>Active.Messages.FirstOrDefault(m=>m.Request==request.Id&&m.Id==id)).ToList();
            Util.Require(earlier.All(m=>m!=null),"同轮消息已变化，请重新发送。");
            string prompt=TurnPayload(request,history,files,earlier.Select(m=>m.Name+"  "+m.Text).ToList(),plan,info.Level,info.Stage,context);
            Util.Require(String.IsNullOrEmpty(info.PayloadHash)||info.PayloadHash==Util.Digest(prompt),"原选区、引用或提议已变化，请重新核对后发送。");
            return prompt;
        }
        async Task<Answer> Recall(Agent agent,RetryInfo info,Message request,Room history,List<Attachment> files,Proposal plan,object context){
            string prompt=RetryPayload(info,request,history,files,plan,context);
            string system=Clients.SystemPrompt(agent,info.Mode,info.Level,info.Stage,files.Count);
            return await InvokeMember(agent,system,prompt,info.Level,info.Mode==Discussion.Mode?"discussion":info.Stage,Running.Token);
        }
        public async Task RetryOne(Message failure){
            if(boundRoom==null){await Bind().RetryOne(failure);return;}
            EnsureFree();var room=Active;
            Util.Require(room.Messages.Contains(failure)&&failure.Kind=="error"&&failure.Retry!=null,"这条消息不属于当前群或已经重试成功。");
            var info=failure.Retry;var agent=RetryAgent(info);
            var request=room.Messages.FirstOrDefault(m=>m.Id==failure.Request&&(m.Sender=="user"||m.ChangeScope!=null));
            Util.Require(request!=null&&request.Round!=null,"找不到原提问。");
            if(request.ChangeScope!=null){
                string changed=ScopeChanges(request.ChangeScope,room).FirstOrDefault();
                Util.Require(changed==null,changed+"，请重新发起修改。");
            }
            var member=request.Round.FirstOrDefault(m=>m.AgentId==agent.Id&&m.ReplyId==failure.Id);
            Util.Require(member!=null&&(member.Status=="失败"||member.Status=="待复核"),"该成员已经处理。");
            var files=RetryFiles(info);var history=RetryHistory(info);
            var related=room.Messages.FirstOrDefault(m=>m.Request==request.Id&&m.Proposal!=null);
            var plan=related==null?null:related.Proposal;
            bool review=info.Stage=="review",lead=info.Stage=="propose";
            if(review)Util.Require(plan!=null&&plan.Status=="incomplete"&&plan.Reviewed<plan.Need,"原提议已处理或已经复核完毕。");
            if(lead){
                Util.Require(plan==null,"已经有一份提议，请先核对。");
                Util.Require(CurrentAuthorRetry(room,request),"已有新的处理结果，请回到任务查看最新版。");
            }
            var team=Members();
            var reviewers=request.Round.Skip(1).Select(t=>team.FirstOrDefault(a=>a.Id==t.AgentId&&a.CanReview)).Where(a=>a!=null).ToList();
            if(lead)Util.Require(reviewers.Count==request.Round.Count-1&&RequiredFinals(room).All(a=>reviewers.Contains(a)),
                "复核人或终审权限已变化，请重新发起修改。");
            Running=new CancellationTokenSource();
            CurrentRound=request.Round;member.Status=review?"复核中":lead?"拟改中":"回复中";
            try{
                var projectTask=State.ProjectTasks.FirstOrDefault(t=>t.RoomId==room.Id);
                if(projectTask!=null){
                    var workspace=Project;var token=Running.Token;
                    await Task.Run(()=>ProjectScope.CheckReuse(workspace,projectTask,files,token),token);
                    token.ThrowIfCancellationRequested();
                }
                BeginTeamCall(agent,"单独重试");
                var answer=await Recall(agent,info,request,history,files,plan,null);
                var msg=new Message{Sender=agent.Id,Name=agent.Name,Color=agent.Color,Text=answer.Text,Model=answer.Model,Request=request.Id,Tokens=answer.Tokens};
                if(review){
                    msg.Kind="review";plan.AddReview(agent.Name,answer.Text,agent.FinalApprover,agent.Id);
                    if(plan.Reviewed==plan.Need)plan.Status="pending";
                }else if(lead){
                    plan=ParseProposal(files,answer.Text,agent.Name,request.Round.Count-1);
                    RegisterProposal(request,msg,plan,reviewers);
                }
                room.Messages.Add(msg);
                member.Status=review?"已复核":lead?(msg.Proposal==null?"无改动":"已提议"):"已回复";member.ReplyId=msg.Id;
                failure.Retry=null;failure.Kind="notice";failure.Text=agent.Name+" · 已单独重试成功。";
                if(projectTask!=null&&IsTaskRequest(projectTask,request)){
                    var cp=projectTask.Checkpoint;
                    cp.Paused=cp.Stopped=cp.Unknown=false;
                    Mark(projectTask,"ready",agent.Name+" 的单独重试已完成。",msg.Proposal==null?related:msg,false);
                    if(lead||review)ReadDecision(projectTask,request,answer.Text,agent.Name,lead,plan);
                }
                if(lead&&msg.Proposal!=null)foreach(var other in request.Round.Skip(1)){
                    var reviewer=Members().FirstOrDefault(a=>a.Id==other.AgentId);
                    if(reviewer==null)continue;
                    var needed=new Message{Kind="error",Name=reviewer.Name,Sender="system",Request=request.Id,
                        Text=reviewer.Name+" · 等待补充复核。",Retry=Ticket(reviewer,"review",2,info.Level,history,files,new List<string>(),
                            TurnPayload(request,history,files,new List<string>(),plan,info.Level,"review"))};
                    room.Messages.Add(needed);other.Status="待复核";other.ReplyId=needed.Id;
                }
                room.Log("重试成功",agent.Name,"success");
            }catch(Exception ex){
                member.Status="失败";failure.Text=agent.Name+" · "+Util.Message(ex);
                room.Log("重试未完成",failure.Text,"error");
            }finally{EndTeamCall();}
        }
        public async Task RetryDiscussion(Message report,DiscussionTurn turn){
            if(boundRoom==null){await Bind().RetryDiscussion(report,turn);return;}
            EnsureFree();var d=report.Discussion;
            Util.Require(Active.Messages.Contains(report)&&d!=null&&d.Rounds.Count>0&&d.Rounds.Last().Turns.Contains(turn)
                &&turn.Retry!=null&&!d.Adopted,"找不到可恢复的讨论请求。");
            Util.Require(d.Calls<d.CallLimit,"本次讨论已用完预算。可选择「继续讨论」并核对新预算。");
            var info=turn.Retry;var agent=RetryAgent(info);
            var files=RetryFiles(info);var history=RetryHistory(info);
            var request=Active.Messages.First(m=>m.Id==report.Request);
            var round=d.Rounds.Last();bool lead=turn==round.Turns[0];
            Running=new CancellationTokenSource();
            CurrentRound=round.Turns.Cast<RoundMember>().ToList();
            d.Calls++;turn.Status=lead?"拟案中":"复核中";d.Outcome="running";
            try{
                BeginTeamCall(agent,"单独重试 · "+d.Calls+" / "+d.CallLimit);Save();Updated();
                var answer=await Recall(agent,info,request,history,files,null,DiscussionContext(d,info.Stage));
                Discussion.ReadAnswer(turn,answer.Text,lead);
                turn.Tokens=answer.Tokens;turn.Model=answer.Model;
                if(turn.Position!="invalid")turn.Retry=null;
                if(lead&&turn.Position=="plan")foreach(var other in round.Turns.Skip(1)){
                    var reviewer=Members().FirstOrDefault(a=>a.Id==other.AgentId);
                    if(reviewer==null)continue;
                    other.Retry=Ticket(reviewer,"check",Discussion.Mode,info.Level,history,files,new List<string>());
                    other.Position="waiting";other.Status="待复核";
                }
            }catch(Exception ex){
                turn.Position="failed";turn.Status="失败";turn.Issue=Util.Message(ex);
            }finally{
                d.Outcome=round.Unanimous()?"agreed":round.Turns.Any(t=>t.Position=="failed")?"failed":
                    round.Turns.Any(t=>t.Position=="invalid")?"invalid":round.Turns.Any(t=>t.Position=="waiting"||t.Position=="")?"waiting":"revised";
                report.Text=d.Summary();EndTeamCall();
            }
        }
        Proposal ParseProposal(List<Attachment> files,string text,string author,int need){
            var sources=files.Select(f=>Project.Read(f.Path,true)).ToList();
            for(int i=0;i<files.Count;i++)Util.Require(sources[i].Hash==files[i].Hash,"提议期间附件已变化，请重新选择。");
            if(files.Count==1)return CompareText.Parse(sources[0],files[0],text,author,need);
            object obj;
            try{obj=Util.Json.DeserializeObject(System.Text.RegularExpressions.Regex.Replace(text.Trim(),@"^\x60{3}(?:json)?\s*|\s*\x60{3}$","",System.Text.RegularExpressions.RegexOptions.IgnoreCase));}
            catch{throw new UserError("没有收到有效的多文件提议，未写入。");}
            string summary=Util.Clip(Util.Str(obj,"summary").Trim(),1600);
            var items=Util.Get(obj,"files") as object[];
            Util.Require(items!=null&&items.Length<=files.Count&&summary.Length>0,"多文件提议缺少摘要或文件列表不正确。");
            Util.CheckShare(summary);
            var plans=new List<Proposal>();
            foreach(var entry in items){
                string path=Util.Str(entry,"path");
                int i=files.FindIndex(f=>f.Path==path);
                Util.Require(i>=0&&!plans.Any(p=>p.File==path),"提议包含未选择或重复的文件。");
                var raw=Util.Json.Serialize(new{summary=summary,edits=Util.Get(entry,"edits")});
                var part=CompareText.Parse(sources[i],files[i],raw,author,need);
                Util.Require(part.Edits.Count>0,"请只列出需要修改的文件。");
                plans.Add(part);
            }
            if(plans.Count==0)return new Proposal{Author=author,Summary=summary};
            plans[0].More=plans.Skip(1).ToList();return plans[0];
        }
    }
}
