using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace PairDesk {
    // Navigation is independent of Room.Mode, Room.Level and the inspector's selected tab.
    // All code material in this view is session-only and is dropped on workspace changes.
    public partial class MainWindow {
        internal Button CompactMenu,OverviewButton;
        internal Border ProjectPage;
        internal GitScan ProjectScan;
        internal string CurrentPage="chat";
        internal bool ChatVisible { get { return CurrentPage=="chat"; } }
        internal bool ReviewVisible { get { return CurrentPage=="review"||CurrentPage=="report"; } }
        internal bool ReadingGit { get {return scanStop!=null;} }
        internal Task LastGitRead=Task.FromResult(0);
        CancellationTokenSource scanStop;
        string gitInputs="";
        ScrollViewer overviewScroll;
        int overviewFilter,historyLimit=6,actionLimit=8;
        readonly Dictionary<TextBlock,DateTime> pageClocks=new Dictionary<TextBlock,DateTime>();

        void BuildProjectPages(){
            ProjectPage=Root.Put(Ui.Box(null,Ui.Surface),1,1);
            ProjectPage.Visibility=Visibility.Collapsed;
            OverviewButton.Visibility=Visibility.Collapsed;
            AutomationProperties.SetName(ProjectPage,"项目工作区");
        }
        void ResetProjectPage(){
            ResetTaskDesk();
            CurrentPage="chat";ProjectScan=null;gitInputs="";ProjectPage.Child=null;overviewScroll=null;
            overviewFilter=0;historyLimit=6;actionLimit=8;
            pageClocks.Clear();ClearReviewPage();
            MainArea.Visibility=Visibility.Visible;ProjectPage.Visibility=Visibility.Collapsed;
            OverviewButton.Visibility=C.Project.Personal?Visibility.Collapsed:Visibility.Visible;
        }
        void RestoreProjectPage(){
            string page=C.State.Page;
            if(C.Project.Personal&&C.State.Rooms.All(r=>r.Messages.Count==0&&String.IsNullOrEmpty(r.Draft))&&!freeChatRequested){ShowWelcome();return;}
            freeChatRequested=false;
            if(page=="home"){ShowHome(C.State.DiscussOnly);return;}
            if(page=="task"){ShowTask(C.State.ProjectTasks.FirstOrDefault(t=>t.Id==C.State.CurrentTask));return;}
            if(page=="report"){
                var r=C.State.Reviews.FirstOrDefault(x=>x.Id==C.State.ReportId);
                if(r!=null){OpenReport(r);return;}
            }
            if(page=="overview")ShowOverview();
            else if(page=="review")OpenGitReview();
            else SelectPage("chat");
        }
        void SelectPage(string page){
            if(!LoadedProject||Switching)return;
            if(C.Project.Personal&&page!="welcome")page="chat";
            if(page!="chat"&&ChatVisible)RememberDraft();
            if(Suggestions!=null)Suggestions.IsOpen=false;
            if(page!=CurrentPage){
                CancelTaskPreview();CancelProjectRead();SaveReviewOffsets();pageClocks.Clear();
                ProjectPage.Child=null;
            }
            bool change=C.State.Page!=page;
            CurrentPage=C.State.Page=page;
            MainArea.Visibility=ChatVisible?Visibility.Visible:Visibility.Collapsed;
            ProjectPage.Visibility=ChatVisible?Visibility.Collapsed:Visibility.Visible;
            OverviewButton.Background=Ui.B(CurrentPage=="overview"?Ui.Light:"");
            OverviewButton.ToolTip="项目总览与静态审查";
            ProjectPage.Background=Ui.B(DeskVisible?Ui.White:Ui.Surface);
            ChatRail.Visibility=ChatVisible?Visibility.Visible:Visibility.Collapsed;
            TaskRail.Visibility=ChatVisible?Visibility.Collapsed:Visibility.Visible;
            if(!ChatVisible)ToastBox.Visibility=Visibility.Collapsed;
            ArrangePanels();DrawRooms();SendState();
            if(change)C.Save();
        }
        void NavigationMenu(){
            if(LoadedProject&&!ChatVisible){ProjectMenu(true);return;}
            var menu=new System.Windows.Controls.ContextMenu();
            Action<string,Action> add=(name,fn)=>{
                var item=new MenuItem{Header=name};
                item.Click+=(s,e)=>{try{fn();}catch(Exception ex){Notify(Util.Message(ex));}};
                menu.Items.Add(item);
            };
            if(LoadedProject){
                if(!C.Project.Personal){
                    add("返回项目    Ctrl+Home",()=>ShowHome(C.State.DiscussOnly));
                    add("项目总览",ShowOverview);
                    add("检查当前改动    Ctrl+R",OpenGitReview);
                }
                add("新建群聊",()=>GroupDialog(null));
                add("项目菜单与设置",()=>ProjectMenu(false));
                menu.Items.Add(new Separator());
                foreach(var room in C.State.Rooms){
                    var rt=C.RoomState(room);
                    add(room.Title+(rt.Running!=null?"  ·  运行中":rt.Unread?"  ·  新回复":""),()=>SwitchRoom(room.Id));
                }
                menu.Items.Add(new Separator());
            }
            add("切换工作区",WorkspaceChooser);
            menu.PlacementTarget=CompactMenu;menu.IsOpen=true;
        }
        void ToggleTheme(){
            C.Settings.DarkMode=!C.Settings.DarkMode;
            Ui.SetAppearance(C.Settings.DarkMode);C.SaveSettings();
        }
        void CancelProjectRead(){
            var previous=scanStop;scanStop=null;
            if(previous!=null)previous.Cancel();
        }
        void LoadProjectGit(){
            if(!LoadedProject||Switching||C.Project.Personal||ChatVisible||DeskVisible)return;
            CancelProjectRead();
            LastGitRead=ReadProjectGit();
        }
        // An external 'git add' need not change the timestamp of a single source file.
        // Only poll local metadata here. The controller always re-reads actual snapshots
        // before sending, even if these inexpensive refresh hints were unchanged.
        static string GitInputs(string root){
            try{
                string folder=Path.Combine(root,".git");
                if(!GitHistory.IsRepo(root))return "folder";
                if(File.Exists(folder))return "worktree:"+File.GetLastWriteTimeUtc(folder).Ticks;
                var names=new[]{"index","HEAD","packed-refs","logs/HEAD","config","info/exclude"};
                return String.Join("|",names.Select(name=>{
                    string file=Path.Combine(folder,name);
                    var info=new FileInfo(file);
                    return info.Exists&&!Util.Linked(file)?info.LastWriteTimeUtc.Ticks+"/"+info.Length:"-";
                }));
            }catch{return "";}
        }
        internal async Task<bool> GitInputsChanged(){
            if(ProjectScan==null||C.Project.Personal)return false;
            var root=C.Project.Root;
            return gitInputs!=await Task.Run(()=>GitInputs(root));
        }
        async Task ReadProjectGit(){
            var current=scanStop=new CancellationTokenSource();
            var state=C.State;var workspace=C.Project;
            try{
                PaintProjectPage();
                GitScan scan;string stamp="";
                try{scan=await Task.Run(()=>{stamp=GitInputs(workspace.Root);return GitReview.Scan(workspace,current.Token);},current.Token);}
                catch(OperationCanceledException){return;}
                catch(Exception ex){scan=new GitScan{Root=workspace.Root,Error=Util.Message(ex)};}
                if(current!=scanStop||state!=C.State||current.IsCancellationRequested||Switching)return;
                ProjectScan=scan;gitInputs=stamp;
                scanStop=null;
                RefreshReviewSelections();
                PaintProjectPage();
            }catch(Exception ex){Notify(Util.Message(ex));}
            finally{if(scanStop==current)scanStop=null;current.Dispose();}
        }
        internal void ShowOverview(){
            if(!LoadedProject||C.Project.Personal){WorkspaceChooser();return;}
            if(Switching)return;
            SelectPage("overview");LoadProjectGit();
        }
        void ProjectUpdated(){
            if(Switching||!LoadedProject||ChatVisible)return;
            if(DeskVisible){if(CurrentPage=="task")DrawTask();return;}
            if(CurrentPage=="overview")DrawOverview();
            else if(CurrentPage=="report")RefreshReport();
            else UpdateDeliveryState();
        }
        void PaintProjectPage(){
            if(CurrentPage=="overview")DrawOverview();
            else if(CurrentPage=="review")DrawReview();
            else if(CurrentPage=="report")DrawReport();
        }
        void UpdatePageProgress(){
            if(!LoadedProject||ChatVisible||Switching)return;
            foreach(var pair in pageClocks)
                pair.Key.Text=Elapsed((long)(DateTime.UtcNow-pair.Value).TotalMilliseconds);
            if(CurrentPage=="report")UpdateReviewProgress();
        }
        static string Elapsed(long ms){
            if(ms<0)return "计时中";
            if(ms<60000)return (ms/1000.0).ToString("0.0")+" 秒";
            var duration=TimeSpan.FromMilliseconds(ms);
            return ((int)duration.TotalMinutes)+" 分 "+duration.Seconds+" 秒";
        }
        static string LocalStamp(long ticks){
            try{return new DateTime(ticks,DateTimeKind.Utc).ToLocalTime().ToString("MM-dd  HH:mm");}
            catch{return "";}
        }
        static string ReviewScopeText(string scope){return scope=="staged"?"已暂存":scope=="untracked"?"未跟踪":"未暂存";}
        string RoomTitle(string id){
            var room=C.State.Rooms.FirstOrDefault(r=>r.Id==id);
            return room==null?"原群聊已移除":room.Title;
        }
        static string ShortHead(string head){return String.IsNullOrEmpty(head)?"尚无提交":head.Substring(0,Math.Min(8,head.Length));}
        static T Named<T>(T control,string key,string label) where T:FrameworkElement {
            control.Name=key;AutomationProperties.SetName(control,label);AutomationProperties.SetAutomationId(control,key);
            return control;
        }
        static Button ItemButton(FrameworkElement content,Action action,string label,string bg=""){
            var button=Ui.Btn(content,action,bg,Ui.Ink,"",label).Padded(10,9);
            button.HorizontalContentAlignment=HorizontalAlignment.Stretch;
            return button;
        }
        static FrameworkElement TagLabel(string label,string ink,string bg){
            var b=Ui.Box(Ui.T(label,12,ink,true),bg,5,Ui.M(8,4,8,4));
            b.VerticalAlignment=VerticalAlignment.Center;return b;
        }
        static FrameworkElement PanelHeading(string title,string note,FrameworkElement action=null){
            var line=Ui.G("*,a");
            var caption=Ui.G("a,*");caption.Put(Ui.T(title,16,Ui.Ink,true));
            if(!String.IsNullOrEmpty(note))caption.Put(Ui.T(note,12,Ui.Muted).Space(12),1);
            line.Put(caption);if(action!=null)line.Put(action,1);line.MinHeight=34;
            return line;
        }
        static Border SectionPanel(FrameworkElement content){
            return Ui.Box(content,Ui.White,10,Ui.M(16,12,16,12),Ui.Line).Space(0,0,0,16);
        }
        void OpenProjectFiles(){
            if(ReviewVisible||DeskVisible)ShowOverview();
            ShowRight=true;Tab=0;ArrangePanels();DrawTray();
            if(FileFilter!=null)FileFilter.Focus();
        }
        FrameworkElement OverviewTop(){
            var head=Ui.G("*,a,a");
            head.Put(Ui.Row(Ui.Glyph("\uE80F",17,Ui.Blue),Ui.T("项目总览",17,Ui.Ink,true).Space(10)));
            head.Put(Named(Ui.LabelBtn("\uE8F2","返回群聊",()=>SwitchRoom(C.Active.Id),"",Ui.Blue),"OverviewChat","返回群聊 · "+C.Active.Title),1);
            head.Put(Ui.LabelBtn("\uE8B7","工作区",ToggleWorkspace,ShowRight?Ui.Light:"",Ui.Blue).Space(8),2);
            return new Border{Background=Ui.B(Ui.White),Child=head,Padding=Ui.M(24,12,20,12),BorderThickness=Ui.M(0,0,0,1),BorderBrush=Ui.B(Ui.Line)};
        }
        FrameworkElement SummaryHeader(){
            var scan=ProjectScan;
            bool ready=scan!=null&&String.IsNullOrEmpty(scan.Error);
            var layout=Ui.Col();var line=Ui.G("*,a");
            var name=Ui.T(Path.GetFileName(C.Project.Root),23,Ui.Ink,true);name.ToolTip=C.Project.Root;line.Put(name);
            var refresh=Named(Ui.Icon("\uE72C","刷新 Git 改动",LoadProjectGit),"RefreshGit","刷新 Git 改动");
            refresh.IsEnabled=!ReadingGit;line.Put(refresh,1);layout.Children.Add(line);
            if(ready){
                var branch=Ui.G("a,*,a");branch.Put(Ui.T("分支",12,Ui.Muted,true));
                branch.Put(Ui.T(scan.Branch+"   ·   "+ShortHead(scan.Head),13,Ui.Muted).Space(8,0,8),1);
                if(ReadingGit)branch.Put(Ui.T("正在读取…",12,Ui.Blue),2);
                layout.Children.Add(branch.Space(0,6,0,12));
                var facts=new WrapPanel();
                foreach(string scope in new[]{"staged","unstaged","untracked"}){
                    int n=scan.Files.Count(f=>f.Scope==scope);
                    var fact=Ui.Row(Ui.T(ReviewScopeText(scope),13,Ui.Muted),Ui.T(n.ToString(),14,Ui.Ink,true).Space(7));
                    facts.Children.Add(fact.Space(0,2,24,4));
                }
                int excluded=scan.Files.Count(f=>!String.IsNullOrEmpty(f.Skip));
                if(excluded>0)facts.Children.Add(Ui.T(excluded+" 项已跳过",12,Ui.Warning).Space(0,2,0,4));
                if(scan.Unchecked.Count>0)facts.Children.Add(Ui.T("另有 "+scan.Unchecked.Count+" 个索引条目未检查",12,Ui.Warning).Space(10,2,0,4));
                layout.Children.Add(facts);
            }
            string hint=!ready?(ReadingGit?"正在读取本机分支和差异…":scan==null?"未读取到项目改动。":scan.Error):
                scan.Files.Count==0?(scan.Unchecked.Count==0?"当前没有 Git 改动。保存代码后可以刷新。":"未发现可列出的改动。未检查的工作树条目或子模块请在 Git 中另行核对。"):
                !C.Enabled().Any(a=>a.CanReview&&a.Configured())?"可以先查看本地差异。配置一位有复核权限的助手，即可开始独立审查。":
                "先在本机选择文件和片段，确认发送后才会调用助手。";
            layout.Children.Add(Ui.T(hint,13,Ui.Muted,false,true).Space(0,6,0,14));
            var actions=new WrapPanel();
            if(ready&&scan.Files.Count>0){
                var start=Named(Ui.LabelBtn("\uE9D5","检查当前改动",OpenGitReview,Ui.Accent,Ui.White).Padded(17,10),"CheckChanges","检查当前改动");
                actions.Children.Add(start.Space(0,0,8,4));
            }else if(!ReadingGit){
                if(!ready)actions.Children.Add(Ui.Btn("查看文件",OpenProjectFiles,Ui.Light,Ui.Blue).Space(0,0,8,4));
                else actions.Children.Add(Ui.LabelBtn("\uE72C","刷新",LoadProjectGit,Ui.Light,Ui.Blue).Space(0,0,8,4));
            }
            var last=C.State.Reviews.OrderByDescending(r=>r.At).FirstOrDefault();
            if(last!=null)actions.Children.Add(Named(Ui.Btn("继续上次审查",()=>OpenReport(last),"",Ui.Blue),"ContinueReview","继续上次审查").Space(0,0,8,4));
            if(ready&&scan.Files.Count>0&&!C.Enabled().Any(a=>a.CanReview&&a.Configured())&&!C.AnyBusy)
                actions.Children.Add(Ui.Btn("添加复核者",()=>EditAgent(null),"",Ui.Blue));
            layout.Children.Add(actions);
            return layout.Space(2,2,2,16);
        }

        internal sealed class OverviewAction {
            internal int Priority;
            internal long At;
            internal string Title,Source,Reason,Next;
            internal bool CanWrite;
            internal Action Open;
        }
        internal List<OverviewAction> OverviewActions(){
            var items=new List<OverviewAction>();
            foreach(var room in C.State.Rooms){
                var task=C.State.ProjectTasks.FirstOrDefault(t=>t.RoomId==room.Id);
                foreach(var message in room.Messages.Where(m=>m.Proposal!=null&&(m.Proposal.Status=="pending"||m.Proposal.Status=="incomplete"))){
                    var p=message.Proposal;string block=C.ProposalBlock(p,room);
                    bool final=p.FinalNeed>0&&!p.FinalReady;
                    bool finalRejected=final&&room.Messages.Any(m=>m.Kind=="review"&&m.Request==message.Request&&
                        p.FinalIds.Contains(m.Sender)&&Util.ReviewVerdict(m.Text)=="reject");
                    bool pending=p.Status=="incomplete"||p.Reviewed<p.Need;
                    bool ready=!pending&&block.Length==0&&p.Need>0&&p.Reviewed==p.Need&&p.Parts().All(part=>part.Diff!=null&&!part.Diff.Clipped);
                    bool validation=!final&&!pending&&block!=""&&C.State.CandidateStrict&&block==C.CandidateBlock(p);
                    string reason=final?(finalRejected?"终审异议":p.FinalDone.Count>p.FinalPass?"终审未明确通过":"等待终审"):
                        pending?"复核未完成":validation?(block.Contains("过期")?"验证已过期":p.Candidate==null?"待验证":"验证未通过"):
                        block.Length>0?"需重新复核":p.Rejected>0?"有反对意见":"待确认提议";
                    bool linked=task!=null&&C.TaskProposal(task)==message;
                    if(linked&&C.RoomState(room).Running!=null)continue;
                    string subtitle=linked?"第 "+p.Version+" 版":room.Title;
                    if(p.Candidate!=null)subtitle+="   ·   写入前验证   "+CandidateResultLabel(p);
                    items.Add(new OverviewAction{Priority=final?0:ready?1:2,At=message.At,Source=subtitle,Reason=reason,
                        Title=linked?task.Title:String.IsNullOrEmpty(p.Summary)?p.Label():p.Summary,CanWrite=ready,
                        Next=linked?"查看成果":pending?"查看进度":validation?"核对验证":"核对提议",
                        Open=()=>{if(linked){ShowTask(task);return;}SwitchRoom(room.Id);if(pending)JumpTo(message);else if(validation)OpenCandidate(message);else Review(message);}});
                }
            }
            // Collapse repeated coverage reminders for the same selection, never an open objection.
            var covered=new HashSet<string>();
            foreach(var report in C.State.Reviews.OrderByDescending(x=>x.At)){
                if(report.Status=="running")continue;
                int open=report.Issues.Count(i=>!i.Handled);
                string key=report.RoomId+"|"+report.Scope+"|"+String.Join("\n",report.Files.Select(f=>f.Path+" "+f.FirstRow+"–"+f.LastRow).OrderBy(s=>s));
                if(!covered.Add(key)&&open==0)continue;
                bool stale=report.Stale||(ProjectScan!=null&&C.ReviewChanges(report,ProjectScan)!="");
                bool objection=report.Latest().Any(t=>t.Final&&t.Verdict=="reject")&&open>0;
                if(!stale&&open==0&&report.Status=="complete")continue;
                items.Add(new OverviewAction{Priority=objection?0:stale?3:2,At=report.At,Source=RoomTitle(report.RoomId),
                    Reason=stale?"需重新审查":objection?"终审异议":open>0?open+" 个待处理问题":report.Heading(),
                    Title=ReportTitle(report),Next="查看报告",Open=()=>OpenReport(report)});
            }
            return items.OrderBy(i=>i.Priority).ThenByDescending(i=>i.At).ToList();
        }
        static string ReportTitle(ReviewReport report){
            var file=report.Files.FirstOrDefault();
            return ReviewScopeText(report.Scope)+"  ·  "+(file==null?"Git 改动":Path.GetFileName(file.Path)+(report.Files.Count>1?" 等 "+report.Files.Count+" 个文件":""));
        }
        FrameworkElement InboxPanel(){
            var list=OverviewActions();var body=Ui.Col();
            var filters=Ui.Row();
            int ready=list.Count(x=>x.CanWrite);
            string[] names={"全部 "+list.Count,"待复核 "+(list.Count-ready),"可确认写入 "+ready};
            for(int i=0;i<3;i++){
                int id=i;bool selected=overviewFilter==i;
                filters.Children.Add(Named(Ui.Btn(names[i],()=>{overviewFilter=id;actionLimit=8;DrawOverview();},
                    selected?Ui.Light:"",selected?Ui.Blue:Ui.Muted).Padded(8,4),"OverviewFilter"+i,names[i]).Space(3));
            }
            body.Children.Add(PanelHeading("待我处理","",filters).Space(0,0,0,6));
            var rows=list.Where(x=>overviewFilter==0||(overviewFilter==2)==x.CanWrite).ToList();
            if(rows.Count==0)body.Children.Add(Ui.T(overviewFilter==2?"还没有复核完成、等待你确认的提议。":overviewFilter==1?"目前没有需要补充复核的改动。":"目前没有待办。新的审查问题和待确认提议会出现在这里。",13,Ui.Muted,false,true).Space(2,10,2,12));
            foreach(var item in rows.Take(actionLimit)){
                var row=Ui.G("a,*,a");
                row.Put(TagLabel(item.Reason,item.Priority==0?Ui.Red:item.CanWrite?Ui.Blue:Ui.Warning,Ui.Light));
                row.Put(Ui.Col(Ui.T(Util.Compact(item.Title,110),14,Ui.Ink,true),Ui.T(item.Source+"   ·   "+LocalStamp(item.At),12,Ui.Muted).Space(0,4)).Space(12,0,8),1);
                row.Put(Ui.T(item.Next+"  ›",13,Ui.Blue,true),2);
                body.Children.Add(Ui.HRule());body.Children.Add(ItemButton(row,item.Open,item.Reason+" · "+item.Title+" · "+item.Source+" · "+item.Next));
            }
            if(rows.Count>actionLimit)body.Children.Add(Ui.Btn("显示更多待办",()=>{actionLimit+=10;DrawOverview();},"",Ui.Blue));
            return SectionPanel(body);
        }
        FrameworkElement RunningPanel(){
            var running=C.State.Rooms.Where(r=>C.RoomState(r).Running!=null).ToList();
            var body=Ui.Col(PanelHeading("正在运行",running.Count>0?running.Count+" 个群聊":""));
            if(running.Count==0)body.Children.Add(Ui.T("当前没有运行中的任务。",13,Ui.Muted).Space(2,9,0,9));
            foreach(var room in running){
                var rt=C.RoomState(room);var source=rt.Running;
                var report=C.State.Reviews.FirstOrDefault(x=>x.RoomId==room.Id&&x.Status=="running");
                var row=Ui.G("*,a,a");
                var task=Ui.Col(Ui.T(room.Title,14,Ui.Ink,true),Ui.T(source.IsCancellationRequested?"正在停止…":String.IsNullOrEmpty(rt.Progress)?"正在准备…":rt.Progress,12,Ui.Muted).Space(0,4));
                row.Put(ItemButton(task,()=>{if(report!=null)OpenReport(report);else SwitchRoom(room.Id);},"查看 "+room.Title+" 的进度"));
                var time=row.Put(Ui.T("",12,Ui.Muted).Space(6,0,12),1);
                if(rt.StartTime!=DateTime.MinValue)pageClocks[time]=rt.StartTime;
                var stop=Ui.Btn("停止",()=>{if(rt.Running==source)source.Cancel();DrawOverview();},"",Ui.Red,Ui.Line);
                stop.IsEnabled=!source.IsCancellationRequested;row.Put(stop,2);
                body.Children.Add(Ui.HRule());body.Children.Add(row);
            }
            return SectionPanel(body);
        }
        FrameworkElement HistoryPanel(){
            var history=new List<Tuple<long,string,string,string,Action>>();
            foreach(var r in C.State.Reviews.Where(r=>r.Status!="running")){
                string detail=String.Join("、",r.Latest().Select(x=>x.Name))+"   ·   "+RoomTitle(r.RoomId);
                if(r.Milliseconds>0)detail+="   ·   "+Elapsed(r.Milliseconds);
                history.Add(Tuple.Create(r.At,ReportTitle(r),detail,r.Heading()+" · "+r.Issues.Count+" 个问题",(Action)(()=>OpenReport(r))));
            }
            foreach(var room in C.State.Rooms){
                var task=C.State.ProjectTasks.FirstOrDefault(t=>t.RoomId==room.Id);
                foreach(var m in room.Messages.Where(x=>x.Test!=null||x.Discussion!=null||x.Proposal!=null||x.Mode=="任务").Reverse().Take(historyLimit+1)){
                    if(m.Discussion!=null&&m.Discussion.Outcome=="running")continue;
                    if(m.Proposal!=null&&new[]{"pending","incomplete","superseded"}.Contains(m.Proposal.Status))continue;
                    bool linked=task!=null&&m.Proposal!=null&&C.TaskProposal(task)==m;
                    var result=m.Test!=null?"写后测试 · "+m.Test.ResultLabel():m.Discussion!=null?m.Discussion.Summary():m.Proposal!=null?PlanStatus(m.Proposal,room):"历史答复";
                    string title=linked?task.Title:m.Test!=null?m.Test.Command:m.Proposal!=null?m.Proposal.Label():m.Discussion!=null?"自主讨论":m.Quote;
                    string detail=room.Title+(String.IsNullOrEmpty(m.Name)?"":"   ·   "+m.Name)+(m.Test!=null?"   ·   "+Elapsed(m.Test.Milliseconds):"");
                    if(linked)detail="第 "+m.Proposal.Version+" 版   ·   "+m.Proposal.Label();
                    if(m.Proposal!=null&&m.Proposal.Candidate!=null)detail+="   ·   写入前验证   "+CandidateResultLabel(m.Proposal);
                    history.Add(Tuple.Create(m.At,title,detail,Util.Compact(result,22),(Action)(()=>{if(linked){ShowTask(task);return;}SwitchRoom(room.Id);if(m.Proposal!=null)Review(m);else JumpTo(m);})));
                }
            }
            var body=Ui.Col(PanelHeading("最近完成","本项目的本机记录"));
            if(history.Count==0)body.Children.Add(Ui.T("还没有审查、提议或任务记录。",13,Ui.Muted).Space(2,9,0,9));
            foreach(var item in history.OrderByDescending(x=>x.Item1).Take(historyLimit)){
                var line=Ui.G("*,0.72*,a");
                line.Put(Ui.Col(Ui.T(Util.Compact(item.Item2,90),14,Ui.Ink,true),Ui.T(item.Item3,12,Ui.Muted).Space(0,4)).Space(0,0,10));
                line.Put(Ui.T(item.Item4,12,Ui.Muted).Space(0,0,8),1);
                line.Put(Ui.T(LocalStamp(item.Item1),12,Ui.Muted),2);
                body.Children.Add(Ui.HRule());body.Children.Add(ItemButton(line,item.Item5,item.Item2+" · "+item.Item3+" · "+item.Item4));
            }
            if(history.Count>historyLimit)body.Children.Add(Ui.Btn("查看更多记录",()=>{historyLimit+=12;DrawOverview();},"",Ui.Blue));
            return SectionPanel(body);
        }
        void DrawOverview(){
            if(CurrentPage!="overview")return;
            double offset=overviewScroll==null?0:overviewScroll.VerticalOffset;pageClocks.Clear();
            var view=Ui.G("*","a,*");view.Put(OverviewTop());
            var content=Ui.Col(SummaryHeader(),InboxPanel(),RunningPanel(),HistoryPanel());
            overviewScroll=view.Put(Ui.Scroll(content.Space(22,18,20,8)),0,1);
            ProjectPage.Child=view;overviewScroll.ScrollToVerticalOffset(offset);
            UpdatePageProgress();
        }
    }
}
