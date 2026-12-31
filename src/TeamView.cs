using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace PairDesk {
    public partial class MainWindow {
        async void RunAction(Func<Task> action){
            try{await action();}
            catch(Exception ex){Notify(Util.Message(ex));}
            finally{DrawProgress();if(CloseAfterStop&&!C.AnyBusy&&IsVisible)Close();}
        }
        bool TeamAvailable(){
            if(!LoadedProject||Switching){Notify("请等群聊加载完成。");return false;}
            if(C.Busy){Notify("本轮正在进行，请等待完成或点击停止。");return false;}
            return true;
        }
        void ShowTasks(){
            if(ReviewVisible||DeskVisible)SwitchRoom(C.Active.Id);
            ShowRight=true;Tab=3;ArrangePanels();DrawTray();
        }
        internal void TaskCenter(){TaskCenter(null);}
        void TaskCenter(Message decision){
            if(!TeamAvailable())return;
            var members=C.Members();
            if(members.Count==0){Notify("请先在群设置中添加助手。");return;}
            var d=new Sheet(this,"任务中心",640,675);
            var box=d.Body;
            box.Children.Add(Ui.T("想让团队完成什么？",17,Ui.Ink,true).Space(0,0,0,5));
            box.Children.Add(Ui.T("协调人先拟定分工。你可以修改任务和负责人，再让成员依次交付。",13,Ui.Muted,false,true).Space(0,0,0,12));
            var goal=Ui.Field("",true);goal.Height=106;goal.Name="Goal";goal.MaxLength=4000;
            box.Children.Add(Ui.Placeholder(goal,"例如，安排一次城市贸易功能的发布检查，列出风险、验收清单和用户说明。").Space(0,0,0,15));
            var leader=Ui.Options(members.Select(a=>a.Name+"   ·   "+a.Provider));
            d.Field("任务协调人",leader,"拆分调用一次，最多生成 "+C.Settings.TaskLimit+" 项。每项执行一次调用，失败后可单独重试。");
            var roster=new WrapPanel();
            foreach(var a in members)
                roster.Children.Add(Ui.Row(Ui.Avatar(a.Name,a.Color,27),Ui.T(a.Name,12.5,Ui.Ink,true).Space(7)).Space(0,2,16,4));
            box.Children.Add(roster.Space(0,0,0,8));
            string shared=C.State.UseMemory?"附带 "+C.State.Memory.Count(x=>x.Enabled)+" 条项目记忆":"不附带项目记忆";
            box.Children.Add(Ui.Box(Ui.T("协调人会收到目标和成员职责，本次"+shared+"。执行时负责人还会看到已完成任务的结果摘要。不会自动附上聊天记录或文件，也不会写入项目。",12,Ui.Muted,false,true),Ui.Surface,9,Ui.M(12,10,12,10)).Space(0,3,0,14));
            var entries=C.State.Jobs.Where(j=>j.RoomId==C.Active.Id).ToList();
            if(entries.Count>0){
                box.Children.Add(Ui.T("本群任务",13,Ui.Muted,true).Space(0,2,0,4));
                foreach(var job in entries){
                    var row=Ui.G("*,a");row.Put(Ui.T(Util.Compact(job.Goal,75),13,Ui.Ink,false,true).Space(0,0,8));
                    var open=Ui.Btn(job.Archived?"恢复到待办":"查看进度",()=>{job.Archived=false;C.Save();d.Close();ShowTasks();ScrollJob(job);},Ui.Light,Ui.Blue);
                    row.Put(open,1);box.Children.Add(row.Space(0,6));
                }
            }
            d.AddAction("取消",d.Close);
            d.AddAction("任务列表",()=>{d.Close();ShowTasks();});
            d.AddAction("拆分任务",()=>{
                try{
                    string text=goal.Text.Trim();Util.Require(text.Length>0,"请输入要拆分的目标。");Util.CheckShare(text);
                    var a=members[leader.SelectedIndex];a.Validate(true);
                    var origin=C.Active;
                    d.Close();ShowTasks();RunAction(async()=>{
                        try{await C.PlanJob(text,a.Id);C.RoomState(origin).TaskDraft="";if(C.Active==origin){DrawTray();Notify("已拆分，请核对右侧分工再执行。");}}
                        catch(Exception ex){C.RoomState(origin).TaskDraft=text;Notify(origin.Title+" · "+Util.Message(ex));}
                    });
                }catch(Exception ex){d.Fail(Util.Message(ex));}
            },true);
            if(decision!=null){
                var plan=decision.Discussion.LastPlan();
                goal.Text=plan.Text+"\n验收方法\n"+plan.Checks;
                int index=members.FindIndex(a=>a.Id==plan.AgentId);
                if(index>=0)leader.SelectedIndex=index;
            }else goal.Text=C.RoomState(C.Active).TaskDraft;
            d.Loaded+=(s,e)=>goal.Focus();d.ShowDialog();
        }
        void ScrollJob(TeamJob job){
            Dispatcher.BeginInvoke(new Action(()=>{
                var element=FileItems.Children.OfType<FrameworkElement>().FirstOrDefault(e=>e.Uid==job.Id);
                if(element!=null)element.BringIntoView();
            }));
        }
        static string WorkStatus(WorkItem item){
            switch(item.Status){
                case "running":return "执行中";
                case "done":return "已完成";
                case "failed":return "失败";
                case "stopped":return "已停止";
                default:return "待执行";
            }
        }
        void DrawJobs(){
            var jobs=C.State.Jobs.Where(j=>j.RoomId==C.Active.Id&&!j.Archived).ToList();
            var add=Ui.LabelBtn("\uE710","新建任务",TaskCenter,Ui.Light,Ui.Blue);
            add.IsEnabled=!C.Busy;FileItems.Children.Add(add.Space(0,3,2,13));
            if(jobs.Count==0){TrayEmpty("\uE9D5","本群还没有待办","给出一个目标，拆分、调整分工，再依次执行。");return;}
            foreach(var job in jobs){
                int complete=job.Items.Count(i=>i.Status=="done");
                var title=Ui.G("*,a");title.Uid=job.Id;
                title.Put(Ui.T(Util.Compact(job.Goal,130),14,Ui.Ink,true,true).Space(0,0,7));
                title.Put(Ui.T(complete+" / "+job.Items.Count,12,Ui.Blue,true),1);
                FileItems.Children.Add(title.Space(4,3,5,6));
                var progress=Ui.G();progress.Height=5;progress.Background=Ui.B(Ui.Light);
                var bar=Ui.Box(null,complete==job.Items.Count?Ui.Ink:Ui.Accent,3);
                bar.HorizontalAlignment=HorizontalAlignment.Left;
                progress.SizeChanged+=(s,e)=>bar.Width=progress.ActualWidth*complete/Math.Max(1,job.Items.Count);
                progress.Put(bar);FileItems.Children.Add(progress.Space(3,2,5,10));
                int index=0;
                foreach(var item in job.Items){
                    var member=C.Settings.Agents.FirstOrDefault(a=>a.Id==item.Owner);
                    var p=Ui.Col();var head=Ui.G("a,*,a");
                    head.Put(Ui.Avatar(member==null?"?":member.Name,member==null?"blue":member.Color,25));
                    head.Put(Ui.T(member==null?"需重新分配":member.Name,12,Ui.Muted,true).Space(7,0,3),1);
                    string color=item.Status=="failed"?Ui.Red:item.Status=="done"?Ui.Green:item.Status=="running"?Ui.Blue:Ui.Muted;
                    head.Put(Ui.T(WorkStatus(item),12,color,true),2);p.Children.Add(head);
                    p.Children.Add(Ui.T((++index)+". "+item.Title,13,Ui.Ink,true,true).Space(0,7,0,4));
                    string detail=item.Status=="done"?item.Output:item.Status=="failed"?item.Problem:item.Instruction;
                    p.Children.Add(Ui.T(Util.Compact(detail,110),12,item.Status=="failed"?Ui.Red:Ui.Muted,false,true));
                    var actions=Ui.Row();
                    if(item.Status=="done"){
                        actions.Children.Add(Ui.Btn("定位回复",()=>{
                            var msg=C.Active.Messages.FirstOrDefault(m=>m.Id==item.MessageId);if(msg!=null)JumpTo(msg);
                        },"",Ui.Blue).Padded(4,3));
                    }else{
                        var edit=Ui.Btn("编辑分工",()=>EditJob(job,item),"",Ui.Muted).Padded(4,3);
                        var run=Ui.Btn(item.Status=="failed"?"重试此项":item.Status=="stopped"?"继续此项":"仅执行此项",
                            ()=>RunAction(()=>C.Dispatch(job,item)),Ui.Light,Ui.Blue).Padded(8,3);
                        run.ToolTip="只请求负责人一次，可能计费。";run.IsEnabled=edit.IsEnabled=!C.Busy;
                        actions.Children.Add(edit);actions.Children.Add(run.Space(6));
                    }
                    p.Children.Add(actions.Space(0,5));
                    FileItems.Children.Add(Ui.Box(p,Ui.White,10,Ui.M(11,10,11,7),Ui.Line).Space(0,0,3,7));
                }
                var footer=Ui.G("*,a");
                if(complete<job.Items.Count){
                    var run=Ui.Btn("执行待办",()=>RunAction(()=>C.Dispatch(job,null)),Ui.Accent,Ui.White);
                    run.IsEnabled=!C.Busy;run.ToolTip="将调用 "+(job.Items.Count-complete)+" 次，包含停止或失败的任务。";
                    footer.Put(run);
                }else footer.Put(Ui.T("全部任务已交付",13,Ui.Green,true));
                var archive=Ui.Btn("归档",()=>{C.EnsureFree();job.Archived=true;C.Save();DrawTrayContent();});
                archive.IsEnabled=!C.Busy;footer.Put(archive.Space(7),1);
                FileItems.Children.Add(footer.Space(0,2,3,16));
                FileItems.Children.Add(Ui.HRule().Space(0,0,0,14));
            }
        }
        internal void EditJob(TeamJob job,WorkItem item){
            if(!TeamAvailable())return;
            var members=C.Members();var d=new Sheet(this,"编辑分工",540,506);
            var title=Ui.Field(item.Title);title.Name="WorkTitle";title.MaxLength=80;
            var assignee=Ui.Options(members.Select(a=>a.Name+" · "+a.Provider),members.FindIndex(a=>a.Id==item.Owner));
            var detail=Ui.Field(item.Instruction,true);detail.Height=145;detail.MaxLength=1200;
            d.Field("任务名称",title);d.Field("负责人",assignee);d.Field("要求与验收条件",detail);
            d.AddAction("取消",d.Close);d.AddAction("保存分工",()=>{
                try{Util.Require(assignee.SelectedIndex>=0,"请指定负责人。");
                    C.EditWork(job,item,title.Text,members[assignee.SelectedIndex].Id,detail.Text);d.Close();DrawTrayContent();
                }catch(Exception ex){d.Fail(Util.Message(ex));}
            },true);d.ShowDialog();
        }
        internal void MemoryCenter(){MemoryCenter(null);}
        void MemoryCenter(Message decision){
            if(!TeamAvailable())return;
            if(C.AnyBusy){Notify("后台群聊仍在运行，请等完成后调整共享记忆。");return;}
            var state=C.State;
            var d=new Sheet(this,"项目记忆",640,745);
            var share=new CheckBox{Content="向当前工作区各群的参与助手发送已启用的记忆",IsChecked=state.UseMemory,Name="ShareMemory"};
            var privacy=Ui.Col(share,Ui.T("仅保存在当前工作区。开启共享后，记忆也会随任务和讨论发送。停用后不会再附加，之前发过的内容仍可能出现在聊天记录里。",12,Ui.Muted,false,true).Space(0,5));
            d.Body.Children.Add(Ui.Box(privacy,Ui.Surface,10,Ui.M(13,12,13,12)).Space(0,0,0,12));
            var list=Ui.Col();d.Body.Children.Add(list);
            var title=Ui.Field();title.Name="MemoryTitle";title.MaxLength=64;
            var body=Ui.Field("",true);body.Height=112;body.Name="MemoryBody";body.MaxLength=4000;
            d.Field("标题",Ui.Placeholder(title,"例如  项目架构、编码约定、产品决定"));
            d.Field("内容",Ui.Placeholder(body,"只保存今后需要沿用的事实和规则。不要记录账号和密钥。"));
            var enabled=new CheckBox{Content="共享开启时包含这条记忆",IsChecked=true};d.Body.Children.Add(enabled);
            if(decision!=null){
                var question=C.Active.Messages.FirstOrDefault(m=>m.Id==decision.Discussion.TopicId);
                title.Text=question==null?"项目决定":Util.Compact(question.Text,54);
                var plan=decision.Discussion.LastPlan();
                body.Text=plan.Text+"\n验收方法\n"+plan.Checks;
                enabled.IsChecked=false;
                d.Loaded+=(s,e)=>{body.Focus();body.BringIntoView();};
            }
            MemoryNote selected=null;
            Action clear=()=>{title.Clear();body.Clear();selected=null;enabled.IsChecked=true;};
            Action draw=null;
            draw=()=>{
                list.Children.Clear();
                list.Children.Add(Ui.T("已保存 "+state.Memory.Count+" 条  ·  启用 "+state.Memory.Count(n=>n.Enabled)+" 条",12,Ui.Muted,true).Space(0,0,0,8));
                foreach(var note in state.Memory){
                    var row=Ui.G("*,a,a");
                    var info=Ui.Col(Ui.T(note.Title+(note.Enabled?"":"  ·  已停用"),13,Ui.Ink,true),Ui.T(Util.Compact(note.Body,84),12,Ui.Muted).Space(0,3));
                    var edit=Ui.Btn(info,()=>{selected=note;title.Text=note.Title;body.Text=note.Body;enabled.IsChecked=note.Enabled;title.Focus();title.BringIntoView();},Ui.Surface).Padded(10,7);
                    edit.HorizontalContentAlignment=HorizontalAlignment.Stretch;row.Put(edit);
                    row.Put(Ui.Btn(note.Enabled?"停用":"启用",()=>{C.SaveMemory(note,note.Title,note.Body,!note.Enabled);if(selected==note)enabled.IsChecked=note.Enabled;draw();},"",Ui.Blue),1);
                    row.Put(Ui.Btn("删除",()=>{
                        if(MessageBox.Show(d,"从本项目删除「"+note.Title+"」？","删除记忆",MessageBoxButton.YesNo,MessageBoxImage.Question)!=MessageBoxResult.Yes)return;
                        C.RemoveMemory(note);if(selected==note)clear();draw();
                    },"",Ui.Red),2);
                    list.Children.Add(row.Space(0,0,0,7));
                }
            };
            draw();
            var save=Ui.Btn("保存记忆",()=>{
                try{
                    C.SaveMemory(selected,title.Text,body.Text,enabled.IsChecked==true);clear();draw();
                    d.Status.Foreground=Ui.B(Ui.Green);d.Fail("已保存到本机。共享开关需要单独保存。");
                }catch(Exception ex){d.Status.Foreground=Ui.B(Ui.Red);d.Fail(Util.Message(ex));}
            },Ui.Light,Ui.Blue);
            d.Body.Children.Add(Ui.Row(save,Ui.Btn("清空编辑框",clear).Space(8)).Space(0,11));
            d.AddAction("关闭",d.Close);
            d.AddAction("保存共享设置",()=>{state.UseMemory=share.IsChecked==true;C.Save();d.Close();DrawComposer();},true);
            d.ShowDialog();
        }
        internal static string UsageText(IEnumerable<UsageEntry> list){
            var entries=list.ToList();long tokens=entries.Sum(e=>(long)e.Tokens);
            string text=entries.Count+" 次调用  ·  "+tokens.ToString("N0")+" tokens";
            foreach(var group in entries.Where(e=>e.Cost.HasValue).GroupBy(e=>e.Currency))
                text+="  ·  ≈ "+group.Sum(e=>e.Cost.Value).ToString("0.########")+" "+group.Key;
            int subscriptions=entries.Count(e=>e.Subscription);
            if(subscriptions>0)text+="  ·  "+subscriptions+" 次使用订阅额度";
            int unpriced=entries.Count(e=>!e.Subscription&&!e.Cost.HasValue);
            if(unpriced>0)text+="  ·  "+unpriced+" 次未估价";
            return text;
        }
        internal void UsageCenter(){
            if(!LoadedProject||Switching)return;
            var d=new Sheet(this,"用量与费用",690,715);
            var daily=Ui.Col(Ui.T("今日 API 预算  ·  所有工作区",13,Ui.Ink,true),
                Ui.T(DayStatus("CNY"),12.5,Ui.Blue,false,true).Space(0,6),
                Ui.T(DayStatus("USD"),12.5,Ui.Blue,false,true).Space(0,4),
                Ui.T("包括已配置单价的连接测试。预留含进行中和未返回完整用量的调用，不等于账单。",11.5,Ui.Muted,false,true).Space(0,6));
            d.Body.Children.Add(Ui.Box(daily,Ui.Surface,10,Ui.M(13,11,13,11)).Space(0,0,0,12));
            var filter=Ui.Options(new[]{"当前工作区","当前群聊","今天 · 当前工作区","近 7 天 · 当前工作区"});
            var results=Ui.Col();
            d.Body.Children.Add(filter.Space(0,0,0,14));d.Body.Children.Add(results);
            Action draw=()=>{
                results.Children.Clear();
                var entries=C.State.Usage.Where(e=>filter.SelectedIndex==0||filter.SelectedIndex==1&&e.RoomId==C.Active.Id||
                    filter.SelectedIndex>=2&&e.At>=DateTime.Today.AddDays(filter.SelectedIndex==2?0:-6).ToUniversalTime().Ticks).ToList();
                results.Children.Add(Ui.Box(Ui.T(UsageText(entries),14,Ui.Blue,true,true),Ui.Light,10,Ui.M(14,12,14,12)).Space(0,0,0,14));
                foreach(var group in entries.GroupBy(e=>e.AgentId).OrderByDescending(g=>g.Count())){
                    var latest=group.Last();
                    var agent=C.Settings.Agents.FirstOrDefault(a=>a.Id==group.Key);
                    var row=Ui.G("a,*,a");
                    row.Put(Ui.Avatar(latest.Name,agent==null?"blue":agent.Color,34));
                    var detail=Ui.Col(Ui.T(latest.Name,14,Ui.Ink,true),Ui.T(UsageText(group),12.5,Ui.Ink,false,true).Space(0,4),
                        Ui.T("输入 "+group.Sum(x=>(long)(x.Input??0)).ToString("N0")+"   ·   输出 "+group.Sum(x=>(long)(x.Output??0)).ToString("N0")+
                            "   ·   缺明细 "+group.Count(x=>!x.Input.HasValue||!x.Output.HasValue)+"   ·   未完成 "+group.Count(x=>x.Status!="ok"),12,Ui.Muted,false,true).Space(0,3));
                    row.Put(detail.Space(12,0,6),1);
                    if(agent!=null){var b=Ui.Btn("设置单价",()=>{d.Close();EditAgent(agent);},Ui.Light,Ui.Blue);b.IsEnabled=!C.Busy;row.Put(b,2);}
                    results.Children.Add(Ui.Box(row,Ui.White,10,Ui.M(12,12,12,12),Ui.Line).Space(0,0,0,9));
                }
                results.Children.Add(Ui.T("按调用当时配置的每百万 tokens 输入和输出单价估算。缓存、折扣、套餐和缺少明细的请求可能造成偏差。不同币种分列，实际费用以服务商账单为准。",12,Ui.Muted,false,true).Space(0,6));
                results.Children.Add(Ui.T("统计当前工作区最近 10,000 次群聊、讨论、任务和 Git 审查调用。用量只合计已返回的数字，不含单独的连接测试。",12,Ui.Muted,false,true).Space(0,7));
            };
            filter.SelectionChanged+=(s,e)=>draw();draw();d.AddAction("关闭",d.Close,true);d.ShowDialog();
        }
    }
}
