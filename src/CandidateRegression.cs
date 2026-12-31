using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace PairDesk {
    internal sealed class CandidateRegression {
        internal string Path="",Content="",Block="",Evidence="";
        internal int Used;
        internal Message Message;
        internal CandidateReport Report;
    }
    public partial class Controller {
        static string RegressionName(string spec){
            return "PairDesk-"+Util.Digest(spec).Substring(0,16)+".pairdeskcase";
        }
        static string RegressionFile(Workspace project,string path){
            string absolute=System.IO.Path.GetFullPath(path);
            string name=System.IO.Path.GetFileName(absolute);
            Util.Require(String.Equals(System.IO.Path.GetDirectoryName(absolute),project.Root,StringComparison.OrdinalIgnoreCase)&&
                name.EndsWith(".pairdeskcase",StringComparison.OrdinalIgnoreCase)&&!name.StartsWith(".")&&!Util.Sensitive(name),
                "只能载入当前项目根目录的 .pairdeskcase 回归用例。");
            return project.ReviewLocation(name);
        }
        static string ReadRegression(Workspace project,string path){
            var file=RegressionFile(new Workspace(project.Root),path);
            using(var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read)){
                Util.Require(CandidateRunner.IsSingleFile(stream,file)&&stream.Length>0&&stream.Length<=64003,
                    "回归文件为空、超过上限、含链接或路径不符合要求。");
                using(var reader=new StreamReader(stream,Util.Utf,false)){
                    string spec=reader.ReadToEnd().TrimStart('\uFEFF');
                    CandidateChecks.Parse(spec);return spec;
                }
            }
        }
        bool RegressionMatches(CandidateReport report){
            string name=RegressionName(report.Spec);
            return report.RegressionPath==name&&ReadRegression(Project,Path.Combine(Project.Root,name))==report.Spec;
        }
        internal async Task<string> LoadCandidateSpec(Message m,string path){
            CandidateOwner(m);EnsureFree();
            var project=Project;var state=State;var room=Active;
            var spec=await Task.Run(()=>ReadRegression(project,path));
            Util.Require(State==state&&Active==room&&room.Messages.Contains(m),"项目或群聊已变化，请重新载入。");
            CandidateOwner(m);EnsureFree();return spec;
        }
        internal CandidateRegression PreviewRegression(Message m){
            var view=new CandidateRegression{Message=m};
            try{
                CandidateOwner(m,true);
                var p=m.Proposal;
                string block=CandidateBlock(p);
                Util.Require(block=="",block);
                var report=p.Candidate;
                view.Report=report;view.Content=report.Spec;view.Evidence=report.Evidence;
                view.Path=Path.Combine(Project.Root,RegressionName(view.Content));
                Util.Require(String.IsNullOrEmpty(report.RegressionPath),"这份用例已经保留。");
                Util.Require(!File.Exists(view.Path)&&!Directory.Exists(view.Path),"目标已存在，不会覆盖。请核对同名回归文件。");
            }catch(Exception ex){view.Block=Util.Message(ex);}
            return view;
        }
        internal async Task KeepRegression(Message m,CandidateRegression preview,bool confirmed){
            Util.Require(confirmed&&preview!=null&&preview.Block==""&&preview.Report!=null,
                "请先预览回归文件的路径和完整内容，并单独确认新增文件。");
            EnsureIdle();CandidateOwner(m,true);
            Util.Require(!Scanning,"工作区正在更新，请稍后重试。");
            var project=Project;var p=m.Proposal;var report=p.Candidate;var room=Active;
            string spec=report==null?"":report.Spec;string path=Path.Combine(project.Root,RegressionName(spec));
            Util.Require(preview.Message==m&&preview.Report==report&&preview.Content==spec&&preview.Path==path&&
                preview.Evidence==report.Evidence&&String.IsNullOrEmpty(report.RegressionPath)&&Interlocked.Exchange(ref preview.Used,1)==0,
                "回归文件、测试或授权已变化，请重新预览。");
            var session=Running=new CancellationTokenSource();
            try{
                StartTime=DateTime.UtcNow;Progress="正在核对回归测试";ProgressChanged();
                string block=await Task.Run(()=>CandidateBlock(p,true),session.Token);
                session.Token.ThrowIfCancellationRequested();
                Util.Require(block=="",block);
                Util.Require(State.Current==room.Id&&Active==room&&ActiveCount==1&&!Scanning&&room.Messages.Contains(m)&&
                    p.Candidate==report&&report.Evidence==preview.Evidence&&CandidateBlock(p)=="",
                    "项目、群聊、任务或验证结果已变化，请重新核对。");
                CandidateOwner(m,true);
                // Only the final move touches a user-named path. The two-argument Move
                // never replaces a file that appeared after preview.
                string destination=RegressionFile(new Workspace(project.Root),path);
                string temporary=Path.Combine(project.Root,".pairdesk-"+Util.Id()+".tmp");
                bool created=false;
                try{
                    using(var stream=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                        created=true;var bytes=Util.Utf.GetBytes(spec);
                        stream.Write(bytes,0,bytes.Length);stream.Flush(true);
                    }
                    session.Token.ThrowIfCancellationRequested();
                    Util.Require(!File.Exists(destination)&&!Directory.Exists(destination),"同名回归文件已存在，未覆盖。");
                    File.Move(temporary,destination);created=false;
                }catch(IOException){throw new UserError("无法新增回归文件，请检查目录权限或同名文件。未覆盖原文件。");}
                finally{if(created&&File.Exists(temporary)&&!Util.Linked(temporary))File.Delete(temporary);}
                report.RegressionPath=Path.GetFileName(destination);
                report.Evidence=CandidateEvidence(report);
                room.Log("已保留回归测试",report.RegressionPath,"success");
                Save();
            }finally{
                var runtime=RoomState(room);runtime.Running=null;runtime.Progress="";
                session.Dispose();Updated();
            }
        }
    }
}
