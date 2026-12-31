using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace PairDesk {
    partial class Tests {
        // All writes in these fixtures target a new repository under the disposable QA directory.
        sealed class ReviewRepository {
            public readonly string Folder;
            public ReviewRepository(string name){
                Folder=Path.Combine(dir,name+" "+Util.Id());Directory.CreateDirectory(Folder);
            }
            public string Full(string rel){return Path.Combine(Folder,rel);}
            public void Put(string rel,string text){
                Directory.CreateDirectory(Path.GetDirectoryName(Full(rel)));
                File.WriteAllText(Full(rel),text,Util.Utf);
            }
            public string Run(params string[] args){return RunInput("",args);}
            public string RunInput(string input,params string[] args){
                var fixedArgs=new[]{"-c","core.fsmonitor=false","-c","core.hooksPath=NUL","-c","commit.gpgSign=false",
                    "-c","user.name=Offline","-c","user.email=fixture@localhost","-c","core.autocrlf=false","-c","core.excludesFile=.git/info/exclude"};
                var cap=ProcessTree.Run(GitHistory.FindGit(),fixedArgs.Concat(args).ToArray(),Folder,input,15000,CancellationToken.None);
                if(cap.ExitCode!=0)throw new Exception("Review git fixture failed ("+args[0]+"): "+cap.Error);
                return cap.Output.Trim();
            }
            public GitScan Scan(){
                var scan=GitReview.Scan(new Workspace(Folder).Rescan(true),CancellationToken.None);
                if(scan.Error!="")throw new Exception("Git review failed: "+scan.Error);
                return scan;
            }
            public string Digest(string rel){return Util.Digest(File.ReadAllBytes(Full(rel)));}
        }
        static Task GitReviewTests(){
            return Task.Run(()=>{
                var repo=new ReviewRepository("订单 & Git 复核");
                var workspace=new Workspace(repo.Folder);
                Pass(GitReview.Scan(workspace,CancellationToken.None).Error!=""&&GitReview.Scan(null,CancellationToken.None).Error!="",
                    "Git review has actionable empty states outside a repository and without a project");
                Reject(()=>workspace.ReviewExclusion("../outside.cs"),"A historical path cannot traverse outside the workspace");
                Reject(()=>workspace.ReviewExclusion("code.cs:stream.cs"),"Windows alternate data streams are not valid review paths");
                Reject(()=>workspace.ReviewExclusion("CON.cs"),"Windows device names are excluded even on historical deleted paths");
                bool cancelled=false;
                try{GitReview.Scan(workspace,new CancellationToken(true));}catch(OperationCanceledException){cancelled=true;}
                Pass(cancelled,"Cancelled Git preview cannot start a process or return stale data");
                var longFile=Enumerable.Range(0,5000).Select(i=>"row "+i+"\n").ToList();
                var edited=longFile.ToList();
                edited[1]="changed\n";edited.Insert(52,"new line\n");edited.RemoveAt(4690);edited[4998]="end edit\n";
                var far=CompareText.ReviewDiff(String.Concat(longFile),String.Concat(edited),CancellationToken.None);
                Pass(!far.Clipped&&far.Added==3&&far.Removed==3&&far.Rows.Count<40&&
                    far.Rows.Any(r=>r.Op=="+"&&r.New==53&&r.Text=="new line")&&far.Rows.Any(r=>r.Op=="-"&&r.Old==4690)&&
                    !far.Rows.Any(r=>r.Text=="row 620"),"Distant edits preserve old and new line numbers without sending thousands of unchanged lines");
                if(GitHistory.FindGit()==null){Console.WriteLine("SKIP Git review fixtures require Git for Windows");return;}
                repo.Run("init","-q","-b","main","--template=");
                repo.Run("config","core.autocrlf","false");
                var empty=repo.Scan();
                Pass(empty.Files.Count==0&&empty.Head==""&&empty.Branch=="main","Git preview handles an unborn empty branch");
                const string path="服务 层/折扣 & [1].cs",moved="服务 层/校验 新.cs",old="服务 层/校验 旧.cs";
                string secret="sk-"+new string('q',24);
                repo.Put(path,"// first\nint total = 1;\n// last\n");
                repo.Put(old,"first\nsecond\nthird\n");
                repo.Put("删除.cs","// preserved old line\n");
                repo.Put("SecretOld.cs","// "+secret+"\n");
                repo.Put("SecretContext.cs","// "+secret+"\nint revision = 1;\n");
                repo.Put("只读.json","{}\n");repo.Put("冲突.cs","initial\n");
                repo.Put("empty.cs","");repo.Put("末尾.txt","no newline");
                repo.Put("保留换行.txt","one\ntwo\n");repo.Put("转换换行.txt","one\ntwo\n");
                repo.Run("add","--",".");
                var initial=repo.Scan();
                Pass(initial.Files.All(f=>f.Scope=="staged")&&initial.Files.Single(f=>f.Path==path).Diff.Added==3&&
                    initial.Files.Single(f=>f.Path=="empty.cs").Diff.Added==0,"Unborn staging compares to an empty tree without spurious terminal lines");
                repo.Run("commit","-qm","initial");
                Pass(repo.Scan().Files.Count==0,"A clean Git repository produces an empty, successful scan");
                repo.Put(path,"// first\nint total = 123;\n// last\n");
                repo.Run("mv","--",old,moved);
                repo.Put(moved,"first\nsecond\nthird\nfourth\n");
                repo.Run("add","--",path,moved);
                repo.Put(path,"// first\nint total = 12345;\n// last\n");
                repo.Put("只读.json","{\"value\":2}\n");
                repo.Put("末尾.txt","no newline\n");
                repo.Put("保留换行.txt","one\r\ntwo\r\n");repo.Put("转换换行.txt","one\r\ntwo\r\n");
                repo.Put("SecretNew.cs","// "+secret+"\n");
                repo.Put("SecretContext.cs","// "+secret+"\nint revision = 20;\n");
                repo.Put("SecretOld.cs","// clean replacement\n");
                repo.Put("--新 文件.cs","untracked only\n");
                repo.Put(".env","private\n");repo.Put("LocalData/cache.cs","not shared\n");
                repo.Put("原始.dat","not an allowed file\n");repo.Put("byte.cs","test\0test\n");repo.Put("控制符.cs","\u0001\u0007");
                repo.Put("过长.cs",new string('x',Workspace.Limit+1));
                repo.Put("大差异.cs",String.Concat(Enumerable.Repeat("changed\n",1800)));
                File.WriteAllBytes(repo.Full("编码.cs"),new byte[]{255,254,1,0,2,0});
                File.Delete(repo.Full("删除.cs"));
                var data=repo.Full("PrivateArea");Directory.CreateDirectory(data);
                Workspace.RegisterDataDirectory(data);repo.Put("PrivateArea/cache.cs","nope\n");
                repo.Put(".gitattributes","*.cs diff=fixture filter=fixture\n转换换行.txt text eol=crlf\n");
                foreach(string name in new[]{"diff.fixture.textconv","diff.fixture.command","filter.fixture.clean","filter.fixture.process","core.fsmonitor"})
                    repo.Run("config",name,"echo CALLED > forbidden-tool.txt");
                var before=new[]{repo.Digest(".git/index"),repo.Digest(".git/HEAD"),repo.Digest(path),repo.Digest("--新 文件.cs"),repo.Run("rev-parse","HEAD")};
                var scan=repo.Scan();
                var after=new[]{repo.Digest(".git/index"),repo.Digest(".git/HEAD"),repo.Digest(path),repo.Digest("--新 文件.cs"),repo.Run("rev-parse","HEAD")};
                Pass(before.SequenceEqual(after)&&scan.Head==before[4]&&scan.Branch=="main"&&!File.Exists(repo.Full("forbidden-tool.txt")),
                    "Git review leaves index, HEAD, branch and worktree bytes intact and never executes repository filters or external diff tools");
                var staged=scan.Files.Single(f=>f.Path==path&&f.Scope=="staged");
                var changed=scan.Files.Single(f=>f.Path==path&&f.Scope=="unstaged");
                Pass(staged.Skip==""&&changed.Skip==""&&staged.Diff.Added==1&&staged.Diff.Removed==1&&
                    staged.Diff.Rows.Any(r=>r.Op=="-"&&r.Old==2&&r.Text=="int total = 1;")&&
                    staged.Diff.Rows.Any(r=>r.Op=="+"&&r.New==2&&r.Text=="int total = 123;")&&
                    !staged.Diff.Rows.Any(r=>r.Text.Contains("12345"))&&changed.Diff.Rows.Any(r=>r.Op=="-"&&r.Text.Contains("123;"))&&
                    changed.Diff.Rows.Any(r=>r.Op=="+"&&r.Text.Contains("12345;")),"Staged and unstaged versions of the same Unicode and space-containing path stay isolated");
                Pass(!staged.MatchesWorktree&&changed.MatchesWorktree&&changed.Writable&&staged.WorkHash==repo.Digest(path)&&
                    changed.WorkHash==staged.WorkHash&&staged.Fingerprint!=changed.Fingerprint,"Reviewed and working versions have separate fingerprints and exact attachment hashes");
                var renamed=scan.Files.Single(f=>f.Path==moved&&f.Scope=="staged");
                Pass(renamed.OldPath==old&&renamed.Status=="重命名"&&renamed.Diff.Added==1&&renamed.Diff.Rows.Any(r=>r.New==4&&r.Text=="fourth"),
                    "Rename metadata retains both paths and the correct post-rename line numbers");
                var removed=scan.Files.Single(f=>f.Path=="删除.cs");
                Pass(removed.Status=="删除"&&removed.Skip==""&&removed.Diff.Removed==1&&removed.Diff.Rows.Single(r=>r.Op=="-").Old==1&&!removed.Writable,
                    "Deleted lines point to their old version and cannot become editable attachments");
                Pass(scan.Files.Single(f=>f.Path=="--新 文件.cs").Scope=="untracked"&&!scan.Files.Single(f=>f.Path=="只读.json").Writable,
                    "Untracked path starting with dashes stays separate and protected formats remain read-only");
                var eof=scan.Files.Single(f=>f.Path=="末尾.txt");
                Pass(eof.Diff.Removed==1&&eof.Diff.Added==1&&eof.Diff.Rows.Any(r=>r.Text.Contains("无换行")),"EOF newline changes have explicit evidence and correct line counts");
                Pass(scan.Files.Single(f=>f.Path=="保留换行.txt").Diff.Rows.Any(r=>r.Text.Contains("LF → CRLF"))&&
                    !scan.Files.Any(f=>f.Path=="转换换行.txt"),"Git attributes distinguish automatic CRLF conversion from an actual line-ending-only change");
                foreach(string label in new[]{"SecretNew.cs","SecretContext.cs","SecretOld.cs",".env","原始.dat","byte.cs","控制符.cs","过长.cs","大差异.cs","编码.cs","LocalData/cache.cs","PrivateArea/cache.cs"}){
                    var item=scan.Files.Single(f=>f.Path==label);
                    Pass(item.Skip!=""&&item.Diff.Rows.Count==0&&item.RightText==""&&!item.Writable,"Unavailable or protected material is counted but not exposed: "+label);
                }
                Pass(!Util.Json.Serialize(scan).Contains("int total")&&!Util.Json.Serialize(scan).Contains(secret),"Serializing snapshot metadata cannot persist source bodies or sensitive material");
                repo.Put(path,"// first\nint total = 54321;\n// last\n");
                var next=repo.Scan();
                Pass(next.Files.Single(f=>f.Path==path&&f.Scope=="staged").Fingerprint==staged.Fingerprint&&
                    next.Files.Single(f=>f.Path==path&&f.Scope=="unstaged").Fingerprint!=changed.Fingerprint,
                    "Editing only the worktree invalidates the worktree fingerprint, leaving the staged version intact");
                string oid=repo.Run("rev-parse","HEAD:冲突.cs");
                repo.RunInput("0 "+new string('0',oid.Length)+"\t冲突.cs\n100644 "+oid+" 1\t冲突.cs\n100644 "+oid+" 2\t冲突.cs\n100644 "+oid+" 3\t冲突.cs\n",
                    "update-index","--index-info");
                var conflict=repo.Scan().Files.Single(f=>f.Path=="冲突.cs");
                Pass(conflict.Skip.Contains("冲突")&&!conflict.Writable,"Unmerged index stages are represented once and excluded from review");
                var excluded=new ReviewRepository("未检查的索引条目");
                excluded.Run("init","-q","-b","main","--template=");
                excluded.Put("omit.cs","original\n");excluded.Put("sparse.cs","sparse\n");
                excluded.Run("add","--","omit.cs","sparse.cs");excluded.Run("commit","-qm","fixture");
                excluded.Run("update-index","--assume-unchanged","--","omit.cs");
                excluded.Run("update-index","--skip-worktree","--","sparse.cs");
                excluded.Put("omit.cs","NOT_AUTHORIZED\n");
                var omitted=excluded.Scan();
                Pass(omitted.Files.Count==0&&omitted.Unchecked.Count==2&&omitted.ScopeEntries("staged").Count()==0&&
                    omitted.ScopeEntries("unstaged").All(f=>!f.Writable&&f.Skip!=""&&f.Diff.Rows.Count==0),
                    "Sparse and assume-unchanged paths are explicit unstaged coverage gaps, never invented changes");
            });
        }
    }
}
