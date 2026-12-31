using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace PairDesk {
    // The room is a compatibility layer for the existing revision, retry and verification
    // engines. Navigation and human decisions use a stable task identity.
    public sealed class ProjectTask {
        public string Id=Util.Id(),Title="",RoomId="",RequestId="";
        public bool ReadOnly,GitBound;
        public long Created=DateTime.UtcNow.Ticks;
        public List<string> Untracked=new List<string>();
        public TaskCheckpoint Checkpoint=new TaskCheckpoint();
        public string DecisionId="";
        public List<string> Requests=new List<string>();
    }

    public partial class Controller {
        void RestoreProjectTasks(WorkspaceState saved,Workspace next){
            if(saved.ProjectSchema==0){
                string source=Path.Combine(Store.Folder,Store.WorkFile(next.Root));
                string backup=source+".pre-v090";
                if(File.Exists(source)&&!File.Exists(backup)){
                    Util.Require(!Util.Linked(source),"不迁移链接文件。");
                    Storage.Atomic(backup,File.ReadAllBytes(source),null);
                }
                saved.ProjectSchema=1;
            }
            if(saved.ProjectSchema==1){
                string source=Path.Combine(Store.Folder,Store.WorkFile(next.Root));
                string backup=source+".pre-v0100";
                if(File.Exists(source)&&!File.Exists(backup)){
                    Util.Require(!Util.Linked(source),"不迁移链接文件。");
                    Storage.Atomic(backup,File.ReadAllBytes(source),null);
                }
                saved.ProjectSchema=2;
            }
            Util.Require(saved.ProjectSchema==2,"项目记录由更新版本创建，请用相应版本打开。");
            if(saved.ProjectTasks==null)saved.ProjectTasks=new List<ProjectTask>();
            RestoreWork(saved,next);
            if(saved.Page=="task"){
                var current=saved.ProjectTasks.FirstOrDefault(t=>t!=null&&t.Id==saved.CurrentTask);
                if(current==null||!saved.Rooms.Any(r=>r.Id==current.RoomId)){saved.Page="home";saved.CurrentTask="";}
                else saved.Current=current.RoomId;
            }
        }

        internal Room TaskRoom(ProjectTask task){
            return State==null||task==null||!State.ProjectTasks.Contains(task)?null:State.Rooms.FirstOrDefault(r=>r.Id==task.RoomId);
        }
        internal IEnumerable<Message> TaskVersions(ProjectTask task){
            var room=TaskRoom(task);
            if(room==null||task.ReadOnly)yield break;
            var ids=new HashSet<string>();
            foreach(var m in room.Messages.Where(m=>m.Proposal!=null)){
                if(m.Request!=task.RequestId&&!task.Requests.Contains(m.Request)&&!ids.Contains(m.Proposal.PreviousId))continue;
                ids.Add(m.Id);yield return m;
            }
        }
        internal Message TaskProposal(ProjectTask task){
            return TaskVersions(task).LastOrDefault();
        }
        internal string RevisionNotice(ProjectTask task,Message candidate){
            var room=TaskRoom(task);
            if(room==null||candidate==null||candidate.Proposal==null)return "";
            var attempt=room.Messages.LastOrDefault(m=>m.ChangeScope!=null&&m.ChangeScope.PreviousId==candidate.Id&&
                String.IsNullOrEmpty(m.ChangeScope.TestId)&&m.Round!=null);
            if(attempt==null||room.Messages.Any(m=>m.Request==attempt.Id&&m.Proposal!=null))return "";
            var failure=room.Messages.LastOrDefault(m=>m.Request==attempt.Id&&m.Kind=="error");
            var answer=room.Messages.LastOrDefault(m=>m.Request==attempt.Id&&m.Sender!="system"&&m.Sender!="user");
            string summary=failure!=null?"上次修订未完成。"+Util.Compact(failure.Text,160):
                answer!=null?"上次修订没有提出新改动。"+Util.Compact(answer.Text,160):
                attempt.Round.Any(r=>r.Status=="已停止")?"上次修订已停止。":"上次修订已中断，未收到完整答复。";
            return summary+" 当前仍是第 "+candidate.Proposal.Version+" 版。再次发起可能计费。";
        }
        internal bool CurrentAuthorRetry(Room room,Message request){
            var scope=request.ChangeScope;
            if(scope==null||String.IsNullOrEmpty(scope.PreviousId)||!String.IsNullOrEmpty(scope.TestId))return true;
            var task=State.ProjectTasks.FirstOrDefault(t=>t.RoomId==room.Id);
            if(task==null)return true;
            var current=TaskProposal(task);
            return current!=null&&current.Id==scope.PreviousId&&CandidatePending(current.Proposal)&&
                request==room.Messages.LastOrDefault(m=>m.ChangeScope!=null&&m.ChangeScope.PreviousId==scope.PreviousId&&m.Round!=null);
        }
        internal IEnumerable<Message> MissingReviews(Message candidate){
            if(candidate==null||candidate.Proposal==null||candidate.Proposal.Status!="incomplete"||
                !Active.Messages.Contains(candidate))return Enumerable.Empty<Message>();
            return Active.Messages.Where(m=>m.Request==candidate.Request&&m.Kind=="error"&&m.Retry!=null&&m.Retry.Stage=="review");
        }
        internal async Task<ProjectPlan> PreviewMissingReview(ProjectTask task,Message candidate,Message failure){
            EnsureFree();
            var state=State;var room=Active;var workspace=Project;
            Util.Require(task!=null&&TaskRoom(task)==room&&candidate==TaskProposal(task)&&MissingReviews(candidate).Contains(failure),
                "这次复核已处理或任务已切换，请重新打开。");
            var info=failure.Retry;
            var request=room.Messages.FirstOrDefault(m=>m.Id==failure.Request&&m.ChangeScope!=null);
            Util.Require(request!=null&&request.Round!=null&&request.Round.Any(x=>x.ReplyId==failure.Id&&x.AgentId==info.AgentId),
                "缺少原复核记录，请重新核对任务。");
            var files=await Task.Run(()=>{
                var selected=RetryFiles(info,workspace);
                ProjectScope.CheckReuse(workspace,task,selected,CancellationToken.None);
                return selected;
            });
            Util.Require(State==state&&Active==room&&TaskProposal(task)==candidate&&!Busy&&failure.Retry==info&&
                MissingReviews(candidate).Contains(failure),"任务或复核状态已变化，请重新核对。");
            var agent=RetryAgent(info);
            Util.Require(ProjectConnected(agent),"原连接已不可用，请先重新连接。");
            var changed=ScopeChanges(request.ChangeScope,room).FirstOrDefault();
            Util.Require(changed==null,changed+"，请重新核对任务。");
            var view=new ProjectPlan{State=state,Request=request,Files=files,Agents=new List<Agent>{agent.Copy()},
                RetryFor=FingerprintOf(new{task=task.Id,candidate=candidate.Id,failure=failure.Id})};
            view.Payload=RetryPayload(info,request,RetryHistory(info),files,candidate.Proposal,null);
            Util.CheckShare(view.Payload);
            view.Budget=ProjectBudget(view.Agents,info.Mode,info.Level,files.Count,view.Payload,view.Systems,true);
            view.Credentials=ReviewCredentialHash(view.Agents);
            view.Stamp=ProjectStamp(view);
            return view;
        }
        internal async Task ResumeReview(ProjectTask task,Message candidate,Message failure,ProjectPlan preview,bool confirmed){
            Util.Require(confirmed&&preview!=null&&State==preview.State&&Interlocked.Exchange(ref preview.Used,1)==0,
                "请重新核对本次复核并确认发送。");
            var fresh=await PreviewMissingReview(task,candidate,failure);
            Util.Require(preview.Stamp==ProjectStamp(preview)&&fresh.Stamp==preview.Stamp&&fresh.Credentials==preview.Credentials,
                "复核材料、连接或费用已变化，请重新预览。");
            await RetryOne(failure);
        }
        internal string TaskStatus(ProjectTask task){
            Room room=TaskRoom(task);
            if(room==null)return "记录缺失";
            if(RoomState(room).Running!=null)return "进行中";
            if(task.Checkpoint.Stage=="conflict")return "需核对文件";
            if(PendingDecision(task)!=null)return "等你决定";
            if(task.Checkpoint.Paused)return "已暂停";
            var m=TaskProposal(task);
            if(task.Checkpoint.Stopped&&m==null)return "已停止";
            if(m==null){
                if(task.Checkpoint.Stage=="decided")return "待继续";
                string latest=task.Requests.LastOrDefault()??task.RequestId;
                if(room.Messages.Any(x=>x.Request==latest&&x.Kind=="error"))return "需要处理";
                if(room.Messages.Any(x=>x.Request==latest&&x.Sender!="user"&&x.Sender!="system"))return task.ReadOnly?"已有答复":"未提出修改";
                if(room.Messages.Any(x=>x.Id==latest&&x.Round!=null&&x.Round.Any(r=>r.Status=="已停止")))return "已停止";
                return "已中断";
            }
            var p=m.Proposal;
            if(p.Status=="applied")return "已采用";
            if(p.Status=="reverted")return "已撤销";
            if(p.Status=="discarded")return "已放弃";
            if(task.Checkpoint.Stage=="decided")return "待继续";
            if(p.Status!="pending"||p.Reviewed!=p.Need)return "复核未完成";
            if(!p.FinalReady||p.Rejected>0)return "有异议";
            if(p.Candidate!=null&&CandidateBlock(p)!="")return "待检查";
            if(p.Candidate==null)return "待验证";
            return "等你验收";
        }
        internal void RenameProjectTask(ProjectTask task,string value){
            var room=TaskRoom(task);
            string name=Util.Compact(value,80);
            Util.Require(room!=null&&name.Length>0,"请填写任务名称。");Util.CheckShare(name);
            task.Title=name;room.Title=Util.Compact(name,36);Save();Updated();
        }
        internal bool ProjectConnected(Agent a){
            return a!=null&&a.Enabled&&a.Configured()&&(!a.Cli||Settings.LinkedClients.Contains(a.RoleSource??a.Id));
        }
        const string ReviewerPrefix="project-review-";
        internal void SetIndependentReview(string sourceId,bool enabled){
            EnsureIdle();
            Util.Require(State!=null&&!Project.Personal,"请先选择项目。");
            if(enabled){
                var source=Settings.Agents.FirstOrDefault(a=>a.Id==sourceId);
                Util.Require(ProjectConnected(source)&&source.CanReview&&source.CanModify&&!source.FinalApprover,
                    "原连接需要同时具有拟改和复核能力，且不能担任终审。");
            }
            string original=State.IndependentReview;
            State.IndependentReview=enabled?sourceId:"";
            try{Save();}catch{State.IndependentReview=original;throw;}
            Updated();
        }
        Agent ProjectRole(string id){
            if(State==null||String.IsNullOrEmpty(State.IndependentReview)||id!=ReviewerPrefix+State.IndependentReview)return null;
            var source=Settings.Agents.FirstOrDefault(a=>a.Id==State.IndependentReview);
            if(!ProjectConnected(source)||source.FinalApprover||!source.CanReview||!source.CanModify)return null;
            var role=source.Copy();
            role.RoleSource=source.Id;role.Id=id;role.Name="独立复核";
            int i=1;
            while(Settings.Agents.Any(a=>a.Name==role.Name))role.Name="独立复核"+(++i);
            role.CanModify=role.CanPropose=role.FinalApprover=false;
            role.Role="独立复核候选修改。查找可复现的反例，核实业务要求与影响，明确区分静态判断和实测。";
            return role;
        }
        internal List<Agent> ProjectTeam(bool readOnly){
            var available=Settings.Agents.Where(ProjectConnected).ToList();
            Util.Require(available.Count>0,"请先连接 AI。需求和已选文件会留在这里。");
            if(readOnly)return new List<Agent>{available.First().Copy()};
            var finals=Settings.Agents.Where(a=>a.FinalApprover&&(a.Enabled||State.Rooms.Any(r=>r.Members.Contains(a.Id)))).ToList();
            Util.Require(finals.All(a=>a.CanReview&&available.Contains(a)),"有指定终审员不可用，请恢复连接或权限。");
            var writer=available.FirstOrDefault(a=>a.CanModify&&!a.FinalApprover);
            Util.Require(writer!=null,"缺少有改码权限且不担任终审的主笔。可以先讨论，或连接可修改的助手。");
            var reviewers=available.Where(a=>a.Id!=writer.Id&&a.CanReview&&!a.FinalApprover)
                .OrderBy(a=>a.Provider==writer.Provider&&a.Model==writer.Model?1:0).Take(Math.Max(0,2-finals.Count)).ToList();
            reviewers.AddRange(finals);
            if(reviewers.Count==0){
                var role=ProjectRole(ReviewerPrefix+writer.Id);
                if(role!=null)reviewers.Add(role);
            }
            Util.Require(reviewers.Count>0,"需要独立复核。可以先讨论，或连接另一位有复核权限的助手。");
            var agents=new[]{writer}.Concat(reviewers).Select(a=>a.Copy()).ToList();
            Util.Require(agents.Count<=8&&agents.Select(a=>a.Id).Distinct().Count()==agents.Count,"请检查重复连接或指定终审人数。");
            return agents;
        }

        string ProjectStamp(ProjectPlan plan){
            return FingerprintOf(new{plan.Goal,plan.ReadOnly,plan.Shared,plan.Files,plan.Payload,plan.Systems,plan.Budget,plan.RetryFor,
                plan.Request.ChangeScope,team=ReviewAgentHash(plan.Agents),State.RunTokenBudget,Settings.DailyCny,Settings.DailyUsd,
                plan.AutoRevise,plan.DecisionId,plan.StepId,plan.ResumeId,Settings.Timeout,
                git=plan.Choices.Where(x=>plan.Files.Any(f=>f.Path==x.File.Path)).Select(x=>new{x.File.Path,x.Untracked,x.GitBound}).ToArray()});
        }
        ProjectPlan PreviewProject(string goal,bool readOnly,bool shared,List<ScopeChoice> choices,List<Attachment> files,
            bool automatic=false,string decisionId="",string resumeId="",string stepId=""){
            var team=ProjectTeam(readOnly);
            var view=new ProjectPlan{State=State,ReadOnly=readOnly,Shared=shared,Goal=goal,Choices=choices,Files=files,Agents=team};
            view.AutoRevise=automatic&&!readOnly;view.DecisionId=decisionId;view.ResumeId=resumeId;view.StepId=stepId;
            var board=shared?State.Board.Where(b=>b.Enabled).Select(b=>b.Id).ToList():new List<string>();
            var notes=shared&&State.UseMemory?State.Memory.Where(n=>n.Enabled).Select(n=>n.Id).ToList():new List<string>();
            const int level=1;
            int mode=readOnly?0:2;
            view.Request=new Message{Sender="user",Name=Settings.Owner,Color="user",Text=goal,Mode=readOnly?"先讨论":"帮我完成",
                File=String.Join("\n",files.Select(f=>f.Path+"  "+f.First+"–"+f.Last+" 行")),
                ChangeScope=CaptureScope(team,files,level,board,notes)};
            BindRules(view.Request.ChangeScope,decisionId);
            view.ScopeNote=board.Count+notes.Count>0?"另含 "+board.Count+" 条共享黑板、"+notes.Count+" 条项目记忆":"不含历史对话、黑板或项目记忆";
            int sentRules=view.Request.ChangeScope.Rules.Count(r=>r.Shared);
            if(sentRules>0)view.ScopeNote+="，另发 "+sentRules+" 条已确认共享的约定";
            if(decisionId!="")view.ScopeNote+="，附本任务的业务决定";
            view.Payload=TurnPayload(view.Request,new Room(),files,new List<string>(),null,level,readOnly?"chat":"propose");
            Util.CheckShare(view.Payload);
            Util.Require(view.Payload.Length<=Clients.Context[level],"材料超过当前长度限制，请在“调整范围”中减少文件或缩小片段。");
            view.Budget=ProjectBudget(team,mode,level,files.Count,view.Payload,view.Systems);
            if(view.AutoRevise)view.Budget+=AutoAllowance(team);
            if(!readOnly&&files.Count==0)view.Blocked="未找到能安全推荐的文件。请调整范围，或先讨论。";
            view.Credentials=ReviewCredentialHash(team);view.Stamp=ProjectStamp(view);
            return view;
        }

        internal async Task<ProjectPlan> PlanProject(string text,bool discussion,List<Attachment> selected,bool shared=false,
            CancellationToken cancel=default(CancellationToken),bool automatic=false,ProjectTask resume=null,WorkStep step=null){
            Util.Require(State!=null&&!Project.Personal,"请先打开一个项目。");
            string goal=(text??"").Trim();Util.CheckShare(goal);
            Util.Require(goal.Length>0&&goal.Length<=8000,"请用 1–8,000 字说明目标。");
            var state=State;var workspace=Project;
            bool readOnly=discussion||ProjectScope.Question(goal);
            ProjectTeam(readOnly);
            var requested=selected==null?null:SelectionRefs(selected);
            var choices=await Task.Run(()=>ProjectScope.Rank(workspace,goal,readOnly,cancel),cancel);
            var refs=requested??(readOnly?new List<Attachment>():ProjectScope.Suggest(choices));
            var files=await Task.Run(()=>ProjectScope.Read(workspace,refs,readOnly,choices,cancel,false),cancel);
            cancel.ThrowIfCancellationRequested();
            Util.Require(state==State,"项目已切换，请重新预览。");
            if(resume!=null)Util.Require(TaskRoom(resume)!=null&&TaskProposal(resume)==null,"这项任务已有候选或不属于当前项目。");
            return PreviewProject(goal,readOnly,shared,choices,files,automatic,resume==null?"":resume.DecisionId,
                resume==null?"":resume.Id,step==null?"":step.Id);
        }

        internal async Task<ProjectTask> StartProject(ProjectPlan preview,bool confirmed,Action<ProjectTask> accepted=null,
            CancellationToken token=default(CancellationToken)){
            Util.Require(confirmed&&preview!=null&&State==preview.State&&preview.Blocked==""&&
                Interlocked.Exchange(ref preview.Used,1)==0,"请重新预览本次材料并确认发送。");
            var workspace=Project;
            var refs=SelectionRefs(preview.Files);
            var files=await Task.Run(()=>ProjectScope.Read(workspace,refs,preview.ReadOnly,preview.Choices,token,true),token);
            token.ThrowIfCancellationRequested();
            Util.Require(State==preview.State&&!Project.Personal&&ActiveCount<Settings.MaxParallel,"项目已切换或运行数已达上限，请稍后再试。");
            var fresh=PreviewProject(preview.Goal,preview.ReadOnly,preview.Shared,preview.Choices,files,
                preview.AutoRevise,preview.DecisionId,preview.ResumeId,preview.StepId);
            Util.Require(preview.Stamp==ProjectStamp(preview)&&fresh.Stamp==preview.Stamp&&fresh.Credentials==preview.Credentials&&
                fresh.Blocked==""&&(fresh.ReadOnly||!ProjectScope.Question(fresh.Goal)),"范围、连接、费用或权限已变化，请重新预览。");
            WorkStep step=null;
            if(fresh.StepId!=""){
                step=State.Work.FirstOrDefault(x=>x.Id==fresh.StepId);
                Util.Require(step!=null&&!step.Paused&&!step.Stopped&&step.Goal==fresh.Goal&&step.TaskId=="","计划已变化，请重新预览。");
            }
            Room room;ProjectTask task;
            if(fresh.ResumeId!=""){
                task=State.ProjectTasks.FirstOrDefault(x=>x.Id==fresh.ResumeId);room=TaskRoom(task);
                Util.Require(room!=null&&RoomState(room).Running==null&&TaskProposal(task)==null&&
                    PendingDecision(task)==null&&task.DecisionId==fresh.DecisionId&&task.ReadOnly==fresh.ReadOnly&&
                    room.Members.SequenceEqual(fresh.Agents.Select(a=>a.Id))&&ResumeGoal(task)==fresh.Goal&&task.Checkpoint.Stage!="conflict",
                    "任务、分工或业务决定已经变化，请重新检查。");
                task.Requests.Add(fresh.Request.Id);
            }else{
                room=new Room{Title=Util.Compact(fresh.Goal,36),Mode=fresh.ReadOnly?0:2,Level=1,Members=fresh.Agents.Select(a=>a.Id).ToList()};
                task=new ProjectTask{Title=Util.Compact(fresh.Goal,80),RoomId=room.Id,RequestId=fresh.Request.Id,ReadOnly=fresh.ReadOnly};
                State.Rooms.Add(room);State.ProjectTasks.Insert(0,task);
            }
            task.GitBound=fresh.Choices.Any(x=>x.GitBound);
            task.Untracked=fresh.Choices.Where(x=>x.Untracked&&files.Any(f=>f.Path==x.File.Path)).Select(x=>x.File.Path).ToList();
            if(step!=null){step.TaskId=task.Id;step.Note="";}
            else{
                State.Current=room.Id;State.CurrentTask=task.Id;State.Page="task";
                if(fresh.ResumeId==""){State.ProjectDraft="";State.DiscussOnly=false;State.ProjectSelection=null;}
            }
            if(accepted!=null)accepted(task);
            var worker=new Controller(Owner,room);
            await worker.RunAuthorized(task,fresh,token);
            return task;
        }

        internal async Task<RevisionPreview> TaskRevision(ProjectTask task,Message parent,string adjustment=""){
            var room=TaskRoom(task);
            Util.Require(room!=null&&room==Active&&parent!=null&&parent==TaskProposal(task)&&!task.ReadOnly,
                "任务或版本已切换，请重新打开。");
            var draft=await PrepareRevision(parent);
            Util.Require(draft.Warnings.Count==0&&draft.Files.All(f=>f.Selected&&f.Current!=null),
                "原材料、分工或选区需要重新确认，请打开修订详情。"+String.Join(" ",draft.Warnings));
            var prior=ScopeOf(parent.Proposal,room);
            Util.Require(prior!=null&&prior.Team.All(t=>Members(room).Any(a=>a.Id==t.Id&&ProjectConnected(a))),
                "原连接已不可用，请重新连接或检查分工。");
            string extra=(adjustment??"").Trim();
            if(extra.Length>0){Util.CheckShare(extra);draft.Text+="\n用户补充  "+extra;}
            Util.Require(Active==room&&TaskProposal(task)==parent,"任务已变化，请重新核对。");
            return PreviewRevision(draft);
        }
    }
}
