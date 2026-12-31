using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace PairDesk {
    public sealed class ProjectRule {
        public string Id=Util.Id();
        public List<RuleEdition> Editions=new List<RuleEdition>();
        [ScriptIgnore] public RuleEdition Current { get {return Editions.Last();} }
    }
    public sealed class RuleEdition {
        public string Title="",Body="",File="",Source="",SourceHash="",Cases="",Spec="",Author="";
        public int Version,Line;
        public bool Shared,Required,Archived;
        public long At;
        internal RuleEdition Copy(){return (RuleEdition)MemberwiseClone();}
    }
    public sealed class RuleLink {
        public string Id="",Stamp="";
        public int Version;
        public bool Shared;
    }
    public sealed class ProjectDecision {
        public string Id=Util.Id(),TaskId="",Origin="",Question="",Answer="",Author="";
        public List<string> Options=new List<string>();
        public long Created=DateTime.UtcNow.Ticks,Answered;
        public int Version;
        public List<DecisionRecord> History=new List<DecisionRecord>();
    }
    public sealed class DecisionRecord {
        public string Answer="",Author="";
        public int Version;
        public long At;
    }

    public partial class Controller {
        // Discover suggestions locally. A suggestion never grants permission to use
        // a sentence as a rule, execute a test or change a user decision.
        static readonly Regex RuleStart=new Regex(@"^\s*(?:[-*•]\s*)?(?:约定|规则|验收标准|业务规则|限制|要求)\s*[:：|]\s*(.+)$",RegexOptions.CultureInvariant);
        internal static List<RuleEdition> ExtractRules(string text,string source="",string hash=""){
            var items=new List<RuleEdition>();RuleEdition last=null;
            var lines=(text??"").Replace("\r","").Split('\n');
            for(int i=0;i<lines.Length&&items.Count<24;i++){
                string line=lines[i].Trim();
                if(line.Length==0||line.StartsWith("#")||line.StartsWith(new string((char)96,3))){last=null;continue;}
                if(line.Length>1700||Util.Sensitive(line)){last=null;continue;}
                if(last!=null&&(line.StartsWith("用例 |")||line.StartsWith("反例 |"))){
                    last.Cases+=(last.Cases==""?"":"\r\n")+line;continue;
                }
                if(last!=null&&Regex.IsMatch(line,@"^适用文件\s*[:：|]")){
                    last.File=Regex.Replace(line,@"^适用文件\s*[:：|]\s*","").Trim();continue;
                }
                var match=RuleStart.Match(line);
                if(!match.Success&&!Regex.IsMatch(line,@"必须|不得|禁止|不允许|只能|应当|不超过|至少保留|不能下单|需要保留")){last=null;continue;}
                string body=(match.Success?match.Groups[1].Value:line).Trim();
                if(body.Length<2||body.Length>900)continue;
                last=new RuleEdition{Body=body,Title=Util.Compact(body,40),Source=source,SourceHash=hash,Line=i+1};
                items.Add(last);
            }
            return items;
        }
        internal async Task<List<RuleEdition>> DiscoverRules(string path){
            var state=State;var workspace=Project;
            Util.Require(state!=null&&!workspace.Personal,"请先打开项目。");
            var found=await Task.Run(()=>{
                var source=workspace.Read(path);
                return ExtractRules(source.Text,source.Path,source.Hash);
            });
            Util.Require(State==state,"项目已切换，请重新打开资料。");return found;
        }
        static string RuleSpec(string cases,string file,Workspace workspace){
            if(String.IsNullOrWhiteSpace(cases))return "";
            Util.Require(file!="","请指定用例对应的项目源文件。");
            var source=workspace.Read(file);var rows=new List<string>();
            foreach(string raw in cases.Replace("\r","").Split('\n')){
                string line=raw.Trim();if(line=="")continue;
                string normalized=Regex.Replace(line,@"^(?:用例|反例)\s*\|","反例 |");
                var parsed=CandidateSuggestion.Parse(normalized,"项目约定",new[]{source.Text});
                Util.Require(parsed!=null,"第 "+(rows.Count+1)+" 条用例无法转换。请核对文件、静态方法、JSON 参数与预期。");
                rows.Add(parsed.Line);
            }
            string spec=String.Join("\r\n",rows);CandidateChecks.Parse(spec);return spec;
        }
        static string CaseKey(CandidateCheck c){return FingerprintOf(new{c.Name,c.Input,c.Expected,c.Expression});}
        internal async Task<ProjectRule> ConfirmRule(ProjectRule existing,RuleEdition input,bool confirmed){
            EnsureIdle();
            Util.Require(confirmed&&input!=null&&State!=null&&!Project.Personal,"请先核对并确认项目约定。");
            var state=State;var workspace=Project;var edition=input.Copy();
            var rule=existing??new ProjectRule();
            Util.Require(existing==null?edition.Version==0:state.Rules.Contains(rule)&&rule.Current.Version==edition.Version,
                "约定版本已变化，请重新打开。");
            int version=edition.Version;
            edition.Title=(edition.Title??"").Trim();edition.Body=(edition.Body??"").Trim();
            edition.File=(edition.File??"").Trim().Replace('\\','/');edition.Cases=(edition.Cases??"").Trim();
            Util.Require(edition.Title.Length>0&&edition.Title.Length<=80&&!edition.Title.Any(Char.IsControl)&&
                edition.Body.Length>0&&edition.Body.Length<=2400&&edition.Cases.Length<=16000,"标题限 1–80 字，约定限 1–2,400 字，用例限 16,000 字。");
            Util.CheckShare(edition.Title+"\n"+edition.Body+"\n"+edition.File+"\n"+edition.Source+"\n"+edition.Cases);
            if(!edition.Archived){
                edition.Spec=await Task.Run(()=>{
                    if(edition.File!="")workspace.Read(edition.File);
                    if(existing==null&&!String.IsNullOrEmpty(edition.SourceHash)){
                        var src=workspace.Read(edition.Source);
                        Util.Require(src.Hash==edition.SourceHash&&edition.Line>=1&&edition.Line<=src.LineCount,
                            "来源文件已变化，请重新提取并确认。");
                    }
                    return RuleSpec(edition.Cases,edition.File,workspace);
                });
                Util.Require(!edition.Required||edition.Spec!="","启用必测前，请至少绑定一条用例。");
            }else{
                Util.Require(existing!=null,"只能归档已有约定。");
                edition=existing.Current.Copy();edition.Archived=true;edition.Shared=false;
            }
            EnsureIdle();
            Util.Require(state==State&&(existing==null||state.Rules.Contains(rule)&&rule.Current.Version==version),"项目或约定已变化，请重试。");
            Util.Require(edition.Archived||!state.Rules.Any(x=>x!=rule&&!x.Current.Archived&&x.Current.File==edition.File&&
                String.Equals(x.Current.Title,edition.Title,StringComparison.OrdinalIgnoreCase)),"同一适用范围已有同名约定，请编辑现有版本。");
            if(!edition.Archived&&edition.Spec!=""){
                var siblings=state.Rules.Where(x=>x!=rule&&!x.Current.Archived&&x.Current.File==edition.File&&x.Current.Spec!="");
                CandidateChecks.Parse(String.Join("\r\n",siblings.Select(x=>x.Current.Spec).Concat(new[]{edition.Spec})));
            }
            edition.Version=version+1;edition.Author=Settings.Owner;edition.At=DateTime.UtcNow.Ticks;
            if(existing==null)state.Rules.Insert(0,rule);
            rule.Editions.Add(edition);
            try{Save();}catch{rule.Editions.Remove(edition);if(existing==null)state.Rules.Remove(rule);throw;}
            Updated();return rule;
        }
        internal static int CaseCount(RuleEdition rule){
            return String.IsNullOrWhiteSpace(rule.Spec)?0:rule.Spec.Split('\n').Length;
        }
        internal IEnumerable<ProjectRule> ApplicableRules(IEnumerable<Attachment> files){
            var paths=new HashSet<string>(files.Select(x=>x.Path),StringComparer.OrdinalIgnoreCase);
            return State.Rules.Where(r=>!r.Current.Archived&&(r.Current.File==""||paths.Contains(r.Current.File)))
                .OrderBy(r=>r.Id,StringComparer.Ordinal);
        }
        List<RuleLink> RuleLinks(IEnumerable<Attachment> files){
            return ApplicableRules(files).Select(r=>new RuleLink{Id=r.Id,Version=r.Current.Version,
                Stamp=FingerprintOf(r.Current),Shared=r.Current.Shared}).ToList();
        }
        internal ProjectDecision Decision(string id){
            return String.IsNullOrEmpty(id)?null:State.Decisions.FirstOrDefault(x=>x.Id==id);
        }
        static string DecisionStamp(ProjectDecision decision){
            return FingerprintOf(new{decision.Id,decision.TaskId,decision.Question,decision.Answer,decision.Version});
        }
        void BindRules(ChangeScope scope,string decisionId){
            scope.Rules=RuleLinks(scope.Selections);
            if(!String.IsNullOrEmpty(decisionId)){
                var decision=Decision(decisionId);
                Util.Require(decision!=null&&decision.Answer!="","请先确认本次业务决定。");
                scope.DecisionId=decision.Id;scope.DecisionHash=DecisionStamp(decision);
            }
            scope.BoardHash=FingerprintOf(ChangeBoard(scope));
        }
        string RuleChange(ChangeScope scope){
            if(scope==null)return "";
            if(scope.Rules!=null&&FingerprintOf(scope.Rules)!=FingerprintOf(RuleLinks(scope.Selections)))
                return "项目约定、必测用例或共享范围已变化";
            if(!String.IsNullOrEmpty(scope.DecisionId)){
                var decision=Decision(scope.DecisionId);
                if(decision==null||decision.Answer==""||scope.DecisionHash!=DecisionStamp(decision))return "业务决定已变化";
            }
            return "";
        }
        BoardExcerpt[] SharedRuleText(ChangeScope scope){
            var extra=new List<BoardExcerpt>();
            if(scope.Rules!=null)foreach(var link in scope.Rules.Where(x=>x.Shared)){
                var rule=State.Rules.FirstOrDefault(x=>x.Id==link.Id);
                if(rule==null||!rule.Current.Shared||rule.Current.Archived||FingerprintOf(rule.Current)!=link.Stamp)continue;
                var r=rule.Current;
                extra.Add(new BoardExcerpt{kind="已确认约定",title=r.Title,version=r.Version,content=r.Body});
            }
            var decision=Decision(scope.DecisionId);
            if(decision!=null&&DecisionStamp(decision)==scope.DecisionHash)
                extra.Add(new BoardExcerpt{kind="本任务已确认决定",title=decision.Question,version=decision.Version,content=decision.Answer});
            return extra.ToArray();
        }
        internal List<RuleEdition> BoundRules(Proposal p){
            if(p==null)return new List<RuleEdition>();
            var room=State.Rooms.FirstOrDefault(x=>x.Messages.Any(m=>m.Proposal==p));
            var scope=room==null?null:ScopeOf(p,room);
            if(scope==null||scope.Rules==null)return new List<RuleEdition>();
            return scope.Rules.Select(link=>{
                var rule=State.Rules.FirstOrDefault(x=>x.Id==link.Id);
                return rule==null?null:rule.Editions.FirstOrDefault(x=>x.Version==link.Version&&FingerprintOf(x)==link.Stamp);
            }).Where(r=>r!=null).ToList();
        }
        internal string CandidatePolicyProblem(Proposal p){
            var room=State.Rooms.FirstOrDefault(x=>x.Messages.Any(m=>m.Proposal==p));
            return room==null?"":RuleChange(ScopeOf(p,room));
        }
        internal bool MustVerify(Proposal p){
            return State.CandidateStrict||BoundRules(p).Any(x=>x.Required);
        }
        void CheckRequiredCases(Proposal p,List<CandidateCheck> checks){
            string problem=CandidatePolicyProblem(p);Util.Require(problem=="",problem+"，请按最新约定重新修订。");
            var keys=new HashSet<string>(checks.Select(CaseKey));
            foreach(var rule in BoundRules(p).Where(x=>x.Required)){
                foreach(var test in CandidateChecks.Parse(rule.Spec))
                    Util.Require(keys.Contains(CaseKey(test)),"缺少或变更了必测用例「"+test.Name+"」。如需更改，请先在项目资料中确认新约定。");
            }
        }
    }
}
