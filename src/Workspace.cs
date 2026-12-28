using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using System.Threading;
using System.Threading.Tasks;

namespace PairDesk {
    public sealed class SourceFile {
        public string Path,Text,Hash;
        public long Stamp,Size;
        public bool Bom,Writable;
        public int LineCount { get { return Text.Count(c=>c=='\n')+1; } }
        public byte[] Bytes(string text){return Util.Utf.GetBytes((Bom?"\uFEFF":"")+text);}
        public string Range(int first,int last) {
            var lines=Text.Replace("\r\n","\n").Split('\n');
            Util.Require(first>=1&&last>=first&&last<=lines.Length,"请输入有效的文件行号。");
            return String.Join("\n",lines.Skip(first-1).Take(last-first+1));
        }
    }
    public class Attachment {
        public string Path="",Hash="",Text="";
        public int First,Last;
    }
    public static class CompareText {
        public static Delta Compare(string left,string right) {
            string[] a=left==null?new string[0]:left.Replace("\r\n","\n").Split('\n');
            string[] b=right==null?new string[0]:right.Replace("\r\n","\n").Split('\n');
            int i=0,ax=a.Length,by=b.Length;
            while(i<ax&&i<by&&a[i]==b[i])i++;
            while(ax>i&&by>i&&a[ax-1]==b[by-1]){ax--;by--;}
            var d=new Delta();
            if(ax==i&&by==i)return d;
            int chars=0;
            Action<string,int,int,string> add=(op,x,y,line)=>{
                if(op=="+")d.Added++;
                if(op=="-")d.Removed++;
                chars+=line.Length;
                if(d.Rows.Count>=500||chars>65000) {d.Clipped=true;return;}
                d.Rows.Add(new DeltaRow{Op=op,Old=x,New=y,Text=line});
            };
            int n=ax-i,m=by-i;
            int[,] lcs=null;
            if(n>0&&m>0&&(long)n*m<=1500000){
                lcs=new int[n+1,m+1];
                for(int u=n-1;u>=0;u--)for(int v=m-1;v>=0;v--)
                    lcs[u,v]=a[i+u]==b[i+v]?1+lcs[u+1,v+1]:Math.Max(lcs[u+1,v],lcs[u,v+1]);
            }
            for(int k=Math.Max(0,i-2);k<i;k++)add(" ",k+1,k+1,a[k]);
            int p=i,q=i;
            while(p<ax||q<by) {
                if(p<ax&&q<by&&a[p]==b[q]){
                    int start=p,other=q;
                    while(p<ax&&q<by&&a[p]==b[q]){p++;q++;}
                    for(int j=0;j<p-start;j++){
                        if(p-start>8&&j>=3&&j<p-start-3) {
                            if(j==3)add("·",0,0,"… "+(p-start-6)+" 行未变化 …");
                            continue;
                        }
                        add(" ",start+j+1,other+j+1,a[start+j]);
                    }
                }
                else if(q==by||(p<ax&&(lcs==null||lcs[p-i+1,q-i]>=lcs[p-i,q-i+1]))){add("-",p+1,0,a[p]);p++;}
                else {add("+",0,q+1,b[q]);q++;}
            }
            for(int k=0;k<2&&ax+k<a.Length;k++)add(" ",ax+k+1,by+k+1,a[ax+k]);
            return d;
        }
        public static Proposal Parse(SourceFile original,Attachment part,string answer,string author,int reviews){
            string json=answer.Trim();
            if(json.StartsWith(new string((char)96,3)))json=Regex.Replace(json,@"^\x60{3}(?:json)?\s*|\s*\x60{3}$","",RegexOptions.IgnoreCase);
            object obj;
            try{obj=Util.Json.DeserializeObject(json);}catch{throw new UserError("提议未返回有效的 JSON，未写入。请缩小范围或改用评审模式。");}
            var plan=new Proposal{Author=author,File=original.Path,BeforeHash=original.Hash,Summary=Util.Clip(Util.Str(obj,"summary").Trim(),1600),Need=reviews};
            Util.CheckShare(plan.Summary);
            Util.Require(!String.IsNullOrEmpty(plan.Summary)&&Util.Get(obj,"edits") is object[],"提议缺少摘要或修改列表，未写入。");
            foreach(var e in Util.ArrayOf(Util.Get(obj,"edits"))) {
                string from=Util.Get(e,"before") as string,to=Util.Get(e,"after") as string;
                Util.CheckShare(from);Util.CheckShare(to);
                Util.Require(!String.IsNullOrWhiteSpace(from)&&to!=null&&from.Length+to.Length<50000,"替换内容不完整或过长。");
                Util.Require(part.Text.Contains(from.Replace("\r\n","\n")),"提议超出附件选区或原文不符，未写入。");
                plan.Edits.Add(new Edit{Before=from,After=to});
            }
            if(plan.Edits.Count==0)return plan;
            string next=ApplyInMemory(original,plan);
            plan.Diff=Compare(original.Text,next);
            Util.Require(!plan.Diff.Clipped && plan.Diff.Added+plan.Diff.Removed>0,"改动过大或没有可见变化，无法提供完整预览。");
            plan.AfterHash=Util.Digest(original.Bytes(next));
            return plan;
        }
        public static string ApplyInMemory(SourceFile src,Proposal plan) {
            Util.Require(src.Writable&&src.Path==plan.File,"该文件不支持写入。");
            Util.Require(src.Hash==plan.BeforeHash,"原文件已更新，已阻止覆盖，请重新提议。");
            Util.Require(plan.Edits.Count>0&&plan.Edits.Count<=8,"只支持 1 至 8 处替换。");
            string original=src.Text, next=original;
            string nl=original.Contains("\r\n")?"\r\n":"\n";
            Util.Require(!original.Replace(nl,"").Contains("\r")&&!original.Replace(nl,"").Contains("\n"),"文件换行不统一，不能自动写入。");
            var parts=new List<Tuple<int,int,string>>();
            foreach(var edit in plan.Edits) {
                string from=edit.Before.Replace("\r\n","\n").Replace("\n",nl), to=edit.After.Replace("\r\n","\n").Replace("\n",nl);
                Util.Require(!String.IsNullOrWhiteSpace(from)&&to.IndexOfAny(new[]{'\0','\uFEFF'})<0&&!to.Replace(nl,"").Contains("\r"),"修改包含不允许的控制字符。");
                int pos=original.IndexOf(from,StringComparison.Ordinal);
                Util.Require(pos>=0&&pos==original.LastIndexOf(from,StringComparison.Ordinal),"原文无法唯一定位，请增加相邻上下文。");
                parts.Add(Tuple.Create(pos,from.Length,to));
            }
            int ceiling=original.Length;
            foreach(var part in parts.OrderByDescending(t=>t.Item1)) {
                Util.Require(part.Item1+part.Item2<=ceiling,"多处替换发生重叠，已取消。");
                next=next.Remove(part.Item1,part.Item2).Insert(part.Item1,part.Item3);ceiling=part.Item1;
            }
            Util.Require(!String.IsNullOrWhiteSpace(next)&&next!=original&&src.Bytes(next).Length<=Workspace.Limit,"修改后为空、无变化或文件过大。");
            Util.CheckShare(next);
            return next;
        }
    }

    public sealed class Workspace {
        public const int Limit=850000;
        public readonly string Root;
        public readonly bool Unity;
        public bool Truncated;
        public readonly bool Personal;
        public int Hidden;
        public Dictionary<string,SourceFile> Index=new Dictionary<string,SourceFile>(StringComparer.OrdinalIgnoreCase);
        static readonly Regex DirBlock=new Regex(@"(?i)^(?:\.|node_modules$|library$|temp$|logs$|build(?:_.*)?$|archive$|usersettings$|obj$|bin$|dist$|localdata$|collab$|coverage$|__pycache__$|vendor$|packages$|target$|debug$|release$|artsource$|memorycaptures$|saved$|intermediate$)");
        static readonly Regex FileBlock=new Regex(@"(?i)^(?:\.|appsettings(?:\..+)?\.json$|credentials?(?:\.json|\.ya?ml|\.toml)?$|secrets?(?:\.json|\.ya?ml|\.toml)?$|tokens?\.(?:json|ya?ml|toml|txt)$|passwords?\.(?:txt|json|csv|ya?ml)$|api[-_]?keys?\.(?:txt|json|ya?ml|toml|key)$|id_(?:rsa|dsa|ed25519|ecdsa)(?:\.pub)?$|.*\.(?:pfx|p12|pem|key|keystore|jks)$|package-lock\.|yarn\.lock|pnpm-lock\.|config\.(?:json|toml|ini)$|settings(?:\.local)?\.json$|launchsettings\.|.*\.min\.)");
        // Credential-shaped filenames stay hidden; ordinary source names such as TokenService.cs rely on content scanning.
        internal static bool FileNameBlocked(string name){return name==null||FileBlock.IsMatch(name)||Regex.IsMatch(name,@"(?i)(?:^|/)\.env(?:\.|$)");}
        static readonly Regex Supported=new Regex(@"\.(?:cs|py|go|java|kt|swift|scala|ts|tsx|js|jsx|cjs|mjs|vue|svelte|rs|rb|css|scss|less|html|htm|xaml|xml|cpp|c|h|hpp|lua|sh|ps1|sql|md|txt|yml|yaml|json|uss|uxml|shader|hlsl|gd|dart|php|toml|cfg|fs|vb|csproj|sln)$",RegexOptions.IgnoreCase);
        static readonly Regex WritableExt=new Regex(@"\.(?:cs|py|go|java|kt|swift|ts|tsx|js|jsx|mjs|cjs|vue|svelte|rs|rb|css|scss|less|html|xaml|cpp|c|h|hpp|lua|sql|md|txt|uss|uxml|shader|hlsl|gd|dart|php|fs|vb)$",RegexOptions.IgnoreCase);
        static readonly Regex ProtectedName=new Regex(@"(?i)(?:^AGENTS\.md$|^AI_CHANGELOG\.md$|^LICENSE|^CHANGELOG\.md$|^UI_SPEC\.md$|^DEVLOG\.md$|(?:Test|Tests|Check|GoldenRunner|Baseline)\.cs$)");
        [StructLayout(LayoutKind.Sequential)]struct FileInfoNative {
            public uint Attributes,CreatedLo,CreatedHi,AccessLo,AccessHi,WrittenLo,WrittenHi,Volume,High,Low,Links,IndexHigh,IndexLow;
        }
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool GetFileInformationByHandle(SafeFileHandle handle,out FileInfoNative info);
        static readonly object dataLock=new object();
        static readonly HashSet<string> ExtraDataDirs=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public static void RegisterDataDirectory(string dir){
            lock(dataLock)ExtraDataDirs.Add(Path.GetFullPath(dir).TrimEnd('\\'));
        }
        static List<string> AllDataDirs(string own){
            var list=new List<string>{Path.Combine(own,"LocalData").TrimEnd('\\'),DataHome.DefaultDir().TrimEnd('\\')};
            lock(dataLock)foreach(var d in ExtraDataDirs)if(!list.Any(x=>x.Equals(d,StringComparison.OrdinalIgnoreCase)))list.Add(d);
            return list;
        }
        static bool IsPersonalChat(string root,string own){
            if(!Path.GetFileName(root).Equals("ChatOnly",StringComparison.OrdinalIgnoreCase))return false;
            string parent=Path.GetDirectoryName(root).TrimEnd('\\');
            return AllDataDirs(own).Any(d=>parent.Equals(d,StringComparison.OrdinalIgnoreCase));
        }
        public Workspace(string directory){
            Root=Path.GetFullPath(directory).TrimEnd('\\');
            Util.Require(Directory.Exists(Root)&&Root.Length>3&&!Root.StartsWith(@"\\")&&!Util.Linked(Root),"请选择一个本机的普通项目文件夹，不能使用磁盘根目录或目录链接。");
            Unity=Directory.Exists(Path.Combine(Root,"Assets")) && Directory.Exists(Path.Combine(Root,"ProjectSettings"));
            string own=AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
            Personal=IsPersonalChat(Root,own);
            bool inOwn=Root.Equals(own,StringComparison.OrdinalIgnoreCase)||Root.StartsWith(own+"\\",StringComparison.OrdinalIgnoreCase);
            bool inData=AllDataDirs(own).Any(d=>Root.Equals(d,StringComparison.OrdinalIgnoreCase)||Root.StartsWith(d+"\\",StringComparison.OrdinalIgnoreCase));
            Util.Require(Personal||(!inOwn&&!inData),"不能把应用程序或其私有数据目录选作工作区。");
        }
        public string Resolve(string rel) {
            Util.Require(!String.IsNullOrWhiteSpace(rel)&&!Path.IsPathRooted(rel)&&rel.IndexOfAny(new[]{':','\\','*','?','\0'})<0,"请选择工作区内的相对路径。");
            string full=Root;
            foreach(string part in rel.Split('/')) {
                Util.Require(part.Length>0&&!part.StartsWith(".")&&!part.EndsWith(" ")&&!part.EndsWith("."),"无效的路径段。");
                full=Path.Combine(full,part);
                Util.Require(!Util.Linked(full),"禁止访问链接文件。");
            }
            return full;
        }
        public SourceFile Read(string rel,bool forEdit=false){
            Util.Require(Index.ContainsKey(rel),"该文件不在当前项目的可见列表中。");
            var src=Inspect(rel);
            Util.Require(src!=null,"文件超出限制、已移动或可能包含隐私数据。");
            if(forEdit)Util.Require(src.Writable,"保护文件仅可阅读。");
            return src;
        }
        private SourceFile Inspect(string rel){
            string full=Resolve(rel),name=Path.GetFileName(full);
            if(!Supported.IsMatch(name)||FileNameBlocked(name))return null;
            var fi=new FileInfo(full);
            if(!fi.Exists||fi.Length>Limit)return null;
            byte[] raw;
            using(var stream=new FileStream(full,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete)) {
                FileInfoNative info;
                if(!GetFileInformationByHandle(stream.SafeFileHandle,out info)||info.Links!=1||stream.Length>Limit)return null;
                raw=new byte[(int)stream.Length]; int pos=0;
                while(pos<raw.Length) {int n=stream.Read(raw,pos,raw.Length-pos);if(n==0)throw new IOException();pos+=n;}
            }
            string text=Util.Utf.GetString(raw);
            if(text.Contains("\0")||Util.Sensitive(text))return null;
            bool bom=text.StartsWith("\uFEFF",StringComparison.Ordinal);if(bom)text=text.Substring(1);
            bool writable=WritableExt.IsMatch(name)&&!ProtectedName.IsMatch(name)&&
                (!Unity||rel.StartsWith("Assets/Scripts/",StringComparison.OrdinalIgnoreCase)||rel.StartsWith("Assets/Editor/",StringComparison.OrdinalIgnoreCase)||rel.StartsWith("tools/",StringComparison.OrdinalIgnoreCase))&&
                (fi.Attributes&FileAttributes.ReadOnly)==0;
            return new SourceFile{Path=rel,Text=text,Bom=bom,Hash=Util.Digest(raw),Size=fi.Length,Stamp=fi.LastWriteTimeUtc.Ticks,Writable=writable};
        }
        public Workspace Rescan(bool full=false) {
            var fresh=new Workspace(Root);
            if(Personal)return fresh;
            long total=0;
            var folders=new Queue<string>();folders.Enqueue(Root);
            int visited=0;
            while(folders.Count>0){
                string dir=folders.Dequeue();
                if(++visited>6000){fresh.Truncated=true;break;}
                string[] dirs,files;
                try{dirs=Directory.GetDirectories(dir);files=Directory.GetFiles(dir);}catch{fresh.Hidden++;continue;}
                foreach(string folder in dirs.OrderBy(x=>x,StringComparer.OrdinalIgnoreCase)){
                    string name=Path.GetFileName(folder);
                    if(DirBlock.IsMatch(name)||folder.Equals(AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\'),StringComparison.OrdinalIgnoreCase))continue;
                    if(Unity&&dir==Root&&!new[]{"Assets","tools","ProjectSettings"}.Contains(name,StringComparer.OrdinalIgnoreCase))continue;
                    if(Unity&&dir==Path.Combine(Root,"Assets")&&!new[]{"Scripts","Editor","Shaders","UI"}.Contains(name,StringComparer.OrdinalIgnoreCase))continue;
                    try{if(!Util.Linked(folder)) folders.Enqueue(folder);}catch{fresh.Hidden++;}
                }
                foreach(string file in files.OrderBy(x=>x,StringComparer.OrdinalIgnoreCase)){
                    string name=Path.GetFileName(file);
                    if(!Supported.IsMatch(name)||FileNameBlocked(name))continue;
                    if(fresh.Index.Count>=4500||total>=42000000){fresh.Truncated=true;return fresh;}
                    string rel=file.Substring(Root.Length+1).Replace('\\','/');
                    try{
                        SourceFile previous;var fi=new FileInfo(file);
                        if(!full&&Index.TryGetValue(rel,out previous)&&previous.Stamp==fi.LastWriteTimeUtc.Ticks&&previous.Size==fi.Length&&!Util.Linked(file)){
                            fresh.Index[rel]=previous;total+=previous.Size;continue;
                        }
                        var src=fresh.Inspect(rel);if(src==null){fresh.Hidden++;continue;}
                        fresh.Index[rel]=src;total+=src.Size;
                    }catch{fresh.Hidden++;}
                }
            }
            return fresh;
        }
        public List<Change> ChangesSince(Workspace old) {
            var list=new List<Change>();
            foreach(string rel in Index.Keys.Union(old.Index.Keys,StringComparer.OrdinalIgnoreCase)){
                SourceFile a,b;old.Index.TryGetValue(rel,out a);Index.TryGetValue(rel,out b);
                if(a!=null&&b!=null&&a.Hash==b.Hash)continue;
                string kind=a==null?"新增":b==null?"移出列表":"修改";
                list.Add(new Change{Kind=kind,Actor="外部保存",Path=rel,Summary=kind+" · "+rel,Diff=CompareText.Compare(a==null?null:a.Text,b==null?null:b.Text)});
                if(list.Count==40)break;
            }
            return list;
        }
        sealed class Prepared {
            public Proposal Plan;
            public SourceFile Before,After;
            public byte[] Raw;
            public List<Edit> Sorted;
            public List<int> Offsets;
            public Change Change;
        }
        public Change Write(Proposal plan,bool confirmed){return Batch(plan,false,confirmed).First();}
        public Change Revert(Proposal plan,bool confirmed){return Batch(plan,true,confirmed).First();}
        Prepared PrepareUndo(Proposal plan){
            Util.Require(plan.Status=="applied"&&plan.BeforeHash!=""&&plan.AfterHash!="","只能撤销亲自确认写入的版本。");
            var now=Read(plan.File,true);
            Util.Require(now.Hash==plan.AfterHash,"文件在写入后又有改动，不能直接撤销。请先对比最新内容。");
            Util.Require(plan.ReverseOffsets.Count==plan.Edits.Count&&plan.Edits.Count>0,"找不到这次修改的回退位置。");
            string text=now.Text;
            for(int k=plan.Edits.Count-1;k>=0;k--){
                var e=plan.Edits[k];int pos=plan.ReverseOffsets[k];
                Util.Require(pos>=0&&pos+e.After.Length<=text.Length&&String.CompareOrdinal(text,pos,e.After,0,e.After.Length)==0,"改动位置已不匹配，未执行撤销。");
                text=text.Remove(pos,e.After.Length).Insert(pos,e.Before);
            }
            var raw=now.Bytes(text);
            Util.Require(Util.Digest(raw)==plan.BeforeHash,"还原内容与原文件不一致，未执行撤销。");
            var diff=CompareText.Compare(now.Text,text);
            return new Prepared{Before=now,Plan=plan,Raw=raw,Change=new Change{Path=plan.File,Actor="我",Kind="已撤销",Summary="撤销 · "+plan.Summary,Diff=diff}};
        }
        Prepared PrepareWrite(Proposal plan) {
            Util.Require(plan.Status=="pending","提议已处理。");
            var src=Read(plan.File,true);
            string next=CompareText.ApplyInMemory(src,plan);
            byte[] raw=src.Bytes(next);
            var delta=CompareText.Compare(src.Text,next);
            Util.Require(Util.Digest(raw)==plan.AfterHash&&!delta.Clipped&&Util.Json.Serialize(delta)==Util.Json.Serialize(plan.Diff),"当前改动与预览不同，已取消。");
            // Store only offsets and the already reviewed text, never another copy of the source.
            string nl=src.Text.Contains("\r\n")?"\r\n":"\n";
            var sorted=plan.Edits.Select(e=>new Edit{Before=e.Before.Replace("\r\n","\n").Replace("\n",nl),After=e.After.Replace("\r\n","\n").Replace("\n",nl)})
                .OrderBy(e=>src.Text.IndexOf(e.Before,StringComparison.Ordinal)).ToList();
            var offsets=new List<int>();int shift=0;
            foreach(var e in sorted){offsets.Add(src.Text.IndexOf(e.Before,StringComparison.Ordinal)+shift);shift+=e.After.Length-e.Before.Length;}
            var change=new Change{Path=plan.File,Actor=plan.Author,Kind="已写入",Summary=plan.Summary,Diff=delta};
            return new Prepared{Before=src,Raw=raw,Plan=plan,Change=change,Sorted=sorted,Offsets=offsets};
        }
        public List<Change> Batch(Proposal plan,bool undo,bool confirmed){
            Util.Require(confirmed&&(undo||plan.Need>0&&plan.Reviewed==plan.Need),"请先核对全部文件、完成复核并明确确认。");
            var parts=plan.Parts().ToList();
            Util.Require(parts.Count<=4&&parts.Select(p=>p.File).Distinct(StringComparer.OrdinalIgnoreCase).Count()==parts.Count,
                "每批限 1–4 个不同文件。");
            // Validate every byte and preview before replacing anything. A later filesystem
            // failure rolls back only files still identical to the version we just wrote.
            var batch=parts.Select(p=>undo?PrepareUndo(p):PrepareWrite(p)).ToList();
            var written=new Stack<Prepared>();
            try{
                foreach(var item in batch){
                    Storage.Atomic(Resolve(item.Plan.File),item.Raw,item.Before.Hash);
                    written.Push(item);
                }
                foreach(var item in batch){
                    item.After=Read(item.Plan.File);
                    Util.Require(item.After.Hash==Util.Digest(item.Raw),"操作期间文件发生变化。");
                }
            }catch{
                var conflicts=new List<string>();
                foreach(var item in written){
                    try{
                        Storage.Atomic(Resolve(item.Plan.File),item.Before.Bytes(item.Before.Text),Util.Digest(item.Raw));
                        Index[item.Plan.File]=Read(item.Plan.File);
                    }catch{conflicts.Add(item.Plan.File);}
                }
                if(conflicts.Count!=0)throw new UserError("无法安全还原部分文件，请立即检查 "+String.Join("、",conflicts));
                throw;
            }
            foreach(var item in batch){
                var part=item.Plan;
                Index[part.File]=item.After;
                if(!undo){part.Edits=item.Sorted;part.ReverseOffsets=item.Offsets;part.ChangeId=item.Change.Id;}
                part.Status=undo?"reverted":"applied";
            }
            return batch.Select(p=>p.Change).ToList();
        }
    }
}
