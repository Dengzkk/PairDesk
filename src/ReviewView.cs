using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace PairDesk {
    internal sealed class ReviewDraft {
        internal ReviewOptions Options;
        internal string RoomId,FileKey="",Search="",Notice="";
        internal bool Initialized,RangeOpen,SeenDelivery;
        internal string RangeStart="",RangeEnd="";
        internal int Limit=90,RangeClick=-1;
        internal double FilesY,DetailsY;
        internal readonly DiffPosition Position=new DiffPosition();
        internal readonly HashSet<string> Expanded=new HashSet<string>();
    }

    public partial class MainWindow {
        readonly Dictionary<string,ReviewDraft> reviewDrafts=new Dictionary<string,ReviewDraft>();
        internal ReviewDraft reviewDraft;
        internal ReviewPreview outbound;
        internal ReviewReport currentReport;
        internal Grid reviewColumns;
        internal Border leftPane,centerPane,rightPane;
        internal Button startReview,filesSwitch,detailsSwitch,actualDelivery;
        internal TextBlock coverageLabel,deliveryWarning;
        internal ScrollViewer reviewFiles,reviewDetails;
        StackPanel reviewRows,deliveryInfo;
        bool preferDetails,hideLeft,hideDetails;
        string returnPage="overview";
        readonly HashSet<string> sendingReviews=new HashSet<string>();

        static string FileKey(string scope,string path){return scope+"\n"+path;}
        static string FileKey(GitReviewFile f){return FileKey(f.Scope,f.Path);}
        static bool Within(string scope,GitReviewFile f){
            return f.Scope==scope||scope=="unstaged"&&f.Scope=="untracked";
        }
        static ReviewSelection FindSlice(ReviewOptions opts,GitReviewFile f){
            return opts.Files.FirstOrDefault(x=>x.Scope==f.Scope&&x.Path==f.Path);
        }
        static ReviewSelection NewSlice(GitReviewFile f,int first=0,int last=0){
            return new ReviewSelection{Path=f.Path,Scope=f.Scope,Fingerprint=f.Fingerprint,FirstRow=first,LastRow=last};
        }
        void ClearReviewPage(){
            reviewDrafts.Clear();reviewDraft=null;currentReport=null;outbound=null;
            reviewColumns=null;reviewFiles=reviewDetails=ReviewCode=null;currentDiffPosition=null;
            deliveryInfo=reviewRows=null;leftPane=centerPane=rightPane=null;
            currentIssue=null;reportFile=null;reportPanel=null;
            preferDetails=hideLeft=hideDetails=false;returnPage="overview";
            sendingReviews.Clear();outboundText=null;outboundTabs=null;
        }
        void SaveReviewOffsets(){
            if(!ReviewVisible)return;
            RememberDiff();
            if(CurrentPage=="review"&&reviewDraft!=null){
                if(reviewFiles!=null&&reviewFiles.IsLoaded)reviewDraft.FilesY=reviewFiles.VerticalOffset;
                if(reviewDetails!=null&&reviewDetails.IsLoaded)reviewDraft.DetailsY=reviewDetails.VerticalOffset;
            }
        }
        ReviewDraft DraftFor(string scope){
            string key=C.Active.Id+"\n"+scope;
            ReviewDraft draft;
            if(reviewDrafts.TryGetValue(key,out draft))return draft;
            var options=new ReviewOptions{Scope=scope};
            options.AgentIds=C.Members().Where(a=>a.CanReview&&a.Configured()).Select(a=>a.Id).Take(8).ToList();
            options.BoardIds=C.State.Board.Where(b=>b.Enabled).Select(b=>b.Id).ToList();
            if(C.State.UseMemory)options.MemoryIds=C.State.Memory.Where(n=>n.Enabled).Select(n=>n.Id).ToList();
            reviewDrafts[key]=draft=new ReviewDraft{Options=options,RoomId=C.Active.Id};
            return draft;
        }
        void RefreshReviewSelections(){
            if(ProjectScan==null||ProjectScan.Error!="")return;
            if(CurrentPage=="review"&&reviewDraft!=null&&!reviewDraft.Initialized&&
                !ProjectScan.Files.Any(f=>f.Scope==reviewDraft.Options.Scope)&&ProjectScan.Files.Count>0){
                string scope=ProjectScan.Files.Any(f=>f.Scope=="staged")?"staged":"unstaged";
                reviewDraft=DraftFor(scope);
                if(C.State.ReviewScope!=scope){C.State.ReviewScope=scope;C.Save();}
            }
            foreach(var draft in reviewDrafts.Values.ToList())SyncFiles(draft);
        }
        void SyncFiles(ReviewDraft draft){
            if(ProjectScan==null||ProjectScan.Error!="")return;
            var options=draft.Options;
            var files=ProjectScan.Files.Where(f=>Within(options.Scope,f)).ToList();
            var lookup=files.ToLookup(f=>FileKey(f));
            if(!draft.Initialized){
                options.Files=files.Where(f=>f.Scope!="untracked"&&String.IsNullOrEmpty(f.Skip)).Select(f=>NewSlice(f)).ToList();
                draft.Initialized=true;
            }else{
                var removed=options.Files.Where(item=>{
                    var candidate=lookup[FileKey(item.Scope,item.Path)].FirstOrDefault();
                    return candidate==null||candidate.Skip!=""||candidate.Fingerprint!=item.Fingerprint;
                }).ToList();
                foreach(var old in removed)options.Files.Remove(old);
                if(removed.Count>0){
                    draft.Notice=String.Join("、",removed.Select(f=>f.Path).Take(3))+" 等 "+removed.Count+" 项已变化，已取消勾选。请重新核对。";
                    draft.Position.Reset();draft.SeenDelivery=false;draft.RangeOpen=false;
                }
            }
            if(!lookup.Contains(draft.FileKey)){
                var first=files.FirstOrDefault(f=>FindSlice(options,f)!=null)??files.FirstOrDefault(f=>f.Skip=="")??files.FirstOrDefault();
                draft.FileKey=first==null?"":FileKey(first);draft.Position.Reset();draft.RangeOpen=false;
            }
        }
        internal void OpenGitReview(){
            if(!LoadedProject||C.Project.Personal){WorkspaceChooser();return;}
            if(Switching)return;
            SaveReviewOffsets();
            if(!ReviewVisible)returnPage=CurrentPage;
            SelectPage("review");currentReport=null;
            reviewDraft=DraftFor(C.State.ReviewScope);
            preferDetails=hideLeft=hideDetails=false;
            reviewFiles=reviewDetails=ReviewCode=null;
            LoadProjectGit();
        }
        void BackFromReview(){
            if(returnPage=="chat")SwitchRoom(C.Active.Id);
            else if(returnPage=="home")ShowHome(C.State.DiscussOnly);
            else if(returnPage=="task")ShowTask(SelectedTask);
            else ShowOverview();
        }
        void ChooseScope(string scope){
            if(CurrentPage!="review"||scope==reviewDraft.Options.Scope)return;
            SaveReviewOffsets();C.State.ReviewScope=scope;C.Save();
            reviewDraft=DraftFor(scope);SyncFiles(reviewDraft);
            preferDetails=false;hideLeft=false;
            reviewFiles=reviewDetails=ReviewCode=null;DrawReview();
        }
        void ChooseReviewFile(GitReviewFile file){
            if(reviewDraft.FileKey!=FileKey(file)){
                reviewDraft.FileKey=FileKey(file);reviewDraft.Position.Reset();reviewDraft.RangeOpen=false;
            }else RememberDiff();
            DrawReviewFiles();DrawSelectedDiff();UpdateDeliveryState();
        }
        void SetReviewFile(GitReviewFile file,bool enabled,int first=0,int last=0){
            if(file.Skip!="")return;
            RememberDiff();
            var options=reviewDraft.Options;
            options.Files.RemoveAll(x=>x.Scope==file.Scope&&x.Path==file.Path);
            if(enabled)options.Files.Add(NewSlice(file,first,last));
            reviewDraft.SeenDelivery=false;
            DrawReviewFiles();DrawSelectedDiff();UpdateDeliveryState();
        }
        void SelectTracked(bool all){
            var options=reviewDraft.Options;
            if(all){
                var known=new HashSet<string>(options.Files.Select(f=>FileKey(f.Scope,f.Path)));
                foreach(var f in ProjectScan.Files.Where(f=>f.Scope==options.Scope&&f.Skip==""))
                    if(known.Add(FileKey(f)))options.Files.Add(NewSlice(f));
            }else options.Files.Clear();
            RememberDiff();reviewDraft.SeenDelivery=false;DrawReviewFiles();DrawSelectedDiff();UpdateDeliveryState();
        }
        void ArrangeReview(double width){
            if(reviewColumns==null||!ReviewVisible)return;
            bool report=CurrentPage=="report";
            bool compact=width<(report?1060:985);
            bool showLeft=!hideLeft&&(!compact||!preferDetails||hideDetails);
            bool showDetails=!hideDetails&&(!compact||preferDetails||hideLeft);
            var columns=reviewColumns.ColumnDefinitions;
            double left=report?(width>=1250?305:274):(width>=1180?252:223);
            double right=report?(width>=1250?352:315):(width>=1180?308:278);
            columns[0].Width=new GridLength(showLeft?left:0);
            columns[2].Width=new GridLength(showDetails?right:0);
            leftPane.Visibility=showLeft?Visibility.Visible:Visibility.Collapsed;
            rightPane.Visibility=showDetails?Visibility.Visible:Visibility.Collapsed;
            filesSwitch.Background=Ui.B(showLeft?Ui.Light:"");detailsSwitch.Background=Ui.B(showDetails?Ui.Light:"");
            if(!report&&reviewDraft!=null&&showDetails)reviewDraft.SeenDelivery=true;
        }
        void ToggleReviewDetails(){
            if(reviewColumns==null||!ReviewVisible)return;
            bool visible=rightPane.Visibility==Visibility.Visible;
            preferDetails=!visible;hideDetails=visible;if(visible)hideLeft=false;
            ArrangePanels();
        }
        void ToggleReviewFiles(){
            if(reviewColumns==null)return;
            bool visible=leftPane.Visibility==Visibility.Visible;
            preferDetails=visible;hideLeft=visible;if(visible)hideDetails=false;
            ArrangePanels();
        }
        void RevealReviewDetails(){
            preferDetails=true;hideDetails=false;
            ArrangePanels();
        }
        Grid ReviewLayout(string title,FrameworkElement context,FrameworkElement footer){
            bool report=CurrentPage=="report";
            var view=Ui.G("*","a,a,*,a");view.Background=Ui.B(Ui.White);
            var band=Ui.G("a,*,a,a,a,a");
            var back=Named(Ui.Icon("\uE72B","返回",BackFromReview,Ui.Blue),"BackFromReview","返回");
            band.Put(back.Space(0,0,8));
            var heading=Ui.G("a,*");
            heading.Put(Ui.T(title,19,Ui.Ink,true));
            var info=Ui.T(report?RoomTitle(currentReport.RoomId):C.Active.Title,12,Ui.Muted);
            info.ToolTip=info.Text;heading.Put(info.Space(12,0,6),1);
            band.Put(heading,1);
            filesSwitch=Named(Ui.LabelBtn(report?"\uE9D5":"\uE8B7",report?"问题":"文件",ToggleReviewFiles,"",Ui.Blue).Padded(10,6),"ReviewFilesPane",report?"展开或收起问题":"展开或收起文件");
            detailsSwitch=Named(Ui.LabelBtn(report?"\uE8BD":"\uE890",report?"证据":"发送预览",ToggleReviewDetails,"",Ui.Blue).Padded(10,6),"ReviewDetailsPane",report?"展开或收起证据":"展开或收起发送预览");
            band.Put(filesSwitch,2);band.Put(detailsSwitch.Space(6),3);
            var refresh=Named(Ui.Icon("\uE72C","刷新本机差异",LoadProjectGit),"ReadGitAgain","刷新本机差异");
            refresh.IsEnabled=!ReadingGit;band.Put(refresh.Space(8),4);
            band.Put(Named(Ui.LabelBtn("\uE8F2","返回群聊",()=>SwitchRoom(report?currentReport.RoomId:C.Active.Id),"",Ui.Muted).Padded(8,5),"ReturnReviewChat","返回来源群聊").Space(4),5);
            view.Put(band.Space(16,12,16,10));
            view.Put(new Border{Child=context,Padding=Ui.M(20,9,18,10),Background=Ui.B(Ui.Surface),BorderBrush=Ui.B(Ui.Line),BorderThickness=Ui.M(0,1,0,1)},0,1);
            reviewColumns=Ui.G("240,*,300");
            leftPane=reviewColumns.Put(new Border{BorderThickness=Ui.M(0,0,1),BorderBrush=Ui.B(Ui.Line)});
            centerPane=reviewColumns.Put(Ui.Box(null,Ui.White),1);
            rightPane=reviewColumns.Put(new Border{BorderThickness=Ui.M(1),BorderBrush=Ui.B(Ui.Line),Background=Ui.B(Ui.Surface)},2);
            view.Put(reviewColumns,0,2);
            view.Put(new Border{Child=footer,Padding=Ui.M(18,12,18,12),BorderThickness=Ui.M(0,1),BorderBrush=Ui.B(Ui.Line)},0,3);
            ProjectPage.Child=view;ArrangePanels();
            return view;
        }
        FrameworkElement ReviewContext(){
            var line=Ui.G("a,a,*,a");
            var scan=ProjectScan;var scope=reviewDraft.Options.Scope;
            foreach(string key in new[]{"staged","unstaged"}){
                var selected=scope==key;
                var count=scan==null?"":"  "+scan.Files.Count(f=>f.Scope==key);
                var tab=Named(Ui.Btn(ReviewScopeText(key)+count,()=>ChooseScope(key),selected?Ui.Light:"",selected?Ui.Blue:Ui.Muted,selected?Ui.Line:"").Padded(12,6),
                    key=="staged"?"ReviewStaged":"ReviewUnstaged",ReviewScopeText(key));
                tab.FontWeight=selected?FontWeights.SemiBold:FontWeights.Normal;
                line.Put(tab.Space(0,0,4),key=="staged"?0:1);
            }
            var compare=scope=="staged"?(scan!=null&&scan.Head==""?"空树 → 暂存区":"HEAD → 暂存区"):"暂存区 → 工作区";
            if(scope=="unstaged"&&scan!=null)compare+="   ·   未跟踪 "+scan.Files.Count(f=>f.Scope=="untracked");
            var desc=Ui.T(compare,12,Ui.Muted);desc.ToolTip=compare;line.Put(desc.Space(10,0,4),2);
            var branch=Ui.T(ReadingGit?"正在读取…":scan==null?"":scan.Branch,12,Ui.Muted,true);branch.MaxWidth=155;
            line.Put(branch,3);
            if(reviewDraft.Notice.Length==0)return line;
            var notice=Ui.G("*,a");notice.Put(Ui.T(reviewDraft.Notice,12,Ui.Warning,false,true));
            notice.Put(Ui.Icon("\uE711","关闭变化提示",()=>{reviewDraft.Notice="";DrawReview();},Ui.Muted,12),1);
            return Ui.Col(line,notice.Space(0,6));
        }
        void DrawReview(){
            if(CurrentPage!="review"||reviewDraft==null)return;
            SaveReviewOffsets();
            var footer=Ui.G("*,a,a,a");
            coverageLabel=Named(Ui.T("",13,Ui.Ink,true),"Coverage","已选和未覆盖数量");
            deliveryWarning=Named(Ui.T("",12,Ui.Muted,false,true),"ReviewWarning","预览检查结果");
            footer.Put(Ui.Col(coverageLabel,deliveryWarning.Space(0,4)).Space(0,0,12));
            actualDelivery=Named(Ui.LabelBtn("\uE8BD","实际发送内容",ShowOutbound,"",Ui.Blue),"ShowReviewPayload","查看实际发送内容");
            footer.Put(actualDelivery.Space(0,0,8),1);
            footer.Put(Ui.Btn("返回",BackFromReview,"",Ui.Muted,Ui.Line).Padded(14,8).Space(0,0,8),2);
            startReview=Named(Ui.Primary("开始独立审查",ConfirmReview),"StartIndependentReview","开始独立审查");
            startReview.MinHeight=39;footer.Put(startReview,3);
            ReviewLayout("检查当前改动",ReviewContext(),footer);
            BuildReviewFileList();DrawSelectedDiff();BuildDelivery();UpdateDeliveryState();
        }
        void BuildReviewFileList(){
            var panel=Ui.G("*","a,a,*");
            var search=Named(Ui.Field(reviewDraft.Search),"FilterReviewFiles","搜索改动文件");
            search.MinHeight=32;search.FontSize=13;
            panel.Put(Ui.Placeholder(search,"搜索文件或路径").Space(12,14,12,6));
            var tools=Ui.G("*,*");
            var all=Named(Ui.Btn("全选可审",()=>SelectTracked(true),"",Ui.Blue).Padded(4,4),"ReviewSelectAll","全选可审的已跟踪文件");
            all.ToolTip="仅全选本范围中可以审查的已跟踪文件。未跟踪项需逐个勾选。";
            tools.Put(all);
            tools.Put(Named(Ui.Btn("取消选择",()=>SelectTracked(false),"",Ui.Muted).Padded(4,4),"ReviewClearAll","取消选择"),1);
            tools.IsEnabled=ProjectScan!=null&&ProjectScan.Error=="";
            panel.Put(tools.Space(8,0,8,6),0,1);
            reviewRows=Ui.Col();reviewFiles=Ui.Scroll(reviewRows.Space(7,0,6,12));
            panel.Put(reviewFiles,0,2);leftPane.Child=panel;
            search.TextChanged+=(s,e)=>{reviewDraft.Search=search.Text;reviewDraft.Limit=90;DrawReviewFiles();reviewFiles.ScrollToTop();};
            search.KeyDown+=(s,e)=>{if(e.Key==Key.Escape){search.Clear();e.Handled=true;}};
            DrawReviewFiles();reviewFiles.ScrollToVerticalOffset(reviewDraft.FilesY);
        }
        void DrawReviewFiles(){
            double offset=reviewFiles.VerticalOffset;
            reviewRows.Children.Clear();
            if(ProjectScan==null||ProjectScan.Error!="")return;
            var opts=reviewDraft.Options;var term=reviewDraft.Search.Trim().Replace('\\','/');
            var files=ProjectScan.ScopeEntries(opts.Scope).Where(f=>f.Path.IndexOf(term,StringComparison.OrdinalIgnoreCase)>=0||
                f.OldPath.IndexOf(term,StringComparison.OrdinalIgnoreCase)>=0).OrderBy(f=>f.Status=="未检查"?2:f.Scope=="untracked"?1:0).ToList();
            if(files.Count==0)reviewRows.Children.Add(Ui.T(term==""?"此范围没有改动。":"没有匹配的文件。",13,Ui.Muted,false,true).Space(10,16,10));
            string heading="";
            foreach(var f in files.Take(reviewDraft.Limit)){
                string section=f.Status=="未检查"?"excluded":f.Scope;
                if(heading!=section){
                    heading=section;
                    string title=heading=="excluded"?"未检查的索引条目  "+files.Count(x=>x.Status=="未检查"):
                        ReviewScopeText(heading)+(heading=="untracked"?" · 逐个勾选后才会发送":"")+"  "+files.Count(x=>x.Scope==heading&&x.Status!="未检查");
                    reviewRows.Children.Add(Ui.T(title,12,Ui.Muted,true,true).Space(8,8,6,6));
                }
                var selected=FindSlice(opts,f);bool active=reviewDraft.FileKey==FileKey(f);
                var row=Ui.G("a,*");bool skipped=!String.IsNullOrEmpty(f.Skip);
                var check=new CheckBox{IsChecked=selected!=null,IsEnabled=!skipped,VerticalAlignment=VerticalAlignment.Center,Tag=f};
                AutomationProperties.SetName(check,"发送 "+f.Path);AutomationProperties.SetAutomationId(check,"SelectReviewFile");
                check.Click+=(s,e)=>{
                    bool restoreFocus=check.IsKeyboardFocused;
                    SetReviewFile(f,check.IsChecked==true);
                    if(restoreFocus){
                        var replacement=reviewRows.Children.OfType<Border>().Select(b=>b.Child).OfType<Grid>()
                            .SelectMany(g=>g.Children.OfType<CheckBox>()).FirstOrDefault(b=>b.Tag==f);
                        if(replacement!=null)replacement.Focus();
                    }
                };
                row.Put(check.Space(9,0,3));
                var blurb=Ui.G("*,a");blurb.Put(Ui.T(Path.GetFileName(f.Path),13,active?Ui.Blue:Ui.Ink,true).Space(0,0,4));
                if(!skipped)blurb.Put(Stats(f.Diff),1);
                var parent=f.Path.Contains("/")?f.Path.Substring(0,f.Path.LastIndexOf('/')):"";
                var state=skipped?"跳过 · "+f.Skip.TrimEnd('。'):f.Status+(selected!=null&&selected.FirstRow!=0?" · 部分行":"")+(parent==""?"":"  ·  "+parent);
                var content=Ui.Col(blurb,Ui.T(state,12,skipped?Ui.Warning:Ui.Muted,false,skipped).Space(0,4));
                var show=ItemButton(content,()=>ChooseReviewFile(f),f.Path+" · "+state).Padded(6,9);
                show.Tag=f;row.Put(show,1);
                reviewRows.Children.Add(Ui.Box(row,active?Ui.Light:"",7).Space(0,0,0,3));
            }
            if(files.Count>reviewDraft.Limit)reviewRows.Children.Add(Ui.Btn("显示更多文件",()=>{reviewDraft.Limit+=90;DrawReviewFiles();},"",Ui.Blue));
            reviewFiles.ScrollToVerticalOffset(offset);
        }
        void DrawSelectedDiff(){
            ReviewCode=null;outboundText=null;
            if(ProjectScan==null||ProjectScan.Error!=""){
                centerPane.Child=ReadingGit?EmptyReviewPane("正在读取本地差异…","不会调用助手或改动项目文件。"):
                    EmptyReviewPane("未能读取 Git 改动",ProjectScan==null?"请重新读取本机项目。":ProjectScan.Error,OpenProjectFiles,"查看文件");
                return;
            }
            var file=ProjectScan.ScopeEntries(reviewDraft.Options.Scope).FirstOrDefault(f=>FileKey(f)==reviewDraft.FileKey);
            if(file==null){
                bool other=ProjectScan.Files.Count>0;
                centerPane.Child=EmptyReviewPane("这里没有改动",other?"可以切换到另一范围查看。":"在编辑器保存代码后，再刷新本机差异。",
                    other?(Action)(()=>ChooseScope(reviewDraft.Options.Scope=="staged"?"unstaged":"staged")):LoadProjectGit,other?"切换范围":"刷新");
                return;
            }
            centerPane.Child=CodePane(file,FindSlice(reviewDraft.Options,file),reviewDraft.Position,null,DrawSelectedDiff,false);
        }
    }
}
