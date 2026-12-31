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
using System.Windows.Threading;

namespace PairDesk {
    public partial class MainWindow {
        Grid ChatRail,TaskRail;
        TextBlock RouteLabel,railProject,goalNote;
        StackPanel taskRows;
        TextBox goalInput;
        Button planButton;
        bool freeChatRequested,includeShared;
        int deskVersion;
        CancellationTokenSource planning;
        ProjectPlan shownPlan;
        List<Attachment> selectedScope;
        RevisionPreview shownRevision;
        bool DeskVisible {get{return CurrentPage=="home"||CurrentPage=="task"||CurrentPage=="welcome";}}
        ProjectTask SelectedTask {get{return C.State.ProjectTasks.FirstOrDefault(t=>t.Id==C.State.CurrentTask);}}
        string ProjectTitle {get{return C.Project.Personal?"选择项目":Path.GetFileName(C.Project.Root);}}
        void CancelTaskPreview(){
            deskVersion++;shownPlan=null;shownRevision=null;
            var previous=planning;planning=null;if(previous!=null)previous.Cancel();
        }
        void ResetTaskDesk(){CancelTaskPreview();selectedScope=C.State.ProjectSelection;includeShared=false;goalInput=null;}
        static Button DeskButton(string id,string title,Action act,bool primary=false){
            var b=Named(primary?Ui.Primary(title,act):Ui.Btn(title,act,"",Ui.Ink,Ui.Edge).Padded(15,8),id,title);
            b.MinHeight=38;b.FontSize=14;return b;
        }
        static Button DeskLink(string id,string title,Action act){
            string glyph=id=="ProjectOverview"?"\uE80F":id=="ProjectFiles"?"\uE8DA":id=="ProjectReview"?"\uE8FB":id=="PastChats"?"\uE8F2":"";
            if(glyph!=""){
                string color=id=="ProjectFiles"?Ui.Warning:id=="ProjectReview"?Ui.Green:id=="PastChats"?Ui.Violet:Ui.Blue;
                string tint=id=="ProjectFiles"?Ui.Warm:id=="ProjectReview"?Ui.Added:id=="PastChats"?Ui.Surface:Ui.Shade;
                return Named(Ui.LabelBtn(glyph,title,act,tint,color,"",13).Padded(12,8).Space(0,0,10),id,title);
            }
            return Named(Ui.Btn(title,act,"",id=="DiscardTask"?Ui.Red:Ui.Blue).Padded(8,6),id,title);
        }
        static Button RailLink(string id,string icon,string text,Action action){
            var b=Named(Ui.LabelBtn(icon,text,action,"",id=="NewTask"?Ui.Blue:id=="ConnectAI"?Ui.Green:Ui.Ink,"",13.5),id,text);
            b.HorizontalContentAlignment=HorizontalAlignment.Left;b.MinHeight=38;b.Padding=Ui.M(11,9,10,9);return b;
        }
        void BuildProjectRail(){
            TaskRail=Side.Put(Ui.G("*","a,a,*,a"));
            TaskRail.Background=Ui.B(Ui.Nav);
            var picker=Ui.G("a,*,a");
            picker.Put(Ui.Glyph("\uE8DA",16,Ui.Ink));railProject=picker.Put(Ui.T("",14,Ui.Ink,true).Space(10,0,8),1);
            picker.Put(Ui.Glyph("\uE70D",11),2);
            var choose=Named(ItemButton(picker,()=>ProjectMenu(false),"项目菜单与切换"),"ProjectPicker","项目菜单与切换");
            choose.MinHeight=42;TaskRail.Put(choose.Space(12,12,12,8));
            var start=RailLink("NewTask","\uE710","新任务",()=>{if(C.Project.Personal)SelectFolder();else ShowHome(C.State.DiscussOnly);});start.Background=Ui.B(Ui.Paper);start.BorderBrush=Ui.B(Ui.Edge);
            TaskRail.Put(start.Space(12,0,12,22),0,1);
            taskRows=Ui.Col();TaskRail.Put(Ui.Scroll(taskRows.Space(12,0,12,8)),0,2);
            var bottom=Ui.Col(Ui.HRule().Space(6,0,6,8),
                RailLink("ConnectAI","\uE71B","连接 AI",()=>Connections()),
                RailLink("ProjectSettings","\uE713","设置",OpenSettings));
            TaskRail.Put(bottom.Space(12,4,12,12),0,3);
            TaskRail.Visibility=Visibility.Collapsed;
        }
        void DrawTaskRail(){
            if(!LoadedProject||TaskRail==null)return;
            railProject.Text=ProjectTitle;railProject.ToolTip=C.Project.Root;
            var active=SelectedTask;
            RouteLabel.Text=C.Project.Personal?(ChatVisible?"自由聊天":""):
                ProjectTitle+"   /   "+(CurrentPage=="home"?"新任务":CurrentPage=="task"&&active!=null?active.Title:
                ReviewVisible?"检查改动":ChatVisible?"历史会话":"项目总览");
            if(ChatVisible)return;
            taskRows.Children.Clear();
            if(C.Project.Personal)return;
            taskRows.Children.Add(Ui.T("项目任务",12,Ui.Muted,true).Space(10,6,0,10));
            foreach(var item in C.State.ProjectTasks.Where(t=>C.TaskRoom(t)!=null)){
                bool chosen=CurrentPage=="task"&&item==active;string status=C.TaskStatus(item);
                var row=Ui.G("a,*");
                row.Put(Ui.Glyph(status=="已采用"||status=="已有答复"?"\uE73E":status=="进行中"?"\uE895":
                    status=="有异议"||status=="待检查"?"\uE946":"\uECCA",14,Ui.StatusColor(status)));
                var name=Ui.T(item.Title,13.5,Ui.Ink,chosen,true);name.MaxHeight=44;name.TextTrimming=TextTrimming.CharacterEllipsis;
                row.Put(Ui.Col(name,Ui.T(status,12,Ui.StatusColor(status),true).Space(0,4)).Space(10,0,0,0),1);
                var button=ItemButton(row,()=>ShowTask(item),item.Title+" · "+status,chosen?Ui.Light:"");
                button.Tag=item.Id;button.Name="TaskRow";taskRows.Children.Add(button.Space(0,0,0,4));
            }
            if(!C.State.ProjectTasks.Any())
                taskRows.Children.Add(Ui.T("开始后，任务会显示在这里。",12,Ui.Faint,false,true).Space(10,4,8));
            var activeOthers=C.State.Rooms.Where(r=>C.RoomState(r).Running!=null&&!C.State.ProjectTasks.Any(t=>t.RoomId==r.Id));
            foreach(var room in activeOthers)
                taskRows.Children.Add(DeskLink("RunningChat",room.Title+" · 运行中",()=>SwitchRoom(room.Id)));
        }
        void ProjectMenu(bool compact){
            if(!LoadedProject)return;
            var d=new Sheet(this,C.Project.Personal?"项目与设置":ProjectTitle,465,Math.Min(660,Math.Max(470,ActualHeight-40)));
            Action<string,string,Action> link=(glyph,title,act)=>{
                var b=Ui.LabelBtn(glyph,title,()=>{d.Close();act();},"",Ui.Ink,"",14);
                b.HorizontalContentAlignment=HorizontalAlignment.Left;b.MinHeight=39;d.Body.Children.Add(b);
            };
            link("\uE8DA","打开或切换项目    Ctrl+O",WorkspaceChooser);
            if(!C.Project.Personal){
                link("\uE710","新任务    Ctrl+N",()=>ShowHome(C.State.DiscussOnly));
                if(compact)foreach(var task in C.State.ProjectTasks.Where(t=>C.TaskRoom(t)!=null)){
                    var row=ItemButton(Ui.T(task.Title+"  ·  "+C.TaskStatus(task),13,Ui.Ink,false,true),()=>{d.Close();ShowTask(task);},task.Title,Ui.Surface);
                    d.Body.Children.Add(row.Space(0,2,0,2));
                }
                d.Body.Children.Add(Ui.HRule().Space(0,9,0,9));
                link("\uE8A5","检查当前改动    Ctrl+R",OpenGitReview);
                link("\uE80F","项目总览与审查记录",ShowOverview);
                link("\uE8B7","项目文件",OpenProjectFiles);
                link("\uE721","知识库",SearchProject);
                link("\uE8F1","项目记忆",MemoryCenter);
                link("\uE70B","共享黑板",()=>{OpenProjectFiles();Tab=4;DrawTray();});
                link("\uE81C","历史版本",TaskHistory);
                link("\uE9D9","用量与预算",UsageCenter);
                link("\uE9D5","历史任务中心",TaskCenter);
            }
            link("\uE8F2","历史会话",ConversationHistory);
            link("\uE71B","连接 AI",()=>Connections());
            link("\uE7C3","离线示例 · 订单金额",OfflineExample);
            link("\uE713","设置",OpenSettings);
            link("\uE715","反馈信箱",FeedbackCenter);
            d.AddAction("关闭",d.Close);d.ShowDialog();
        }
        void ConversationHistory(){
            var d=new Sheet(this,"历史会话",510,560);
            d.Body.Children.Add(Ui.T("保留原来的消息、附件和草稿。打开记录不会发送请求。",13,Ui.Muted,false,true).Space(0,0,0,12));
            foreach(var room in C.State.Rooms){
                var task=C.State.ProjectTasks.FirstOrDefault(t=>t.RoomId==room.Id);
                var row=Ui.G("*,a");row.Put(Ui.T(room.Title,14,Ui.Ink,true));row.Put(Ui.T(task==null?"会话":"任务过程",12,Ui.Muted),1);
                d.Body.Children.Add(ItemButton(row,()=>{d.Close();SwitchRoom(room.Id);},room.Title).Space(0,0,0,5));
            }
            d.AddAction("新建群聊",()=>{d.Close();SwitchRoom(C.Active.Id);GroupDialog(null);});
            d.AddAction("搜索消息",()=>{d.Close();SearchMessages();});d.ShowDialog();
        }
        static FrameworkElement Centered(FrameworkElement content,double width=740){
            var box=Ui.G();box.MaxWidth=width;box.VerticalAlignment=VerticalAlignment.Center;
            box.Put(content);return Ui.Scroll(box.Space(36,36,36,42));
        }
        void ShowWelcome(){
            if(!LoadedProject)return;
            if(!C.Project.Personal){ShowHome(C.State.DiscussOnly);return;}
            SelectPage("welcome");
            var title=Ui.Row(Ui.Spark().Space(0,0,10),Ui.T("想改哪个项目？",28,Ui.Ink,true));
            var panel=Ui.Col(title,Ui.T("选择电脑上的文件夹，或先用离线示例体验一次验收。",14,Ui.Muted,false,true).Space(0,12,0,26));
            var actions=Ui.Row(DeskButton("OpenProject","打开项目",SelectFolder,true),
                DeskButton("OfflineExample","离线示例",OfflineExample).Space(10),DeskLink("FreeChat","自由聊天",()=>SwitchRoom(C.Active.Id)).Space(8));
            panel.Children.Add(actions);
            if(C.Settings.Recent.Count>0){
                panel.Children.Add(Ui.T("最近项目",13,Ui.Muted,true).Space(0,34,0,10));
                foreach(var folder in C.Settings.Recent.Take(5)){
                    var info=Ui.Col(Ui.T(Path.GetFileName(folder),14,Ui.Ink,true),Ui.T(folder,12,Ui.Muted,false,true).Space(0,4));
                    var item=ItemButton(info,()=>OpenFolder(folder),folder);item.IsEnabled=Directory.Exists(folder);panel.Children.Add(item);
                }
            }
            ProjectPage.Child=Centered(panel,640);
        }
        void OfflineExample(){
            var d=new Sheet(this,"离线示例 · 订单金额",570,455);
            int step=0;Action draw=null;
            draw=()=>{
                d.Body.Children.Clear();d.Actions.Children.Clear();
                d.Body.Children.Add(Ui.T("模拟数据  /  无需账号，不发送请求，不写入项目",13,Ui.Muted,false,true).Space(0,0,0,22));
                d.Body.Children.Add(Ui.T(step==0?"修复平均金额偶尔少一分的问题":step==1?"复核发现一个反例":"看看修改前后的差别",21,Ui.Ink,true,true));
                string note=step==0?"系统会先在本机找出相关文件，推荐主笔和复核者。确认范围后才会发送材料。":
                    step==1?"199 笔 1 元和 1 笔 2 元，平均金额为 1.005 元。按约定保留两位小数，应该得到 1.01 元。":
                    "同一笔订单均值，原版为 1.00 元，修订版为 1.01 元。实际项目需要单独授权运行，确认采用才会写入。";
                d.Body.Children.Add(Ui.T(note,15,Ui.Muted,false,true).Space(0,12,0,16));
                if(step==2)d.Body.Children.Add(Ui.T("1.00   →   1.01  元",25,Ui.Ink,true));
                Named(d.AddAction("关闭",d.Close),"OfflineClose","关闭离线示例");
                if(step<2){
                    string label=step==0?"查看复核意见":"模拟按意见修订";
                    Named(d.AddAction(label,()=>{step++;draw();},true),step==0?"OfflineOpinion":"OfflineRevise",label);
                }
                else{
                    d.AddAction("打开项目",()=>{d.Close();SelectFolder();});
                    Named(d.AddAction("用本机验证",()=>PreviewOfflineOrders(d),true),"PreviewOfflineCheck","用本机验证示例");
                }
            };
            draw();d.ShowDialog();
        }
        void ShowHome(bool discuss){
            if(!LoadedProject||Switching)return;
            if(C.Project.Personal){ShowWelcome();return;}
            CancelTaskPreview();C.State.DiscussOnly=discuss;SelectPage("home");
            var state=C.State;
            var prior=goalInput;
            int caret=prior==null?state.ProjectDraft.Length:prior.SelectionStart;
            int length=prior==null?0:prior.SelectionLength;
            double offset=prior==null?0:prior.VerticalOffset;
            var body=Ui.Col();
            body.Children.Add(Ui.Row(Ui.Spark().Space(0,0,10),Ui.T("你想改什么？",28,Ui.Ink,true)).Space(0,0,0,20));
            var input=goalInput=Named(Ui.Field(state.ProjectDraft,true),"ProjectGoal","任务目标与限制条件");
            input.MaxLength=8000;input.Height=116;input.FontSize=16;input.Padding=new Thickness(0);input.BorderThickness=new Thickness(0);
            input.Background=Ui.B(Ui.Paper);input.VerticalScrollBarVisibility=ScrollBarVisibility.Auto;
            var hint=Ui.T("描述想要的结果，例如“修复平均金额偶尔少一分的问题”",15,Ui.Faint,false,true);
            hint.IsHitTestVisible=false;hint.VerticalAlignment=VerticalAlignment.Top;
            var text=Ui.G();text.Put(input);text.Put(hint);
            var tool=Ui.G("a,a,*,a");
            var mode=tool.Put(Named(Ui.Btn("",null,Ui.Shade,Ui.Blue,"").Padded(12,7),"TaskMode","切换工作方式"));
            Action updateMode=()=>{
                string label=state.DiscussOnly?"先讨论":"帮我完成";
                mode.Content=Ui.Row(Ui.T(label,13,Ui.Blue,true),Ui.Glyph("\uE70D",10,Ui.Muted).Space(9));
                AutomationProperties.SetName(mode,label+"，切换工作方式");
            };
            mode.Click+=(s,e)=>{
                var menu=new ContextMenu{PlacementTarget=mode};
                foreach(bool only in new[]{false,true}){
                    var item=new MenuItem{Header=only?"先讨论   ·   只分析，不修改":"帮我完成   ·   生成候选并复核",IsChecked=only==state.DiscussOnly};
                    item.Click+=(sender,args)=>{state.DiscussOnly=only;updateMode();C.Save();};
                    menu.Items.Add(item);
                }
                menu.IsOpen=true;
            };
            updateMode();
            var attach=tool.Put(Named(Ui.Icon("\uE723","选择项目文件",()=>ChooseTaskScope(null)),"ChooseScope","选择项目文件"),1);
            attach.Margin=Ui.M(7,0,0,0);
            if(selectedScope!=null)tool.Put(DeskLink("ScopeCount",selectedScope.Count+" 个文件",()=>ChooseTaskScope(null)),2).HorizontalAlignment=HorizontalAlignment.Left;
            planButton=tool.Put(DeskButton("PlanTask","开始",PlanTask,true),3);
            planButton.MinWidth=94;planButton.FontWeight=FontWeights.SemiBold;
            var compose=Ui.Box(Ui.Col(text,tool.Space(0,14,0,0)),Ui.Paper,15,Ui.M(18,17,15,14),Ui.Edge);
            body.Children.Add(compose);
            input.IsKeyboardFocusWithinChanged+=(s,e)=>compose.BorderBrush=Ui.B(input.IsKeyboardFocusWithin?Ui.Focus:Ui.Edge);
            Action update=()=>{
                hint.Visibility=input.Text.Length==0?Visibility.Visible:Visibility.Collapsed;
                planButton.IsEnabled=planning==null&&!String.IsNullOrWhiteSpace(input.Text);
                planButton.ToolTip=planButton.IsEnabled?"先在本机预览范围  Ctrl+Enter":"请先描述任务目标";
            };
            input.TextChanged+=(s,e)=>{
                if(state!=C.State||input!=goalInput||CurrentPage!="home")return;
                if(planning!=null)CancelTaskPreview();
                state.ProjectDraft=Util.Sensitive(input.Text)?"":input.Text;update();draftTimer.Stop();draftTimer.Start();
            };
            input.PreviewKeyDown+=(s,e)=>{if(e.Key==Key.Enter&&Keyboard.Modifiers==ModifierKeys.Control){e.Handled=true;PlanTask();}};
            update();
            goalNote=Ui.T("先在本机预览范围和分工。确认前不会发送项目内容。",13,Ui.Muted,false,true);
            body.Children.Add(goalNote.Space(2,12,0,0));
            var links=Ui.Row(DeskLink("ProjectOverview","项目总览",ShowOverview),
                DeskLink("ProjectFiles","查看文件",OpenProjectFiles),DeskLink("ProjectReview","检查改动",OpenGitReview),
                DeskLink("PastChats","历史会话",ConversationHistory));
            body.Children.Add(links.Space(0,22));
            ProjectPage.Child=Centered(body,752);DrawTaskRail();
            Dispatcher.BeginInvoke(DispatcherPriority.Input,new Action(()=>{
                if(input.IsVisible&&input==goalInput){
                    input.Focus();int start=Math.Min(caret,input.Text.Length);
                    input.Select(start,Math.Min(length,input.Text.Length-start));input.ScrollToVerticalOffset(offset);
                }
            }));
        }
    }
}
