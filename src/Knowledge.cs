using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;

namespace PairDesk {
    public sealed class KnowledgeHit {
        public string Path,Hash,Snippet;
        public int Line,First,Last,Score;
    }
    public static class Knowledge {
        static readonly HashSet<string> Docs=new HashSet<string>(new[]{".md",".txt",".rst",".mdx",".adoc"},StringComparer.OrdinalIgnoreCase);
        public static List<KnowledgeHit> Find(SourceFile[] files,string query,int scope,CancellationToken ct){
            string[] words=Regex.Split((query??"").Trim(),@"\s+").Where(s=>s.Length>0).Distinct(StringComparer.OrdinalIgnoreCase).Take(10).ToArray();
            var hits=new List<KnowledgeHit>();
            if(words.Length==0)return hits;
            foreach(var f in files){
                ct.ThrowIfCancellationRequested();
                bool doc=Docs.Contains(System.IO.Path.GetExtension(f.Path));
                if(scope==1&&doc||scope==2&&!doc)continue;
                var missing=words.Where(w=>f.Path.IndexOf(w,StringComparison.OrdinalIgnoreCase)<0).ToArray();
                bool pathHit=missing.Length==0;
                if(missing.Any(w=>f.Text.IndexOf(w,StringComparison.OrdinalIgnoreCase)<0))continue;
                var best=new List<KnowledgeHit>();int no=0;
                using(var reader=new StringReader(f.Text)){
                    string line;
                    while((line=reader.ReadLine())!=null){
                        if(++no%100==0)ct.ThrowIfCancellationRequested();
                        if(line.Length==0||missing.Any(w=>line.IndexOf(w,StringComparison.OrdinalIgnoreCase)<0))continue;
                        int matched=0,first=line.Length;
                        foreach(string word in words){
                            int pos=line.IndexOf(word,StringComparison.OrdinalIgnoreCase);
                            if(pos>=0){matched++;first=Math.Min(first,pos);}
                        }
                        if(matched==0)continue;
                        int start=Math.Max(0,first-42);
                        if(start>0&&Char.IsLowSurrogate(line[start]))start--;
                        int score=matched*15+(pathHit?25:0)+(line.TrimStart().StartsWith("#")?5:0)+(first<28?3:0);
                        if(best.Count==4&&best[3].Score>=score)continue;
                        best.Add(new KnowledgeHit{Path=f.Path,Hash=f.Hash,Line=no,Score=score,Snippet=(start>0?"…":"")+Util.Compact(line.Substring(start,Math.Min(260,line.Length-start)),148)});
                        best=best.OrderByDescending(h=>h.Score).ThenBy(h=>h.Line).Take(4).ToList();
                    }
                }
                if(pathHit&&best.Count==0)best.Add(new KnowledgeHit{Path=f.Path,Hash=f.Hash,Line=1,Score=20,Snippet=Util.Compact(Util.Clip(f.Text,350),120)});
                foreach(var h in best){h.First=Math.Max(1,h.Line-3);h.Last=Math.Min(Math.Max(1,no),h.Line+3);hits.Add(h);}
            }
            return hits.OrderByDescending(h=>h.Score).ThenBy(h=>h.Path,StringComparer.OrdinalIgnoreCase).ThenBy(h=>h.Line).Take(60).ToList();
        }
    }

    public sealed class RoleTemplate {
        public string Title="",Instruction="";
        public bool Propose,Modify,Review,Final;
        public Agent Apply(Agent source){
            var copy=source.Copy();copy.Role=Instruction;
            copy.CanPropose=Propose;copy.CanModify=Modify;copy.CanReview=Review;copy.FinalApprover=Final;
            return copy;
        }
    }
    public static class RoleLibrary {
        static RoleTemplate Role(string name,string prompt,bool propose,bool modify,bool review,bool final=false){
            return new RoleTemplate{Title=name,Instruction=prompt,Propose=propose,Modify=modify,Review=review,Final=final};
        }
        public static readonly RoleTemplate[] BuiltIn={
            Role("产品经理","将目标整理成用户场景、范围与验收条件。指出模糊的业务规则，区分必须交付和可延期的事项。",true,false,true),
            Role("架构师","梳理模块边界、接口契约、数据迁移与兼容风险。提出两个可行选项，标明实现代价和建议。",true,false,true),
            Role("开发工程师","基于所给代码提出最小且完整的改动，保留公开接口和已有行为，说明实现依据、回退办法与验证步骤。",true,true,true),
            Role("测试工程师","从验收条件推导正常、边界和失败场景。为每项提供最小复现输入、预期输出和优先级，明确哪些尚未执行。",true,false,true),
            Role("代码审查员","独立查找会触发错误的具体输入和代码路径，关注数据丢失、权限、并发与兼容问题。按影响列出依据与可操作的修复建议。",false,false,true),
            Role("终审员","逐项核对目标、差异、测试证据和回滚方案。证据不足或有阻断问题时明确反对，给出最小复现与通过条件。",false,false,true,true),
            Role("技术文档","面向使用者整理可复现的操作步骤、前提、示例与限制，逐项检查文档术语是否对应真实界面和行为。",true,false,true)
        };
    }
    public partial class Controller {
        public void AttachHit(KnowledgeHit hit){
            EnsureFree();var source=Project.Read(hit.Path,Active.Mode==2);
            Util.Require(source.Hash==hit.Hash,"文件已变化，请刷新后重新选择。");
            Attach(hit.Path,hit.First,hit.Last,hit.Hash);
        }
        public RoleTemplate SaveTemplate(string title,Agent source){
            EnsureIdle();title=(title??"").Trim();
            Util.Require(title.Length>0&&title.Length<=32&&!title.Any(Char.IsControl),"模板名需要 1–32 个字。");
            Util.Require(source.Role.Trim().Length>0&&source.Role.Length<=1800,"请先填写角色指令。");
            Util.CheckShare(title+"\n"+source.Role);
            Util.Require(source.CanPropose||source.CanModify||source.CanReview,"至少需要一种角色权限。");
            Util.Require(!source.FinalApprover||source.CanReview,"终审员需要复核权限。");
            Util.Require(!RoleLibrary.BuiltIn.Concat(Settings.Templates).Any(t=>String.Equals(t.Title,title,StringComparison.OrdinalIgnoreCase)),"已有同名模板。");
            Util.Require(Settings.Templates.Count<50,"最多 50 个自定义模板。");
            var tplt=new RoleTemplate{Title=title,Instruction=source.Role.Trim(),Propose=source.CanPropose,Modify=source.CanModify,Review=source.CanReview,Final=source.FinalApprover};
            Settings.Templates.Add(tplt);SaveSettings();return tplt;
        }
        public void RemoveTemplate(RoleTemplate template){
            EnsureIdle();Util.Require(Settings.Templates.Remove(template),"仅能移除自定义角色模板。");SaveSettings();
        }
    }
}
