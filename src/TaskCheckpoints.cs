using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace PairDesk {
    public sealed class WorkStep {
        public string Id=Util.Id(),Goal="",TaskId="",Note="";
        public bool Paused,Stopped;
        public long Created=DateTime.UtcNow.Ticks;
    }
    public sealed class TaskCheckpoint {
        public string Stage="",Note="",Operation="",Request="",Candidate="",Fingerprint="",LastFailure="",AgentId="";
        public int Calls,Revisions,NoProgress,Repeated,LastBlockers;
        public long Tokens,Updated;
        public bool Unknown,Paused,Stopped;
        public List<CheckpointEvent> Events=new List<CheckpointEvent>();
    }
    public sealed class CheckpointEvent {
        public string Stage,Text,Operation;
        public long At;
    }
    public partial class Controller {
        static void RestoreWork(WorkspaceState saved,Workspace workspace){
            saved.Rules=saved.Rules??new List<ProjectRule>();
            saved.Decisions=saved.Decisions??new List<ProjectDecision>();
            saved.Work=saved.Work??new List<WorkStep>();
            Util.Require(saved.ProjectTasks.All(t=>t!=null&&t.Id!=""&&t.RoomId!="")&&
                saved.ProjectTasks.Select(t=>t.Id).Distinct().Count()==saved.ProjectTasks.Count&&
                saved.ProjectTasks.Select(t=>t.RoomId).Distinct().Count()==saved.ProjectTasks.Count&&
                saved.Rules.All(r=>r!=null&&r.Editions!=null&&r.Editions.Count>0&&r.Editions.All(v=>v!=null))&&
                saved.Work.All(x=>x!=null&&x.Id!="")&&saved.Work.Select(x=>x.Id).Distinct().Count()==saved.Work.Count,
                "项目任务或约定记录不完整。原文件未改写，请先从项目记录备份恢复。");
            foreach(var task in saved.ProjectTasks){
                task.Requests=task.Requests??new List<string>();
                task.Untracked=task.Untracked??new List<string>();
                var cp=task.Checkpoint=task.Checkpoint??new TaskCheckpoint();
                cp.Events=cp.Events??new List<CheckpointEvent>();
                var room=saved.Rooms.FirstOrDefault(r=>r.Id==task.RoomId);
                if(room==null)continue;
                var current=room.Messages.FirstOrDefault(m=>m.Id==cp.Candidate&&m.Proposal!=null);
                if(cp.Stage=="writing"||cp.Stage=="undoing"){
                    if(current==null){cp.Stage="conflict";cp.Note="写入记录缺失，请先核对文件和历史版本。";continue;}
                    var parts=current.Proposal.Parts().ToList();bool before=true,after=true;
                    foreach(var p in parts){
                        SourceFile f;workspace.Index.TryGetValue(p.File,out f);
                        before&=f!=null&&f.Hash==p.BeforeHash;
                        after&=f!=null&&f.Hash==p.AfterHash;
                    }
                    bool undoing=cp.Stage=="undoing";
                    if((undoing&&before)||(!undoing&&after)){
                        foreach(var part in parts)part.Status=undoing?"reverted":"applied";
                        cp.Stage=undoing?"reverted":"applied";
                        cp.Note="重启后已核对整批文件的指纹。请查看历史版本，未再次写入。";
                    }else if((undoing&&after)||(!undoing&&before)){
                        cp.Stage="paused";cp.Paused=true;
                        cp.Note="文件仍保持操作前的版本。上次确认已失效，请重新检查。";
                    }else{
                        cp.Stage="conflict";cp.Paused=true;
                        cp.Note="中断后各文件状态不一致或存在外部修改。请先比对历史版本与当前文件，未自动覆盖。";
                    }
                }else if(cp.Stage=="calling"||cp.Stage=="starting"||cp.Stage=="preparing"||cp.Stage=="revising"||
                    cp.Stage=="reviewing"||cp.Stage=="returned"||cp.Stage=="testing"){
                    cp.Unknown=cp.Stage=="calling";cp.Paused=true;
                    cp.Note=cp.Unknown?"上次请求结果未知，可能已计费。请先核对用量，再决定是否重新发送。":
                        cp.Stage=="testing"?"上次验证已中断。重新运行需要再次授权。":"已保留上次进度。请核对待办后继续。";
                    cp.Stage="paused";
                }
                if(cp.Stage=="paused"||cp.Unknown){
                    var request=room.Messages.FirstOrDefault(m=>m.Id==cp.Request);
                    if(request!=null&&request.Round!=null){
                        foreach(var member in request.Round.Where(x=>x.ReplyId==null))member.Status="已中断";
                    }
                }
            }
        }
        internal ProjectTask TaskForRoom(Room room){
            return State==null||room==null?null:State.ProjectTasks.FirstOrDefault(x=>x.RoomId==room.Id);
        }
        void Mark(ProjectTask task,string stage,string note,Message candidate=null,bool persist=true){
            if(task==null)return;
            var cp=task.Checkpoint;
            cp.Stage=stage;cp.Note=Util.Compact(note,420);cp.Updated=DateTime.UtcNow.Ticks;
            if(candidate!=null)cp.Candidate=candidate.Id;
            cp.Events.Add(new CheckpointEvent{Stage=stage,Text=cp.Note,Operation=cp.Operation,At=cp.Updated});
            if(cp.Events.Count>60)cp.Events.RemoveAt(0);
            if(persist)Save();
        }
        internal void PauseTask(ProjectTask task,bool stop){
            var room=TaskRoom(task);
            Util.Require(room!=null,"请回到当前项目的任务。");
            var cp=task.Checkpoint;
            Util.Require(cp.Stage!="conflict","请先核对中断的写入。");
            cp.Paused=!stop;cp.Stopped=stop;
            cp.Unknown=cp.Unknown||cp.Stage=="calling";
            Mark(task,stop?"stopped":"paused",stop?"已停止后续处理，保留已有成果。":"已保存进度，继续时会重新核对材料和费用。");
            var running=RoomState(room).Running;if(running!=null)running.Cancel();
            Updated();
        }
        internal void ResumeLocal(ProjectTask task){
            var room=TaskRoom(task);
            Util.Require(room!=null&&RoomState(room).Running==null&&task.Checkpoint.Stage!="conflict","请先核对当前运行或文件状态。");
            var cp=task.Checkpoint;cp.Paused=cp.Stopped=false;
            Mark(task,"ready",cp.Unknown?"上次请求结果未知，未自动重发。":"已恢复到上次成果。尚未发出请求。");
            Updated();
        }
        internal ProjectDecision PendingDecision(ProjectTask task){
            var d=task==null?null:Decision(task.DecisionId);
            return d!=null&&d.Answer==""?d:null;
        }
        static bool ValidChoice(string text){
            return !String.IsNullOrWhiteSpace(text)&&text.Length<=200&&!text.Any(Char.IsControl)&&!Util.Sensitive(text)&&
                !System.Text.RegularExpressions.Regex.IsMatch(text,@"(?i)https?://|api.?key|授权|凭据|密钥|修改预算|执行命令|自动写入|添加终审|跳过复核|免复核|发送文件|审批权限|密码|付费|订阅额度");
        }
        bool RecordDecision(ProjectTask task,Message request,string question,IEnumerable<string> options,string from){
            if(task==null||task.ReadOnly||request==null||request.ChangeScope==null)return false;
            var picks=options.Where(ValidChoice).Select(x=>x.Trim()).Distinct().Take(4).ToList();
            if(!ValidChoice(question)||picks.Count<2)return false;
            var old=Decision(task.DecisionId);
            if(old!=null){
                if(old.Answer!="")Mark(task,"attention","已确认的业务决定仍未落实。请检查主笔说明，未自动改动你的选择。",null,false);
                return true;
            }
            var decision=new ProjectDecision{TaskId=task.Id,Origin=from,Question=question.Trim(),Options=picks};
            State.Decisions.Insert(0,decision);task.DecisionId=decision.Id;
            Mark(task,"decision","请确认业务选择。其他独立工作可以继续。",null,false);
            return true;
        }
        void ReadDecision(ProjectTask task,Message request,string answer,string name,bool writer,Proposal plan){
            if(task==null||task.ReadOnly||request.ChangeScope==null||!IsTaskRequest(task,request))return;
            if(writer){
                if(plan==null||plan.Edits.Count!=0)return;
                object choice;
                try{
                    string raw=answer.Trim();
                    if(raw.StartsWith(new string((char)96,3)))raw=System.Text.RegularExpressions.Regex.Replace(raw,@"^\x60{3}(?:json)?\s*|\s*\x60{3}$","",System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                    choice=Util.Get(Util.Json.DeserializeObject(raw),"decision");
                }catch{return;}
                if(choice!=null)RecordDecision(task,request,Util.Str(choice,"question"),
                    Util.ArrayOf(Util.Get(choice,"options")).OfType<string>(),name+" · 主笔");
            }else if(Util.ReviewVerdict(answer)=="reject"){
                foreach(var line in answer.Split('\n')){
                    var fields=line.Split('|').Select(s=>s.Trim()).ToArray();
                    if(fields.Length>=4&&fields[0]=="待决定"&&RecordDecision(task,request,fields[1],fields.Skip(2),name+" · 复核"))break;
                }
            }
        }
        internal void ConfirmDecision(ProjectDecision decision,string answer,int expectedVersion,bool confirmed){
            EnsureIdle();answer=(answer??"").Trim();
            Util.Require(confirmed&&decision!=null&&State.Decisions.Contains(decision)&&decision.Version==expectedVersion&&ValidChoice(answer),
                "请核对当前决定并填写 1–200 字业务选择，不要填写凭据或授权指令。");
            var task=State.ProjectTasks.SingleOrDefault(t=>t.Id==decision.TaskId&&t.DecisionId==decision.Id);
            Util.Require(task!=null,"找不到原任务。");
            var previous=decision.Answer;var time=decision.Answered;var author=decision.Author;
            decision.Answer=answer;decision.Answered=DateTime.UtcNow.Ticks;decision.Author=Settings.Owner;decision.Version++;
            decision.History.Add(new DecisionRecord{Answer=answer,Author=decision.Author,At=decision.Answered,Version=decision.Version});
            try{Save();}catch{decision.History.RemoveAt(decision.History.Count-1);decision.Answer=previous;decision.Author=author;decision.Answered=time;decision.Version--;throw;}
            Mark(task,"decided","决定已保存，等待核对本任务的发送材料。");
            Updated();
        }
        bool IsTaskRequest(ProjectTask task,Message request){
            if(task==null||request==null)return false;
            if(task.RequestId==request.Id||task.Requests.Contains(request.Id))return true;
            return request.ChangeScope!=null&&request.ChangeScope.PreviousId!=""&&TaskVersions(task).Any(m=>m.Id==request.ChangeScope.PreviousId);
        }
        internal string ResumeGoal(ProjectTask task){
            var room=TaskRoom(task);
            var request=room==null?null:room.Messages.FirstOrDefault(m=>m.Id==task.RequestId);
            Util.Require(request!=null&&PendingDecision(task)==null,"请先完成业务决定或恢复原需求。");
            return request.Text;
        }
        internal async Task<ProjectPlan> PlanContinuation(ProjectTask task,bool automatic=true){
            string goal=ResumeGoal(task);var room=TaskRoom(task);
            var source=room.Messages.LastOrDefault(m=>m.Id==task.RequestId||task.Requests.Contains(m.Id));
            Util.Require(TaskProposal(task)==null&&source!=null&&source.ChangeScope!=null&&task.Checkpoint.Stage!="conflict",
                "请回到已有候选查看成果。");
            var files=source.ChangeScope.Selections;
            var view=await PlanProject(goal,task.ReadOnly,files,false,CancellationToken.None,automatic,task);
            Util.Require(view.Agents.Select(a=>a.Id).SequenceEqual(source.ChangeScope.Team.Select(a=>a.Id)),
                "原连接或分工已变化。请先恢复原分工，或重新创建任务。");
            return view;
        }
    }
}
