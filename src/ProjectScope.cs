using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace PairDesk {
    // These objects are local to an open preview. Text and model payloads never enter the task index.
    internal sealed class ScopeChoice {
        internal Attachment File;
        internal string Reason;
        internal bool Untracked,GitBound;
        internal int Score;
    }
    internal sealed class ProjectPlan {
        internal WorkspaceState State;
        internal string Goal,Payload,Stamp,Credentials,Budget,ScopeNote,Blocked="",RetryFor="";
        internal bool ReadOnly,Shared;
        internal bool AutoRevise;
        internal string DecisionId="",ResumeId="",StepId="";
        internal int Used;
        internal List<ScopeChoice> Choices=new List<ScopeChoice>();
        internal List<Attachment> Files=new List<Attachment>();
        internal List<Agent> Agents;
        internal List<string> Systems=new List<string>();
        internal Message Request;
    }
    internal static class ProjectScope {
        // Only an explicit change request can propose edits. Ambiguous requests can be discussed first.
        internal static bool Question(string goal){
            if(Regex.IsMatch(goal,@"(?i)(?:(?:不要|先别|暂不|先不|无需|不必|禁止|不用|别)(?:直接|自动|实际|擅自|马上|急着|再)?(?:修复|修正|修好|解决|重构|更改|实现|更新|执行|提交|动手|落地|改代码)|(?:只|仅)(?:需|要|想)?(?:提出|提供|列出|说明|描述|评估|给出|规划|梳理|研究)|(?:么|呢)[。！!]?\s*$|\b(?:do\s+not|don['’]t|without|never)\s+(?:actually\s+)?(?:fix|implement|refactor|update|build|add|remove|apply|run|touch|alter|correct)\b)"))return true;
            if(Regex.IsMatch(goal,@"(?:能不能|可不可以|有没有|需不需要|要不要|说明一下|安不安全|吗[。！!]?\s*$|不做修改|(?:不要|不许|不必|别|禁止|无需|不允许|先不)(?:直接|自动|实际|擅自)?(?:修改|更改|改动|写入|改写|改|写|动)|只给建议|解释.{0,20}原因)"))return true;
            if(Regex.IsMatch(goal,@"(?i)(?:[?？]\s*$|为什么|怎么(?:做|改|实现|会|办)|如何|是否|能否|可否|可以.{0,14}吗|不要(?:改|写|动)|不(?:改|写|要修改)代码|仅(?:分析|讨论|建议)|只(?:问|想知道|讨论|分析|读|解释|给)|先讨论|解释一下|帮我看看|分析一下|有哪些|什么原因|哪里有问题|\b(?:why|how|what|where|when|explain|discuss|review|read.only)\b|\b(?:do not|don't|without)\s+(?:modify|edit|change|write))"))return true;
            return !Regex.IsMatch(goal,@"(?i)(修复|修好|解决|改[为成进动造掉一]|修改|更改|修正|新增|添加|加上|实现|完善|调整|优化|重构|替换|更新|升级|简化|禁止|限制|支持|移除|删除|去掉|补上|补齐|创建|开发|编写|完成|适配|纠正|处理|做一|改下|改好|\b(?:fix|correct|implement|replace|add|remove|update|change|refactor|improve|build|create|prevent|support)\b)");
        }
        static readonly string[][] Vocabulary={
            new[]{"平均","均值","average","mean"},new[]{"金额","价格","价钱","amount","price","money","total"},
            new[]{"舍入","四舍五入","少一分","小数","round","decimal"},new[]{"订单","order","checkout"},
            new[]{"库存","缺货","补货","stock","inventory"},new[]{"下单","购买","结算","checkout","purchase"},
            new[]{"购物车","cart","basket"},new[]{"折扣","优惠","discount","coupon"},new[]{"分页","页码","page","offset"},
            new[]{"登录","登陆","login","signin","auth"},new[]{"存档","保存","save","serialize"},
            new[]{"界面","布局","样式","view","window","style","layout"},new[]{"运输","transport","shipping"},
            new[]{"搜索","查找","search","find"},new[]{"导出","export"},new[]{"通知","提醒","notify","notification"}
        };
        static List<string> Terms(string goal){
            var terms=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(Match m in Regex.Matches(goal,@"[a-zA-Z_][a-zA-Z0-9_.-]{1,90}|[\u3400-\u9fff]{2,}")){
                if(m.Value[0]<128){terms.Add(m.Value);continue;}
                for(int i=0;i+1<m.Length&&terms.Count<60;i++)terms.Add(m.Value.Substring(i,2));
            }
            foreach(var set in Vocabulary)
                if(set.Any(x=>goal.IndexOf(x,StringComparison.OrdinalIgnoreCase)>=0))foreach(var s in set)terms.Add(s);
            return terms.OrderByDescending(s=>s.Length).Take(80).ToList();
        }
        static bool NestedRepository(string root,string path,Dictionary<string,bool> known){
            string dir=Path.GetDirectoryName(Path.Combine(root,path));
            if(dir==root||String.IsNullOrEmpty(dir))return false;
            bool nested;
            if(!known.TryGetValue(dir,out nested)){
                string git=Path.Combine(dir,".git");
                nested=Directory.Exists(git)||File.Exists(git)||NestedRepository(root,Path.GetDirectoryName(path),known);
                known[dir]=nested;
            }
            return nested;
        }
        internal static List<ScopeChoice> Rank(Workspace project,string goal,bool readOnly,CancellationToken cancel){
            var git=GitReview.TaskPaths(project,cancel);
            var nested=new Dictionary<string,bool>(StringComparer.OrdinalIgnoreCase);
            var terms=Terms(goal);
            var rows=new List<ScopeChoice>();
            foreach(var src in project.Index.Values){
                cancel.ThrowIfCancellationRequested();
                bool tracked=true;
                if((!readOnly&&!src.Writable)||String.IsNullOrWhiteSpace(src.Text)||Util.Sensitive(src.Path)||
                    (git!=null&&!git.TryGetValue(src.Path,out tracked))||NestedRepository(project.Root,src.Path,nested))continue;
                int score=0,at=-1;string why="";
                string name=Path.GetFileName(src.Path);
                if(goal.IndexOf(name,StringComparison.OrdinalIgnoreCase)>=0){score=1000;why="需求中点名的文件";}
                foreach(string word in terms){
                    bool path=src.Path.IndexOf(word,StringComparison.OrdinalIgnoreCase)>=0;
                    int pos=src.Text.IndexOf(word,StringComparison.OrdinalIgnoreCase);
                    if(!path&&pos<0)continue;
                    if(pos>=0&&at<0)at=pos;
                    score+=path?12:4;
                    if(why=="")why=(path?"文件名":"内容")+"匹配「"+word+"」";
                }
                int first=1,last=src.LineCount;
                int length=src.Text.Length;
                if(src.Text.Length>9000||last>180){
                    int line=at<0?1:1+src.Text.Take(at).Count(x=>x=='\n');
                    first=Math.Max(1,line-30);last=Math.Min(last,line+60);
                    var lines=src.Text.Replace("\r\n","\n").Split('\n');
                    length=lines.Skip(first-1).Take(last-first+1).Sum(x=>x.Length+1)-1;
                    while(last>first&&length>11000){
                        if(line-first>=last-line){length-=lines[first-1].Length+1;first++;}
                        else {length-=lines[last-1].Length+1;last--;}
                    }
                }
                if(length>24000||length<1)continue;
                var file=new Attachment{Path=src.Path,Hash=src.Hash,First=first,Last=last,
                    TaskTracking=git==null?"local":tracked?"tracked":"untracked"};
                rows.Add(new ScopeChoice{File=file,Score=score,GitBound=git!=null,Untracked=!tracked,Reason=why!=""?why:"可用的项目文件"});
            }
            return rows.OrderByDescending(x=>x.Score).ThenBy(x=>x.File.Path,StringComparer.OrdinalIgnoreCase).ToList();
        }
        internal static List<Attachment> Suggest(List<ScopeChoice> rows){
            var eligible=rows.Where(x=>!x.Untracked).ToList();
            if(eligible.Count==0)return new List<Attachment>();
            if(eligible.Count==1){if(eligible[0].Score==0)eligible[0].Reason="项目中唯一可用的文件";return new List<Attachment>{eligible[0].File};}
            if(eligible[0].Score==0)return new List<Attachment>();
            return eligible.Where(x=>x.Score>=Math.Max(1,eligible[0].Score*0.85)).Take(4).Select(x=>x.File).ToList();
        }
        internal static bool SameSelection(Attachment saved,ScopeChoice row){
            return row!=null&&saved.Path==row.File.Path&&saved.Hash==row.File.Hash&&
                (String.IsNullOrEmpty(saved.TaskTracking)?!row.Untracked:saved.TaskTracking==row.File.TaskTracking);
        }
        internal static List<Attachment> Read(Workspace project,List<Attachment> refs,bool readOnly,
            List<ScopeChoice> allowed,CancellationToken token,bool recheck){
            Util.Require(refs.Count<=4&&refs.Select(x=>x.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count()==refs.Count,"每批最多选择 4 个不同的文件。");
            var paths=recheck?GitReview.TaskPaths(project,token):null;
            var files=new List<Attachment>();
            var nested=new Dictionary<string,bool>(StringComparer.OrdinalIgnoreCase);
            foreach(var reference in refs){
                token.ThrowIfCancellationRequested();
                var row=allowed.FirstOrDefault(x=>x.File.Path==reference.Path);
                bool tracked=true;
                Util.Require(SameSelection(reference,row)&&!NestedRepository(project.Root,reference.Path,nested)&&
                    (!recheck||row.GitBound==(paths!=null)&&(paths==null||paths.TryGetValue(reference.Path,out tracked))&&tracked!=row.Untracked),
                    "可发送范围或 Git 跟踪状态已变化，请重新选择文件。");
                var src=project.Read(reference.Path,!readOnly);
                Util.Require(src.Hash==reference.Hash&&src.Hash==row.File.Hash,"文件已变化，请重新检查范围。");
                string part=src.Range(reference.First,reference.Last);
                Util.CheckShare(reference.Path);Util.CheckShare(part);
                Util.Require(!String.IsNullOrWhiteSpace(part),"选区没有有效内容。");
                files.Add(new Attachment{Path=reference.Path,First=reference.First,Last=reference.Last,Hash=src.Hash,Text=part,TaskTracking=row.File.TaskTracking});
            }
            return files;
        }
        internal static void CheckReuse(Workspace project,ProjectTask task,List<Attachment> files,CancellationToken token){
            if(task==null||files.Count==0)return;
            var paths=GitReview.TaskPaths(project,token);
            var nested=new Dictionary<string,bool>(StringComparer.OrdinalIgnoreCase);
            foreach(var f in files){
                bool tracked=true;
                Util.Require(task.GitBound==(paths!=null)&&(paths==null||paths.TryGetValue(f.Path,out tracked))&&
                    !NestedRepository(project.Root,f.Path,nested)&&tracked!=task.Untracked.Contains(f.Path),
                    f.Path+" 的 Git 跟踪状态或可发送范围已变化，请重新选择并确认发送。");
            }
        }
    }
}
