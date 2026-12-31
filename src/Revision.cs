using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace PairDesk {
    // A saved revision is separate from the chat textbox. It contains only the user's
    // instructions and references. Source text, response copies and keys are never saved.
    public sealed class SavedRevision {
        public string SourceId="",Text="",LeadId="";
        public int Level;
        public List<string> ReviewerIds=new List<string>(),OpinionIds=new List<string>(),BoardIds=new List<string>(),MemoryIds=new List<string>();
        public List<Attachment> Files=new List<Attachment>();
    }
    internal sealed class RevisionFile {
        internal string Path="",Note="",Blocked="";
        internal SourceFile Current;
        internal Delta Comparison;
        internal int First,Last;
        internal bool Selected,Reselect;
    }
    internal sealed class RevisionOpinion {
        internal string Id,Label,Text,Path;
        internal bool Selected;
    }
    internal sealed class RevisionDraft {
        internal WorkspaceState State;
        internal Room Room;
        internal Message Parent;
        internal ReviewReport Report;
        internal string SourceId,Text="",LeadId="",ScanHash="",SourceHash="";
        internal int Level;
        internal List<string> ReviewerIds=new List<string>(),BoardIds=new List<string>(),MemoryIds=new List<string>(),Warnings=new List<string>();
        internal List<RevisionFile> Files=new List<RevisionFile>();
        internal List<RevisionOpinion> Opinions=new List<RevisionOpinion>();
        internal bool Split,FullBoard,TechnicalOnly;
        internal void CheckOwner(WorkspaceState current){
            Util.Require(State==current&&current.Rooms.Contains(Room)&&
                (Parent==null?current.Reviews.Contains(Report)&&Report.RoomId==Room.Id&&Report.Status!="running":
                    Room.Messages.Contains(Parent)&&Parent.Proposal!=null&&
                    (Parent.Proposal.Status=="pending"||Parent.Proposal.Status=="incomplete"||Parent.Proposal.Status=="superseded")),
                "原项目、群聊或提议状态已变化，请重新打开修订。");
        }
    }
    internal sealed class RevisionPreview {
        internal RevisionDraft Draft;
        internal string Payload,Budget,Stamp,CredentialHash;
        internal Message Request;
        internal List<string> Systems=new List<string>();
        internal List<Agent> Agents;
        internal List<Attachment> Files;
        internal int Used;
    }

    public partial class Controller {
        static List<RevisionOpinion> ProposalOpinions(Room room,Message prior){
            var result=new List<RevisionOpinion>();
            var p=prior.Proposal;
            // Old automatic repairs reused their parent's request ID. Only use messages
            // following this particular candidate, never an adjacent version's votes.
            foreach(var m in room.Messages.Skip(room.Messages.IndexOf(prior)+1).Where(m=>m.Request==prior.Request)){
                if(m.Proposal!=null)break;
                if(m.Kind!="review")continue;
                string verdict=Util.ReviewVerdict(m.Text);
                string label=(p.FinalIds.Contains(m.Sender)?"终审 · ":"复核 · ")+m.Name+
                    (verdict=="approve"?" · 通过":verdict=="reject"?" · 反对":" · 未标明结论");
                result.Add(new RevisionOpinion{Id=m.Id,Label=label,Text=m.Text,Selected=verdict!="approve"});
            }
            if(result.Count==0&&!String.IsNullOrWhiteSpace(p.Review))
                result.Add(new RevisionOpinion{Id=prior.Id,Label="原始复核意见",Text=p.Review,Selected=true});
            return result;
        }
        static List<RevisionOpinion> ReportOpinions(ReviewReport report){
            var result=new List<RevisionOpinion>();
            foreach(var i in report.Issues){
                string label=i.Severity+" · "+i.Path+(i.Line>0?" · "+(i.Side=="old"?"旧":"新")+"版第 "+i.Line+" 行":"");
                var entries=i.Evidence.Select(e=>e.Name+" · "+e.Trigger+"\n预期  "+e.Expected+
                    "\n依据  "+e.Basis+(String.IsNullOrWhiteSpace(e.Rule)?"":"\n约定  "+e.Rule)+"\n建议用例  "+e.Test);
                result.Add(new RevisionOpinion{Id=i.Id,Label=label,Path=i.Path,Text=i.Cause+"\n"+String.Join("\n\n",entries),Selected=!i.Handled});
            }
            foreach(var t in report.Latest().Where(t=>(t.Verdict=="invalid"||t.Verdict=="reject"||t.Verdict=="abstain")&&
                !String.IsNullOrWhiteSpace(t.Text)&&report.Issues.All(i=>i.Evidence.All(e=>e.TurnId!=t.Id))))
                result.Add(new RevisionOpinion{Id=t.Id,Label=t.Name+" · 需人工判断",Text=t.Text});
            return result;
        }
        internal static IEnumerable<Edit> SelectedPriorEdits(Proposal part,IEnumerable<Attachment> files){
            // A Delta contains local context. Never forward it wholesale, even for a
            // previously authorized proposal whose selection has now been narrowed.
            var file=files.FirstOrDefault(f=>f.Path==part.File&&f.Hash==part.BeforeHash);
            if(file==null)return Enumerable.Empty<Edit>();
            return part.Edits.Where(e=>file.Text.Contains(e.Before.Replace("\r\n","\n")));
        }
        object RevisionMaterial(ChangeScope scope,List<Attachment> files){
            var room=Active;
            if(!String.IsNullOrEmpty(scope.TestId)){
                var test=room.Messages.FirstOrDefault(m=>m.Id==scope.TestId&&m.Request==scope.PreviousId&&m.Test!=null);
                Util.Require(test!=null&&test.Test.Status=="failed"&&!test.Test.Redacted,"原失败测试记录已变化或无法安全共享。");
                var source=room.Messages.FirstOrDefault(m=>m.Id==scope.PreviousId&&m.Proposal!=null);
                Util.Require(source!=null&&source.Proposal.Status=="applied","原写入已撤销，不能沿用该测试结果。");
                var task=room.Messages.FirstOrDefault(m=>m.Id==source.Request);
                return new{task=task==null?"":Util.Clip(task.Text,3000),test=new{command=test.Test.Command,
                    exitCode=test.Test.ExitCode,output=test.Test.Output},note="仅上一版已执行测试。当前候选尚未运行测试。"};
            }
            if(String.IsNullOrEmpty(scope.PreviousId)&&String.IsNullOrEmpty(scope.ReviewId))return null;
            List<RevisionOpinion> available;
            object previous=null;
            if(!String.IsNullOrEmpty(scope.PreviousId)){
                var parent=room.Messages.FirstOrDefault(m=>m.Id==scope.PreviousId&&m.Proposal!=null);
                Util.Require(parent!=null,"上一版提议已不可用，请重新发起。");
                available=ProposalOpinions(room,parent);
                previous=parent.Proposal.Parts().Select(p=>new{path=p.File,
                        edits=SelectedPriorEdits(p,files).Select(e=>new{before=e.Before,after=e.After}).ToArray()})
                    .Where(p=>p.edits.Length>0).ToArray();
            }else{
                var report=State.Reviews.FirstOrDefault(r=>r.Id==scope.ReviewId&&r.RoomId==room.Id);
                Util.Require(report!=null,"原审查报告已不可用，请重新发起。");
                available=ReportOpinions(report);
            }
            var selected=scope.OpinionIds.Select(id=>available.FirstOrDefault(i=>i.Id==id)).ToList();
            Util.Require(selected.All(i=>i!=null),"选中的复核意见已变化，请重新核对。");
            if(scope.TechnicalOnly){
                var seen=new HashSet<string>();
                var reduced=new List<RevisionOpinion>();
                foreach(var item in selected){
                    var safe=TechnicalLines(item.Text,files.Select(f=>f.Text));
                    Util.Require(safe!="","异议无法自动处理，请核对原文。");
                    if(seen.Add(safe))reduced.Add(new RevisionOpinion{Label=item.Label,Text=safe});
                }
                selected=reduced;
                Util.Require(selected.Count>0,"没有明确的技术异议。");
            }
            return new{previousEdits=previous,feedback=selected.Select(i=>new{source=i.Label,text=i.Text}).ToArray(),
                note="以上是上一版的静态意见与历史位置。仅当前 files 内的选区可修改，基于当前原文给出完整替换。"};
        }
        static List<Attachment> OriginalRefs(Proposal p,ChangeScope original){
            if(original!=null&&original.Selections.Count>0)return SelectionRefs(original.Selections);
            // v0.6 stores post-write selection ends for automatic repair. Invert the
            // newline delta to recover the original selection in an unapplied proposal.
            return p.Parts().Select(part=>new Attachment{Path=part.File,Hash=part.BeforeHash,First=part.SelectionFirst,
                Last=part.SelectionLast-part.Edits.Sum(e=>e.After.Count(c=>c=='\n')-e.Before.Count(c=>c=='\n'))}).ToList();
        }
        static RevisionFile ReadRevisionFile(Workspace workspace,Attachment reference,ReviewSelection fromGit,GitReviewFile reviewed){
            var item=new RevisionFile{Path=reference.Path};
            try{
                if(fromGit!=null){
                    if(reviewed==null||!String.IsNullOrEmpty(reviewed.Skip)||reviewed.Fingerprint!=fromGit.Fingerprint)
                        throw new UserError("无法还原被审版本，请先重新审查。");
                    Util.Require(reviewed.Writable,"删除项、只读或受保护的文件不能作为修改附件。");
                }
                var current=item.Current=workspace.Read(item.Path,true);
                if(fromGit!=null){
                    if(!reviewed.MatchesWorktree||current.Hash!=reviewed.WorkHash){
                        item.Comparison=CompareText.Compare(reviewed.RightText,current.Text);
                        item.Reselect=true;
                        item.Note=(fromGit.Scope=="staged"?"暂存版":"被审版本")+"与工作区不同。请对照两版，在当前文件重新选择行号。";
                        return item;
                    }
                    IEnumerable<DeltaRow> rows=reviewed.Diff.Rows;
                    if(fromGit.FirstRow>0)rows=rows.Skip(fromGit.FirstRow-1).Take(fromGit.LastRow-fromGit.FirstRow+1);
                    var numbers=rows.Where(r=>r.New>0).Select(r=>r.New).Distinct().OrderBy(n=>n).ToList();
                    if(numbers.Count==0||numbers.Last()-numbers.First()+1!=numbers.Count){
                        item.Reselect=true;
                        item.Note=numbers.Count==0?"选区没有对应的新行，请在当前文件明确选择。":"原差异有多段，不能默认分享中间的未选内容。请为本批选择连续范围。";
                        return item;
                    }
                    item.First=numbers.First();item.Last=numbers.Last();
                }else{
                    if(current.Hash!=reference.Hash||reference.First<1||reference.Last<reference.First||reference.Last>current.LineCount){
                        item.Reselect=true;
                        item.Note=current.Hash!=reference.Hash?"原文件已变化，请按当前文件重新选择。":"早期提议缺少准确行号，请重新选择。";
                        return item;
                    }
                    item.First=reference.First;item.Last=reference.Last;
                }
                item.Selected=true;
            }catch(Exception ex){item.Blocked=Util.Message(ex);item.Current=null;}
            return item;
        }
        static string RevisionScanStamp(ReviewReport report,GitScan scan){
            return FingerprintOf(new{scan.Root,scan.Branch,scan.Head,files=report.Files.Select(s=>{
                var f=scan.Files.FirstOrDefault(x=>x.Path==s.Path&&x.Scope==s.Scope);
                return f==null?null:new{f.Path,f.Scope,f.Fingerprint,f.WorkHash,f.Writable,f.MatchesWorktree,f.Skip};
            }).ToArray()});
        }
        internal async Task<RevisionDraft> PrepareRevision(Message parent,ReviewReport report=null,GitScan scan=null,
            IEnumerable<ReviewIssue> selected=null){
            Util.Require((parent==null)!=(report==null),"请选择一份提议或审查报告。");
            var room=report==null?Active:State.Rooms.FirstOrDefault(r=>r.Id==report.RoomId);
            Util.Require(room!=null,"原群聊已不存在，请重新选择项目。");
            var draft=new RevisionDraft{State=State,Room=room,Parent=parent,Report=report,SourceId=parent==null?report.Id:parent.Id};
            draft.CheckOwner(State);
            var workspace=Project;
            var team=Members(room);
            var lead=team.FirstOrDefault(a=>a.CanModify&&!a.FinalApprover);
            var refs=new List<Attachment>();
            var choices=selected==null?null:selected.ToList();
            if(parent!=null){
                var p=parent.Proposal;
                var original=ScopeOf(p,room);
                var request=room.Messages.FirstOrDefault(m=>m.Id==parent.Request);
                refs=OriginalRefs(p,original);
                draft.LeadId=parent.Sender;
                draft.ReviewerIds=original!=null?original.Team.Skip(1).Select(a=>a.Id).ToList():
                    request!=null&&request.Round!=null?request.Round.Skip(1).Select(a=>a.AgentId).ToList():p.FinalIds.ToList();
                draft.Level=original==null?room.Level:original.Level;
                draft.Text="请按所选意见修订上一版提议，基于当前附件给出完整的最小改动。"+
                    (request==null?"":"\n原任务  "+Util.Clip(request.Text,3000));
                draft.Opinions=ProposalOpinions(room,parent);
                if(original!=null)draft.Warnings.AddRange(ScopeChanges(original,room));
                else draft.Warnings.Add("早期提议缺少模型与共享材料指纹，请重新核对。");
                draft.FullBoard=original!=null&&original.FullBoard;
                if(original!=null&&original.BoardIds!=null)draft.BoardIds=original.BoardIds.ToList();
                else draft.BoardIds=State.Board.Where(b=>b.Enabled).OrderByDescending(b=>b.Updated).Take(SharedBoard().Count).Select(b=>b.Id).ToList();
                if(original!=null&&original.MemoryIds!=null)draft.MemoryIds=original.MemoryIds.ToList();
                else if(State.UseMemory)draft.MemoryIds=State.Memory.Where(n=>n.Enabled).Select(n=>n.Id).ToList();
            }else{
                ValidateReviewScan(scan);
                Util.Require(String.Equals(report.Root,workspace.Root,StringComparison.OrdinalIgnoreCase),"审查记录不属于当前项目。");
                Util.Require(choices==null||choices.All(i=>report.Issues.Contains(i)),"选中的问题不属于本报告。");
                draft.SourceHash=ReviewSelectionHash(report);
                Util.Require(report.SelectionHash==draft.SourceHash,"原审查选区记录已变化，请重新审查后再发起修订。");
                draft.ScanHash=RevisionScanStamp(report,scan);
                var changed=ReviewChanges(report,scan);
                if(changed!="")draft.Warnings.Add(changed);
                draft.Level=report.Level;draft.FullBoard=true;
                draft.Text="请针对选中的审查意见，核对触发条件并修订当前工作区选区。只提出最小改动，说明还需要哪些验证。";
                draft.Opinions=ReportOpinions(report);
                if(choices!=null)foreach(var item in draft.Opinions)item.Selected=choices.Any(i=>i.Id==item.Id);
                draft.BoardIds=report.BoardIds.ToList();draft.MemoryIds=report.MemoryIds.ToList();
                lead=team.FirstOrDefault(a=>a.CanModify&&!a.FinalApprover&&!report.AgentIds.Contains(a.Id))??lead;
                draft.LeadId=lead==null?"":lead.Id;
                draft.ReviewerIds=report.AgentIds.Where(id=>id!=draft.LeadId&&team.Any(a=>a.Id==id&&a.CanReview)).ToList();
                if(draft.ReviewerIds.Count==0)draft.Warnings.Add("本群缺少原审查复核者，请核对成员并选择一位独立复核者。");
                refs=report.Files.Select(f=>new Attachment{Path=f.Path,Hash=f.WorkHash}).ToList();
            }
            foreach(var id in RequiredFinals(room).Select(a=>a.Id))if(!draft.ReviewerIds.Contains(id))draft.ReviewerIds.Add(id);
            var selections=report==null?new List<ReviewSelection>():report.Files.Select(s=>s.Copy()).ToList();
            draft.Files=await Task.Run(()=>refs.Select(f=>{
                var range=selections.FirstOrDefault(s=>s.Path==f.Path);
                var git=range==null?null:scan.Files.FirstOrDefault(x=>x.Path==f.Path&&x.Scope==range.Scope);
                return ReadRevisionFile(workspace,f,range,git);
            }).ToList());
            draft.CheckOwner(State);
            if(report!=null&&choices!=null&&report.Issues.Count>0)
                foreach(var f in draft.Files)f.Selected=f.Selected&&choices.Any(i=>i.Path==f.Path);
            if(draft.Files.Count(f=>f.Selected)>4){
                foreach(var f in draft.Files)f.Selected=false;
                draft.Warnings.Add("已超过 4 个可修改文件，请明确选择本批文件。其余文件仍可在原记录中另起一批。");
            }
            var saved=room.RevisionDrafts.FirstOrDefault(r=>r.SourceId==draft.SourceId);
            if(saved!=null){
                draft.Text=saved.Text;draft.Level=saved.Level;draft.LeadId=saved.LeadId;
                draft.ReviewerIds=saved.ReviewerIds.ToList();draft.BoardIds=saved.BoardIds.ToList();draft.MemoryIds=saved.MemoryIds.ToList();
                if(choices==null)foreach(var op in draft.Opinions)op.Selected=saved.OpinionIds.Contains(op.Id);
                foreach(var f in draft.Files){
                    var old=saved.Files.FirstOrDefault(a=>a.Path==f.Path);
                    f.Selected=old!=null&&f.Current!=null&&f.Current.Hash==old.Hash;
                    if(f.Selected){f.First=old.First;f.Last=old.Last;}
                    else if(old!=null){f.First=f.Last=0;f.Note="保存草稿后文件已变化，请重新选择。";}
                }
                draft.Warnings.Add("已恢复单独保存的修订草稿，请核对本次选区与意见。");
            }
            draft.BoardIds.RemoveAll(id=>!State.Board.Any(b=>b.Enabled&&b.Id==id));
            draft.MemoryIds.RemoveAll(id=>!State.UseMemory||!State.Memory.Any(n=>n.Enabled&&n.Id==id));
            draft.ReviewerIds.RemoveAll(id=>!team.Any(a=>a.Id==id&&a.CanReview));
            return draft;
        }
        internal void SaveRevision(RevisionDraft draft){
            draft.CheckOwner(State);
            Util.Require(draft.Text.Length<=8000,"草稿最多 8,000 字。");Util.CheckShare(draft.Text);
            var saved=new SavedRevision{SourceId=draft.SourceId,Text=draft.Text,LeadId=draft.LeadId,Level=draft.Level,
                OpinionIds=draft.Opinions.Where(o=>o.Selected).Select(o=>o.Id).ToList(),ReviewerIds=draft.ReviewerIds.ToList(),
                BoardIds=draft.BoardIds.ToList(),MemoryIds=draft.MemoryIds.ToList(),
                Files=draft.Files.Where(f=>f.Selected&&f.Current!=null).Select(f=>new Attachment{
                    Path=f.Path,Hash=f.Current.Hash,First=f.First,Last=f.Last}).ToList()};
            var list=draft.Room.RevisionDrafts;
            list.RemoveAll(s=>s.SourceId==draft.SourceId);list.Add(saved);Save();
        }
    }
}
