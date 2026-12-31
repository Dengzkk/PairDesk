using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace PairDesk {
    public partial class Controller {
        List<Agent> RevisionTeam(RevisionDraft draft){
            var room=draft.Room;
            var members=Members(room);
            var author=members.FirstOrDefault(a=>a.Id==draft.LeadId&&a.CanModify&&!a.FinalApprover);
            Util.Require(author!=null,"请在原群选择一位有改码权限、且不担任终审的主笔。");
            var ids=draft.ReviewerIds;
            Util.Require(ids.Count>=1&&ids.Count<=7&&ids.Distinct().Count()==ids.Count&&!ids.Contains(author.Id),
                "请为主笔选择 1–7 位不同的复核者。主笔不能复核自己的提议。");
            var reviewers=ids.Select(id=>members.FirstOrDefault(a=>a.Id==id&&a.CanReview)).ToList();
            Util.Require(reviewers.All(a=>a!=null),"有复核者已离开本群、停用或权限变化，请重新选择。");
            var required=RequiredFinals(room).Select(a=>a.Id).ToList();
            if(draft.Parent!=null)required.AddRange(draft.Parent.Proposal.FinalIds);
            else required.AddRange(draft.Report.Turns.Where(t=>t.Final).Select(t=>t.AgentId));
            foreach(var id in required.Distinct()){
                var a=Settings.Agents.FirstOrDefault(x=>x.Id==id);
                Util.Require(a!=null&&a.FinalApprover&&reviewers.Contains(a),
                    "缺少原终审员"+(a==null?"":" "+a.Name)+"，请先在原群恢复其成员身份与终审权限。");
            }
            var result=new[]{author}.Concat(reviewers).Select(a=>a.Copy()).ToList();
            foreach(var a in result)a.Validate(true);
            return result;
        }
        string RevisionStamp(RevisionPreview preview){
            return FingerprintOf(new{preview.Draft.SourceId,preview.Draft.ScanHash,preview.Request.ChangeScope,
                preview.Payload,preview.Systems,preview.Budget,team=ReviewAgentHash(preview.Agents),State.RunTokenBudget,Settings.DailyCny,Settings.DailyUsd});
        }
        internal RevisionPreview PreviewRevision(RevisionDraft draft){
            draft.CheckOwner(State);
            if(boundRoom!=draft.Room)return new Controller(Owner,draft.Room).PreviewRevision(draft);
            string text=(draft.Text??"").Trim();
            Util.Require(text.Length>=1&&text.Length<=8000,"请填写 1–8,000 字修订要求。");Util.CheckShare(text);
            int level=draft.Level;
            Util.Require(level>=0&&level<Clients.Context.Length,"请选择有效的调用档位。");
            var agents=RevisionTeam(draft);
            var selected=draft.Files.Where(f=>f.Selected).ToList();
            Util.Require(selected.Count>0&&selected.Count<=4,"本批请选择 1–4 个可修改文件。");
            Util.Require(selected.Select(f=>f.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count()==selected.Count,"不能重复选择文件。");
            Util.Require(draft.Split||selected.Count==draft.Files.Count,"本批未包含所有文件。请确认拆批，其余文件保留在原记录中。");
            var files=new List<Attachment>();
            foreach(var f in selected){
                var current=f.Current;
                Util.Require(current!=null&&current.Writable&&String.IsNullOrEmpty(f.Blocked)&&current.Path==f.Path,
                    f.Path+" 目前无法作为可修改附件。");
                Util.Require(f.First>=1&&f.Last>=f.First&&f.Last<=current.LineCount,
                    f.Path+" 请按工作区当前文件选择有效行号。");
                string part=current.Range(f.First,f.Last);
                Util.Require(!String.IsNullOrWhiteSpace(part),f.Path+" 的选区没有内容。");
                Util.CheckShare(f.Path);Util.CheckShare(part);
                files.Add(new Attachment{Path=f.Path,First=f.First,Last=f.Last,Hash=current.Hash,Text=part});
            }
            var board=ReviewIds(draft.BoardIds);var memory=ReviewIds(draft.MemoryIds);
            Util.Require(board.All(id=>State.Board.Any(b=>b.Enabled&&b.Id==id)),"共享黑板条目已停用或移除，请重新核对。");
            Util.Require(memory.All(id=>State.UseMemory&&State.Memory.Any(n=>n.Enabled&&n.Id==id)),"项目记忆已停用或移除，请重新核对。");
            var scope=CaptureScope(agents,files,level,board,memory,draft.FullBoard);
            var linkedTask=State.ProjectTasks.FirstOrDefault(t=>t.RoomId==draft.Room.Id);
            if(linkedTask!=null)BindRules(scope,linkedTask.DecisionId);
            if(draft.Parent!=null){
                var p=draft.Parent.Proposal;
                scope.PreviousId=draft.Parent.Id;scope.Version=p.Version+1;scope.ReviewId=p.ReviewId;scope.RepairDepth=p.RepairDepth;
            }else scope.ReviewId=draft.Report.Id;
            scope.OpinionIds=draft.Opinions.Where(o=>o.Selected).Select(o=>o.Id).ToList();
            scope.TechnicalOnly=draft.TechnicalOnly;
            if(draft.Report!=null)Util.Require(ReviewSelectionHash(draft.Report)==draft.SourceHash,"原审查选区已变化，请重新核对。");
            scope.MaterialHash=FingerprintOf(RevisionMaterial(scope,files));
            var request=new Message{Sender="user",Color="user",Name=Settings.Owner,Text=text,Mode="修订 · "+Clients.Levels[level],
                File=String.Join("\n",files.Select(a=>a.Path+"  "+a.First+"–"+a.Last+" 行")),ChangeScope=scope};
            var view=new RevisionPreview{Draft=draft,Request=request,Agents=agents,CredentialHash=ReviewCredentialHash(agents),Files=files};
            view.Payload=TurnPayload(request,new Room(),files,new List<string>(),null,level,"propose");
            Util.CheckShare(view.Payload);
            Util.Require(view.Payload.Length<=Clients.Context[level],"修订材料共 "+view.Payload.Length.ToString("N0")+" 字，超过当前档位的 "+
                Clients.Context[level].ToString("N0")+" 字。请缩小范围、减少意见或提高档位。");
            view.Budget=ProjectBudget(agents,2,level,files.Count,view.Payload,view.Systems);
            view.Stamp=RevisionStamp(view);
            return view;
        }
        string ProjectBudget(List<Agent> agents,int mode,int level,int fileCount,string payload,List<string> systems,bool reviewOnly=false){
            var totals=new Dictionary<string,decimal>();
            int unknown=0,subscription=0;
            long input=0;
            foreach(var a in agents){
                string system=Clients.SystemPrompt(a,mode,level,reviewOnly?"review":mode==0?"chat":a==agents[0]?"propose":"review",fileCount);
                Util.CheckShare(system);systems.Add(system);input+=(system.Length+payload.Length)/3+200;
                if(a.Cli){subscription++;continue;}
                var estimate=Estimate(a,system,payload,level);
                var limit=DailyLimit(a.Currency);
                if(limit.HasValue){
                    Util.Require(limit.Value>0,"每日 "+a.Currency+" 预算为 0，已暂停调用。");
                    Util.Require(estimate.HasValue,"请先填写 "+a.Name+" 的输入与输出单价。");
                }
                if(!estimate.HasValue){unknown++;continue;}
                if(!totals.ContainsKey(a.Currency))totals.Add(a.Currency,0);
                totals[a.Currency]+=estimate.Value;
            }
            Util.Require(State.RunTokenBudget==0||input<=State.RunTokenBudget,"预计输入已超过本轮 token 预算，请减少材料或提高预算。");
            var notes=new List<string>{agents.Count+" 次调用",Clients.Levels[level]+" · 每位最多输出 "+Clients.Budgets[level].ToString("N0")+" tokens"};
            foreach(var pair in totals){
                var limit=DailyLimit(pair.Key);
                if(limit.HasValue){
                    var account=BudgetFor(pair.Key);
                    Util.Require(limit.Value-account.Held-account.Spent>=pair.Value,"每日 "+pair.Key+" 预算不足。请缩小范围、降低档位或调整预算。");
                }
                notes.Add("按当前材料估算 "+pair.Key+" "+pair.Value.ToString("0.########"));
            }
            if(unknown>0)notes.Add(unknown+" 位费用未知");
            if(subscription>0)notes.Add(subscription+" 位使用订阅额度");
            return String.Join("  ·  ",notes);
        }
        internal Task<Message> SendRevision(RevisionPreview preview,bool confirmed,Action accepted=null){
            return DispatchRevision(preview,confirmed,accepted,null);
        }
        async Task<Message> DispatchRevision(RevisionPreview preview,bool confirmed,Action accepted,CancellationTokenSource chain){
            Util.Require(confirmed&&preview!=null&&preview.Draft!=null,"请先核对修订预览并明确确认。");
            var draft=preview.Draft;
            draft.CheckOwner(State);
            if(boundRoom==null){
                Util.Require(ActiveCount<Settings.MaxParallel,"已达到同时运行的群聊上限，请稍后再试。");
                return await new Controller(Owner,draft.Room).SendRevision(preview,confirmed,accepted);
            }
            if(chain==null)EnsureFree();
            else Util.Require(chain==Running&&allowance!=null&&allowance.Automatic,"自动修订授权已失效。");
            Util.Require(boundRoom==draft.Room&&Interlocked.Exchange(ref preview.Used,1)==0,"这份预览已使用，请重新核对。");
            var workspace=Project;
            var session=Running=chain??new CancellationTokenSource();
            try{
                StartTime=DateTime.UtcNow;Progress="正在核对修订选区";ProgressChanged();
                var refs=SelectionRefs(preview.Files);
                var task=State.ProjectTasks.FirstOrDefault(t=>t.RoomId==draft.Room.Id);
                var scan=await Task.Run(()=>{
                    ProjectScope.CheckReuse(workspace,task,refs,session.Token);
                    var git=draft.Report==null?null:GitReview.Scan(workspace,session.Token);
                    foreach(var file in refs){
                        session.Token.ThrowIfCancellationRequested();
                        var current=workspace.Read(file.Path,true);
                        Util.Require(current.Hash==file.Hash,file.Path+" 在预览后已变化，请重新打开并选择。");
                    }
                    return git;
                },session.Token);
                session.Token.ThrowIfCancellationRequested();
                draft.CheckOwner(State);
                if(scan!=null){
                    ValidateReviewScan(scan);
                    Util.Require(RevisionScanStamp(draft.Report,scan)==draft.ScanHash,"Git 版本或工作区在预览后已变化，请重新打开修订。");
                }
                var problem=ScopeChanges(preview.Request.ChangeScope,draft.Room).FirstOrDefault();
                Util.Require(problem==null,problem+"，请重新打开修订。");
                var fresh=PreviewRevision(draft);
                Util.Require(preview.Stamp==RevisionStamp(preview)&&preview.Stamp==fresh.Stamp&&preview.CredentialHash==fresh.CredentialHash,
                    "选区、意见、模型配置或预算在预览后已变化，请重新核对。");
                if(accepted!=null)accepted();
                session.Token.ThrowIfCancellationRequested();
                draft.Room.RevisionDrafts.RemoveAll(s=>s.SourceId==draft.SourceId);
                return await Exchange(fresh.Request,new Room(),fresh.Agents,fresh.Files,2,fresh.Request.ChangeScope.Level,"",session);
            }finally{
                ActiveAgent=Progress=ProgressNote="";CurrentRound=null;
                if(chain==null){Running=null;session.Dispose();}
                Save();Updated();
            }
        }
    }
}
