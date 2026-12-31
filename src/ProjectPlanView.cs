using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace PairDesk {
    public partial class MainWindow {
        void TaskOutbound(){
            if(CurrentPage=="task"&&shownRevision!=null){
                ShowTaskPayload(shownRevision.Agents,shownRevision.Systems,shownRevision.Payload);return;
            }
            if(CurrentPage=="home"&&shownPlan!=null){
                ShowTaskPayload(shownPlan.Agents,shownPlan.Systems,shownPlan.Payload);return;
            }
            if(CurrentPage=="home")PlanTask();else Notify("当前没有等待确认的发送材料。");
        }
        void ShowTaskPayload(List<Agent> agents,List<string> systems,string payload){
            var sheet=new Sheet(this,"发送预览",Math.Min(820,ActualWidth-38),Math.Min(715,ActualHeight-32));
            sheet.Body.Children.Add(Ui.T(agents.Count==1?"以下是本次只读讨论发送的正文和指令。":
                "主笔收到以下正文。复核者另收主笔生成的候选修改，不会看到同轮其他人的结论。",13,Ui.Muted,false,true));
            var text=Ui.Selectable(payload,12,true);text.Height=236;text.VerticalScrollBarVisibility=ScrollBarVisibility.Auto;
            sheet.Body.Children.Add(text.Space(0,12,0,16));
            for(int i=0;i<agents.Count;i++){
                var a=agents[i];
                sheet.Body.Children.Add(Ui.T(a.Name+"   /   "+TaskAddress(a),13,Ui.Ink,true,true));
                var details=Ui.Selectable(systems[i],12,true);details.MaxHeight=155;details.VerticalScrollBarVisibility=ScrollBarVisibility.Auto;
                sheet.Body.Children.Add(details.Space(0,8,0,16));
            }
            sheet.AddAction("关闭",sheet.Close,true);sheet.ShowDialog();
        }
        static string TaskAddress(Agent a){
            return (a.Cli?a.Provider:Clients.Address(a).AbsoluteUri)+"  ·  "+(a.Model==""?"客户端默认":a.Model);
        }
        void SetDraftNote(string value){
            if(goalNote!=null){goalNote.Text=value;goalNote.Foreground=Ui.B(Ui.Ink);}
        }
        async void PlanTask(){
            if(CurrentPage!="home"||Switching||planning!=null||shownPlan!=null||goalInput==null||String.IsNullOrWhiteSpace(goalInput.Text))return;
            var state=C.State;var input=goalInput;
            bool readOnly=state.DiscussOnly||ProjectScope.Question(input.Text);
            try{C.ProjectTeam(readOnly);}
            catch(UserError ex){
                SetDraftNote(ex.Message);Connections(ex.Message);
                if(C.State!=state||CurrentPage!="home"||input!=goalInput)return;
                try{C.ProjectTeam(readOnly);}catch(UserError more){SetDraftNote(more.Message);return;}
            }
            var stop=planning=new CancellationTokenSource();
            try{
                planButton.IsEnabled=false;SetDraftNote("正在本机查找相关文件…");
                var view=await C.PlanProject(input.Text,state.DiscussOnly,selectedScope,includeShared,stop.Token);
                if(planning!=stop||state!=C.State||input!=goalInput||CurrentPage!="home")return;
                DrawPlan(view);
            }catch(OperationCanceledException){}
            catch(Exception ex){if(planning==stop)SetDraftNote(Util.Message(ex));}
            finally{
                if(planning==stop){planning=null;planButton.IsEnabled=!String.IsNullOrWhiteSpace(input.Text);}
                stop.Dispose();
            }
        }
        Grid DetailLine(string title,FrameworkElement detail){
            var row=Ui.G("104,*");var label=Ui.T(title,13,Ui.Muted);
            label.VerticalAlignment=VerticalAlignment.Top;row.Put(label.Space(0,2,8));row.Put(detail,1);
            int pad=CurrentPage=="task"&&shortTask?5:12;
            return row.Space(0,pad,0,pad);
        }
        static FrameworkElement TeamSummary(List<Agent> agents,bool readOnly){
            var list=Ui.Col();
            foreach(var a in agents){
                var role=readOnly?"分析":a==agents[0]?"主笔":a.FinalApprover?"终审":"复核";
                var row=Ui.G("126,*");row.Put(Ui.T(role+"   "+a.Name,13.5,a.FinalApprover?Ui.Violet:a==agents[0]?Ui.Blue:Ui.Green,true,true));
                row.Put(Ui.T(TaskAddress(a),12.5,Ui.Muted,false,true).Space(8),1);
                list.Children.Add(row.Space(0,0,0,5));
            }
            if(!readOnly&&agents.Skip(1).Any(a=>a.Provider==agents[0].Provider&&a.Model==agents[0].Model))
                list.Children.Add(Ui.T("同模型独立复核 · 角色分开，判断仍可能相似。",12,Ui.Muted,false,true));
            return list;
        }
        static Grid DeskFrame(FrameworkElement body,FrameworkElement bottom,double width=790,bool tight=false){
            var frame=Ui.G("*","*,a");
            var column=Ui.G();column.MaxWidth=width;column.Put(body);
            frame.Put(Ui.Scroll(column.Space(32,tight?12:28,32,tight?10:26)));
            var footer=Ui.G();footer.MaxWidth=width;footer.Put(bottom);
            frame.Put(new Border{Child=footer,Background=Ui.B(Ui.Paper),BorderBrush=Ui.B(Ui.Line),
                BorderThickness=Ui.M(0,1),Padding=Ui.M(32,tight?10:14,32,tight?10:16)},0,1);
            return frame;
        }
        void DrawPlan(ProjectPlan plan){
            shownPlan=plan;
            var body=Ui.Col();
            var header=Ui.G("*,a");
            header.Put(Ui.T(plan.ReadOnly?"确认讨论内容":"确认本次任务",25,Ui.Ink,true));
            header.Put(DeskLink("BackToGoal","返回编辑",()=>ShowHome(C.State.DiscussOnly)),1);
            body.Children.Add(header);
            body.Children.Add(Ui.T(plan.Goal,16,Ui.Ink,false,true).Space(0,12,0,18));
            body.Children.Add(Ui.HRule());
            var files=Ui.Col();
            foreach(var f in plan.Files){
                var row=plan.Choices.First(x=>x.File.Path==f.Path);
                files.Children.Add(Ui.T(f.Path,14,Ui.Ink,true,true));
                files.Children.Add(Ui.T((row.Untracked?"已单独选择未跟踪文件    ·    ":"")+
                    (selectedScope==null?row.Reason:"手动选择")+"    ·    第 "+f.First+"–"+f.Last+" 行",12,Ui.Muted,false,true).Space(0,4,0,6));
            }
            if(plan.Files.Count==0)files.Children.Add(Ui.T(plan.ReadOnly?"不附加项目文件":"暂无已选文件",14,Ui.Ink,true));
            files.Children.Add(Ui.T(plan.ScopeNote+"。"+(C.Project.Truncated?"本机索引达到上限，未扫描整个项目。":"")+
                (C.Project.Hidden>0?"另有 "+C.Project.Hidden+" 项不可读或受保护。":""),12,Ui.Muted,false,true));
            var scope=Ui.G("*,a");scope.Put(files);scope.Put(DeskLink("EditTaskScope","调整范围",()=>ChooseTaskScope(plan)),1);
            body.Children.Add(DetailLine("发送材料",scope));body.Children.Add(Ui.HRule());
            body.Children.Add(DetailLine("本次分工",TeamSummary(plan.Agents,plan.ReadOnly)));
            body.Children.Add(Ui.HRule());
            body.Children.Add(DetailLine("预计用量",Ui.T(plan.Budget,13.5,Ui.Ink,false,true)));
            var more=Ui.Row(DeskLink("TaskPayload","查看实际发送内容",TaskOutbound),
                DeskLink("ChangeConnection","管理连接",()=>{Connections();ShowHome(C.State.DiscussOnly);}));
            body.Children.Add(more.Space(-8,0,0,12));
            string note=plan.ReadOnly?"本次只分析，不生成修改，不执行代码。":
                "主笔拟改后交给独立复核。运行测试和应用到项目都要另行同意。";
            var status=Ui.T(plan.Blocked!=""?plan.Blocked:note,13,Ui.Muted,false,true);
            var bar=Ui.G("*,a");bar.Put(status.Space(0,0,14));
            var send=bar.Put(DeskButton("SendTask",plan.ReadOnly?"确认讨论":"确认发送",null,true),1);
            send.IsEnabled=plan.Blocked=="";
            send.Click+=async(s,e)=>{
                if(planning!=null||shownPlan!=plan||CurrentPage!="home"||!send.IsEnabled)return;
                var stop=planning=new CancellationTokenSource();
                try{
                    send.IsEnabled=false;status.Text="正在核对文件和授权…";
                    await C.StartProject(plan,true,task=>{
                        planning=null;selectedScope=null;includeShared=false;ShowTask(task);
                    },stop.Token);
                }catch(OperationCanceledException){}
                catch(Exception ex){
                    if(shownPlan==plan){
                        ShowHome(C.State.DiscussOnly);SetDraftNote(Util.Message(ex));
                    }else if(plan.State==C.State)Notify(Util.Message(ex));
                }finally{
                    if(planning==stop)planning=null;stop.Dispose();
                    if(CloseAfterStop&&!C.AnyBusy&&IsVisible)Close();
                }
            };
            ProjectPage.Child=DeskFrame(body,bar);
        }
        async void ChooseTaskScope(ProjectPlan plan){
            if(planning!=null||CurrentPage!="home")return;
            var state=C.State;var workspace=C.Project;
            var local=planning=new CancellationTokenSource();
            bool readOnly=plan!=null?plan.ReadOnly:state.DiscussOnly||(!String.IsNullOrWhiteSpace(goalInput.Text)&&ProjectScope.Question(goalInput.Text));
            List<ScopeChoice> choices;
            try{
                string goal=goalInput.Text;
                choices=plan==null?await Task.Run(()=>ProjectScope.Rank(workspace,goal,readOnly,local.Token),local.Token):plan.Choices;
                if(planning!=local||C.State!=state||CurrentPage!="home")return;
            }catch(OperationCanceledException){return;}
            catch(Exception ex){if(planning==local)SetDraftNote(Util.Message(ex));return;}
            finally{if(planning==local)planning=null;local.Dispose();}
            var d=new Sheet(this,"调整发送范围",Math.Min(720,ActualWidth-40),Math.Min(690,ActualHeight-32));
            var selected=(plan!=null?plan.Files:selectedScope??new List<Attachment>()).Select(x=>new Attachment{
                Path=x.Path,First=x.First,Last=x.Last,Hash=x.Hash,TaskTracking=x.TaskTracking}).ToList();
            int removed=selected.RemoveAll(x=>!choices.Any(row=>ProjectScope.SameSelection(x,row)));
            if(removed>0)d.Body.Children.Add(Ui.T(removed+" 个文件的内容、权限或跟踪状态已变化，已取消勾选。请重新选择要发送的内容。",13,Ui.Ink,true,true).Space(0,0,0,12));
            var find=Named(Ui.Field(),"FilterTaskFiles","按文件名查找");
            d.Body.Children.Add(Ui.Placeholder(find,"查找文件").Space(0,0,0,10));
            var share=new CheckBox{Content="附上已启用共享的黑板和项目记忆",IsChecked=includeShared};
            share.IsEnabled=state.Board.Any(b=>b.Enabled)||state.UseMemory&&state.Memory.Any(n=>n.Enabled);
            d.Body.Children.Add(share.Space(0,3,0,12));
            var caption=Ui.T("",12,Ui.Muted,false,true);d.Body.Children.Add(caption.Space(0,0,0,6));
            var rows=Ui.Col();d.Body.Children.Add(rows);int limit=32;
            Action draw=null;
            draw=()=>{
                rows.Children.Clear();
                var matches=choices.Where(x=>x.File.Path.IndexOf(find.Text.Trim(),StringComparison.OrdinalIgnoreCase)>=0).ToList();
                caption.Text=matches.Count+" 个可选文件  ·  每批最多 4 个。未跟踪文件需逐项选择。";
                foreach(var choice in matches.Take(limit)){
                    var f=choice.File;var saved=selected.FirstOrDefault(x=>x.Path==f.Path);
                    var check=Named(new CheckBox{Content=Ui.T(f.Path+(choice.Untracked?"  ·  未跟踪":""),13,Ui.Ink,false,true),
                        IsChecked=saved!=null},"TaskFile",f.Path);
                    var range=Ui.Btn(saved==null?"选择片段":saved.First+"–"+saved.Last+" 行",null,"",Ui.Muted,Ui.Line);
                    var row=Ui.G("*,a");row.Put(check.Space(0,0,10));row.Put(range,1);
                    Action<int,int> update=(first,last)=>{
                        if(saved==null&&selected.Count>=4){check.IsChecked=false;d.Fail("已选 4 个文件，请先移除一个。");return;}
                        if(saved!=null)selected.Remove(saved);
                        saved=new Attachment{Path=f.Path,First=first,Last=last,Hash=f.Hash,TaskTracking=f.TaskTracking};
                        selected.Add(saved);check.IsChecked=true;range.Content=first+"–"+last+" 行";d.Status.Text="";
                    };
                    check.Click+=(s,e)=>{
                        if(check.IsChecked==true)update(f.First,f.Last);
                        else {if(saved!=null)selected.Remove(saved);saved=null;range.Content="选择片段";}
                    };
                    range.Click+=(s,e)=>{
                        var editor=new Sheet(d,"选择发送片段",600,500);
                        var src=workspace.Index[f.Path];var initial=saved??f;
                        var from=Ui.Field(initial.First.ToString());var to=Ui.Field(initial.Last.ToString());from.Width=to.Width=80;
                        editor.Field(f.Path,Ui.Row(Ui.T("从第"),from.Space(7,0,7),Ui.T("行到第"),to.Space(7,0,7),Ui.T("行")));
                        var part=Ui.Selectable("",12,true);part.Height=220;part.VerticalScrollBarVisibility=ScrollBarVisibility.Auto;
                        editor.Body.Children.Add(part);
                        Action preview=()=>{int a,b;part.Text=Int32.TryParse(from.Text,out a)&&Int32.TryParse(to.Text,out b)&&a>0&&b>=a&&b<=src.LineCount?src.Range(a,b):"";};
                        from.TextChanged+=(a,b)=>preview();to.TextChanged+=(a,b)=>preview();preview();
                        editor.AddAction("取消",editor.Close);
                        editor.AddAction("选择片段",()=>{
                            if(String.IsNullOrWhiteSpace(part.Text)){editor.Fail("请填写有效的起止行号。");return;}
                            update(Int32.Parse(from.Text),Int32.Parse(to.Text));editor.Close();
                        },true);editor.ShowDialog();
                    };
                    rows.Children.Add(row.Space(0,5,0,5));
                }
                if(matches.Count>limit)rows.Children.Add(DeskLink("MoreScopeFiles","显示更多",()=>{limit+=32;draw();}));
            };
            find.TextChanged+=(s,e)=>{limit=32;draw();};draw();
            Action<bool> finish=automatic=>{
                selectedScope=automatic?null:selected;includeShared=share.IsChecked==true;
                state.ProjectSelection=selectedScope;C.Save();d.Close();
                if(plan!=null){ShowHome(state.DiscussOnly);Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ContextIdle,new Action(PlanTask));}
                else ShowHome(state.DiscussOnly);
            };
            d.AddAction("恢复自动建议",()=>finish(true));d.AddAction("取消",d.Close);
            d.AddAction("使用所选范围",()=>finish(false),true);d.ShowDialog();
        }
    }
}
