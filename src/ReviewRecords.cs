using System;
using System.Collections.Generic;
using System.Linq;

namespace PairDesk {
    // Row numbers address the visible diff, not the current working file. (0,0) means the
    // whole diff. A narrowed selection has inclusive, one-based endpoints.
    public sealed class ReviewSelection {
        public string Path="",Scope="",Fingerprint="",Status="",OldPath="",WorkHash="",Reason="";
        public int FirstRow,LastRow;
        public bool MatchesWorktree,Writable;
        internal ReviewSelection Copy(){return (ReviewSelection)MemberwiseClone();}
    }

    public sealed class ReviewOptions {
        public string Scope="unstaged",Question="检查所选改动是否违反项目约定，优先寻找可复现的错误、边界条件和回归风险。";
        public int Level=1;
        public List<string> AgentIds=new List<string>(),BoardIds=new List<string>(),MemoryIds=new List<string>();
        public List<ReviewSelection> Files=new List<ReviewSelection>();
    }

    public sealed class ReviewRule {
        public string Id="",Kind="",Title="",Hash="";
        public int Version;
    }

    public sealed class ReviewEvidence {
        public string AgentId="",Name="",Severity="",Trigger="",Expected="",Basis="",Test="",Rule="",TurnId="";
    }

    public sealed class ReviewIssue {
        public string Id=Util.Id(),Severity="",Path="",Side="",Cause="",LocationError="";
        public int Line;
        public bool Handled;
        public List<ReviewEvidence> Evidence=new List<ReviewEvidence>();
    }

    public sealed class ReviewTurn : RoundMember {
        public string Id=Util.Id(),Model="",Provider="",Verdict="",Text="",Summary="",Error="",Currency="";
        public bool Final,Cli;
        public int Tokens,Round;
        public decimal? Cost;
        public long Milliseconds;
        // References into the prior round. A retry reproduces even a challenge without
        // adding later responses, or keeping another copy of the original request.
        public List<string> Disputes=new List<string>();
        internal bool Valid(){return Verdict=="approve"||Verdict=="reject"||Verdict=="abstain";}
    }

    public sealed class ReviewReport {
        public string Id=Util.Id(),RoomId="",Root="",Branch="",Head="",Scope="",Question="",Status="",Error="";
        public string BoardHash="",MemoryHash="",AgentHash="",SnapshotHash="",SelectionHash="",StaleReason="";
        public long At=DateTime.UtcNow.Ticks,Finished,UsedTokens,Milliseconds;
        public int Level,Calls,RoundLimit,CallLimit,Round=1,TokenLimit;
        public bool Stale,HasEvidence;
        public List<string> AgentIds=new List<string>(),BoardIds=new List<string>(),MemoryIds=new List<string>(),RevisionIds=new List<string>();
        public List<ReviewRule> Rules=new List<ReviewRule>();
        public List<ReviewSelection> Files=new List<ReviewSelection>(),Uncovered=new List<ReviewSelection>();
        public List<ReviewTurn> Turns=new List<ReviewTurn>();
        public List<ReviewIssue> Issues=new List<ReviewIssue>();

        public string Heading(){
            switch(Status){
                case "running":return "审查中";
                case "complete":return "结果完整";
                case "incomplete":return "结果不完整";
                case "cancelled":return "已取消";
                case "failed":return "失败";
                default:return "未验证";
            }
        }
        public List<ReviewTurn> Latest(){
            return Turns.Where(t=>t.Round==Round).GroupBy(t=>t.AgentId).Select(g=>g.Last()).ToList();
        }
        public bool CanRetry(ReviewTurn turn){
            return !Stale&&Status!="running"&&Calls<CallLimit&&(TokenLimit==0||UsedTokens<TokenLimit)&&turn!=null&&Latest().Contains(turn)&&
                turn.Disputes.All(id=>Issues.Any(i=>i.Id==id&&!i.Handled))&&
                (turn.Verdict=="failed"||turn.Verdict=="invalid"||turn.Verdict=="stopped");
        }
        internal List<string> DisputedIds(){
            var rejects=new HashSet<string>(Latest().Where(t=>t.Verdict=="reject").Select(t=>t.Id));
            return Issues.Where(i=>!i.Handled&&i.Evidence.Any(e=>rejects.Contains(e.TurnId))).Select(i=>i.Id).ToList();
        }
        public bool CanChallenge(){
            if(Stale||Status=="running"||Round>=RoundLimit||Calls+AgentIds.Count>CallLimit||TokenLimit>0&&UsedTokens>=TokenLimit)return false;
            var latest=Latest();
            return latest.Count==AgentIds.Count&&latest.All(t=>t.Valid())&&latest.Any(t=>t.Verdict=="approve")&&DisputedIds().Count>0;
        }
        public ReviewOptions Options(){
            return new ReviewOptions{Scope=Scope,Question=Question,Level=Level,AgentIds=AgentIds.ToList(),
                BoardIds=BoardIds.ToList(),MemoryIds=MemoryIds.ToList(),Files=Files.Select(f=>f.Copy()).ToList()};
        }
    }

    // Nothing below this point belongs in the workspace file. Keep model instructions and
    // source slices in memory solely for the local preview and its one confirmed run.
    public sealed class ReviewRecipient {
        public string AgentId="",Name="",Provider="",Model="",Role="",System="",Budget="",Currency="";
        public bool Final,Cli;
    }
    public sealed class ReviewPreview {
        public string Error="",Budget="",Payload="",Action="",Id="";
        public List<ReviewRecipient> Recipients=new List<ReviewRecipient>();
        internal ReviewIntent Intent;
    }
    internal sealed class ReviewIntent {
        internal WorkspaceState State;
        internal ReviewReport Snapshot,Existing;
        internal ReviewTurn Retry;
        internal ReviewOptions Original;
        internal string DisplayHash,CredentialsHash,Action,OptionsHash,PriorHash;
        internal int Used,Round;
        internal List<string> Disputes=new List<string>();
    }
}
