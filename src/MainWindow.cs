using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Text.RegularExpressions;
using System.Windows.Automation;
using Forms=System.Windows.Forms;

namespace PairDesk {
    public partial class MainWindow:Window {
        internal readonly Controller C;
        internal Grid Root,MainArea,Side,Tray,Head,Composer;
        internal TextBox Input;
        internal StackPanel RoomList,Roster,Feed,ChipList,FileItems,TrayTabs;
        internal ScrollViewer FeedScroll;
        internal Border BusyBox,ToastBox;
        internal TextBlock LiveText;
        internal Border LiveBox;
        internal TextBlock HeaderTitle,Presence,Activity,SidebarTitle,InputHint,Subhead,FooterHint;
        internal Button AddGroup,SendButton,PanelToggle,ModeButton,LevelButton,Audience,AttachButton,PlusAgent,ScrollBottom;
        internal Button DiscussionOptions,DiscussionEntry;
        internal readonly DispatcherTimer Timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(850)};
        DispatcherTimer toastTimer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(4)};
        DispatcherTimer draftTimer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(580)};
        internal bool LoadedProject,Switching,ShowRight,Compact,UpdatingDraft,CloseAfterStop;
        internal int Tab,PageLimit=65;
        internal string FileTerm="";
        internal Popup Suggestions;
        internal List<string> Candidates=new List<string>();
        int candidateIndex,atStart=-1;
        bool handlingMention=false;
        internal HashSet<string> Expanded=new HashSet<string>();
        internal HashSet<string> ExpandedMessages=new HashSet<string>();
        long tick;
        public MainWindow(Controller c) {
            C=c;ShowRight=C.Settings.ShowPanel;Ui.SetAppearance(C.Settings.DarkMode);
            Title="PairDesk · 项目与任务";
            FontFamily=Ui.MainFont;FontSize=14;Foreground=Ui.B(Ui.Ink);Background=Ui.B(Ui.White);
            Width=Math.Min(1480,SystemParameters.WorkArea.Width*.93);Height=Math.Min(930,SystemParameters.WorkArea.Height*.92);
            MinWidth=Math.Min(850,SystemParameters.WorkArea.Width); MinHeight=Math.Min(600,SystemParameters.WorkArea.Height);
            WindowStartupLocation=WindowStartupLocation.CenterScreen;
            WindowStyle=WindowStyle.None;ResizeMode=ResizeMode.CanResize;
            WindowChrome.SetWindowChrome(this,new WindowChrome{CaptionHeight=0,ResizeBorderThickness=new Thickness(6),CornerRadius=new CornerRadius(0),GlassFrameThickness=new Thickness(0),UseAeroCaptionButtons=false});
            UseLayoutRounding=true;TextOptions.SetTextFormattingMode(this,TextFormattingMode.Display);
            Root=Ui.G("246,*,326","a,*");Content=Ui.Box(Root,Ui.White,0,null,Ui.Line);
            BuildChrome();BuildSidebar();BuildConversation();BuildTray();BuildProjectPages();BuildProjectRail();
            ToastBox=Root.Put(Ui.Box(Ui.T("",13,Ui.OnAccent,false,true),Ui.Accent,10,Ui.M(16,11,16,11)),0,0,3,2);
            ToastBox.HorizontalAlignment=HorizontalAlignment.Center;ToastBox.VerticalAlignment=VerticalAlignment.Top;
            ToastBox.Margin=Ui.M(25,120,25,0);ToastBox.MaxWidth=630;ToastBox.Visibility=Visibility.Collapsed;Panel.SetZIndex(ToastBox,12);
            ToastBox.MouseLeftButtonDown+=(s,e)=>ToastBox.Visibility=Visibility.Collapsed;
            toastTimer.Tick+=(s,e)=>{toastTimer.Stop();ToastBox.Visibility=Visibility.Collapsed;};
            draftTimer.Tick+=(s,e)=>{draftTimer.Stop();if(LoadedProject&&!Switching)C.Save();};
            C.Updated+=()=>RefreshAll(true);
            C.BackgroundChanged+=()=>{if(LoadedProject){DrawRooms();DrawRecipients();SendState();ProjectUpdated();}};
            C.PreviewChanged+=()=>{if(ChatVisible)DrawLiveText();else UpdatePageProgress();};
            C.ProgressChanged+=()=>{DrawProgress();DrawRooms();DrawRoster();if(ChatVisible)DrawMessages(true);if(Tab==2)DrawTrayContent();ProjectUpdated();};
            Timer.Tick+=async(s,e)=>{tick++;DrawProgress();UpdatePageProgress();if(tick%5==0&&LoadedProject&&!Switching&&!C.Scanning)await Rescan(false);};
            SizeChanged+=(s,e)=>{ArrangePanels();if(CurrentPage=="task"&&shortTask!=(ActualHeight<680))DrawTask();};
            StateChanged+=(s,e)=>{Root.Margin=WindowState==WindowState.Maximized?new Thickness(6):new Thickness(0);};
            PreviewKeyDown+=Keys;
            Closing+=(s,e)=>{
                if(C.AnyBusy){e.Cancel=true;if(MessageBox.Show(this,"还有 "+C.ActiveCount+" 项工作正在运行。要全部停止并退出吗？已发出的请求可能计费，重新打开时不会自动重发。","关闭 PairDesk",MessageBoxButton.YesNo,MessageBoxImage.Question)==MessageBoxResult.Yes){CloseAfterStop=true;C.StopAll();if(!C.AnyBusy)Dispatcher.BeginInvoke(new Action(Close));}return;}
                try{Timer.Stop();draftTimer.Stop();CancelProjectRead();CancelTaskPreview();if(LoadedProject){RememberDraft();C.Save();C.SaveSettings();}}catch(Exception ex){Ui.Warn(Util.Message(ex));}
            };
            ArrangePanels();
        }
        void BuildChrome(){
            var title=Ui.G("*,a,a,a,a");title.Height=46;
            title.Background=Ui.B(Ui.Paper);
            var brand=Ui.Row(Ui.Mark(26),Ui.T("PairDesk",15,Ui.Blue,true).Space(8));
            CompactMenu=Named(Ui.Icon("\uE700","打开项目菜单",NavigationMenu,Ui.Ink,16),"ProjectMenu","打开项目菜单");
            var route=Ui.G("a,a,*");
            route.Put(CompactMenu);route.Put(brand.Space(4),1);
            RouteLabel=route.Put(Ui.T("",13,Ui.Muted).Space(22,0,12),2);
            title.Put(route.Space(14));
            var actions=Ui.Row();
            var theme=Named(Ui.Icon("\uE706","切换深浅主题",ToggleTheme,Ui.Muted,15),"ToggleTheme","切换深浅主题");
            actions.Children.Add(theme);title.Put(actions.Space(0,0,12),1);
            title.MouseLeftButtonDown+=(s,e)=>{if(actions.IsMouseOver||CompactMenu.IsMouseOver||e.Handled)return;if(e.ClickCount==2)ToggleMaximize();else if(e.ButtonState==MouseButtonState.Pressed)DragMove();};
            Action<string,string,Action,int> add=(g,t,fn,col)=>{
                var btn=Ui.Icon(g,t,fn,Ui.Muted,11.5);btn.Width=44;btn.Height=34;
                title.Put(btn,col);
            };
            add("\uE921","最小化",()=>WindowState=WindowState.Minimized,2);
            add("\uE922","最大化或还原",ToggleMaximize,3);
            add("\uE8BB","关闭",Close,4);Root.Put(title,0,0,3);
        }
        void ToggleMaximize(){WindowState=WindowState==WindowState.Maximized?WindowState.Normal:WindowState.Maximized;}
        void BuildSidebar() {
            Side=Root.Put(Ui.G(),0,1);
            ChatRail=Side.Put(Ui.G("*","a,a,a,*,a,a,a"));
            Side.Background=Ui.B(Ui.Nav);
            var top=Ui.G("a,*,a");top.Put(Ui.Mark(38));var labels=Ui.Col();
            SidebarTitle=Ui.T("PairDesk",15,Ui.Ink,true);Presence=Ui.T("历史会话",11.5,Ui.Muted);
            labels.Children.Add(SidebarTitle);labels.Children.Add(Ui.Row(Ui.Dot(Ui.Ink,6),Presence.Space(6)).Space(0,3));
            top.Put(labels.Space(10),1);top.Put(Named(Ui.Icon("\uE712","项目菜单",()=>ProjectMenu(false),Ui.Muted,16),"ChatTools","项目菜单"),2);
            labels.Cursor=Cursors.Hand;labels.ToolTip="切换工作区";labels.MouseLeftButtonUp+=(s,e)=>WorkspaceChooser();
            ChatRail.Put(top.Space(17,23,13,19));
            AddGroup=Ui.LabelBtn("\uE710","新建群聊",()=>GroupDialog(null),Ui.Accent,Ui.OnAccent,Ui.Edge);
            OverviewButton=Ui.LabelBtn("\uE80F","项目总览",ShowOverview,"",Ui.Ink);
            OverviewButton.Name="LegacyOverview";OverviewButton.Height=38;OverviewButton.HorizontalContentAlignment=HorizontalAlignment.Left;
            AddGroup.Height=37;ChatRail.Put(Ui.Col(OverviewButton.Space(0,0,0,8),AddGroup).Space(14,0,14,16),0,1);
            var strip=Ui.G("*,a");strip.Put(Ui.T("我的群聊",12,Ui.Muted,true));strip.Put(Ui.Icon("\uE721","查找群聊或消息",SearchMessages,Ui.Muted,14),1);
            ChatRail.Put(strip.Space(21,0,13,3),0,2);
            RoomList=Ui.Col();ChatRail.Put(Ui.Scroll(RoomList.Space(11,0,10,7)),0,3);
            var members=Ui.G("*,a,a");members.Put(Ui.T("助手",12,Ui.Muted,true));
            members.Put(Named(Ui.Btn("管理助手",()=>{if(C.AnyBusy){Notify("请等所有群的任务结束后再修改助手设置。");return;}ManageAgents();},"",Ui.Muted).Padded(6,4),"ManageModels","管理助手"),1);
            PlusAgent=members.Put(Ui.Icon("\uE710","添加 API 助手",()=>EditAgent(null),Ui.Muted,15),2);
            ChatRail.Put(new Border{BorderThickness=Ui.M(0,1),BorderBrush=Ui.B(Ui.Line),Child=members.Space(7,11,0,3)}.Space(14,0,13),0,4);
            Roster=Ui.Col();var sc=Ui.Scroll(Roster.Space(12,0,9,11));sc.MaxHeight=235;ChatRail.Put(sc,0,5);
            ChatRail.Put(Ui.LabelBtn("\uE72B","返回项目与任务",()=>ShowHome(C.State.DiscussOnly),"",Ui.Muted).Space(12,6,12,10),0,6);
        }
        void BuildConversation(){
            MainArea=Root.Put(Ui.G("*","a,*,a"),1,1);
            MainArea.Background=Ui.B(Ui.Surface);
            Head=Ui.G("*,a,a,a,a");Head.Height=73;
            var intro=Ui.G("a,*");
            var headingIcon=Ui.Box(Ui.Glyph("\uE716",19,Ui.Blue),Ui.Light,12,Ui.M(11,11,11,11)).Space(0,0,12);
            headingIcon.VerticalAlignment=VerticalAlignment.Center;intro.Put(headingIcon);
            var texts=Ui.Col();
            HeaderTitle=Ui.T("开发群",18,Ui.Ink,true);
            Subhead=Ui.T("选择项目，开始群聊",11.5,Ui.Muted).Space(0,4);texts.Children.Add(HeaderTitle);texts.Children.Add(Subhead);
            texts.VerticalAlignment=VerticalAlignment.Center;intro.Put(texts,1);
            Head.Put(intro.Space(22,0,6));
            DiscussionEntry=Head.Put(Ui.LabelBtn("\uE8F2","讨论",ConfigureDiscussion,"",Ui.Blue).Padded(8,6).Space(0,0,4),1);
            DiscussionEntry.ToolTip="历史会话中的自主讨论";
            Head.Put(Ui.Icon("\uE721","搜索当前聊天  Ctrl+K",SearchMessages),2);
            Head.Put(Ui.Icon("\uE902","群聊设置",()=>{if(LoadedProject)GroupDialog(C.Active);}).Space(4,0,5),3);
            PanelToggle=Head.Put(Ui.LabelBtn("\uE8B7","工作区",ToggleWorkspace,Ui.Light,Ui.Blue).Space(4,0,18),4);
            PanelToggle.VerticalAlignment=VerticalAlignment.Center;
            MainArea.Put(new Border{Background=Ui.B(Ui.White),Child=Head,BorderThickness=Ui.M(0,0,0,1),BorderBrush=Ui.B(Ui.Line)});
            var area=MainArea.Put(Ui.G(),0,1);
            Feed=Ui.Col();FeedScroll=Ui.Scroll(Feed.Space(23,11,16,15));area.Put(FeedScroll);
            ScrollBottom=area.Put(Ui.LabelBtn("\uE74B","回到最新",()=>FeedScroll.ScrollToEnd(),Ui.White,Ui.Blue,Ui.Line));
            ScrollBottom.VerticalAlignment=VerticalAlignment.Bottom;ScrollBottom.HorizontalAlignment=HorizontalAlignment.Center;
            ScrollBottom.Margin=Ui.M(0,0,0,12);ScrollBottom.Visibility=Visibility.Collapsed;
            FeedScroll.ScrollChanged+=(s,e)=>ScrollBottom.Visibility=FeedScroll.ScrollableHeight-FeedScroll.VerticalOffset>200?Visibility.Visible:Visibility.Collapsed;
            var foot=Ui.Col();MainArea.Put(foot.Space(22,0,22,14),0,2);
            LiveText=Ui.T("",14,Ui.Ink,false,true);
            var liveScroll=Ui.Scroll(LiveText);liveScroll.MaxHeight=124;
            LiveBox=Ui.Box(liveScroll,Ui.White,12,Ui.M(13,10,13,10),Ui.Line);
            LiveBox.Visibility=Visibility.Collapsed;foot.Children.Add(LiveBox.Space(0,0,0,5));
            Activity=Ui.T("",12,Ui.Blue,true,true);
            Activity.MaxWidth=520;
            BusyBox=Ui.Box(Ui.Row(Ui.Dot(Ui.Ink,7),Activity.Space(8)),Ui.Light,9,Ui.M(12,8,12,8)).Space(0,2,0,8);
            BusyBox.Visibility=Visibility.Collapsed;foot.Children.Add(BusyBox);
            Composer=Ui.G("*","a,a,a");var border=Ui.Box(Composer,Ui.White,15,Ui.M(11,7,11,10),Ui.Line);foot.Children.Add(border);
            ChipList=Ui.Col();Composer.Put(ChipList);
            Input=Ui.Field("",true);Input.FontSize=C.Settings.Size;Input.BorderThickness=new Thickness(0);Input.MinHeight=58;Input.MaxHeight=146;
            Input.Padding=Ui.M(6,8,6,7);Input.MaxLength=8000;Input.AcceptsTab=false;Input.VerticalScrollBarVisibility=ScrollBarVisibility.Auto;
            var ph=Ui.G();ph.Put(Input);
            InputHint=ph.Put(Ui.T("发消息，输入 @ 指定助手…",C.Settings.Size,Ui.Faint).Space(8,8,8));
            InputHint.IsHitTestVisible=false;InputHint.VerticalAlignment=VerticalAlignment.Top;
            Composer.Put(ph,0,1);
            Input.GotKeyboardFocus+=(s,e)=>border.BorderBrush=Ui.B(Ui.Edge);
            Input.LostKeyboardFocus+=(s,e)=>border.BorderBrush=Ui.B(Ui.Line);
            Input.TextChanged+=(s,e)=>{
                InputHint.Visibility=Input.Text.Length==0?Visibility.Visible:Visibility.Hidden;
                if(!UpdatingDraft&&LoadedProject&&!Switching){
                    RememberDraft();draftTimer.Stop();draftTimer.Start();DrawRecipients();
                    if(!handlingMention)Dispatcher.BeginInvoke(DispatcherPriority.Input,new Action(ShowMentions));
                }
                SendState();
            };
            Input.PreviewKeyDown+=(s,e)=>{
                if(!ChatVisible)return;
                if(Suggestions!=null&&Suggestions.IsOpen&&Candidates.Count>0){
                    if(e.Key==Key.Escape){e.Handled=true;Suggestions.IsOpen=false;return;}
                    if(e.Key==Key.Enter||e.Key==Key.Tab){e.Handled=true;PickMention(Candidates[candidateIndex]);return;}
                    if(e.Key==Key.Down||e.Key==Key.Up){e.Handled=true;candidateIndex=(candidateIndex+Candidates.Count+(e.Key==Key.Up?-1:1))%Candidates.Count;DrawSuggestions();return;}
                }
                if(e.Key==Key.Enter&&(Keyboard.Modifiers&ModifierKeys.Shift)==0&&(C.Settings.EnterSend||(Keyboard.Modifiers&ModifierKeys.Control)!=0)){
                    e.Handled=true;if(!C.Busy)Post();
                }
            };
            DiscussionOptions=Ui.Btn("",ConfigureDiscussion,Ui.Surface,Ui.Blue,"","设置轮数和调用预算").Padded(10,5);
            DiscussionOptions.HorizontalContentAlignment=HorizontalAlignment.Stretch;
            DiscussionOptions.Visibility=Visibility.Collapsed;
            var tools=Ui.G("a,a,a,a,a,a,*,a,a");
            AttachButton=tools.Put(Ui.Icon("\uE723","选择本地项目文件",Attach).Space(0,0,1));
            tools.Put(Ui.Icon("\uE910","提及成员",()=>Mention(Audience)),1);
            tools.Put(new Border{Width=1,Height=17,Background=Ui.B(Ui.Line)}.Space(6,0,6),2);
            ModeButton=tools.Put(Ui.Btn("",ChooseMode).Padded(8,6),3);
            LevelButton=tools.Put(Ui.Btn("",ChooseLevel).Padded(8,6),4);
            ModelsButton=tools.Put(Named(Ui.Btn("模型",PickRoomModel,"",Ui.Blue).Padded(7,6),"ChooseModels","选择模型型号"),5);
            Audience=tools.Put(Ui.Btn("",()=>Mention(Audience)).Padded(5,6).Space(2,0,4),6);
            tools.Put(Ui.Icon("\uE890","发送预览 · 查看收件人、用量上限和材料",DeliveryPreview).Space(0,0,4),7);
            Audience.HorizontalAlignment=HorizontalAlignment.Right;
            SendButton=tools.Put(Ui.Btn("",Post,Ui.Accent,Ui.White).Padded(12,7),8);
            SendButton.Height=36;SendButton.MinWidth=40;
            Composer.Put(tools,0,2);
            FooterHint=Ui.T("",11,Ui.Muted).Space(3,8,3);FooterHint.HorizontalAlignment=HorizontalAlignment.Center;
            foot.Children.Add(FooterHint);SendState();
        }
        internal void ShowMentions() {
            if(!LoadedProject||!ChatVisible||!Input.IsKeyboardFocused||handlingMention||Input.SelectionLength>0){if(Suggestions!=null)Suggestions.IsOpen=false;return;}
            string prefix=Input.Text.Substring(0,Math.Min(Input.CaretIndex,Input.Text.Length));
            var m=Regex.Match(prefix,@"(?<![A-Za-z0-9_.-])@([\p{L}\p{N}_-]*)$");
            if(!m.Success||Regex.IsMatch(prefix,@"(?s)(?:\x60{3}|~~~)[^\n]*\n(?:(?!\x60{3}|~~~).)*$")){
                if(Suggestions!=null)Suggestions.IsOpen=false;return;
            }
            var term=m.Groups[1].Value;
            Candidates=C.Members().Select(a=>a.Name).Concat(new[]{"所有人"}).Where(n=>n.StartsWith(term,StringComparison.OrdinalIgnoreCase)).ToList();
            if(Candidates.Count==0){if(Suggestions!=null)Suggestions.IsOpen=false;return;}
            atStart=m.Index;candidateIndex=0;DrawSuggestions();
        }
        void PickMention(string name) {
            if(Suggestions!=null)Suggestions.IsOpen=false;
            int end=Input.CaretIndex;
            if(atStart<0||atStart>end||end>Input.Text.Length)return;
            handlingMention=true;
            try{
                string insert="@"+name+" ";
                Input.Text=Input.Text.Remove(atStart,end-atStart).Insert(atStart,insert);
                Input.Focus();Input.CaretIndex=atStart+insert.Length;
            }finally{handlingMention=false;atStart=-1;}
        }
        void DrawSuggestions(){
            if(Suggestions==null)Suggestions=new Popup{PlacementTarget=Input,Placement=PlacementMode.Top,AllowsTransparency=true,StaysOpen=false,VerticalOffset=-4};
            var body=Ui.Col();body.Width=230;
            for(int i=0;i<Candidates.Count;i++){
                string candidate=Candidates[i];var a=C.Members().FirstOrDefault(x=>x.Name==candidate);
                var row=Ui.G("a,*,a");row.Put(a==null?(FrameworkElement)Ui.Glyph("\uE716",17,Ui.Blue):Ui.Avatar(a.Name,a.Color,24));
                row.Put(Ui.T(candidate,13,Ui.Ink,true).Space(8,0,5),1);
                row.Put(Ui.T(a==null?"全群":a.Cli?"CLI":"API",11,Ui.Muted),2);
                var button=Ui.Btn(row,()=>PickMention(candidate),i==candidateIndex?Ui.Light:"").Padded(9,6);
                button.Focusable=false;button.HorizontalContentAlignment=HorizontalAlignment.Stretch;
                body.Children.Add(button);
            }
            Suggestions.Child=Ui.Box(body,Ui.White,11,new Thickness(5),Ui.Edge);
            Suggestions.IsOpen=true;
        }
        internal async Task Start(string preferred){
            if(Directory.Exists(preferred))await SwitchProject(preferred);
            else EmptyProject();
            Timer.Start();
            if(C.Settings.CheckUpdates&&LoadedProject)await CheckVersion(false);
        }
        void DrawLiveText(){
            LiveBox.Visibility=C.Preview==""?Visibility.Collapsed:Visibility.Visible;
            string text=C.Preview;
            int start=Math.Max(0,text.Length-1400);
            if(start>0&&Char.IsLowSurrogate(text[start]))start++;
            LiveText.Text=(start==0?"":"…")+text.Substring(start);
            ((ScrollViewer)LiveBox.Child).ScrollToEnd();
        }
        void EmptyProject(){
            Feed.Children.Clear();
            var p=Ui.Col(Ui.Mark(67),Ui.T("选择一个项目，开始协作",21,Ui.Ink,true).Space(0,17,0,16),Ui.Primary("选择工作区",SelectFolder));
            p.HorizontalAlignment=HorizontalAlignment.Center;Feed.Children.Add(p.Space(0,70));SendState();
        }
        internal async Task SwitchProject(string path){
            if(Switching||C.AnyBusy)return;
            try{
                if(LoadedProject){RememberDraft();C.Save();}
                CancelTaskPreview();Switching=true;CancelProjectRead();HeaderTitle.Text="正在读取项目…";SendState();
                await C.Open(path);LoadedProject=true;PageLimit=65;FileTerm="";Expanded.Clear();Tab=0;
                Switching=false;UpdatingDraft=true;Input.Text=C.Active.Draft;UpdatingDraft=false;
                ResetProjectPage();RefreshAll(true);DrawTray();RestoreProjectPage();
                await Dispatcher.InvokeAsync(()=>FeedScroll.ScrollToEnd(),DispatcherPriority.ContextIdle);
            }catch(Exception ex){Switching=false;if(!LoadedProject)EmptyProject();else RefreshAll(false);Notify(Util.Message(ex));}
        }
        internal void WorkspaceChooser(){
            if(C.AnyBusy||Switching||C.Scanning){Notify("请等所有群完成再切换工作区。");return;}
            var d=new Sheet(this,"切换工作区",590,550);
            d.Body.Children.Add(Ui.T("每个工作区使用独立的群聊与改动记录。选择文件夹不会向模型发送内容。",13,Ui.Muted,false,true).Space(0,0,0,14));
            var free=Ui.LabelBtn("\uE8F2","自由聊天 · 不绑定文件夹",()=>{
                string p=Path.Combine(C.Store.Folder,"ChatOnly");Directory.CreateDirectory(p);d.Close();freeChatRequested=true;OpenFolder(p);
            },Ui.Light,Ui.Blue);free.HorizontalContentAlignment=HorizontalAlignment.Left;
            d.Body.Children.Add(free.Space(0,0,0,15));
            d.Body.Children.Add(Ui.T("最近打开",12,Ui.Muted,true).Space(0,2,0,9));
            foreach(var item in C.Settings.Recent.ToList()){
                string folder=item;bool present=Directory.Exists(folder);
                var row=Ui.G("a,*,a");row.Put(Ui.Glyph("\uE8B7",17,Ui.Blue));
                row.Put(Ui.Col(Ui.T(Path.GetFileName(folder),13.5,Ui.Ink,true),Ui.T(folder,11.5,Ui.Muted,false,true).Space(0,4)).Space(11,0,7),1);
                if(LoadedProject&&folder.Equals(C.Project.Root,StringComparison.OrdinalIgnoreCase))row.Put(Ui.Glyph("\uE73E",16,Ui.Green),2);
                var btn=Ui.Btn(row,()=>{d.Close();OpenFolder(folder);},Ui.White,Ui.Ink,Ui.Line).Padded(11,9);
                btn.IsEnabled=present;btn.HorizontalContentAlignment=HorizontalAlignment.Stretch;
                d.Body.Children.Add(btn.Space(0,0,0,6));
            }
            if(C.Settings.Recent.Count==0)d.Body.Children.Add(Ui.T("还没有打开过项目。",13,Ui.Faint));
            d.AddAction("取消",d.Close);d.AddAction("选择文件夹…",()=>{d.Close();SelectFolder();},true);d.ShowDialog();
        }
        void SelectFolder(){
            if(C.AnyBusy){Notify("请先结束所有群的回复。");return;}
            using(var picker=new Forms.FolderBrowserDialog{Description="选择工作区。只有你附到消息的内容会交给助手。",ShowNewFolderButton=false,SelectedPath=LoadedProject&&!C.Project.Personal?C.Project.Root:""}){
                if(picker.ShowDialog()==Forms.DialogResult.OK)OpenFolder(picker.SelectedPath);
            }
        }
        async void OpenFolder(string folder){await SwitchProject(folder);}
        void ToggleWorkspace(){ShowRight=!ShowRight;C.Settings.ShowPanel=ShowRight;C.SaveSettings();ArrangePanels();}
        void ArrangePanels(){
            if(Root==null||Tray==null)return;
            double width=ActualWidth>0?ActualWidth:Width;
            bool narrow=width<1140;
            Compact=narrow;
            bool reviewing=ReviewVisible;
            bool show=ShowRight&&!reviewing&&!DeskVisible;
            Root.ColumnDefinitions[0].Width=new GridLength(DeskVisible?(width<960?0:width<1200?208:224):reviewing?(width<1270?0:width<1400?208:228):width<960||width<1040&&show?0:width<1270?210:232);
            Root.ColumnDefinitions[2].Width=new GridLength(!show?0:width>=1400?341:width>=1180?300:277);
            Side.Visibility=Root.ColumnDefinitions[0].Width.Value<1?Visibility.Collapsed:Visibility.Visible;
            Tray.Visibility=show?Visibility.Visible:Visibility.Collapsed;
            CompactMenu.Visibility=Side.Visibility==Visibility.Visible?Visibility.Collapsed:Visibility.Visible;
            if(ReviewVisible)ArrangeReview(width-Root.ColumnDefinitions[0].Width.Value-2);
            double area=width-Root.ColumnDefinitions[0].Width.Value-Root.ColumnDefinitions[2].Width.Value;
            PanelToggle.Background=Ui.B(show?Ui.Light:"");
            if(LoadedProject){DrawRecipients();foreach(UIElement row in Feed.Children){var tagged=row as Grid;if(tagged!=null&&tagged.Tag is StackPanel)((StackPanel)tagged.Tag).MaxWidth=Math.Max(226,Math.Min(775,area-138));}}
        }
        internal void Notify(string message) {
            ((TextBlock)ToastBox.Child).Text=message;ToastBox.Visibility=Visibility.Visible;toastTimer.Stop();toastTimer.Start();
        }
        void RememberDraft(){
            if(!LoadedProject||UpdatingDraft||Switching||!ChatVisible)return;
            try{C.Active.Draft=Util.Sensitive(Input.Text)?"":Input.Text;}catch{C.Active.Draft="";}
        }
        internal void RefreshAll(bool bottom) {
            if(!LoadedProject)return;
            var r=C.Active;
            if(Input.Text!=r.Draft&&(!Input.IsKeyboardFocused||C.Busy&&C.Progress=="")){
                UpdatingDraft=true;Input.Text=r.Draft;Input.CaretIndex=Input.Text.Length;UpdatingDraft=false;
            }
            HeaderTitle.Text=r.Title;
            var members=C.Members();Subhead.Text=(members.Count+1)+" 人  ·  "+String.Join("、",members.Select(a=>a.Name))+(members.Count>0?" 和你":"仅自己");
            SidebarTitle.Text=C.Project.Personal?"自由聊天":Path.GetFileName(C.Project.Root);SidebarTitle.ToolTip=C.Project.Personal?"未绑定文件夹":C.Project.Root;
            DrawRooms();DrawRoster();DrawMessages(bottom);DrawComposer();DrawLiveText();DrawProgress();DrawTrayContent();
            ProjectUpdated();
        }
        internal void SwitchRoom(string id){
            if(!LoadedProject||(id==C.Active.Id&&ChatVisible)||!C.State.Rooms.Any(r=>r.Id==id))return;
            if(Switching)return;
            if(Suggestions!=null)Suggestions.IsOpen=false;
            RememberDraft();SelectPage("chat");C.Choose(id);PageLimit=65;UpdatingDraft=true;Input.Text=C.Active.Draft;UpdatingDraft=false;
            RefreshAll(true);Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle,new Action(()=>FeedScroll.ScrollToEnd()));Input.Focus();Input.CaretIndex=Input.Text.Length;
        }
        void DrawRooms(){
            RoomList.Children.Clear();
            DrawTaskRail();
            foreach(var r in C.State.Rooms) {
                var chosen=ChatVisible&&r.Id==C.Active.Id;
                var row=Ui.G("a,*,a");
                row.Put(Ui.Glyph(r.Id.StartsWith("web-")||r.Id.StartsWith("md-")?"\uE81C":"\uE8F2",16,Ui.Muted));
                row.Put(Ui.T(r.Title,13.5,Ui.Ink,chosen).Space(10,0,8),1);
                int pending=r.Messages.Count(m=>m.Proposal!=null&&m.Proposal.Status=="pending");
                var state=C.RoomState(r);
                if(state.Running!=null)row.Put(Ui.T("运行中",11,Ui.Muted,true),2);
                else if(state.Unread)row.Put(Ui.T("新回复",11,Ui.Ink,true),2);
                else if(pending>0)row.Put(Ui.Dot(Ui.Muted,7),2);
                else if(r.Messages.Count>0)row.Put(Ui.T(r.Messages.Count.ToString(),11,Ui.Muted),2);
                var b=Ui.Btn(row,()=>SwitchRoom(r.Id),chosen?Ui.Light:"",Ui.Ink,"",r.Title).Padded(11,10);
                b.HorizontalContentAlignment=HorizontalAlignment.Stretch;b.MinHeight=43;
                RoomList.Children.Add(b.Space(0,0,0,4));
            }
        }
        bool IsLocalAgent(Agent a){try{return !a.Cli&&Clients.Address(a).IsLoopback;}catch{return false;}}
        void DrawRoster(){
            if(!LoadedProject)return;Roster.Children.Clear();
            foreach(var a in C.Settings.Agents){
                bool inGroup=C.Active.Members.Contains(a.Id),busy=C.ActiveAgent==a.Id;
                var r=Ui.G("a,*,a");
                r.Put(Ui.Avatar(a.Name,a.Color,31));
                var title=Ui.Col(Ui.T(a.Name,13.5,Ui.Ink,true));
                var model=Ui.T(ModelLabel(a),11.5,Ui.Muted).Space(0,2);
                model.ToolTip=ModelLabel(a);title.Children.Add(model);
                r.Put(title.Space(9,0,3),1);
                bool ready=a.Cli?Clients.Locate(a.Provider)!=null:a.HasKey||IsLocalAgent(a);
                var caption=busy?"回复中":!a.Enabled||!inGroup?(ready?"未加入":"待配置"):a.Cli?"CLI":ready?"API":"待配置";
                var dotColor=busy?Ui.Ink:!a.Enabled||!inGroup?Ui.Muted:ready?Ui.Ink:Ui.Muted;
                var turn=C.CurrentRound==null?null:C.CurrentRound.FirstOrDefault(x=>x.AgentId==a.Id);
                if(turn!=null){
                    caption=turn.Status;
                    dotColor=caption=="排队中"?Ui.Muted:Ui.Ink;
                }
                r.Put(Ui.Row(Ui.Dot(dotColor,6),Ui.T(caption,11,Ui.Muted).Space(5)),2);
                var btn=Ui.Btn(r,()=>{if(!inGroup||!a.Enabled||!ready)EditAgent(a);else {if(!ChatVisible)SwitchRoom(C.Active.Id);InsertMention(a.Name);}},"",Ui.Ink,"",a.Name+" · "+a.Provider+" · 右键设置助手").Padded(9,6);
                btn.HorizontalContentAlignment=HorizontalAlignment.Stretch;
                btn.MouseRightButtonUp+=(s,e)=>{e.Handled=true;EditAgent(a);};
                var group=Ui.G("*,a");group.Put(btn);
                var pick=Named(Ui.Icon("\uE70D","选择 "+a.Name+" 的模型型号",()=>PickAgentModel(a),Ui.Muted,11),"RosterModel","选择 "+a.Name+" 的模型型号");
                pick.Tag=a.Id;pick.Width=23;pick.IsEnabled=!C.AnyBusy;group.Put(pick,1);
                Roster.Children.Add(group);
            }
        }
        void DrawProgress(){
            if(!LoadedProject)return;
            BusyBox.Visibility=C.Busy?Visibility.Visible:Visibility.Collapsed;
            string note=String.IsNullOrEmpty(C.ProgressNote)?"":(" · "+C.ProgressNote);
            Activity.Text=C.Busy?(C.Running.IsCancellationRequested?"正在停止…":(String.IsNullOrEmpty(C.Progress)?"正在准备本轮…":C.Progress+note+" · "+Math.Max(0,(int)(DateTime.UtcNow-C.StartTime).TotalSeconds)+" 秒")):"";
            SendState();
        }
        void SendState(){
            if(SendButton==null)return;
            bool busy=C.Busy;
            SendButton.IsEnabled=ChatVisible&&LoadedProject&&!Switching&&(busy?!C.Running.IsCancellationRequested:!String.IsNullOrWhiteSpace(Input.Text));
            SendButton.Background=Ui.B(busy?Ui.Light:Ui.Accent);
            SendButton.Content=Ui.Row(Ui.Glyph(busy?"\uE71A":"\uE724",15,busy?Ui.Red:Ui.White),Ui.T(busy?"停止":"发送",13,busy?Ui.Red:Ui.White,true).Space(6));
            AutomationProperties.SetName(SendButton,busy?"停止":"发送");
            ModeButton.IsEnabled=LevelButton.IsEnabled=AttachButton.IsEnabled=LoadedProject&&!busy;
            ModelsButton.IsEnabled=LoadedProject&&!Switching&&!C.AnyBusy;
            DiscussionEntry.IsEnabled=DiscussionOptions.IsEnabled=LoadedProject&&!busy&&!Switching;
            AddGroup.IsEnabled=LoadedProject&&!Switching;PlusAgent.IsEnabled=!C.AnyBusy;
        }
        async void Post() {
            if(!ChatVisible||!MainArea.IsVisible)return;
            if(Suggestions!=null)Suggestions.IsOpen=false;
            if(C.Busy){C.Stop();DrawProgress();return;}
            toastTimer.Stop();ToastBox.Visibility=Visibility.Collapsed;
            if(!LoadedProject||Switching)return;
            try{
                var task=C.Ask(Input.Text);
                if(C.Busy||(!task.IsFaulted&&C.Active.Draft.Length==0)){UpdatingDraft=true;Input.Clear();UpdatingDraft=false;}
                await task;
            }catch(Exception ex){Notify(Util.Message(ex));}
            finally{DrawProgress();if(CloseAfterStop&&!C.AnyBusy&&IsVisible)Close();}
        }
        void Keys(object sender,KeyEventArgs e){
            if(Keyboard.Modifiers!=ModifierKeys.Control)return;
            if(e.Key==Key.L&&LoadedProject){PickRoomModel();e.Handled=true;return;}
            if(LoadedProject&&(e.Key==Key.Home||e.Key==Key.N||e.Key==Key.D)){
                if(C.Project.Personal){if(e.Key==Key.Home)ShowWelcome();else if(e.Key==Key.N)WorkspaceChooser();else SwitchRoom(C.Active.Id);}
                else ShowHome(e.Key==Key.D||C.State.DiscussOnly);
                e.Handled=true;return;
            }
            if(DeskVisible&&e.Key==Key.P){TaskOutbound();e.Handled=true;return;}
            if(DeskVisible&&e.Key==Key.B){OpenProjectFiles();e.Handled=true;return;}
            if(e.Key==Key.R&&LoadedProject&&!C.Project.Personal){OpenGitReview();e.Handled=true;return;}
            if(!ChatVisible&&(e.Key==Key.P||e.Key==Key.D||e.Key==Key.B)){
                if(e.Key==Key.B){if(ReviewVisible)ToggleReviewDetails();else ToggleWorkspace();}
                else if(e.Key==Key.P&&ReviewVisible)ShowOutbound();
                e.Handled=true;return;
            }
            if(e.Key==Key.K){SearchMessages();e.Handled=true;}
            if(e.Key==Key.O){WorkspaceChooser();e.Handled=true;}
            if(e.Key==Key.OemComma){OpenSettings();e.Handled=true;}
            if(e.Key==Key.B){ToggleWorkspace();e.Handled=true;}
            if(e.Key==Key.P){DeliveryPreview();e.Handled=true;}
            if(e.Key==Key.T){TaskCenter();e.Handled=true;}
            if(e.Key==Key.M){MemoryCenter();e.Handled=true;}
            if(e.Key==Key.F){SearchProject();e.Handled=true;}
            if(e.Key==Key.G){GitCenter();e.Handled=true;}
        }
    }
}
