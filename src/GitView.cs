using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace PairDesk {
    public partial class MainWindow {
        internal void GitCenter(){
            if(!LoadedProject||Switching)return;
            if(C.Project.Personal){Notify("请先打开项目文件夹。");return;}
            var d=new Sheet(this,"Git 版本与恢复点",706,726);
            var body=d.Body;
            bool installed=GitHistory.FindGit()!=null;
            bool project=installed&&GitHistory.IsRepo(C.Project.Root);
            string branch="本地文件夹";
            try{if(project)branch=GitHistory.Branch(C.Project.Root);}catch(Exception ex){branch="无法读取分支";d.Fail(Util.Message(ex));}
            var header=Ui.G("*,a");
            var label=Ui.Col(Ui.T("当前分支  ·  "+branch,15,Ui.Ink,true,true),Ui.T(project?
                "创建本地分支会以当前提交为起点，不切换分支或推送。":"恢复点使用独立的本机仓库，项目本身无需初始化 Git。",12,Ui.Muted,false,true).Space(0,5,8));
            header.Put(label);
            if(project){
                var create=Ui.Btn("创建本地分支",()=>NewGitBranch(d),Ui.Light,Ui.Blue);
                create.IsEnabled=!C.AnyBusy;header.Put(create,1);
            }
            body.Children.Add(header.Space(0,0,0,14));
            if(project)body.Children.Add(Ui.LabelBtn("\uE9D5","检查当前改动",()=>{d.Close();OpenGitReview();},Ui.Light,Ui.Blue).Space(0,0,0,14));
            var enabled=new CheckBox{Content="每次确认写入前创建 Git 恢复点",Name="GitCheckpoints",IsChecked=C.State.GitCheckpoints,IsEnabled=!C.AnyBusy&&(installed||C.State.GitCheckpoints)};
            var explanation=Ui.T("仅备份本次涉及的完整文件。恢复库位于 PairDesk 数据目录的 Snapshots 中，不会暂存项目文件或推送到远程。快照是本机明文数据，关闭此选项后已保存的版本仍会保留。",12,Ui.Muted,false,true).Space(0,7);
            body.Children.Add(Ui.Box(Ui.Col(enabled,explanation),Ui.Surface,10,Ui.M(14,12,14,12)));
            if(!installed)body.Children.Add(Ui.T("未找到 Git。请安装 Git for Windows 或 GitHub Desktop 后重试。关闭恢复点也可以正常使用原有撤销功能。",12,Amber,false,true).Space(0,8));
            var points=C.State.Checkpoints.Where(p=>p.RoomId==C.Active.Id).ToList();
            body.Children.Add(Ui.T("本群恢复点  ·  "+points.Count,14,Ui.Ink,true).Space(0,21,0,10));
            if(points.Count==0)body.Children.Add(Ui.T("启用并保存设置后，下一次确认写入时将在这里留下还原记录。",13,Ui.Muted,false,true));
            foreach(var point in points){
                var state=Ui.G("*,a");
                var title=new DateTime(point.At,DateTimeKind.Utc).ToLocalTime().ToString("yyyy-MM-dd HH:mm")+"   ·   "+point.Branch+"   ·   "+Util.Clip(point.Commit,8);
                state.Put(Ui.T(title,12,Ui.Blue,true,true));
                state.Put(Ui.T(point.Restored?"已还原":point.Files.Count+" 个文件",12,point.Restored?Ui.Green:Ui.Muted).Space(10),1);
                var row=Ui.Col(state,Ui.T(Util.Compact(point.Summary,140),13.5,Ui.Ink,true,true).Space(0,8,0,6));
                foreach(var file in point.Files){
                    var line=Ui.G("*,a");line.Put(Ui.T(file.Path,12.5,Ui.Ink,false,true).Space(0,0,10));
                    var compare=Ui.Btn("对比版本",()=>CompareGit(d,point,file.Path),Ui.Light,Ui.Blue).Padded(10,4);
                    compare.IsEnabled=installed;line.Put(compare,1);row.Children.Add(line.Space(0,4));
                }
                if(!point.Restored){
                    var revert=Ui.Btn("还原这一批",()=>{
                        if(MessageBox.Show(d,"将核对并还原这 "+point.Files.Count+" 个文件。只要其中一个在写入后发生变化，整批就会停止。确定继续吗？","还原本群文件",MessageBoxButton.YesNo,MessageBoxImage.Question)!=MessageBoxResult.Yes)return;
                        try{C.RestoreCheckpoint(point,true);d.Close();Notify("已还原并核验文件。");}catch(Exception ex){d.Fail(Util.Message(ex));}
                    },"",Ui.Red).Padded(3,3);
                    revert.HorizontalAlignment=HorizontalAlignment.Left;revert.IsEnabled=installed&&!C.AnyBusy&&point.Branch==branch;
                    row.Children.Add(revert.Space(0,6));
                }
                body.Children.Add(Ui.Box(row,Ui.White,10,Ui.M(14,12,14,12),Ui.Line).Space(0,0,0,9));
            }
            d.AddAction("关闭",d.Close);
            var save=d.AddAction("保存设置",()=>{
                try{C.EnsureIdle();C.State.GitCheckpoints=enabled.IsChecked==true;C.Save();d.Close();Notify(C.State.GitCheckpoints?"本项目写入前将创建恢复点。":"本项目不再创建新恢复点。");}
                catch(Exception ex){d.Fail(Util.Message(ex));}
            },true);save.IsEnabled=!C.AnyBusy;
            d.ShowDialog();
        }
        void NewGitBranch(Sheet parent){
            var d=new Sheet(parent,"创建本地分支",510,405);
            var current=GitHistory.Branch(C.Project.Root);
            var name=Ui.Field();name.MaxLength=100;
            d.Field("新分支名称",Ui.Placeholder(name,"例如 feature/trade"),"将从 "+current+" 的当前提交创建本地分支。未提交修改不包含在分支里，工作目录与暂存区保持原样。");
            var existing=GitHistory.Branches(C.Project.Root);
            d.Body.Children.Add(Ui.T("已有分支",12,Ui.Muted,true).Space(0,0,0,6));
            d.Body.Children.Add(Ui.T(String.Join("  ·  ",existing.Take(50)),12,Ui.Ink,false,true));
            d.AddAction("取消",d.Close);
            d.AddAction("确认创建",()=>{
                try{C.CreateLocalBranch(name.Text,true);d.Close();parent.Status.Foreground=Ui.B(Ui.Green);parent.Fail("已在本机创建 "+name.Text+"，仍留在原分支。");}
                catch(Exception ex){d.Fail(Util.Message(ex));}
            },true);d.ShowDialog();
        }
        void CompareGit(Sheet parent,GitPoint point,string path){
            var d=new Sheet(parent,"对比文件版本",565,345);
            var others=C.State.Checkpoints.Where(p=>p!=point&&p.RoomId==C.Active.Id&&p.Files.Any(f=>f.Path==path)).ToList();
            var list=Ui.Options(new[]{"当前工作区文件"}.Concat(others.Select(p=>new DateTime(p.At,DateTimeKind.Utc).ToLocalTime().ToString("MM-dd HH:mm:ss")+" · "+p.Branch+" · "+Util.Clip(p.Commit,8))));
            d.Body.Children.Add(Ui.T(path,14,Ui.Ink,true,true).Space(0,0,0,12));
            d.Field("从恢复点 "+Util.Clip(point.Commit,8)+" 对比到",list,"只查看差异，不会改动文件。");
            d.AddAction("取消",d.Close);
            d.AddAction("查看差异",()=>{
                try{
                    var other=list.SelectedIndex==0?null:others[list.SelectedIndex-1];
                    var delta=C.CompareCheckpoint(point,other,path);
                    DiffDialog(path,delta,"本机恢复点 "+Util.Clip(point.Commit,8)+" → "+list.SelectedItem,null);
                }catch(Exception ex){d.Fail(Util.Message(ex));}
            },true);d.ShowDialog();
        }
    }
}
