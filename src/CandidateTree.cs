using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace PairDesk {
    // Only names and byte fingerprints are durable. Project text lives in this scan and
    // the two one-use execution directories, never in a retry or a second source archive.
    public sealed class CandidateBaseline {
        public string Project="",Stamp="",Block="";
        public List<CandidateFile> Files=new List<CandidateFile>();
    }
    public sealed class CandidateFile {
        public string Path="",Hash="";
    }
    internal sealed class CandidateTree {
        internal const string DriverName="PairDeskChecks.cs";
        internal readonly SortedDictionary<string,SourceFile> Sources=
            new SortedDictionary<string,SourceFile>(StringComparer.Ordinal);
        internal CandidateBaseline Baseline;
        internal static bool IsSource(string path){
            return path.EndsWith(".cs",StringComparison.OrdinalIgnoreCase);
        }
        internal static string Stamp(IEnumerable<CandidateFile> files){
            return Util.Digest(Util.Json.Serialize(files.OrderBy(f=>f.Path,StringComparer.Ordinal).ToArray()));
        }
        internal static string IndexStamp(Workspace workspace,Proposal overlay=null){
            var names=workspace.Index.Values.Where(f=>IsSource(f.Path)).Select(f=>new CandidateFile{Path=f.Path,Hash=f.Hash}).ToList();
            if(overlay!=null)foreach(var part in overlay.Parts()){
                var file=names.FirstOrDefault(f=>f.Path==part.File);
                if(file!=null)file.Hash=part.AfterHash;
            }
            return Stamp(names);
        }
        internal static string ChangeStamp(Proposal proposal){
            // A successful write normalizes CRLF and sorts edits by location.
            var parts=proposal.Parts().Select(p=>new{p.File,p.BeforeHash,p.AfterHash,p.Diff,
                edits=p.Edits.Select(e=>new{before=e.Before.Replace("\r\n","\n"),after=e.After.Replace("\r\n","\n")})
                    .OrderBy(e=>e.before,StringComparer.Ordinal).ToArray()}).ToArray();
            return Util.Digest(Util.Json.Serialize(new{proposal.SourceRequestId,proposal.PreviousId,proposal.Version,parts}));
        }
        internal static CandidateBaseline Capture(Workspace project,List<Attachment> selections,CancellationToken cancel){
            try{
                if(!selections.Any(f=>IsSource(f.Path)))return new CandidateBaseline{Block="目前仅支持能独立编译的本地 C# 源文件。"};
                var snapshot=Read(project,cancel);
                foreach(var selection in selections.Where(s=>IsSource(s.Path))){
                    SourceFile file;
                    Util.Require(snapshot.Sources.TryGetValue(selection.Path,out file)&&file.Hash==selection.Hash,
                        selection.Path+" 在发起修改时已变化，请重新发起。");
                }
                return snapshot.Baseline;
            }catch(OperationCanceledException){throw;}
            catch(Exception ex){return new CandidateBaseline{Block=Util.Message(ex)};}
        }
        internal static CandidateTree Read(Workspace project,CancellationToken cancel){
            var workspace=new Workspace(project.Root);
            Util.Require(!workspace.Personal,"自由聊天没有本地代码基线。");
            var tree=new CandidateTree();
            var dirs=new Queue<string>();dirs.Enqueue(workspace.Root);
            var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long bytes=0;int entries=0;
            while(dirs.Count!=0){
                cancel.ThrowIfCancellationRequested();
                string dir=dirs.Dequeue();
                foreach(var path in Directory.EnumerateFileSystemEntries(dir)){
                    cancel.ThrowIfCancellationRequested();
                    Util.Require(++entries<=25000,"项目目录过大，无法完整固定本地 C# 基线。");
                    string name=Path.GetFileName(path);
                    if(name.StartsWith(".",StringComparison.Ordinal))continue;
                    string rel=path.Substring(workspace.Root.Length+1).Replace('\\','/');
                    FileAttributes attributes=File.GetAttributes(path);
                    if((attributes&FileAttributes.Directory)!=0){
                        // Use the same directory, private data and Unity policy as read-only review.
                        if(workspace.ReviewExclusion(rel+"/Source.cs")=="")dirs.Enqueue(path);
                        continue;
                    }
                    if(!IsSource(rel))continue;
                    Util.Require(names.Add(rel)&&!rel.Equals(DriverName,StringComparison.OrdinalIgnoreCase),
                        "C# 源文件名称冲突，或包含保留文件 "+DriverName+"。");
                    Util.Require(names.Count<=64,"本地验证限 64 个 C# 源文件，不能只编译部分文件。");
                    var file=workspace.ReviewSource(rel);
                    Util.Require(file!=null,"无法安全读取完整 C# 源文件，请检查项目范围和编码。");
                    bytes+=file.Size;
                    Util.Require(bytes<=15*1024*1024,"C# 源文件合计超过 15 MiB，未建立不完整基线。");
                    tree.Sources.Add(rel,file);
                }
            }
            Util.Require(tree.Sources.Count>0,"当前范围没有可验证的 C# 源文件。");
            var baseline=tree.Baseline=new CandidateBaseline{Project=workspace.Root};
            baseline.Files=tree.Sources.Values.Select(f=>new CandidateFile{Path=f.Path,Hash=f.Hash}).ToList();
            baseline.Stamp=Stamp(baseline.Files);
            return tree;
        }
        internal void RequireSame(CandidateBaseline baseline){
            Util.Require(baseline!=null,"这份早期提议没有发起时的基线，请重新发起修改。");
            Util.Require(String.IsNullOrEmpty(baseline.Block),baseline.Block);
            Util.Require(Baseline.Project==baseline.Project&&baseline.Stamp==Stamp(baseline.Files),
                "基线所属项目或文件记录已变化，请重新发起修改。");
            if(baseline.Stamp==Baseline.Stamp)return;
            var names=baseline.Files.Select(f=>f.Path).Union(Sources.Keys).ToList();
            string changed=names.FirstOrDefault(path=>!Sources.ContainsKey(path)||
                !baseline.Files.Any(f=>f.Path==path&&f.Hash==Sources[path].Hash));
            throw new UserError((changed??"C# 项目")+" 与发起提议时不同，验证已过期。请按当前文件重新发起修改。");
        }
        internal SortedDictionary<string,byte[]> Overlay(Proposal proposal){
            var output=new SortedDictionary<string,byte[]>(StringComparer.Ordinal);
            foreach(var f in Sources.Values)output.Add(f.Path,f.Bytes(f.Text));
            if(proposal==null)return output;
            RequireSame(proposal.Baseline);
            var parts=proposal.Parts().ToList();
            Util.Require(parts.Count<=4&&parts.Select(p=>p.File).Distinct(StringComparer.OrdinalIgnoreCase).Count()==parts.Count,
                "提议包含重复的文件或超过 4 个文件。");
            foreach(var part in parts){
                SourceFile file;
                Util.Require(Sources.TryGetValue(part.File,out file),"提议中有不属于本次 C# 编译范围的文件。");
                Util.Require(!Regex.IsMatch(part.File,@"(?i)(?:^|/)(?:tests?|specs?|checks?)(?:/|\.cs$)|(?:Tests?|Checks?|Spec|Fixture|Baseline|GoldenRunner)\.cs$"),
                    "本次提议会修改测试文件，请将业务改动与测试修改分开。");
                var after=CompareText.ApplyInMemory(file,part);
                var bytes=file.Bytes(after);
                var delta=CompareText.Compare(file.Text,after);
                Util.Require(Util.Digest(bytes)==part.AfterHash&&!delta.Clipped&&Util.Json.Serialize(delta)==Util.Json.Serialize(part.Diff),
                    part.File+" 的候选补丁与已显示的差异不一致，请重新提议。");
                output[part.File]=bytes;
            }
            return output;
        }
        internal static string VersionStamp(SortedDictionary<string,byte[]> data){
            return Stamp(data.Select(p=>new CandidateFile{Path=p.Key,Hash=Util.Digest(p.Value)}));
        }
        internal string DescribeFiles(SortedDictionary<string,byte[]> before,SortedDictionary<string,byte[]> after){
            var text=new StringBuilder();
            foreach(var f in Baseline.Files){
                string a=Util.Digest(before[f.Path]),b=Util.Digest(after[f.Path]);
                text.AppendLine(f.Path).Append("  基线 SHA-256  ").AppendLine(f.Hash);
                if(a!=f.Hash)text.Append("  对照 SHA-256  ").AppendLine(a);
                if(b!=f.Hash)text.Append("  候选 SHA-256  ").AppendLine(b);
            }
            return text.ToString().TrimEnd();
        }
    }
}
