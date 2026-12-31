using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace PairDesk {
    // Transient. The persisted report holds identities, fingerprints and ranges only.
    public sealed class GitScan {
        public string Root="",Branch="",Head="",Error="";
        public List<GitReviewFile> Files=new List<GitReviewFile>();
        // These index entries do not assert a worktree change. Keep them separate from
        // the Git counts but include the inspection boundary in unstaged reports.
        public List<GitReviewFile> Unchecked=new List<GitReviewFile>();
        internal IEnumerable<GitReviewFile> ScopeEntries(string scope){
            return Files.Where(f=>f.Scope==scope||scope=="unstaged"&&f.Scope=="untracked")
                .Concat(scope=="unstaged"?Unchecked:Enumerable.Empty<GitReviewFile>());
        }
    }
    public sealed class GitReviewFile {
        public string Path="",OldPath="",Scope="",Status="",Skip="",Fingerprint="",WorkHash="";
        public bool Writable,MatchesWorktree;
        [ScriptIgnore] public string RightText="";
        [ScriptIgnore] public Delta Diff=new Delta();
    }

    // Read only the index, HEAD and raw objects. In particular, asking Git to diff or
    // refresh worktree files can run arbitrary configured *clean* filters even with
    // --no-ext-diff and --no-textconv. We read worktree bytes via Workspace instead.
    public sealed class GitReview {
        const int ListingLimit=24*1024*1024,ContentLimit=32*1024*1024;
        const string Invalid="无法识别 Git 的输出格式，请更新 Git for Windows 后重试。";
        static readonly string[] Flags={"--no-pager","--no-optional-locks","--no-lazy-fetch","--no-replace-objects",
            "-c","core.longpaths=true","-c","core.fsmonitor=false","-c","core.hooksPath=NUL","-c","core.untrackedCache=false",
            "-c","protocol.allow=never","-c","color.ui=false","-c","diff.autoRefreshIndex=false"};
        static readonly Regex ObjectId=new Regex(@"\A(?:[0-9a-f]{40}|[0-9a-f]{64})\z");
        static readonly Regex Stat=new Regex(@"\G  ctime: [^\n]+\n  mtime: (\d+):(\d+)\r?\n  dev: [^\n]+\n  uid: [^\n]+\n  size: (\d+)\s+flags: ([0-9a-fA-F]+)\r?\n");
        static readonly long Epoch=new DateTime(1970,1,1,0,0,0,DateTimeKind.Utc).Ticks;
        readonly Workspace project;
        readonly CancellationToken cancel;
        readonly string git;
        readonly GitScan result=new GitScan();
        readonly List<Entry> entries=new List<Entry>();
        readonly Dictionary<string,Blob> blobs=new Dictionary<string,Blob>();
        readonly HashSet<string> conflicts=new HashSet<string>(StringComparer.Ordinal);
        Dictionary<string,bool> normalizeEol;
        sealed class Entry {
            public GitReviewFile File;
            public string Before="",After="",Mode="";
            public bool Deleted,Intent;
        }
        sealed class Blob {
            public string Text,Error="";
            public int Size;
        }

        GitReview(Workspace workspace,CancellationToken token){
            project=workspace;cancel=token;git=GitHistory.FindGit();result.Root=project.Root;
        }
        public static GitScan Scan(Workspace project,CancellationToken token){
            token.ThrowIfCancellationRequested();
            if(project==null||project.Personal)return new GitScan{Error="请选择一个 Git 项目文件夹。"};
            try{
                var reader=new GitReview(project,token);
                reader.Collect();return reader.result;
            }catch(OperationCanceledException){throw;}
            catch(Exception ex){return new GitScan{Root=project.Root,Error=Describe(ex)};}
        }
        static string Describe(Exception ex){
            if(ex is DecoderFallbackException)return "二进制内容或文本编码不是 UTF-8。";
            if(ex is RegexMatchTimeoutException)return "敏感信息检查超时，此项未共享。";
            if(ex is TimeoutException)return "读取 Git 超时，请缩小改动范围后刷新。";
            return Util.Message(ex);
        }
        Capture Run(string input,int limit,bool allowMissing,params string[] args){
            cancel.ThrowIfCancellationRequested();
            var cap=ProcessTree.Run(git,Flags.Concat(args).ToArray(),project.Root,input,20000,cancel,limit,true);
            cancel.ThrowIfCancellationRequested();
            Util.Require(!cap.Truncated,"Git 清单过大，无法完整列出改动。请缩小改动范围或排除生成目录后刷新。");
            Util.Require(cap.ExitCode==0||(allowMissing&&cap.ExitCode==1),"无法读取本地 Git 数据，请检查项目根目录、Git 版本和仓库权限后刷新。");
            return cap;
        }
        string List(params string[] args){
            return Util.Utf.GetString(Run("",ListingLimit,false,args).Bytes);
        }
        // Task planning reads only path metadata. Ignored files never become suggestions.
        // Unknown/untracked files require an explicit user selection, even after a rescan.
        internal static Dictionary<string,bool> TaskPaths(Workspace workspace,CancellationToken token){
            var folder=new DirectoryInfo(workspace.Root);
            while(folder!=null&&!Directory.Exists(Path.Combine(folder.FullName,".git"))&&!File.Exists(Path.Combine(folder.FullName,".git")))
                folder=folder.Parent;
            if(folder==null)return null;
            Util.Require(String.Equals(folder.FullName,workspace.Root,StringComparison.OrdinalIgnoreCase),
                "请打开 Git 仓库根目录，以便区分受跟踪、未跟踪和忽略的文件。");
            var reader=new GitReview(workspace,token);
            reader.CheckRoot();
            var paths=new Dictionary<string,bool>(StringComparer.Ordinal);
            foreach(var path in reader.List("ls-files","--cached","-z","--").Split('\0'))
                if(path.Length>0)paths[path]=true;
            foreach(var path in reader.List("ls-files","--others","--exclude-standard","-z","--").Split('\0'))
                if(path.Length>0)paths[path]=false;
            foreach(var row in reader.List("ls-files","--unmerged","-z","--").Split('\0')){
                int tab=row.IndexOf('\t');if(tab>=0)paths.Remove(row.Substring(tab+1));
            }
            return paths;
        }
        void CheckRoot(){
            Util.Require(git!=null,"未检测到 Git，请安装 Git for Windows 或 GitHub Desktop，也可直接查看文件。");
            Util.Require(Directory.Exists(project.Root)&&!Util.Linked(project.Root),"项目目录已移动或变为链接，请重新选择项目。");
            Util.Require(GitHistory.IsRepo(project.Root),"当前文件夹不是 Git 仓库根目录。可查看文件，或选择另一个项目。");
            foreach(var key in new[]{"GIT_DIR","GIT_COMMON_DIR","GIT_WORK_TREE","GIT_OBJECT_DIRECTORY","GIT_ALTERNATE_OBJECT_DIRECTORIES","GIT_INDEX_FILE","GIT_NAMESPACE"})
                Util.Require(String.IsNullOrEmpty(Environment.GetEnvironmentVariable(key)),"Git 路径被环境变量覆盖，请清除后重试。");
            var rev=Run("",65536,true,"rev-parse","--show-toplevel","--verify","--quiet","HEAD");
            var lines=Util.Utf.GetString(rev.Bytes).Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries);
            Util.Require(lines.Length==(rev.ExitCode==0?2:1)&&Path.GetFullPath(lines[0]).TrimEnd('\\').Equals(project.Root,StringComparison.OrdinalIgnoreCase),
                "Git 根目录与当前项目不一致，请重新选择项目根目录。");
            if(rev.ExitCode==0){result.Head=lines[1];Util.Require(ObjectId.IsMatch(result.Head),Invalid);}
        }
        void Collect(){
            CheckRoot();
            var branch=Run("",65536,true,"symbolic-ref","--quiet","--short","HEAD");
            result.Branch=branch.ExitCode==0?Util.Utf.GetString(branch.Bytes).Trim():"HEAD-"+result.Head.Substring(0,8);
            var args=new List<string>{"diff","--cached","--raw","--no-abbrev","--no-ext-diff","--no-textconv","--find-renames",
                "--ita-invisible-in-index","-z"};
            if(result.Head!="")args.Add(result.Head);
            args.Add("--");string staged=List(args.ToArray());
            ReadStaged(staged);
            ReadIndex(List("ls-files","-v","--stage","--debug","--cached","--others","--exclude-standard","-z","--"));
            foreach(var entry in entries){
                cancel.ThrowIfCancellationRequested();
                var f=entry.File;
                try{
                    if(conflicts.Contains(f.Path))f.Skip="存在合并冲突，请先在编辑器解决。";
                    if(f.Skip=="")f.Skip=project.ReviewExclusion(f.Path);
                    if(f.Skip==""&&f.OldPath!="")f.Skip=project.ReviewExclusion(f.OldPath);
                    if(f.Skip!="")continue;
                    foreach(string id in new[]{entry.Before,entry.After})
                        if(id!=""&&!blobs.ContainsKey(id))blobs.Add(id,new Blob());
                }catch(OperationCanceledException){throw;}
                catch(Exception ex){f.Skip=Describe(ex);}
            }
            ReadBlobs();
            int used=0;
            foreach(var entry in entries){
                cancel.ThrowIfCancellationRequested();
                var f=entry.File;
                try{
                    if(f.Skip==""){
                        Util.Require(used<ContentLimit,"本轮本地预览超过 32 MiB，请缩小项目改动范围后刷新。");
                        if(!Materialize(entry,ref used))continue;
                    }
                }catch(OperationCanceledException){throw;}
                catch(Exception ex){f.Skip=Describe(ex);}
                if(f.Skip!=""){
                    f.Writable=f.MatchesWorktree=false;f.RightText="";f.WorkHash="";
                    f.Diff.Rows.Clear();
                }
                f.Fingerprint=Util.Digest(Util.Json.Serialize(new{result.Root,result.Head,result.Branch,f.Path,f.OldPath,f.Scope,f.Status,
                    entry.Before,entry.After,entry.Mode,Work=f.Scope=="staged"?"":f.WorkHash,f.Skip}));
                result.Files.Add(f);
            }
            result.Files=result.Files.OrderBy(f=>f.Path,StringComparer.OrdinalIgnoreCase).ThenBy(f=>f.Scope,StringComparer.Ordinal).ToList();
        }
        Entry Add(string scope,string path,string status,string before,string after,string mode){
            Util.Require(!String.IsNullOrEmpty(path)&&ObjectIdOrEmpty(before)&&ObjectIdOrEmpty(after),Invalid);
            var e=new Entry{File=new GitReviewFile{Scope=scope,Path=path,Status=status},Before=before,After=after,Mode=mode};
            entries.Add(e);return e;
        }
        static bool ObjectIdOrEmpty(string id){return id==""||ObjectId.IsMatch(id);}
        static bool Regular(string mode){return mode=="100644"||mode=="100755"||mode=="000000";}
        void ReadStaged(string raw){
            var fields=raw.Split('\0');
            for(int i=0;i<fields.Length-1;){
                cancel.ThrowIfCancellationRequested();
                var header=fields[i++].Split(' ');
                Util.Require(header.Length==5&&header[0].StartsWith(":")&&header[4].Length>0&&i<fields.Length-1,Invalid);
                string mode=header[0].Substring(1),nextMode=header[1];
                char code=header[4][0];string path=fields[i++],previous="";
                if(code=='R'||code=='C'){Util.Require(i<fields.Length-1,Invalid);previous=path;path=fields[i++];}
                if(code=='U'){conflicts.Add(path);continue;}
                string status=code=='R'?"重命名":code=='C'?"复制":code=='D'?"删除":code=='A'?"新增":code=='T'?"类型变化":"修改";
                var e=Add("staged",path,status,mode=="000000"?"":header[2],nextMode=="000000"?"":header[3],mode+" → "+nextMode);
                e.Deleted=code=='D';e.File.OldPath=previous;
                if(!Regular(mode)||!Regular(nextMode))e.File.Skip="不读取子模块或符号链接。";
            }
        }
        void ReadIndex(string raw){
            int cursor=0;
            var seenConflicts=new HashSet<string>(StringComparer.Ordinal);
            while(cursor<raw.Length){
                cancel.ThrowIfCancellationRequested();
                int end=raw.IndexOf('\0',cursor);
                Util.Require(end>cursor+2,Invalid);
                string line=raw.Substring(cursor,end-cursor);cursor=end+1;
                if(line.StartsWith("? ",StringComparison.Ordinal)){
                    Add("untracked",line.Substring(2),"未跟踪","","","");continue;
                }
                int tab=line.IndexOf('\t');Util.Require(tab>0,Invalid);
                var h=line.Substring(0,tab).Split(' ');string path=line.Substring(tab+1);
                var stat=Stat.Match(raw,cursor);
                Util.Require(h.Length==4&&stat.Success&&stat.Index==cursor,Invalid);
                cursor+=stat.Length;
                if(h[3]!="0"){
                    conflicts.Add(path);
                    if(seenConflicts.Add(path))Add("unstaged",path,"冲突","","",h[1]);
                    continue;
                }
                bool sparse=h[0]=="S"||h[0]=="s",assumed=h[0]=="h";
                if(sparse||assumed||h[1]=="160000"){
                    var why=sparse?"稀疏检出或跳过工作树，未比较本机内容。":assumed?
                        "Git 标为假定未改变，未比较本机内容。":"未递归检查子模块内部的工作区。";
                    result.Unchecked.Add(new GitReviewFile{Path=path,Scope="unstaged",Status="未检查",Skip=why,
                        Fingerprint=Util.Digest(path+"\0"+h[2]+"\0"+why)});
                    continue;
                }
                bool intent=(UInt32.Parse(stat.Groups[4].Value,NumberStyles.HexNumber,CultureInfo.InvariantCulture)&0x20000000)!=0;
                string skip="";bool deleted=false;
                try{
                    string full=project.ReviewLocation(path);
                    if(Directory.Exists(full)){
                        skip="文件已变为目录。";
                    }else{
                        var info=new FileInfo(full);
                        if(!info.Exists){
                            try{File.GetAttributes(full);}
                            catch(FileNotFoundException){deleted=true;}
                            catch(DirectoryNotFoundException){deleted=true;}
                        }else{
                            long stamp=Epoch+Int64.Parse(stat.Groups[1].Value)*TimeSpan.TicksPerSecond+Int64.Parse(stat.Groups[2].Value)/100;
                            if(!intent&&stamp==info.LastWriteTimeUtc.Ticks&&info.Length==Int64.Parse(stat.Groups[3].Value))continue;
                        }
                    }
                }catch(Exception ex){skip=Describe(ex);}
                var e=Add("unstaged",path,deleted?"删除":intent?"新增":"修改",intent?"":h[2],"",h[1]);
                e.Deleted=deleted;e.Intent=intent;e.File.Skip=Regular(h[1])?skip:"不读取子模块或符号链接。";
            }
        }
        // Query sizes first so compressed multi-gigabyte objects are not inflated
        // into a pipe. Read admitted blobs by validated OID, never by a pathspec.
        void ReadBlobs(){
            if(blobs.Count==0)return;
            var ids=blobs.Keys.ToArray();
            string info=Util.Utf.GetString(Run(String.Join("\n",ids)+"\n",ListingLimit,false,"cat-file","--batch-check").Bytes);
            var rows=info.Split(new[]{'\n'},StringSplitOptions.RemoveEmptyEntries);
            Util.Require(rows.Length==ids.Length,Invalid);
            int used=0;var chosen=new List<string>();
            for(int i=0;i<ids.Length;i++){
                string id=ids[i];var item=blobs[id];var parts=rows[i].TrimEnd('\r').Split(' ');
                if(parts.Length!=3||parts[0]!=id||parts[1]!="blob")item.Error="本机没有该版本的 Git 文件对象。";
                else if(!Int32.TryParse(parts[2],out item.Size)||item.Size<0||item.Size>Workspace.Limit)item.Error="Git 文件超过 850,000 字节。";
                else if(used+item.Size+128>ContentLimit)item.Error="本轮 Git 文件超过 32 MiB，请缩小项目改动范围后刷新。";
                else{chosen.Add(id);used+=item.Size+128;}
            }
            if(chosen.Count==0)return;
            var bytes=Run(String.Join("\n",chosen)+"\n",used,false,"cat-file","--batch").Bytes;int cursor=0;
            foreach(var id in chosen){
                cancel.ThrowIfCancellationRequested();
                var blob=blobs[id];int end=Array.IndexOf(bytes,(byte)10,cursor);
                Util.Require(end>cursor&&Encoding.ASCII.GetString(bytes,cursor,end-cursor)==id+" blob "+blob.Size.ToString(CultureInfo.InvariantCulture),Invalid);
                cursor=end+1;
                Util.Require(cursor+blob.Size<bytes.Length&&bytes[cursor+blob.Size]==10,Invalid);
                try{
                    string text=Util.Utf.GetString(bytes,cursor,blob.Size);
                    CheckText(text);Util.CheckShare(text);
                    blob.Text=text;
                }catch(Exception ex){blob.Error=Describe(ex);}
                cursor+=blob.Size+1;
            }
            Util.Require(cursor==bytes.Length,Invalid);
        }
        string Text(string id){
            if(id=="")return null;
            var b=blobs[id];Util.Require(b.Error=="",b.Error);return b.Text;
        }
        static string RemoveBom(string text){
            return text!=null&&text.StartsWith("\uFEFF",StringComparison.Ordinal)?text.Substring(1):text;
        }
        static void CheckText(string text){
            Util.Require(!text.Any(c=>Char.IsControl(c)&&c!='\t'&&c!='\r'&&c!='\n'&&c!='\f'),"二进制内容或不可显示的控制符。");
        }
        // Normalizing all line endings unconditionally hides real changes in
        // repositories with autocrlf disabled. Query attributes only for this case.
        bool SameVersion(string stored,string work,string path){
            if(stored==work)return true;
            if(stored==null||stored!=work.Replace("\r\n","\n"))return false;
            if(normalizeEol==null){
                var settings=new Dictionary<string,bool>(StringComparer.Ordinal);
                var cfg=Run("",4096,true,"config","--get","core.autocrlf");
                var value=Util.Utf.GetString(cfg.Bytes).Trim().ToLowerInvariant();
                bool auto=value=="true"||value=="input"||value=="yes"||value=="on"||value=="1";
                string[] paths=entries.Where(e=>!e.Deleted&&e.File.Skip=="").Select(e=>e.File.Path).Distinct().ToArray();
                var output=Run(String.Join("\0",paths)+"\0",ListingLimit,false,"check-attr","-z","--stdin","text","eol","crlf");
                var fields=Util.Utf.GetString(output.Bytes).Split('\0');
                Util.Require(fields.Length==paths.Length*9+1,Invalid);
                for(int i=0;i<paths.Length;i++){
                    int k=i*9;string text=fields[k+2],eol=fields[k+5],crlf=fields[k+8];
                    Util.Require(fields[k]==paths[i]&&fields[k+3]==paths[i]&&fields[k+6]==paths[i],Invalid);
                    if(text=="unspecified")text=crlf;
                    settings[paths[i]]=text!="unset"&&(text=="set"||text=="auto"||text=="input"||eol=="lf"||eol=="crlf"||auto);
                }
                normalizeEol=settings;
            }
            return normalizeEol[path];
        }
        static string Endings(string text){
            if(!text.Contains("\n"))return "无换行";
            if(!text.Contains("\r\n"))return "LF";
            return text.Replace("\r\n","").Contains("\n")?"混合换行":"CRLF";
        }
        bool Materialize(Entry e,ref int used){
            var f=e.File;string left=Text(e.Before),right=Text(e.After);
            if(!e.Deleted){
                SourceFile work=null;
                try{
                    var current=project.ReviewSource(f.Path);
                    CheckText(current.Text);work=current;
                }
                catch(Exception){if(f.Scope!="staged")throw;} // reviewed index remains available independently
                if(work!=null){
                    f.WorkHash=work.Hash;f.Writable=work.Writable;
                    string raw=(work.Bom?"\uFEFF":"")+work.Text;
                    if(f.Scope!="staged")right=raw;
                    f.MatchesWorktree=SameVersion(right,raw,f.Path);
                }
            }
            if(f.Scope=="unstaged"&&!e.Intent&&!e.Deleted&&right!=null&&SameVersion(left,right,f.Path))return false;
            f.RightText=RemoveBom(right)??"";
            used+=Util.Utf.GetByteCount(f.RightText);
            Util.Require(used<=ContentLimit,"本轮本地预览超过 32 MiB，请缩小项目改动范围后刷新。");
            f.Diff=CompareText.ReviewDiff(RemoveBom(left),RemoveBom(right),cancel);
            Util.Require(!f.Diff.Clipped,"差异超过 1,500 行或 65,000 字，未发送截断内容。");
            if(f.OldPath!="")f.Diff.Rows.Insert(0,new DeltaRow{Op="·",Text=f.Status+"  "+f.OldPath+" → "+f.Path});
            if(left!=null&&right!=null&&left!=right&&left.Replace("\r\n","\n")==right.Replace("\r\n","\n"))
                f.Diff.Rows.Insert(0,new DeltaRow{Op="·",Text="换行格式变化  "+Endings(left)+" → "+Endings(right)});
            if(left!=null&&right!=null&&left.StartsWith("\uFEFF",StringComparison.Ordinal)!=right.StartsWith("\uFEFF",StringComparison.Ordinal))
                f.Diff.Rows.Insert(0,new DeltaRow{Op="·",Text=right.StartsWith("\uFEFF",StringComparison.Ordinal)?"添加 UTF-8 BOM":"移除 UTF-8 BOM"});
            if(f.Diff.Rows.Count==0)f.Diff.Rows.Add(new DeltaRow{Op="·",Text=f.Status+"  "+(left==null||right==null?"空文件":e.Mode)});
            Util.CheckShare(String.Join("\n",f.Diff.Rows.Select(r=>r.Text)));
            return true;
        }
    }
}
