using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace PairDesk {
    // Feedback may propose data for a call. It may not supply a process, a script,
    // a C# expression or an assertion. The user must add it, inspect it and opt in.
    internal sealed class CandidateSuggestion {
        internal string Author,Label,Line;
        internal const string Instruction="若所见 C# 代码中有可直接调用的静态方法，可另起一行给出数据型反例，格式为「反例 | 用例名 | 类型.方法 | JSON 参数数组 | 预期字符串」。"+
            "参数只用整数、布尔值、字符串、整数列表（嵌套数组），不能提供命令、代码或文件路径。无可靠预期时省略。";
        static readonly Regex Member=new Regex(@"\A[\p{L}_][\p{L}\p{Nd}_]*(?:\.[\p{L}_][\p{L}\p{Nd}_]*){1,8}\z",
            RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(150));
        static string Literal(object item){
            if(item is int)return ((int)item).ToString(CultureInfo.InvariantCulture);
            if(item is long)return ((long)item).ToString(CultureInfo.InvariantCulture)+"L";
            if(item is bool)return (bool)item?"true":"false";
            if(item is string){
                string s=(string)item;
                if(s.Length>140||s.Contains("|")||s.Any(ch=>Char.IsControl(ch)||Char.GetUnicodeCategory(ch)==UnicodeCategory.Format))return null;
                return "@\""+s.Replace("\"","\"\"")+"\"";
            }
            var values=item as object[];
            if(values==null||values.Length>240||values.Any(x=>!(x is int)))return null;
            if(values.Length>12){
                int count=values.TakeWhile(x=>Object.Equals(x,values[0])).Count();
                if(count>=values.Length-4){
                    var rest=values.Skip(count).Select(Literal).ToList();
                    return "Enumerable.Repeat("+Literal(values[0])+","+count+")"+
                        (rest.Count==0?"":".Concat(new int[]{"+String.Join(",",rest)+"})")+".ToList()";
                }
            }
            return "new List<int>{"+String.Join(",",values.Select(Literal))+"}";
        }
        internal static CandidateSuggestion Parse(string line,string author,IEnumerable<string> sources){
            if(String.IsNullOrWhiteSpace(line)||line.Length>1700)return null;
            try{
                var fields=line.Trim().Split('|').Select(s=>s.Trim()).ToArray();
                if(fields.Length!=5||fields[0]!="反例"||fields.Any(s=>s.Length==0||s.Any(Char.IsControl))||
                    fields[1].Length>80||fields[2].Length>160||fields[3].Length>500||fields[4].Length>512||
                    !Member.IsMatch(fields[2])||Util.Sensitive(line))return null;
                var parts=fields[2].Split('.');
                if(new[]{"System","Microsoft","PairDeskChecks","global"}.Contains(parts[0],StringComparer.Ordinal))return null;
                string type=parts[parts.Length-2],method=parts.Last();
                var typePattern=@"\b(?:class|struct)\s+"+Regex.Escape(type)+@"\b";
                var methodPattern=@"\bstatic\s+[\w<>,. \[\]?]{1,120}\s+"+Regex.Escape(method)+@"\s*(?:<[^;{}]{1,100}>)?\s*\(";
                if(!sources.Any(s=>s!=null&&Regex.IsMatch(s,typePattern,RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(150))&&
                    Regex.IsMatch(s,methodPattern,RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(150))))return null;
                var args=Util.Json.DeserializeObject(fields[3]) as object[];
                if(args==null||args.Length>12)return null;
                var parameters=args.Select(Literal).ToList();
                if(parameters.Any(x=>x==null))return null;
                string call=fields[2]+"("+String.Join(", ",parameters)+")";
                string spec=fields[1]+" | "+fields[3]+" | "+fields[4]+" | "+call;
                CandidateChecks.Parse(spec);
                return new CandidateSuggestion{Author=author,Label=fields[1],Line=spec};
            }catch(Exception){return null;}
        }
    }
    public partial class Controller {
        internal List<CandidateSuggestion> SuggestedCases(Message target){
            CandidateOwner(target);
            var plan=target.Proposal;
            var sources=plan.Parts().Select(part=>{
                SourceFile f;return Project.Index.TryGetValue(part.File,out f)?f.Text:"";
            }).ToList();
            var result=new List<CandidateSuggestion>();
            var seen=new HashSet<string>(StringComparer.Ordinal);
            Action<string,string> append=(from,text)=>{
                if(String.IsNullOrEmpty(text)||result.Count>=12)return;
                foreach(string line in text.Split('\n')){
                    if(!line.TrimStart().StartsWith("反例",StringComparison.Ordinal))continue;
                    var item=CandidateSuggestion.Parse(line,from,sources);
                    if(item!=null&&seen.Add(item.Line))result.Add(item);
                    if(result.Count>=12)break;
                }
            };
            foreach(var msg in Active.Messages.Where(m=>m.Kind=="review"&&m.Request==target.Request))
                append(msg.Name,msg.Text);
            var source=Active.Messages.FirstOrDefault(m=>m.Id==plan.PreviousId&&m.Proposal!=null);
            if(source!=null)foreach(var msg in Active.Messages.Where(m=>m.Kind=="review"&&m.Request==source.Request))
                append(msg.Name+" · 上版",msg.Text);
            var report=State.Reviews.FirstOrDefault(r=>r.Id==plan.ReviewId&&r.RoomId==Active.Id);
            if(report!=null)foreach(var issue in report.Issues.Where(i=>!i.Handled&&plan.Parts().Any(p=>p.File==i.Path)))
                foreach(var evidence in issue.Evidence)append(evidence.Name+" · Git 审查",evidence.Test);
            return result;
        }
    }
}
