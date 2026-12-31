using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace PairDesk {
    // The user sees these exact paths before authorization. Create every directory
    // exclusively and delete only entries we created, never an untrusted subtree.
    internal sealed class CandidateCopies : IDisposable {
        readonly Stack<string> directories=new Stack<string>();
        readonly Stack<string> files=new Stack<string>();
        readonly string root;
        internal static string Folder(string id,string project){
            string temp=Path.GetFullPath(Path.GetTempPath()).TrimEnd('\\');
            Util.Require(temp.Length>3&&!temp.StartsWith("\\")&&!temp.Equals(project,StringComparison.OrdinalIgnoreCase)&&
                !temp.StartsWith(project+"\\",StringComparison.OrdinalIgnoreCase),"临时目录必须在本机且位于项目之外。");
            return Path.Combine(temp,"PairDesk-Candidate-"+id);
        }
        static void Ordinary(string path){
            for(var parent=new DirectoryInfo(path);parent!=null;parent=parent.Parent)
                Util.Require(!Util.Linked(parent.FullName),"临时目录含有链接，无法安全执行。");
        }
        void Create(string path){
            Ordinary(Path.GetDirectoryName(path));
            Util.Require(CandidateRunner.CreateDirectory(path,IntPtr.Zero),"无法独占创建临时副本，请检查权限或重新预览。");
            directories.Push(path);
        }
        internal CandidateCopies(CandidateReport report){
            root=Folder(report.Id,report.Project);
            Util.Require(report.Folder==root,"临时工作目录已变化，请重新预览。");
            Create(root);
        }
        internal CandidateObservation Run(CandidateReport report,SortedDictionary<string,byte[]> contents,bool after,
            List<CandidateCheck> checks,CancellationToken cancel){
            string folder=Path.Combine(root,after?"after":"before");Create(folder);
            var handles=new List<FileStream>();
            try{
                Util.Require(CandidateTree.VersionStamp(contents)==(after?report.AfterTree:report.BeforeTree)&&
                    CandidateChecks.Driver(checks,report.Id)==report.Driver,"实际版本或测试与已授权预览不一致。");
                string[] sources=contents.Keys.ToArray();
                Util.Require(CandidateRunner.Describe(sources,CandidateTree.DriverName)==report.Command,"执行命令已变化，请重新预览。");
                var dirs=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach(var pair in contents.Concat(new[]{new KeyValuePair<string,byte[]>(CandidateTree.DriverName,Util.Utf.GetBytes(report.Driver))})){
                    cancel.ThrowIfCancellationRequested();
                    string path=folder;
                    var parts=pair.Key.Split('/');
                    for(int j=0;j<parts.Length-1;j++){
                        path=Path.Combine(path,parts[j]);
                        if(dirs.Add(path))Create(path);
                    }
                    Ordinary(path);path=Path.Combine(path,parts.Last());
                    using(var write=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                        files.Push(path);write.Write(pair.Value,0,pair.Value.Length);
                    }
                    // Deny modifications, renames and deletes while the runner copies inputs.
                    var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);handles.Add(input);
                    Util.Require(CandidateRunner.IsSingleFile(input,path)&&input.Length==pair.Value.Length&&
                        Util.Digest(File.ReadAllBytes(path))==Util.Digest(pair.Value),"临时副本被更改，未启动验证。");
                }
                var run=CandidateRunner.Run(folder,sources,CandidateTree.DriverName,report.TimeoutSeconds,cancel);
                if(cancel.IsCancellationRequested)run.Status="cancelled";
                return CandidateChecks.Read(run,checks,report.Id);
            }finally{foreach(var handle in handles)handle.Dispose();}
        }
        public void Dispose(){
            bool failed=false;
            while(files.Count>0){
                string path=files.Pop();
                try{Ordinary(Path.GetDirectoryName(path));if(!Util.Linked(path))File.Delete(path);else failed=true;}
                catch{failed=true;}
            }
            while(directories.Count>0){
                string path=directories.Pop();
                try{Ordinary(path);Directory.Delete(path,false);}
                catch{failed=true;}
            }
            Util.Require(!failed,"临时目录未能完全清理，请核对 "+root+"。");
        }
    }
    public partial class Controller {
        internal async Task<CandidateReport> RunCandidate(Message m,CandidatePreview preview,bool confirmed){
            Util.Require(confirmed,"请先核对两版的测试代码、命令、目录和风险，并单独授权运行。");
            if(boundRoom==null)return await Bind().RunCandidate(m,preview,confirmed);
            EnsureFree();CheckCandidatePreview(m,preview);
            Util.Require(Interlocked.Exchange(ref preview.Used,1)==0,"这份执行授权已经用过，请重新预览。");
            var project=Project;var p=m.Proposal;var prior=preview.Prior;
            var report=preview.Report();var checks=CandidateChecks.Parse(report.Spec);
            report.IndexAtRun=CandidateTree.IndexStamp(project);report.IndexAfterWrite=CandidateTree.IndexStamp(project,p);
            if(p.Candidate!=null&&p.Candidate.Spec==report.Spec&&p.Candidate.RegressionPath==RegressionName(report.Spec))
                report.RegressionPath=p.Candidate.RegressionPath;
            var cts=Running=new CancellationTokenSource();var cancel=cts.Token;
            var left=new CandidateObservation();var right=new CandidateObservation();
            var task=TaskForRoom(Active);
            if(task!=null&&!TaskVersions(task).Contains(m))task=null;
            var side=left;bool checkingVersion=true;
            try{
                report.Status="running";p.Candidate=report;
                Mark(task,"testing","已单独授权，正在验证第 "+p.Version+" 版。",m,false);
                StartTime=DateTime.UtcNow;Progress="正在核对验证基线";ActiveAgent=ProgressNote="";
                Save();Updated();ProgressChanged();
                var tree=await Task.Run(()=>CandidateTree.Read(project,cancel),cancel);
                tree.RequireSame(p.Baseline);
                var before=tree.Overlay(prior);var after=tree.Overlay(p);
                CheckCandidatePreview(m,preview);
                cancel.ThrowIfCancellationRequested();
                checkingVersion=false;
                using(var copies=new CandidateCopies(report)){
                    Progress="正在验证 · "+report.BeforeLabel;ProgressChanged();
                    left=await Task.Run(()=>copies.Run(report,before,false,checks,cancel),cancel);
                    side=right;
                    cancel.ThrowIfCancellationRequested();
                    if(left.Status!="cancelled"&&left.Status!="environment"){
                        checkingVersion=true;
                        CheckCandidatePreview(m,preview);
                        checkingVersion=false;
                        Progress="正在验证 · "+report.AfterLabel;ProgressChanged();
                        right=await Task.Run(()=>copies.Run(report,after,true,checks,cancel),cancel);
                        side=right;
                    }
                }
                cancel.ThrowIfCancellationRequested();
                checkingVersion=true;
                Progress="正在核对验证后的工作区";ProgressChanged();
                var current=await Task.Run(()=>CandidateTree.Read(project,cancel),cancel);
                current.RequireSame(p.Baseline);CheckCandidatePreview(m,preview);
                cancel.ThrowIfCancellationRequested();
            }catch(OperationCanceledException){
                side.Status="cancelled";side.Output="本次验证已停止。";
            }catch(Exception ex){
                string reason=Util.Message(ex);
                if(checkingVersion&&ex is UserError){
                    report.StaleReason=reason;
                    if(!side.Complete)side.Output=reason;
                }else{
                    side.Status="environment";side.Output=reason;
                }
            }finally{
                try{
                    if(cancel.IsCancellationRequested&&left.Status!="cancelled"&&right.Status!="cancelled"){
                        right.Status="cancelled";right.Output="本次验证已停止。";
                    }
                    CandidateChecks.Compare(report,checks,left,right);
                    if(!String.IsNullOrEmpty(report.StaleReason)){report.Passed=false;report.Status="stale";}
                    report.Evidence=CandidateEvidence(report);
                    Mark(task,report.Passed?"verified":"unverified",report.Passed?"本机验证已通过，等待采用。":"本次验证未通过或未完成。",m,false);
                    Active.Log("写入前验证 · "+CandidateStatus(report.Status),p.Label()+" · "+report.Summary,report.Passed?"success":"error");
                }finally{
                    ActiveAgent=Progress=ProgressNote="";Running=null;cts.Dispose();Save();Updated();
                }
            }
            return report;
        }
    }
}
