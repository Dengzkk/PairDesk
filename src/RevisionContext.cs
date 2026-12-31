using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace PairDesk {
    // The user message owns the references. A retry and a later revision rebuild their
    // material from these IDs and byte fingerprints, never from a stored model request.
    public sealed class ChangeScope {
        // References only. A failed author's retry uses the original worktree stamp.
        public CandidateBaseline Baseline;
        public List<Attachment> Selections=new List<Attachment>();
        public List<ChangeMember> Team=new List<ChangeMember>();
        public List<string> BoardIds,MemoryIds;
        public List<RuleLink> Rules;
        public string DecisionId="",DecisionHash="";
        public List<string> OpinionIds=new List<string>();
        public string BoardHash="",MemoryHash="",PreviousId="",ReviewId="",TestId="",MaterialHash="";
        public bool FullBoard,TechnicalOnly;
        public int Level,RepairDepth,Version=1;
    }
    public sealed class ChangeMember {
        public string Id,Name,Connection,Permissions;
        public bool Final;
    }

    public partial class Controller {
        static string FingerprintOf(object value){return Util.Digest(Util.Json.Serialize(value));}
        static List<Attachment> SelectionRefs(IEnumerable<Attachment> files){
            return files.Select(f=>new Attachment{Path=f.Path,First=f.First,Last=f.Last,Hash=f.Hash,TaskTracking=f.TaskTracking}).ToList();
        }
        // Null means the usual chat sharing policy. An explicitly empty selection sends
        // nothing, including when more board entries become shared in the meantime.
        object ChangeBoard(ChangeScope scope){
            if(scope==null||scope.BoardIds==null)return BoardContext();
            var rows=scope.BoardIds.Select(id=>State.Board.FirstOrDefault(b=>b.Enabled&&b.Id==id))
                .Where(b=>b!=null).Select(b=>new BoardExcerpt{kind=b.Kind,title=b.Title,version=b.Version,content=scope.FullBoard?b.Content:Util.Clip(b.Content,2200)}).ToArray();
            var extra=SharedRuleText(scope);
            return rows.Length==0&&extra.Length==0?null:new{items=rows.Concat(extra).ToArray(),note="本次修订选定的项目共享黑板。"};
        }
        object ChangeNotes(ChangeScope scope){
            if(scope==null||scope.MemoryIds==null)return SharedNotes();
            if(!State.UseMemory)return null;
            var rows=scope.MemoryIds.Select(id=>State.Memory.FirstOrDefault(n=>n.Enabled&&n.Id==id))
                .Where(n=>n!=null).Select(n=>new{title=n.Title,content=n.Body}).ToArray();
            return rows.Length==0?null:rows;
        }
        ChangeScope CaptureScope(IEnumerable<Agent> agents,IEnumerable<Attachment> files,int level,
            List<string> boardIds=null,List<string> memoryIds=null,bool fullBoard=false){
            var scope=new ChangeScope{Level=level,Selections=SelectionRefs(files),BoardIds=boardIds==null?null:boardIds.ToList(),
                MemoryIds=memoryIds==null?null:memoryIds.ToList(),FullBoard=fullBoard};
            scope.Team=agents.Select(a=>new ChangeMember{Id=a.Id,Name=a.Name,Connection=Destination(a),
                Permissions=a.PermSummary(),Final=a.FinalApprover}).ToList();
            scope.BoardHash=FingerprintOf(ChangeBoard(scope));scope.MemoryHash=FingerprintOf(ChangeNotes(scope));
            return scope;
        }
        IEnumerable<Agent> RequiredFinals(Room room){
            return Settings.Agents.Where(a=>a.FinalApprover&&room.Members.Contains(a.Id));
        }
        IEnumerable<string> ScopeChanges(ChangeScope scope,Room room){
            string policy=RuleChange(scope);
            if(policy!="")yield return policy;
            var current=Members(room);
            foreach(var member in scope.Team){
                var a=current.FirstOrDefault(x=>x.Id==member.Id);
                if(a==null){yield return member.Name+" 已停用或已离开本群";continue;}
                if(member.Name!=a.Name||member.Connection!=Destination(a))yield return member.Name+" 的名称、模型、地址或角色指令已变化";
                if(member.Permissions!=a.PermSummary()||member.Final!=a.FinalApprover)yield return member.Name+" 的权限已变化";
            }
            foreach(var a in RequiredFinals(room).Where(a=>scope.Team.All(t=>t.Id!=a.Id||!t.Final)))
                yield return "本群新增终审员 "+a.Name;
            if(scope.BoardHash!=FingerprintOf(ChangeBoard(scope)))yield return "共享黑板内容、版本或共享范围已变化";
            if(scope.MemoryHash!=FingerprintOf(ChangeNotes(scope)))yield return "项目记忆内容或共享范围已变化";
        }
        ChangeScope ScopeOf(Proposal p,Room room){
            if(String.IsNullOrEmpty(p.SourceRequestId))return null;
            var request=room.Messages.FirstOrDefault(m=>m.Id==p.SourceRequestId);
            return request==null?null:request.ChangeScope;
        }
        public string ProposalBlock(Proposal proposal,Room room=null){
            return ProposalBlock(proposal,room??Active,false);
        }
        static List<Attachment> ProposalFiles(Proposal p,ChangeScope scope){
            return scope==null?p.Parts().Select(part=>new Attachment{Path=part.File,Hash=part.BeforeHash}).ToList():
                SelectionRefs(scope.Selections);
        }
        static string CheckProposalFiles(Workspace project,List<Attachment> files,bool readFiles){
            foreach(var f in files){
                SourceFile file;
                if(readFiles){
                    try{file=project.Read(f.Path,true);}
                    catch(Exception ex){return f.Path+" 无法核验。"+Util.Message(ex);}
                }else project.Index.TryGetValue(f.Path,out file);
                if(file==null||!file.Writable||file.Hash!=f.Hash)return f.Path+" 内容或写入权限已变化，请按当前文件重新选择。";
            }
            return "";
        }
        // The periodic workspace index can lag behind an external editor. Re-read the
        // exact selections before enabling consent. Decide repeats this check on write.
        internal async Task<string> CheckProposalVersion(Message message,Action<string> evidenceChecked=null){
            var state=State;var room=Active;var project=Project;
            if(message==null||message.Proposal==null||!room.Messages.Contains(message))return "请回到提议所属的群聊。";
            var p=message.Proposal;
            var files=ProposalFiles(p,ScopeOf(p,room));
            bool strict=MustVerify(p);
            string evidence=null;
            string block=await Task.Run(()=>{
                string reason=CheckProposalFiles(project,files,true);
                // Normal mode can accept unverified work. It still needs a current
                // description of the evidence, even between two workspace refreshes.
                if(strict||evidenceChecked!=null)evidence=CandidateBlock(p,true);
                return reason!=""||!strict?reason:evidence;
            });
            if(State!=state||Active!=room||!room.Messages.Contains(message)||message.Proposal!=p||
                p.Status!="pending"||p.Need<1||p.Need!=p.Reviewed)return "提议状态已变化，请重新打开。";
            if(AnyBusy)return "仍有任务运行，请在所有群空闲后重新核对。";
            if(strict!=MustVerify(p))return "写入保护设置已变化，请重新核对。";
            if(evidenceChecked!=null)evidenceChecked(evidence);
            return block==""?ProposalBlock(p,room):block;
        }
        string ProposalBlock(Proposal p,Room room,bool readFiles){
            if(p==null)return "找不到提议。";
            if(p.Status=="superseded")return "已有后续修订，请核对新版。";
            if(!p.FinalReady)return "终审尚未全部明确通过，请按意见修订。";
            var finals=RequiredFinals(room).ToList();
            if(finals.Any(a=>!a.Enabled||!a.CanReview||!p.FinalDone.Contains(a.Id))||
                p.FinalIds.Any(id=>finals.All(a=>a.Id!=id)))
                return "所需终审员缺席或权限已变化，请重新复核。";
            var scope=ScopeOf(p,room);
            var task=State.ProjectTasks.FirstOrDefault(t=>t.RoomId==room.Id);
            if(task!=null&&task.Checkpoint.Stage=="conflict")return "写入中断后文件状态不一致，请比对历史版本。";
            if(task!=null&&task.DecisionId!=""&&(scope==null||scope.DecisionId!=task.DecisionId))
                return "请先确认业务决定，并让主笔按决定重新拟改。";
            if(scope==null&&!String.IsNullOrEmpty(p.SourceRequestId))return "原选区记录缺失，请重新发起修改。";
            if(scope!=null){
                var problem=ScopeChanges(scope,room).FirstOrDefault();
                if(problem!=null)return problem+"，请重新核对并修订。";
            }
            string fileBlock=CheckProposalFiles(Project,ProposalFiles(p,scope),readFiles);
            if(fileBlock!=""||!MustVerify(p))return fileBlock;
            return CandidateBlock(p,readFiles);
        }
        // This is the sole payload builder for normal turns, retries, discussions and
        // post-write repair. A reviewer only sees the candidate, never its vote totals.
        string TurnPayload(Message request,Room history,List<Attachment> files,List<string> prior,Proposal plan,
            int level,string stage,object discussion=null){
            if(Clients.IndependentStage(stage)){
                prior=new List<string>();
                history=new Room{Messages=history.Messages.Where(m=>m.Id!=request.Id&&m.Request!=request.Id).ToList()};
            }
            var scope=request.ChangeScope;
            object revision=scope==null?null:RevisionMaterial(scope,files);
            if(scope!=null&&!String.IsNullOrEmpty(scope.MaterialHash))
                Util.Require(scope.MaterialHash==FingerprintOf(revision),"选中的意见或上一版差异已变化，请重新核对。");
            return Clients.ContextPayload(history,request.Text,files,request.Quote,prior,plan,level,
                discussion,ChangeNotes(scope),ChangeBoard(scope),revision);
        }
        void RegisterProposal(Message request,Message message,Proposal plan,List<Agent> reviewers){
            plan.RequireFinal(reviewers);
            message.Text=plan.Summary;
            if(plan.Edits.Count==0)return;
            plan.Status="incomplete";
            message.Kind="proposal";message.Proposal=plan;message.File=plan.File;
            var scope=request.ChangeScope;
            if(scope==null)return;
            plan.SourceRequestId=request.Id;plan.Version=scope.Version;plan.RepairDepth=scope.RepairDepth;
            plan.Baseline=scope.Baseline;
            scope.Baseline=null;
            plan.PreviousId=scope.PreviousId;plan.ReviewId=scope.ReviewId;
            var prior=Active.Messages.FirstOrDefault(m=>m.Id==plan.PreviousId&&m.Proposal!=null);
            if(prior!=null&&(prior.Proposal.Status=="pending"||prior.Proposal.Status=="incomplete"))
                foreach(var part in prior.Proposal.Parts())part.Status="superseded";
            var report=State.Reviews.FirstOrDefault(r=>r.Id==plan.ReviewId);
            if(report!=null&&!report.RevisionIds.Contains(message.Id))report.RevisionIds.Add(message.Id);
        }
    }
}
