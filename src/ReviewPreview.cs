using System;
using System.Collections.Generic;
using System.Linq;

namespace PairDesk {
    internal sealed class ReviewPart {
        internal ReviewSelection File;
        internal List<DeltaRow> Lines;
    }

    public partial class Controller {
        static ReviewSelection Selection(GitReviewFile f,string reason=""){
            // Even an excluded pathname can itself contain a credential. A local history
            // row needs a stable reference and a reason, never the credential.
            string path=Util.Sensitive(f.Path)?"已隐藏敏感路径 · "+Util.Clip(f.Fingerprint,8):f.Path;
            return new ReviewSelection{Scope=f.Scope,Path=path,OldPath=Util.Sensitive(f.OldPath)?"":f.OldPath,Status=f.Status,
                Fingerprint=f.Fingerprint,WorkHash=f.WorkHash,MatchesWorktree=f.MatchesWorktree,Writable=f.Writable,Reason=reason};
        }
        static string HashReviewData(object data){return Util.Digest(Util.Json.Serialize(data));}
        static string ReviewSelectionHash(ReviewReport report){
            return HashReviewData(new{report.Root,report.RoomId,report.Branch,report.Head,report.Level,report.Scope,
                report.Question,report.AgentIds,report.BoardIds,report.MemoryIds,report.AgentHash,report.BoardHash,
                report.MemoryHash,report.SnapshotHash,files=report.Files.Select(f=>new{f.Scope,f.Path,f.Fingerprint,f.FirstRow,f.LastRow}).ToArray()});
        }
        static string ScopeHash(GitScan scan,string scope){
            return HashReviewData(scan.ScopeEntries(scope).OrderBy(f=>f.Scope,StringComparer.Ordinal)
                .ThenBy(f=>f.Path,StringComparer.Ordinal).Select(f=>new{f.Path,f.OldPath,f.Scope,f.Status,f.Fingerprint,f.Skip}).ToArray());
        }
        void ValidateReviewScan(GitScan scan){
            Util.Require(State!=null&&Project!=null&&!Project.Personal,"请先选择一个 Git 项目。");
            Util.Require(scan!=null,"请先读取 Git 改动。");
            Util.Require(String.IsNullOrEmpty(scan.Error),scan.Error);
            Util.Require(String.Equals(scan.Root,Project.Root,StringComparison.OrdinalIgnoreCase),"工作区已变化，请重新读取当前项目。");
        }
        static List<ReviewPart> ReviewParts(GitScan scan,ReviewOptions options,ReviewReport report){
            Util.Require(options.Scope=="staged"||options.Scope=="unstaged","请选择已暂存或未暂存改动。");
            Util.Require(options.Files!=null&&options.Files.Count>0,"请先勾选至少一个可审文件。");
            var files=scan.ScopeEntries(options.Scope).ToList();
            var lookup=files.ToLookup(f=>f.Path,StringComparer.Ordinal);
            var selected=new HashSet<GitReviewFile>();
            var parts=new List<ReviewPart>();
            long minimumSize=0;
            foreach(var item in options.Files){
                var matches=lookup[item.Path].Where(entry=>String.IsNullOrEmpty(item.Scope)||item.Scope==entry.Scope).ToList();
                Util.Require(matches.Count==1,"选中的文件已变化或不属于本次范围，请重新勾选。");
                var f=matches[0];
                Util.Require(selected.Add(f),"同一份改动不能重复选择。");
                Util.Require(String.IsNullOrEmpty(item.Fingerprint)||item.Fingerprint==f.Fingerprint,
                    "选中的改动已更新，请核对新版差异后重新选择。");
                Util.Require(String.IsNullOrEmpty(f.Skip),f.Path+" 已跳过，"+f.Skip);
                Util.Require(f.Diff!=null&&!f.Diff.Clipped&&!String.IsNullOrEmpty(f.Fingerprint),"差异不完整，请缩小范围并重新读取。");
                Util.CheckShare(f.Path);Util.CheckShare(f.OldPath);
                int count=f.Diff.Rows.Count;
                bool whole=item.FirstRow==0&&item.LastRow==0;
                Util.Require(whole||(item.FirstRow>=1&&item.LastRow>=item.FirstRow&&item.LastRow<=count),
                    f.Path+" 的差异行号无效，请重新选择。");
                var slice=Selection(f);
                var rows=f.Diff.Rows;
                if(!whole){
                    slice.FirstRow=item.FirstRow;slice.LastRow=item.LastRow;
                    rows=rows.Skip(item.FirstRow-1).Take(item.LastRow-item.FirstRow+1).ToList();
                    if(rows.Count!=count){
                        Util.Require(rows.Any(r=>r.Op=="+"||r.Op=="-"),"选区只有上下文，请至少选中一行改动。");
                        report.Uncovered.Add(Selection(f,"仅共享差异第 "+item.FirstRow+"–"+item.LastRow+" 行，其他行未覆盖"));
                    }
                }
                // Reject an obviously oversized request before allocating a JSON tree for
                // thousands of changed files. The final exact serialized length is checked too.
                minimumSize+=rows.Sum(r=>30L+(r.Text??"").Length)+f.Path.Length;
                Util.Require(minimumSize<=Clients.Context[options.Level],"选中差异已超过当前档位的 "+
                    Clients.Context[options.Level].ToString("N0")+" 字上限，请缩小选区、减少文件或提高档位。");
                Util.CheckShare(String.Join("\n",rows.Select(r=>r.Text)));
                report.Files.Add(slice);
                parts.Add(new ReviewPart{File=slice,Lines=rows});
            }
            foreach(var f in files.Where(f=>!selected.Contains(f)))
                report.Uncovered.Add(Selection(f,!String.IsNullOrEmpty(f.Skip)?f.Skip:f.Scope=="untracked"?"未选择的未跟踪文件":"未选择"));
            report.SnapshotHash=ScopeHash(scan,options.Scope);
            return parts;
        }
        static string BoardRuleHash(string kind,string title,string body,int version){
            return HashReviewData(new{kind,title,body,version});
        }
        static string MemoryRuleHash(MemoryNote note){
            return HashReviewData(new{note.Title,note.Body,note.Updated});
        }
        static List<string> ReviewIds(List<string> ids){
            Util.Require(ids!=null&&ids.All(i=>!String.IsNullOrWhiteSpace(i))&&ids.Distinct().Count()==ids.Count,"选择中有无效或重复的条目。");
            return ids.ToList();
        }
        object ReviewBoard(ReviewReport r){
            var rows=new List<BoardExcerpt>();
            foreach(string id in r.BoardIds){
                var entry=State.Board.FirstOrDefault(b=>b.Id==id&&b.Enabled);
                Util.Require(entry!=null,"已选黑板条目已删除或停止共享，请重新核对。");
                Util.CheckShare(entry.Kind+"\n"+entry.Title+"\n"+entry.Content);
                var hash=BoardRuleHash(entry.Kind,entry.Title,entry.Content,entry.Version);
                r.Rules.Add(new ReviewRule{Id=id,Kind="board",Title=entry.Title,Version=entry.Version,Hash=hash});
                rows.Add(new BoardExcerpt{kind=entry.Kind,title=entry.Title,content=entry.Content,version=entry.Version});
            }
            r.BoardHash=HashReviewData(r.Rules.Where(x=>x.Kind=="board").ToArray());
            return rows.Count>0?new{items=rows.ToArray()}:null;
        }
        object ReviewMemory(ReviewReport r){
            var rows=new List<MemoryNote>();
            foreach(string id in r.MemoryIds){
                var note=State.UseMemory?State.Memory.FirstOrDefault(n=>n.Id==id&&n.Enabled):null;
                Util.Require(note!=null,"所选项目记忆已删除或停止共享，请重新核对。");
                Util.CheckShare(note.Title+"\n"+note.Body);
                r.Rules.Add(new ReviewRule{Id=id,Kind="memory",Title=note.Title,Hash=MemoryRuleHash(note)});
                rows.Add(note);
            }
            r.MemoryHash=HashReviewData(r.Rules.Where(x=>x.Kind=="memory").ToArray());
            return rows.Count>0?rows.Select(n=>new{title=n.Title,content=n.Body}).ToArray():null;
        }
        public string ReviewRulesChanged(ReviewReport report){
            try{
                var current=new ReviewReport{BoardIds=report.BoardIds,MemoryIds=report.MemoryIds};
                ReviewBoard(current);
                if(current.BoardHash!=report.BoardHash)return "共享黑板版本或内容已变化，请重新预览。";
                ReviewMemory(current);
                if(current.MemoryHash!=report.MemoryHash)return "项目记忆已变化，请重新预览。";
                return "";
            }catch(Exception ex){return Util.Message(ex);}
        }
        public string ReviewRuleText(ReviewReport report,ReviewRule rule){
            if(report==null||rule==null||!State.Reviews.Contains(report)||!report.Rules.Contains(rule))return "";
            if(rule.Kind=="board"){
                var item=State.Board.FirstOrDefault(b=>b.Id==rule.Id);
                if(item==null)return "";
                if(BoardRuleHash(item.Kind,item.Title,item.Content,item.Version)==rule.Hash)return item.Content;
                var rev=item.History.FirstOrDefault(h=>h.Version==rule.Version);
                if(rev!=null&&BoardRuleHash(rev.Kind,rev.Title,rev.Content,rev.Version)==rule.Hash)return rev.Content;
            }else{
                var note=State.Memory.FirstOrDefault(n=>n.Id==rule.Id);
                if(note!=null&&MemoryRuleHash(note)==rule.Hash)return note.Body;
            }
            return "";
        }
        List<Agent> ReviewAgents(List<string> ids,bool validate){
            Util.Require(ids!=null&&ids.Count>0&&ids.Count<=8,"请在管理助手中配置一位有复核权限的助手，最多选择 8 位。");
            var result=new List<Agent>();
            foreach(string id in ids){
                var a=Settings.Agents.FirstOrDefault(x=>x.Id==id&&x.Enabled&&x.CanReview);
                Util.Require(a!=null,"复核者已停用、移除或不再有复核权限，请重新选择。");
                var copy=a.Copy();
                copy.Validate(validate);result.Add(copy);
            }
            return result;
        }
        static string ReviewAgentHash(List<Agent> agents){
            return HashReviewData(agents.Select(a=>new{a.Id,a.Name,a.Provider,a.Model,a.Endpoint,a.Role,a.CanReview,
                a.CanModify,a.CanPropose,a.FinalApprover,a.AllowStreaming,a.InputPrice,a.OutputPrice,a.Currency}).ToArray());
        }
        // This short-lived comparison never becomes part of a report or retry ticket.
        static string ReviewCredentialHash(List<Agent> agents){
            return HashReviewData(agents.Select(a=>new{a.Id,a.Vault,a.SessionKey}).ToArray());
        }
        public string ReviewChanges(ReviewReport report,GitScan scan){
            try{
                ValidateReviewScan(scan);
                if(report==null||!String.Equals(report.Root,scan.Root,StringComparison.OrdinalIgnoreCase))return "工作区已变化，请回到原项目。";
                if(report.Stale)return String.IsNullOrEmpty(report.StaleReason)?"这份报告已过期，请重新审查。":report.StaleReason;
                if(report.SelectionHash!=ReviewSelectionHash(report))return "原审查目标、选区或接收方记录已变化，请重新审查。";
                if(report.Branch!=scan.Branch||report.Head!=scan.Head)return "Git 分支或提交已变化，请重新审查。";
                var lookup=scan.Files.ToLookup(f=>f.Path,StringComparer.Ordinal);
                foreach(var selected in report.Files){
                    var f=lookup[selected.Path].FirstOrDefault(x=>x.Scope==selected.Scope);
                    if(f==null||f.Fingerprint!=selected.Fingerprint||!String.IsNullOrEmpty(f.Skip)||f.Diff==null||f.Diff.Clipped)
                        return selected.Path+" 的被审版本已变化或无法读取，请重新审查。";
                }
                if(ScopeHash(scan,report.Scope)!=report.SnapshotHash)return "该范围的文件清单或内容已变化，请重新审查。";
                string rules=ReviewRulesChanged(report);if(rules!="")return rules;
                if(ReviewAgentHash(ReviewAgents(report.AgentIds,false))!=report.AgentHash)
                    return "接收助手、模型、权限或配置已变化，请重新预览。";
                return "";
            }catch(Exception ex){return Util.Message(ex);}
        }
        public ReviewPreview PreviewReview(GitScan scan,ReviewOptions options){
            return PrepareReview(scan,options,null,null,"start");
        }
        public ReviewPreview PreviewRetry(GitScan scan,ReviewReport report,ReviewTurn turn){
            return PrepareReview(scan,null,report,turn,"retry");
        }
        public ReviewPreview PreviewChallenge(GitScan scan,ReviewReport report){
            return PrepareReview(scan,null,report,null,"challenge");
        }
        static string ReviewDisplayHash(ReviewPreview preview){
            return HashReviewData(new{preview.Action,preview.Id,preview.Error,preview.Payload,preview.Budget,preview.Recipients});
        }
        ReviewPreview PrepareReview(GitScan scan,ReviewOptions options,ReviewReport existing,ReviewTurn retry,string action){
            var view=new ReviewPreview{Action=action};
            try{
                ValidateReviewScan(scan);
                Room room=Active;
                var intent=new ReviewIntent{State=State,Existing=existing,Action=action,Retry=retry,Round=1};
                if(action!="start"){
                    Util.Require(existing!=null&&State.Reviews.Contains(existing),"请从本项目的报告重新进入。");
                    room=State.Rooms.FirstOrDefault(r=>r.Id==existing.RoomId);
                    Util.Require(room!=null,"原群聊已不存在，请重新发起审查。");
                    string changed=ReviewChanges(existing,scan);
                    Util.Require(changed=="",changed);
                    if(action=="retry"){
                        Util.Require(existing.CanRetry(retry),"该回复已处理、正在审查或调用次数已达上限。");
                        intent.Disputes=retry.Disputes.ToList();intent.Round=retry.Round;
                    }else{
                        Util.Require(existing.CanChallenge(),"仅对未处理的真实分歧继续，请检查剩余轮数和调用上限。");
                        intent.Disputes=existing.DisputedIds();intent.Round=existing.Round+1;
                    }
                    options=existing.Options();
                }
                Util.Require(options!=null&&options.Level>=0&&options.Level<Clients.Context.Length,"请选择有效的审查档位。");
                var report=new ReviewReport{Root=scan.Root,Branch=scan.Branch,Head=scan.Head,Scope=options.Scope,Level=options.Level,
                    Question=(options.Question??"").Trim(),RoomId=room.Id,Round=intent.Round,AgentIds=ReviewIds(options.AgentIds),
                    BoardIds=ReviewIds(options.BoardIds),MemoryIds=ReviewIds(options.MemoryIds),
                    RoundLimit=room.DiscussionRounds,CallLimit=room.DiscussionBudget,TokenLimit=State.RunTokenBudget};
                if(existing!=null){
                    report.Id=existing.Id;report.Calls=existing.Calls;report.UsedTokens=existing.UsedTokens;
                    report.RoundLimit=Math.Min(existing.RoundLimit,report.RoundLimit);
                    report.CallLimit=Math.Min(existing.CallLimit,report.CallLimit);
                    report.TokenLimit=SmallerTokenLimit(existing.TokenLimit,report.TokenLimit);
                }
                view.Id=report.Id;
                Util.Require(report.Question.Length>0&&report.Question.Length<=4000,"请输入 1–4,000 字的审查目标。");
                Util.CheckShare(report.Question);
                var parts=ReviewParts(scan,options,report);
                var board=ReviewBoard(report);var memory=ReviewMemory(report);
                view.Payload=ReviewBody(report,parts,board,memory,existing,intent.Disputes);
                Util.CheckShare(view.Payload);
                Util.Require(view.Payload.Length<=Clients.Context[report.Level],"已选材料共 "+view.Payload.Length.ToString("N0")+
                    " 字，超过当前档位上限 "+Clients.Context[report.Level].ToString("N0")+" 字。请缩小选区、减少共享材料或提高档位。");
                var agents=ReviewAgents(report.AgentIds,true);
                report.AgentHash=ReviewAgentHash(agents);
                report.SelectionHash=ReviewSelectionHash(report);
                intent.CredentialsHash=ReviewCredentialHash(agents);
                var recipients=agents.Where(a=>retry==null||a.Id==retry.AgentId).ToList();
                Util.Require(report.RoundLimit>=report.Round&&report.RoundLimit<=Discussion.MaxRounds&&
                    report.CallLimit<=Discussion.MaxCalls&&recipients.Count>0&&report.Calls+recipients.Count<=report.CallLimit,
                    "本群剩余轮数或次数不足。请减少接收人，或在群聊讨论设置中调整上限后重新审查。");
                ReviewBudget(view,report,recipients);
                intent.Snapshot=report;intent.DisplayHash=ReviewDisplayHash(view);
                intent.Original=options;intent.OptionsHash=HashReviewData(options);
                if(existing!=null)intent.PriorHash=HashReviewData(existing);
                view.Intent=intent;
            }catch(Exception ex){view.Error=Util.Message(ex);}
            return view;
        }
        static int SmallerTokenLimit(int original,int current){
            return original==0?current:current==0?original:Math.Min(original,current);
        }
        static string ReviewBody(ReviewReport report,List<ReviewPart> parts,object board,object memory,ReviewReport existing,List<string> disputes){
            object focus=null;
            if(disputes.Count>0){
                // Deliberately omit transcripts, authors and votes. Follow-up requests contain
                // only the disputed conditions from the previous round, never a peer's reply.
                var turns=new HashSet<string>(existing.Turns.Where(t=>t.Round==report.Round-1&&t.Verdict=="reject").Select(t=>t.Id));
                var items=existing.Issues.Where(i=>disputes.Contains(i.Id)).Select(i=>new{
                    path=i.Path,side=i.Side,line=i.Line,cause=i.Cause,conditions=i.Evidence.Where(e=>turns.Contains(e.TurnId))
                        .Select(e=>new{trigger=e.Trigger,expected=e.Expected,basis=e.Basis,test=e.Test}).ToArray()}).ToArray();
                Util.Require(items.Length==disputes.Count&&items.All(i=>i.conditions.Length>0),"原分歧证据不完整，请重新审查。");
                focus=items;
            }
            return Util.Json.Serialize(new{task=report.Question,scope=report.Scope,
                files=parts.Select(p=>new{path=p.File.Path,oldPath=p.File.OldPath,scope=p.File.Scope,status=p.File.Status,
                    lines=p.Lines.Select(r=>new{old=r.Old,@new=r.New,op=r.Op,text=r.Text}).ToArray()}).ToArray(),
                board=board,projectNotes=memory,disputes=focus});
        }
        void ReviewBudget(ReviewPreview view,ReviewReport report,List<Agent> agents){
            var totals=new Dictionary<string,decimal>();int unknown=0,subscriptions=0;
            long input=0;
            foreach(var a in agents){
                string system=ReviewProtocol.Instructions(a,report.Level,report.Round>1);
                Util.CheckShare(system);
                input+=(view.Payload.Length+system.Length)/3+200;
                decimal? price=Estimate(a,system,view.Payload,report.Level);
                string text;
                if(a.Cli){subscriptions++;text="使用订阅额度";}
                else if(!price.HasValue){unknown++;text="费用未知";}
                else{
                    if(!totals.ContainsKey(a.Currency))totals[a.Currency]=0;
                    totals[a.Currency]+=price.Value;text="预计预留 "+a.Currency+" "+price.Value.ToString("0.########");
                }
                view.Recipients.Add(new ReviewRecipient{AgentId=a.Id,Name=a.Name,Provider=a.Provider,Model=a.Model,
                    Role=a.Role,Final=a.FinalApprover,System=system,Budget=text,Currency=a.Currency,Cli=a.Cli});
            }
            var labels=new List<string>{"第 "+report.Round+" / "+report.RoundLimit+" 轮",
                agents.Count+" 次调用（已用 "+report.Calls+" / "+report.CallLimit+"）",
                "预计输入约 "+input.ToString("N0")+" tokens，每位最多输出 "+Clients.Budgets[report.Level].ToString("N0")};
            if(report.TokenLimit>0)labels.Add("本轮剩余 "+Math.Max(0L,report.TokenLimit-report.UsedTokens).ToString("N0")+" tokens");
            foreach(var total in totals)labels.Add("预计预留 "+total.Key+" "+total.Value.ToString("0.########"));
            if(unknown>0)labels.Add(unknown+" 位费用未知");
            if(subscriptions>0)labels.Add(subscriptions+" 位使用订阅额度");
            view.Budget=String.Join(" · ",labels);
            Util.Require(report.TokenLimit==0||input+report.UsedTokens<=report.TokenLimit,
                "预计输入已超出本轮 token 预算。请减少文件或接收人，或提高预算后重新审查。");
            foreach(var currency in agents.Where(a=>!a.Cli).Select(a=>a.Currency).Distinct()){
                var limit=DailyLimit(currency);if(!limit.HasValue)continue;
                Util.Require(limit.Value>0,"每日 "+currency+" 预算为 0，请在设置中调整预算或更换接收人。");
                Util.Require(agents.Where(a=>!a.Cli&&a.Currency==currency).All(a=>a.InputPrice.HasValue&&a.OutputPrice.HasValue),
                    "已启用每日 "+currency+" 预算，请先在管理助手中补齐输入和输出单价。");
                var account=BudgetFor(currency);
                decimal remaining=limit.Value-account.Held-account.Spent;
                Util.Require(totals[currency]<=remaining,"每日 "+currency+" 预算不足，剩余 "+Math.Max(0m,remaining).ToString("0.########")+
                    "，本次需预留 "+totals[currency].ToString("0.########")+"。请缩小范围、降低档位或调整设置。");
            }
        }
    }
}
