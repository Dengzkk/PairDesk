using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace PairDesk {
    public sealed class GitPoint {
        public string Commit,Branch,RoomId,MessageId,Summary;
        public long At=DateTime.UtcNow.Ticks;
        public bool Restored;
        public List<GitFile> Files=new List<GitFile>();
    }
    public sealed class GitFile {
        public string Path,Blob,Hash,AfterHash;
    }

    // A private bare repository stores the exact selected UTF-8 bytes. No staging, checkout,
    // commit, reset or push runs in the user's project when a snapshot is made.
    public static class GitHistory {
        static string executable;
        public static string FindGit(){
            if(!String.IsNullOrEmpty(executable)&&File.Exists(executable))return executable;
            var local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var options=new List<string>();
            foreach(var folder in new[]{Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),Path.Combine(local,"Programs")})
                if(!String.IsNullOrEmpty(folder))options.Add(Path.Combine(folder,"Git","cmd","git.exe"));
            string desktop=Path.Combine(local,"GitHubDesktop");
            if(Directory.Exists(desktop))try{
                foreach(var d in Directory.GetDirectories(desktop,"app-*").OrderByDescending(x=>x,StringComparer.OrdinalIgnoreCase))
                    options.Add(Path.Combine(d,"resources","app","git","cmd","git.exe"));
            }catch(UnauthorizedAccessException){}
            foreach(var dir in (Environment.GetEnvironmentVariable("PATH")??"").Split(';')){
                string lookup=dir.Trim(' ','"');
                if(Regex.IsMatch(lookup,@"^[a-zA-Z]:[\\/]"))options.Add(Path.Combine(lookup,"git.exe"));
            }
            return executable=options.FirstOrDefault(File.Exists);
        }
        static string Git(string cwd,string input,bool allowFailure,params string[] args){
            string exe=FindGit();Util.Require(exe!=null,"未检测到 Git，请先安装 Git for Windows 或 GitHub Desktop。");
            foreach(var key in new[]{"GIT_DIR","GIT_COMMON_DIR","GIT_WORK_TREE","GIT_OBJECT_DIRECTORY","GIT_ALTERNATE_OBJECT_DIRECTORIES","GIT_INDEX_FILE"})
                Util.Require(String.IsNullOrEmpty(Environment.GetEnvironmentVariable(key)),"检测到 Git 路径覆盖变量，无法安全定位仓库。");
            // The private bare repo can be short enough for the .NET data directory
            // while its objects/xx/<oid> names exceed MAX_PATH. Apply this per process.
            var flags=new[]{"--no-pager","--no-replace-objects","-c","core.longpaths=true","-c","core.hooksPath=NUL","-c","core.fsmonitor=false","-c","commit.gpgSign=false"};
            var cap=ProcessTree.Run(exe,flags.Concat(args).ToArray(),cwd,input,12000,CancellationToken.None);
            Util.Require(!cap.Truncated,"Git 输出过大。");
            if(allowFailure&&cap.ExitCode!=0)return "";
            Util.Require(cap.ExitCode==0,"Git 操作未成功。请检查仓库、文件权限和分支名。");
            return cap.Output;
        }
        static string Oid(string value){
            value=(value??"").Trim();
            Util.Require(Regex.IsMatch(value,@"\A(?:[0-9a-f]{40}|[0-9a-f]{64})\z"),"Git 对象标识无效。");return value;
        }
        public static bool IsRepo(string root){
            string meta=Path.Combine(root,".git");
            return (File.Exists(meta)||Directory.Exists(meta))&&!Util.Linked(meta);
        }
        public static string Branch(string root){
            if(!IsRepo(root))return "本地文件夹";
            var branch=Git(root,"",true,"symbolic-ref","--quiet","--short","HEAD").Trim();
            if(branch.Length>0)return branch;
            var commit=Git(root,"",true,"rev-parse","--short","HEAD").Trim();
            Util.Require(commit.Length>0,"无法识别当前 Git 分支。");return "HEAD-"+commit;
        }
        public static string[] Branches(string root){
            if(!IsRepo(root))return new string[0];
            return Git(root,"",false,"for-each-ref","--format=%(refname:short)","--sort=-committerdate","refs/heads")
                .Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries);
        }
        public static void CreateBranch(string root,string name){
            Util.Require(IsRepo(root),"请选择已有提交的 Git 项目根目录。");
            Util.Require(Regex.IsMatch(name??"",@"\A[\p{L}\p{N}][\p{L}\p{N}._/-]{0,99}\z")&&!name.Contains("..")&&!name.Contains("//")&&
                !name.EndsWith("/")&&!name.EndsWith(".")&&!name.EndsWith(".lock",StringComparison.OrdinalIgnoreCase),"请输入有效的本地分支名。");
            Git(root,"",false,"branch","--no-track",name,"HEAD");
        }
        static string Bare(Controller c,bool create){
            var home=c.Store.Folder;
            string root=Path.Combine(home,"Snapshots"),path=Path.Combine(root,Path.GetFileNameWithoutExtension(c.Store.WorkFile(c.Project.Root))+".git");
            foreach(string p in new[]{root,path}){
                if(!Directory.Exists(p)&&create)Directory.CreateDirectory(p);
                Util.Require(Directory.Exists(p)&&!Util.Linked(p),"Git 恢复库不存在或目录不安全。");
            }
            if(create&&!File.Exists(Path.Combine(path,"HEAD")))Git(path,"",false,"init","--bare","--quiet","--template=",".");
            Util.Require(File.Exists(Path.Combine(path,"HEAD"))&&!Util.Linked(Path.Combine(path,"HEAD")),"无法打开本机恢复库。");
            return path;
        }
        static string RunBare(string folder,string input,params string[] args){
            return Git(folder,input,false,new[]{"--git-dir="+folder}.Concat(args).ToArray());
        }
        public static GitPoint Capture(Controller c,Message source,List<SourceFile> originals){
            var point=new GitPoint{MessageId=source.Id,RoomId=c.Active.Id,Summary=source.Proposal.Summary,Branch=Branch(c.Project.Root)};
            string folder=Bare(c,true);
            var tree=new StringBuilder();
            foreach(var file in originals){
                string bytes=(file.Bom?"\uFEFF":"")+file.Text;
                Util.CheckShare(bytes);
                var part=source.Proposal.Parts().Single(p=>p.File==file.Path);
                Util.Require(file.Hash==part.BeforeHash,"创建恢复点前源文件已变化。");
                string blob=Oid(RunBare(folder,bytes,"hash-object","-w","--stdin"));
                point.Files.Add(new GitFile{Path=file.Path,Blob=blob,Hash=file.Hash,AfterHash=part.AfterHash});
                tree.Append("100644 blob ").Append(blob).Append('\t').Append("source-").Append(point.Files.Count).Append('\n');
            }
            var manifest=Util.Json.Serialize(new{point.Branch,point.Files});
            tree.Append("100644 blob ").Append(Oid(RunBare(folder,manifest,"hash-object","-w","--stdin"))).Append("\tfiles.json\n");
            string treeId=Oid(RunBare(folder,tree.ToString(),"mktree"));
            var args=new List<string>{"-c","user.name=PairDesk","-c","user.email=local@localhost","commit-tree",treeId};
            var prior=c.State.Checkpoints.FirstOrDefault(p=>p.Branch==point.Branch);
            if(prior!=null){args.Add("-p");args.Add(Oid(prior.Commit));}
            point.Commit=Oid(RunBare(folder,"PairDesk checkpoint "+point.At+"\n",args.ToArray()));
            string reference="refs/heads/work-"+Util.Digest(point.Branch).Substring(0,20);
            RunBare(folder,"","update-ref",reference,point.Commit);
            return point;
        }
        public static string Read(Controller c,GitFile file){
            string raw=RunBare(Bare(c,false),"","cat-file","blob",Oid(file.Blob));
            Util.Require(Util.Digest(raw)==file.Hash,"恢复点内容校验失败，未改动文件。");
            return raw;
        }
    }

    public partial class Controller {
        public void CreateLocalBranch(string name,bool confirmed){
            EnsureIdle();Util.Require(confirmed,"请先确认创建分支。");
            GitHistory.CreateBranch(Project.Root,(name??"").Trim());
        }
        GitFile SnapshotFile(GitPoint point,string path){
            Util.Require(point!=null&&State.Checkpoints.Contains(point)&&point.RoomId==Active.Id,"只能查看当前群的恢复点。");
            var entry=point.Files.FirstOrDefault(x=>x.Path==path);
            Util.Require(entry!=null,"该恢复点中没有这个文件。");return entry;
        }
        public Delta CompareCheckpoint(GitPoint source,GitPoint target,string path){
            var a=SnapshotFile(source,path);
            var left=GitHistory.Read(this,a).TrimStart('\uFEFF');
            var right=target==null?Project.Read(path).Text:GitHistory.Read(this,SnapshotFile(target,path)).TrimStart('\uFEFF');
            return CompareText.Compare(left,right);
        }
        public void RestoreCheckpoint(GitPoint point,bool confirmed){
            EnsureIdle();
            Util.Require(confirmed&&!Scanning&&State.Checkpoints.Contains(point)&&point.RoomId==Active.Id&&!point.Restored,"请确认要恢复的本群版本，并等待工作区空闲。");
            Util.Require(GitHistory.Branch(Project.Root)==point.Branch,"当前 Git 分支和恢复点不一致。请先切换到原分支。");
            var values=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            foreach(var file in point.Files)values.Add(file.Path,GitHistory.Read(this,file));
            foreach(var change in Project.RestoreFiles(point,values))RecordChange(change);
            point.Restored=true;
            var msg=Active.Messages.FirstOrDefault(m=>m.Id==point.MessageId&&m.Proposal!=null);
            if(msg!=null)foreach(var part in msg.Proposal.Parts())part.Status="reverted";
            Active.Messages.Add(new Message{Sender="system",Kind="notice",Text="已从本机 Git 恢复点还原 "+point.Files.Count+" 个文件，内容已核验。"});
            Save();Updated();
        }
    }
}
