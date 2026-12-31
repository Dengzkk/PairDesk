using System;
using System.Linq;
using System.IO;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Input;
using System.Threading.Tasks;
using System.Text.RegularExpressions;

namespace PairDesk {
    public partial class MainWindow {
        internal Border TrayContent;
        internal TextBlock TrayFoot,TrayLabel;
        internal TextBox FileFilter;
        internal ScrollViewer ListScroller;
        internal int FileLimit=125;
        internal string LastScan="";
        void BuildTray(){
            Tray=Root.Put(Ui.G("*","a,a,*,a"),2,1);Tray.Background=Ui.B(Ui.White);
            var top=Ui.G("*,a,a");
            TrayLabel=top.Put(Ui.T("工作区",16,Ui.Ink,true));
            top.Put(Ui.Icon("\uE72C","重新扫描",async()=>await Rescan(true)),1);
            top.Put(Ui.Icon("\uE711","收起右侧栏",ToggleWorkspace,Ui.Muted,13),2);
            Tray.Put(top.Space(19,12,9,8));
            TrayTabs=Ui.Row();Tray.Put(TrayTabs.Space(14,0,10,9),0,1);
            TrayContent=Tray.Put(Ui.Box(null,"",0,Ui.M(13,0,10,0)),0,2);
            TrayFoot=Ui.T("准备中…",11.5,Ui.Muted,false,true);
            Tray.Put(new Border{Child=TrayFoot,BorderBrush=Ui.B(Ui.Line),BorderThickness=Ui.M(0,1),Padding=Ui.M(17,12,14,13)},0,3);
            var v=new Border{Width=1,HorizontalAlignment=HorizontalAlignment.Left,Background=Ui.B(Ui.Line)};
            Tray.Put(v,0,0,1,4);
            DrawTray();
        }
        async Task Rescan(bool explicitScan){
            if(!LoadedProject||Switching||C.Scanning)return;
            try{
                var state=C.State;
                int count=await C.Refresh(explicitScan);LastScan=DateTime.Now.ToString("HH:mm:ss");
                if(state!=C.State||Switching)return;
                if(DeskVisible&&count>0)ProjectUpdated();
                if(!ChatVisible&&!ReadingGit&&!DeskVisible){
                    bool changed=explicitScan||count>0;
                    if(!changed)changed=await GitInputsChanged();
                    if(changed&&state==C.State&&!Switching&&!ReadingGit&&!ChatVisible)LoadProjectGit();
                }
                if(count>0){
                    if(Tab!=0)DrawTrayContent();else {DrawFileItems();RenderTabs();}
                    if(ChatVisible&&(explicitScan||Tab!=1))Notify(count+" 个文件有保存变化，见右侧「改动」。");
                }else if(explicitScan){DrawTrayContent();Notify("文件列表已刷新，没有新的改动。");}
                UpdateTrayFoot();
            }catch(Exception ex){if(explicitScan)Notify(Util.Message(ex));}
        }
        void RenderTabs(){
            TrayTabs.Children.Clear();
            string[] labels={"文件","改动","输出","任务","黑板"};
            int pending=LoadedProject?C.Active.Messages.Count(m=>m.Proposal!=null&&m.Proposal.Status=="pending"):0;
            for(int i=0;i<labels.Length;i++){
                int key=i;bool chosen=Tab==key;
                var title=labels[i];
                if(i==1&&LoadedProject&&(pending+C.State.Changes.Count)>0)title+=" "+(pending+C.State.Changes.Count);
                var btn=Ui.Btn(title,()=>{Tab=key;DrawTray();},chosen?Ui.Light:"",chosen?Ui.Blue:Ui.Muted).Padded(8,6);
                btn.FontWeight=chosen?FontWeights.SemiBold:FontWeights.Normal;
                TrayTabs.Children.Add(btn.Space(0,0,4));
            }
        }
        void UpdateTrayFoot(){
            if(!LoadedProject){TrayFoot.Text="请先选择一个工作区。";return;}
            if(Tab==0){
                if(C.Project.Personal){TrayFoot.Text="当前是自由聊天，不读取项目文件。";return;}
                TrayFoot.Text=C.Project.Index.Count+" 个文本文件  ·  "+(C.Project.Truncated?"已限制扫描规模":LastScan==""?"本机监看":"更新于 "+LastScan);
                TrayFoot.ToolTip="只监看可读的项目文本。已跳过构建、依赖、敏感文件、链接和大型文件。";
            }else if(Tab==1)TrayFoot.Text="保留最近 40 份文件差异。外部保存不推断作者。";
            else if(Tab==4)TrayFoot.Text="每条保留最近 25 版，发送前可预览共享范围。";
            else if(Tab==3)TrayFoot.Text="任务只返回文字和建议，写入需单独确认。";
            else TrayFoot.Text="只记录调用、复核和文件状态。不会显示密钥或内部推理。";
        }
        internal void DrawTray(){
            if(Tray==null)return;
            RenderTabs();UpdateTrayFoot();
            if(!LoadedProject){TrayContent.Child=Ui.LabelBtn("\uE8B7","打开工作区",SelectFolder,Ui.Light,Ui.Blue).Space(0,0,0,8);TrayContent.Child.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Top);return;}
            if(Tab==0){
                var view=Ui.G("*","a,a,*");
                var row=Ui.G("a,*,a");
                row.Put(Ui.Glyph("\uE8B7",16,Ui.Muted));
                row.Put(Ui.T(C.Project.Personal?"选择工作区":Path.GetFileName(C.Project.Root),13.5,Ui.Ink,true).Space(8,0,5),1);
                row.Put(Ui.Glyph("\uE8AB",13,Ui.Muted),2);
                var button=Ui.Btn(row,WorkspaceChooser,Ui.Surface,Ui.Muted,"","切换工作区  "+(C.Project.Personal?"":C.Project.Root)).Padded(11,10);button.HorizontalContentAlignment=HorizontalAlignment.Stretch;
                view.Put(button.Space(1,0,4,10));
                FileFilter=Ui.Field(FileTerm);FileFilter.MinHeight=35;FileFilter.FontSize=13;
                FileFilter.Padding=Ui.M(28,7,9,7);
                var search=Ui.Placeholder(FileFilter,"查找文件或路径",29);
                var glyph=Ui.Glyph("\uE721",13,Ui.Faint);glyph.IsHitTestVisible=false;glyph.HorizontalAlignment=HorizontalAlignment.Left;search.Put(glyph.Space(10));
                view.Put(search.Space(1,0,4,10),0,1);FileItems=Ui.Col();
                ListScroller=view.Put(Ui.Scroll(FileItems),0,2);
                FileFilter.TextChanged+=(s,e)=>{FileTerm=FileFilter.Text;FileLimit=125;DrawFileItems();ListScroller.ScrollToTop();};
                FileFilter.KeyDown+=(s,e)=>{if(e.Key==Key.Escape){FileFilter.Clear();e.Handled=true;}};
                TrayContent.Child=view;DrawFileItems();
            }else {
                FileItems=Ui.Col();ListScroller=Ui.Scroll(FileItems);
                TrayContent.Child=ListScroller;DrawTrayContent();
            }
        }
        void DrawTrayContent(){
            if(TrayContent==null||!LoadedProject)return;
            RenderTabs();UpdateTrayFoot();
            if(FileItems==null){DrawTray();return;}
            if(Tab==0){DrawFileItems();return;}
            FileItems.Children.Clear();
            if(Tab==3){DrawJobs();return;}
            if(Tab==4){DrawBoardItems();return;}
            if(Tab==1){
                if(!C.Project.Personal){
                    FileItems.Children.Add(Ui.T("Git 当前改动",12,Ui.Muted,true).Space(5,4,0,6));
                    FileItems.Children.Add(Named(Ui.LabelBtn("\uE9D5","检查当前改动",OpenGitReview,Ui.Light,Ui.Blue),
                        "InspectorReview","检查当前改动").Space(1,0,3,10));
                }
                FileItems.Children.Add(Ui.T("本机 Git 恢复点",12,Ui.Muted,true).Space(5,4,0,5));
                var versions=Ui.LabelBtn("\uE81C","Git 版本",GitCenter,Ui.Light,Ui.Blue);
                versions.ToolTip="本地分支、写入前恢复点和版本比较  Ctrl+G";
                FileItems.Children.Add(versions.Space(1,3,3,10));
                var proposals=C.Active.Messages.Where(m=>m.Proposal!=null&&(m.Proposal.Status=="pending"||m.Proposal.Status=="incomplete")).Reverse().ToList();
                if(proposals.Count>0)FileItems.Children.Add(Ui.T("本群修改提议",12,Ui.Muted,true).Space(5,6,0,9));
                foreach(var m in proposals)FileItems.Children.Add(ChangeButton(m.Proposal.Label(),PlanStatus(m.Proposal),m.Proposal.Totals(),()=>Review(m)));
                if(C.State.Changes.Count>0)FileItems.Children.Add(Ui.T("PairDesk 历史改动 · 最近保存",12,Ui.Muted,true).Space(5,15,0,9));
                foreach(var item in C.State.Changes) {
                    var change=item;
                    FileItems.Children.Add(ChangeButton(change.Path,(change.Version>0?"v"+change.Version+" · ":"")+Storage.LocalTime(change.At)+" · "+change.Actor+" · "+change.Kind,change.Diff,()=>ViewChange(change)));
                }
                if(proposals.Count+C.State.Changes.Count==0)TrayEmpty("\uE8A5","还没有本机记录","群里的修改提议和在本机监看到的保存记录会显示在这里。");
            }else{
                var entries=C.Active.Output;
                if(entries.Count==0)TrayEmpty("\uE9D5","等待新指令","发送消息后，这里会记录成员回复、用量、复核和文件写入情况。");
                foreach(var op in entries.Take(130)){
                    var row=Ui.G("a,*,a","a,a");
                    string color=op.Kind=="error"?Ui.Red:op.Kind=="success"?Ui.Green:Ui.Blue;
                    row.Put(Ui.Dot(color,7).Space(0,0,9));
                    row.Put(Ui.T(op.Title,13,Ui.Ink,true,true),1);
                    row.Put(Ui.T(Storage.LocalTime(op.At),11,Ui.Faint).Space(8),2);
                    row.Put(Ui.T(op.Detail,12,Ui.Muted,false,true).Space(0,5),1,1,2);
                    FileItems.Children.Add(Ui.Box(row,"",0,Ui.M(5,10,7,10)));FileItems.Children.Add(Ui.HRule());
                }
            }
        }
        void TrayEmpty(string glyph,string title,string detail) {
            var art=Ui.Glyph(glyph,29,Ui.Muted).Space(0,0,0,18);
            var heading=Ui.T(title,15,Ui.Ink,true);heading.HorizontalAlignment=HorizontalAlignment.Center;
            var p=Ui.T(detail,12,Ui.Muted,false,true).Space(0,9);p.TextAlignment=TextAlignment.Center;
            FileItems.Children.Add(Ui.Col(art,heading,p).Space(13,66,12));
        }
        internal FrameworkElement Stats(Delta d){
            return Ui.Row(Ui.T("+"+d.Added,12,Ui.Green,true),Ui.T("−"+d.Removed,12,Ui.Red,true).Space(8));
        }
        Button ChangeButton(string file,string note,Delta d,Action fn) {
            var line=Ui.G("*,a");
            line.Put(Ui.T(Path.GetFileName(file),13,Ui.Ink,true).Space(0,0,6));
            line.Put(Stats(d),1);
            var btn=Ui.Btn(Ui.Col(line,Ui.T(note,11.5,Ui.Muted,false,true).Space(0,4)),fn,"",Ui.Ink,"",file).Padded(9,9);
            btn.HorizontalContentAlignment=HorizontalAlignment.Stretch;return btn.Space(0,0,2,4);
        }
        void DrawFileItems(){
            if(!LoadedProject||FileItems==null||Tab!=0)return;
            FileItems.Children.Clear();
            var all=C.Project.Index.Values.OrderBy(f=>f.Path,StringComparer.OrdinalIgnoreCase).ToList();
            string term=FileTerm.Trim().Replace('\\','/');
            if(term.Length>0){
                var matches=all.Where(f=>f.Path.IndexOf(term,StringComparison.OrdinalIgnoreCase)>=0)
                    .OrderBy(f=>Path.GetFileName(f.Path).StartsWith(term,StringComparison.OrdinalIgnoreCase)?0:1).ThenBy(f=>f.Path.Length).ToList();
                FileItems.Children.Add(Ui.T(matches.Count+" 个匹配",11.5,Ui.Muted).Space(7,3,0,6));
                foreach(var file in matches.Take(FileLimit))FileItems.Children.Add(SourceButton(file,0,true));
                if(matches.Count>FileLimit)AddPage();
                return;
            }
            if(C.Project.Personal){TrayEmpty("\uE8B7","先聊天，随时添加项目","选择项目文件夹后，可以查看代码、选择行号和复核改动。");FileItems.Children.Add(Ui.Primary("打开工作区",WorkspaceChooser).Space(12,2,12));return;}
            if(all.Count==0){TrayEmpty("\uE8B7","没有可读文件","可以从上方切换到其他项目文件夹。");return;}
            if(Expanded.Count==0&&all.Any(x=>x.Path.StartsWith("Assets/Scripts/"))){Expanded.Add("Assets");}
            var remain=FileLimit;
            AddFolder("",all,0,ref remain);
            if(remain<=0)AddPage();
        }
        void AddPage(){FileItems.Children.Add(Ui.Btn("查看更多",()=>{FileLimit+=120;DrawFileItems();},"",Ui.Blue));}
        void AddFolder(string prefix,List<SourceFile> items,int depth,ref int remaining) {
            var group=items.GroupBy(f=>{string p=f.Path.Substring(prefix.Length);return p.Contains("/")?p.Split('/')[0]:"";})
                .OrderBy(g=>g.Key==""?1:0).ThenBy(g=>g.Key,StringComparer.OrdinalIgnoreCase).ToList();
            foreach(var g in group){
                if(remaining<=0)break;
                if(g.Key.Length==0){
                    foreach(var file in g){if(remaining--<=0)break;FileItems.Children.Add(SourceButton(file,depth,false));}
                    continue;
                }
                var dir=prefix+g.Key;bool open=Expanded.Contains(dir);
                var row=Ui.G("a,a,*,a");
                row.Put(Ui.Glyph(open?"\uE70D":"\uE76C",10,Ui.Muted).Space(0,0,7));
                row.Put(Ui.Glyph(open?"\uE838":"\uE8B7",15,Ui.Muted),1);
                row.Put(Ui.T(g.Key,13,Ui.Ink,true).Space(7,0,3),2);
                row.Put(Ui.T(g.Count().ToString(),11,Ui.Faint),3);
                var button=Ui.Btn(row,()=>{if(open)Expanded.Remove(dir);else Expanded.Add(dir);if(Expanded.Count==0)Expanded.Add("#collapsed");DrawFileItems();},"",Ui.Ink,"",dir);
                button.Padding=Ui.M(7+Math.Min(depth,6)*13,6,10,6);button.HorizontalContentAlignment=HorizontalAlignment.Stretch;
                FileItems.Children.Add(button.Space(0,0,1,1));remaining--;
                if(open)AddFolder(dir+"/",g.ToList(),depth+1,ref remaining);
            }
        }
        Button SourceButton(SourceFile f,int depth,bool pathToo){
            var row=Ui.G("a,*,a");
            string ext=Path.GetExtension(f.Path).ToLowerInvariant();
            var glyph=Ui.T(ext==".cs"?"C#":ext==".md"?"M↓":ext==".js"||ext==".mjs"?"JS":"‹›",11,ext==".cs"?Ui.Muted:ext==".md"?Ui.Muted:Ui.Muted,true);
            glyph.Width=22;row.Put(glyph);
            var title=Ui.Col(Ui.T(Path.GetFileName(f.Path),12.7,Ui.Ink));
            if(pathToo)title.Children.Add(Ui.T(f.Path,10.8,Ui.Faint).Space(0,3));
            row.Put(title.Space(4,0,5),1);
            if(!f.Writable)row.Put(Ui.Glyph("\uE72E",11,Ui.Faint),2);
            var button=Ui.Btn(row,()=>FileDialog(f.Path),"",Ui.Ink,"",f.Path+(f.Writable?"":"（保护文件）"));
            button.HorizontalContentAlignment=HorizontalAlignment.Stretch;button.Padding=Ui.M(11+Math.Min(depth,6)*13,5,9,5);
            return button;
        }
        void Attach(){
            if(!LoadedProject||C.Busy)return;
            if(C.Project.Personal){WorkspaceChooser();return;}
            Tab=0;ShowRight=true;ArrangePanels();DrawTray();
            if(FileFilter!=null){FileFilter.Focus();FileFilter.SelectAll();}
            Notify("在工作区选择文件，再指定要附上的行。");
        }
        internal void FileDialog(string rel,KnowledgeHit match=null) {
            var f=C.Project.Read(rel);string[] lines=f.Text.Replace("\r\n","\n").Split('\n');
            Util.Require(match==null||match.Hash==f.Hash,"文件已变化，请重新检索。");
            var d=new Sheet(this,"查看文件 · "+Path.GetFileName(rel),945,790);
            var pathRow=Ui.G("*,a");
            pathRow.Put(Ui.T(rel,13,Ui.Ink,true,true).Space(0,0,10));
            pathRow.Put(Ui.T(lines.Length+" 行  ·  "+((f.Size+1023)/1024)+" KB  ·  "+(f.Writable?"可提议":"只读"),12,Ui.Muted),1);
            d.Body.Children.Add(pathRow.Space(0,0,0,12));
            var first=Ui.Field("1");first.Width=69;first.MinHeight=32;
            var relBudget=Clients.Context[C.Active.Level]-C.Files.Where(x=>x.Path!=rel).Sum(a=>a.Text.Length);
            int count=0,last=0;
            foreach(string line in lines){if(count+line.Length+(last==0?0:1)>relBudget)break;count+=line.Length+(last>0?1:0);last++;}
            var end=Ui.Field(Math.Max(1,last).ToString());end.Width=75;end.MinHeight=32;
            if(match!=null){first.Text=match.First.ToString();end.Text=match.Last.ToString();}
            var range=Ui.Row(Ui.T("选择行",13,Ui.Muted),first.Space(10),Ui.T("至",13,Ui.Muted).Space(9,0,9),end);
            var results=Ui.T("",12,Ui.Muted,false,true);
            var body=Ui.Selectable("",13,true);body.VerticalScrollBarVisibility=ScrollBarVisibility.Auto;body.MaxHeight=Math.Min(410,d.Height-320);
            body.Background=Ui.B(Ui.Surface);body.Padding=Ui.M(12,9,12,9);
            var find=Ui.Field();find.Width=190;find.FontSize=12.5;find.MinHeight=31;
            var search=Ui.Placeholder(find,"在文件中查找");
            var nav=Ui.G("*,a,a");nav.Put(range);nav.Put(search,1);
            var next=Ui.Icon("\uE721","查找下一个匹配行",null);nav.Put(next.Space(5),2);
            d.Body.Children.Add(nav.Space(0,0,0,10));d.Body.Children.Add(results.Space(0,0,0,9));d.Body.Children.Add(body);
            var privacy=Ui.T("这里只在本机预览。附到消息后，发送时会将选区和相对路径提供给参与助手。",12,Ui.Muted,false,true);
            d.Body.Children.Add(privacy.Space(0,12));
            int currentPage=0,matchIndex=-1;
            int from=0,to=0;
            var pg=Ui.T("",12,Ui.Muted);var prev=Ui.Btn("上一页",null,Ui.Surface,Ui.Blue);var more=Ui.Btn("下一页",null,Ui.Surface,Ui.Blue);
            d.Body.Children.Add(Ui.Row(prev,pg.Space(10,0,10),more).Space(0,10));
            d.AddAction("关闭",d.Close);
            var attach=d.AddAction("附到消息",()=>{
                try{C.Attach(rel,from,to,f.Hash);d.Close();if(!ChatVisible)SwitchRoom(C.Active.Id);DrawComposer();Input.Focus();Notify("已附上 "+Path.GetFileName(rel)+" 的选定行。");}catch(Exception ex){d.Fail(Util.Message(ex));}
            },true);
            Action draw=()=>{
                bool ok=Int32.TryParse(first.Text,out from)&&Int32.TryParse(end.Text,out to)&&from>=1&&to>=from&&to<=lines.Length;
                int length=ok?f.Range(from,to).Length:0;
                attach.IsEnabled=ok&&length>0&&length<=relBudget&&(!C.Busy)&&(C.Active.Mode!=2||f.Writable);
                results.Foreground=Ui.B(attach.IsEnabled?Ui.Muted:Ui.Red);
                results.Text=!ok?"行号无效":C.Active.Mode==2&&!f.Writable?"该文件受保护，切回只读模式可作为参考。":length>relBudget?"选区超出上限，请减少行数或提高工作档位。":"选中 "+(to-from+1)+" 行 · "+length.ToString("N0")+" 字符  /  可用 "+Math.Max(0,relBudget).ToString("N0")+" 字符";
                if(!ok){body.Text="";return;}
                int pages=Math.Max(1,(to-from+120)/120);currentPage=Math.Max(0,Math.Min(currentPage,pages-1));
                int pageStart=from+currentPage*120;
                var chunk=lines.Skip(pageStart-1).Take(Math.Min(120,to-pageStart+1)).Select((x,k)=>(pageStart+k).ToString().PadLeft(5)+"    "+x);
                body.Text=String.Join("\n",chunk);body.ScrollToHome();
                pg.Text=(currentPage+1)+" / "+pages;prev.IsEnabled=currentPage>0;more.IsEnabled=currentPage<pages-1;
            };
            first.TextChanged+=(s,e)=>{currentPage=0;draw();};end.TextChanged+=(s,e)=>{currentPage=0;draw();};
            more.Click+=(s,e)=>{currentPage++;draw();};prev.Click+=(s,e)=>{currentPage--;draw();};
            next.Click+=(s,e)=>{
                if(String.IsNullOrWhiteSpace(find.Text))return;
                for(int k=0;k<lines.Length;k++){
                    int index=(matchIndex+1+k)%lines.Length;
                    if(lines[index].IndexOf(find.Text,StringComparison.OrdinalIgnoreCase)<0)continue;
                    matchIndex=index;first.Text=Math.Max(1,index-8).ToString();end.Text=Math.Min(lines.Length,index+30).ToString();draw();
                    int off=body.Text.IndexOf(find.Text,StringComparison.OrdinalIgnoreCase);
                    if(off>=0){body.Focus();body.Select(off,find.Text.Length);}
                    d.Status.Text="匹配第 "+(index+1)+" 行，选区已定位到附近。";d.Status.Foreground=Ui.B(Ui.Blue);return;
                }
                d.Fail("没有找到匹配内容。");
            };
            find.KeyDown+=(s,e)=>{if(e.Key==Key.Enter){e.Handled=true;next.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));}};
            draw();d.ShowDialog();
        }
        internal void ViewChange(Change c){
            var related=C.Active.Messages.FirstOrDefault(x=>x.Proposal!=null&&x.Proposal.Parts().Any(p=>p.ChangeId==c.Id));
            if(related!=null)Review(related);else DiffDialog(c.Path,c.Diff,c.Summary,null);
        }
        internal void Review(Message m){DiffDialog(m.Proposal.File,m.Proposal.Diff,m.Proposal.Summary,m);}
        internal void DiffDialog(string path,Delta delta,string summary,Message message) {
            var p=message==null?null:message.Proposal;
            bool pending=p!=null&&(p.Status=="pending"||p.Status=="incomplete");
            var sheet=new Sheet(this,pending?"核对修改提议":"查看文件差异",930,805);
            var head=Ui.G("*,a");head.Put(Ui.T(p==null?path:p.Label(),13,Ui.Ink,true,true));head.Put(Stats(p==null?delta:p.Totals()),1);
            sheet.Body.Children.Add(head.Space(0,0,0,10));sheet.Body.Children.Add(Ui.T(summary,13,Ui.Muted,false,true).Space(0,0,0,12));
            Action refreshGate=delegate{};
            TextBlock verification=null,decision=null,reason=null;
            if(p!=null&&CandidateAvailable(p)){
                var line=Ui.G("*,a");
                verification=line.Put(Ui.T("",12,Ui.Muted,false,true).Space(0,0,12));
                line.Put(CandidateButton(message,sheet,"CandidateFromDiff",()=>refreshGate()),1);
                sheet.Body.Children.Add(line.Space(0,0,0,12));
            }
            var parts=p==null?new[]{new Proposal{File=path,Diff=delta}}:p.Parts().ToArray();
            foreach(var part in parts){
            if(parts.Length>1){
                var file=Ui.G("*,a");file.Put(Ui.T(part.File,13,Ui.Blue,true,true));file.Put(Stats(part.Diff),1);
                sheet.Body.Children.Add(file.Space(0,10,0,6));
            }
            var rows=Ui.Col();
            foreach(var line in part.Diff.Rows){
                var grid=Ui.G("40,40,22,*");
                bool add=line.Op=="+",remove=line.Op=="-";
                var ink=Ui.Ink;
                grid.Background=Ui.B(add?Ui.Added:remove?Ui.Removed:Ui.Surface);
                grid.Put(Ui.T(line.Old==0?"":line.Old.ToString(),11,Ui.Faint).Space(5),0);
                grid.Put(Ui.T(line.New==0?"":line.New.ToString(),11,Ui.Faint).Space(5),1);
                grid.Put(Ui.T(line.Op,13,ink,true),2);
                var value=Ui.T(line.Text,13,ink,false,true);value.FontFamily=Ui.Mono;grid.Put(value.Space(0,3,8,3),3);
                rows.Children.Add(grid);
            }
            if(part.Diff.Rows.Count==0)rows.Children.Add(Ui.T("无可见文本差异，文件编码或换行可能发生变化。",13,Ui.Muted,false,true));
            sheet.Body.Children.Add(Ui.Box(rows,Ui.Surface,9,Ui.M(3,5,3,5),Ui.Line));
            if(part.Diff.Clipped)sheet.Body.Children.Add(Ui.T("差异过长，仅展示部分行。",12,Ui.Red).Space(0,7));
            }
            if(p!=null){
                if(pending&&C.State.GitCheckpoints)sheet.Body.Children.Add(Ui.T("确认后会先在本机保存此次涉及文件的完整原文。无法创建 Git 恢复点时将取消写入。",12,Ui.Blue,false,true).Space(0,12));
                if(pending&&C.AnyBusy)sheet.Body.Children.Add(Ui.T("正在等待其他任务完成。请在所有群空闲后重新打开差异确认。",12,Ui.Muted,false,true).Space(0,8));
                decision=Ui.T(PlanStatus(p),13,p.Rejected>0||!p.FinalReady?Ui.Red:Ui.Blue,true,true);
                sheet.Body.Children.Add(decision.Space(0,17,0,8));
                if(pending){
                    reason=Ui.T("",12,Ui.Red,false,true);
                    sheet.Body.Children.Add(reason.Space(0,8));
                    var revise=Named(Ui.Btn("按意见修订",()=>{sheet.Close();OpenProposalRevision(message);},Ui.Light,Ui.Blue),"ReviseProposal","按意见修订");
                    revise.IsEnabled=!C.Busy;revise.HorizontalAlignment=HorizontalAlignment.Left;sheet.Body.Children.Add(revise.Space(0,8));
                }
                if(!String.IsNullOrWhiteSpace(p.Review))sheet.Body.Children.Add(Ui.Box(Ui.Rich(p.Review,14),Ui.Surface,10,new Thickness(14)));
                string tip=p.Rejected>0?
                    "注意：有成员明确反对当前差异。只有你判断其意见不成立时才勾选写入。":
                    "复核意见按模型返回的首行结论统计，仍需你核对正文。确认会将差异写入原文件。";
                tip+=(C.State.AutoTest&&!String.IsNullOrWhiteSpace(C.State.TestCommand)?" 确认写入后将自动运行已配置的项目测试命令。":" 本次不会自动运行测试。");
                if(p.FinalNeed>0)tip+=" 终审确认人规则：需全部 "+p.FinalNeed+" 位终审成员明确「结论：通过」（当前通过 "+p.FinalPass+" 位）。";
                sheet.Body.Children.Add(Ui.T(tip,12,p.Rejected>0?Ui.Red:Ui.Muted,false,true).Space(0,9));
            }
            sheet.AddAction("引用到聊天",()=>{
                var b=new System.Text.StringBuilder("请检查这些改动，说明风险和验收方法。\n");
                bool clipped=parts.Any(part=>part.Diff.Clipped);
                foreach(var part in parts){
                b.Append(part.File+"\n~~~diff\n");
                foreach(var l in part.Diff.Rows) {
                    if(b.Length+l.Text.Length>5900){clipped=true;break;}
                    b.AppendLine(l.Op+"  "+l.Text);
                }
                b.Append("~~~\n");if(clipped)break;
                }
                if(clipped)b.Append("（只引用部分差异）");
                if(Input.Text.Length+b.Length>7900){sheet.Fail("请先精简草稿再引用。");return;}
                sheet.Close();if(!ChatVisible)SwitchRoom(C.Active.Id);C.Active.Mode=0;Input.Text+=(Input.Text.Length>0?"\n":"")+b.ToString();DrawComposer();Input.Focus();
            });
            if(pending){
                var discard=sheet.AddAction("放弃提议",()=>{
                    if(MessageBox.Show(sheet,"保留聊天记录并放弃这份提议？文件不会改变。","放弃提议",MessageBoxButton.YesNo,MessageBoxImage.Question)!=MessageBoxResult.Yes)return;
                    try{C.Decide(message,false,false);sheet.Close();}catch(Exception ex){sheet.Fail(Util.Message(ex));}
                });discard.Foreground=Ui.B(Ui.Red);discard.IsEnabled=!C.AnyBusy;
            }
            if(p!=null&&p.Status=="applied"&&p.ReverseOffsets.Count>0){
                var undo=sheet.AddAction("撤销这次写入",()=>{
                    if(MessageBox.Show(sheet,"核对这批 "+parts.Length+" 个文件的当前版本，还原写入前的内容。确认撤销？","撤销本次写入",MessageBoxButton.YesNo,MessageBoxImage.Question)!=MessageBoxResult.Yes)return;
                    try{C.Undo(message,true);sheet.Close();Notify("已还原并核对原始文件。");}catch(Exception ex){sheet.Fail(Util.Message(ex));}
                });undo.Foreground=Ui.B(Ui.Red);undo.IsEnabled=!C.AnyBusy;
            }
            sheet.AddAction("关闭",sheet.Close);
            int fixedActions=sheet.Actions.Children.Count,versionCheck=0;
            refreshGate=()=>{
                // A nested verification may have invalidated consent or unlocked a strict project.
                // Rebuild from the controller's current decision and always require a fresh check.
                versionCheck++;
                while(sheet.Actions.Children.Count>fixedActions)sheet.Actions.Children.RemoveAt(fixedActions);
                sheet.Status.Text="";
                if(verification!=null)verification.Text=CandidateSummary(p);
                if(decision!=null)decision.Text=PlanStatus(p);
                if(reason!=null){
                    reason.Text=C.ProposalBlock(p);
                    reason.Visibility=String.IsNullOrEmpty(reason.Text)?Visibility.Collapsed:Visibility.Visible;
                }
                if(!pending||p.Status!="pending"||p.Need<1||p.Reviewed!=p.Need||!C.FinalGate(p)||C.AnyBusy||
                    parts.Any(part=>part.Diff==null||part.Diff.Clipped))return;
                string checkLabel=p.Rejected>0?"已了解反对意见，仍同意应用这批修改":"同意将这批修改应用到项目";
                var checkbox=Named(new CheckBox{Content=Ui.T(checkLabel,13,Ui.Ink,false,true),MaxWidth=Math.Max(185,sheet.Width-492),
                    VerticalAlignment=VerticalAlignment.Center,IsEnabled=false},"ProposalWriteConsent",checkLabel);
                sheet.Actions.Children.Add(checkbox.Space(18,0,8));
                var commit=sheet.AddAction("确认写入",()=>{
                    try{
                        C.Decide(message,true,checkbox.IsChecked==true);sheet.Close();
                        if(C.State.AutoTest&&!String.IsNullOrWhiteSpace(C.State.TestCommand)){
                            Notify("已写入文件，正在后台运行项目测试。");
                            RunAction(async()=>{await C.VerifyWrite(message,true);});
                        }else Notify("已写入文件。请按工程规则验证。");
                    }
                    catch(Exception ex){checkbox.IsChecked=false;sheet.Fail(Util.Message(ex));}
                },true);
                commit.IsEnabled=false;
                Action refreshConsent=async()=>{
                    int checking=++versionCheck;
                    commit.IsEnabled=false;
                    string block;
                    try{block=await C.CheckProposalVersion(message);}catch(Exception ex){block=Util.Message(ex);}
                    if(checking!=versionCheck||!sheet.IsVisible)return;
                    checkbox.IsEnabled=block=="";
                    if(block!=""){checkbox.IsChecked=false;sheet.Fail(block);}
                    commit.IsEnabled=checkbox.IsEnabled&&checkbox.IsChecked==true;
                };
                checkbox.Unchecked+=(s,e)=>commit.IsEnabled=false;
                checkbox.Click+=(s,e)=>{
                    if(checkbox.IsEnabled&&checkbox.IsChecked==true)refreshConsent();
                };
                refreshConsent();
            };
            sheet.Loaded+=(s,e)=>refreshGate();
            sheet.ShowDialog();
        }
    }
}
