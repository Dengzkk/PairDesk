using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace PairDesk {
    public partial class MainWindow {
        readonly HashSet<string> OpenDiscussions=new HashSet<string>();
        const string Amber=Ui.Warning,Warm=Ui.Light,Mint=Ui.Light;

        void ShowDiscussionBudget(List<Agent> team,string tip){
            var room=C.Active;
            int cycles=Discussion.AffordableRounds(team.Count,room.DiscussionRounds,room.DiscussionBudget);
            var line=Ui.G("*,a,a");
            string roles=team.Count<2?"至少选择两位成员":"主笔  "+team[0].Name+"   ·   "+(team.Count-1)+" 位复核";
            string budget=cycles==0?"检查讨论设置":"最多 "+cycles+" 轮  /  "+cycles*team.Count+" 次调用";
            line.Put(Ui.T(roles,12,Ui.Blue,true).Space(0,0,8));
            line.Put(Ui.T(budget,12,cycles==0?Ui.Red:Ui.Blue),1);
            line.Put(Ui.Glyph("\uE713",13,Ui.Blue).Space(8),2);
            DiscussionOptions.Content=line;
            FooterHint.Text=C.Busy?"按停止可结束讨论，已收到的回复会保留":
                "只讨论方案，不写入文件  ·  达成共识后提前结束  ·  Ctrl + P 预览";
            FooterHint.ToolTip=tip;
        }

        void ConfigureDiscussion(){
            if(!LoadedProject||Switching||C.Busy)return;
            var room=C.Active;
            List<Agent> team;
            string routing;
            try{team=C.Route(Input.Text,out routing,Discussion.Mode);}catch(UserError ex){Notify(ex.Message);return;}
            var dialog=new Sheet(this,"自主讨论",572,586);
            var body=dialog.Body;
            body.Children.Add(Ui.T("先提案，再独立复核",16,Ui.Ink,true));
            body.Children.Add(Ui.T("有人提出异议，主笔就根据反馈修订。全员明确同意且没有待决问题时提前结束。讨论只生成纪要，不会改动项目。",13,Ui.Muted,false,true).Space(0,5,0,15));
            var members=Ui.Col();
            for(int i=0;i<team.Count;i++){
                var a=team[i];
                var row=Ui.G("a,*,a");
                row.Put(Ui.Avatar(a.Name,a.Color,29));
                row.Put(Ui.T(a.Name,13,Ui.Ink,true).Space(10,0,8),1);
                row.Put(Ui.T(i==0?"主笔 · 提案与修订":"独立复核",12,i==0?Ui.Blue:Ui.Muted,i==0),2);
                members.Children.Add(row.Space(0,i==0?0:9));
            }
            if(team.Count==0)members.Children.Add(Ui.T("请先在群设置中添加助手。",13,Ui.Muted));
            body.Children.Add(Ui.Box(members,Ui.Surface,10,Ui.M(14,11,14,11)));
            body.Children.Add(Ui.T("按顺序选择首位有提案权的助手作为主笔，其余有复核权的成员独立评审。",12,Ui.Muted,false,true).Space(0,7,0,17));
            var choices=Ui.G("*,16,*");
            var rounds=Ui.Options(Enumerable.Range(1,Discussion.MaxRounds).Select(x=>x+" 轮"),room.DiscussionRounds-1);
            var budget=Ui.Options(Enumerable.Range(2,Discussion.MaxCalls-1).Select(x=>x+" 次"),room.DiscussionBudget-2);
            rounds.Name="DiscussionRounds";budget.Name="DiscussionBudget";
            choices.Put(Ui.Col(Ui.T("最多讨论",13,Ui.Ink,true).Space(0,0,0,6),rounds));
            choices.Put(Ui.Col(Ui.T("总调用上限",13,Ui.Ink,true).Space(0,0,0,6),budget),2);
            body.Children.Add(choices);
            var estimate=Ui.T("",13,Ui.Blue,true,true);
            body.Children.Add(Ui.Box(estimate,Ui.Light,9,Ui.M(12,9,12,9)).Space(0,14,0,8));
            body.Children.Add(Ui.T("每人每轮调用一次，失败也占用次数。剩余预算不够一整轮时停止。调用上限不等于费用上限。",12,Ui.Muted,false,true));
            dialog.AddAction("取消",dialog.Close);
            if(team.Count<2)dialog.AddAction("选择群成员",()=>{dialog.Close();GroupDialog(room);});
            var apply=dialog.AddAction("使用自主讨论",()=>{
                room.DiscussionRounds=rounds.SelectedIndex+1;room.DiscussionBudget=budget.SelectedIndex+2;
                room.Mode=Discussion.Mode;C.Save();dialog.Close();DrawComposer();Input.Focus();
            },true);
            Action update=()=>{
                int cycles=Discussion.AffordableRounds(team.Count,rounds.SelectedIndex+1,budget.SelectedIndex+2);
                apply.IsEnabled=cycles>0;
                estimate.Foreground=Ui.B(cycles>0?Ui.Blue:Ui.Red);
                estimate.Text=team.Count<2?"请至少选择两位成员。点名一位时不会自动加入其他成员。":
                    cycles==0?"每轮需要 "+team.Count+" 次调用，请提高总调用上限。":
                    team.Count+" 位成员 × "+cycles+" 轮，最多调用 "+team.Count*cycles+" 次";
            };
            rounds.SelectionChanged+=(s,e)=>update();budget.SelectionChanged+=(s,e)=>update();
            update();dialog.ShowDialog();
        }

        FrameworkElement DiscussionCard(Message report){
            var d=report.Discussion;
            bool running=d.Outcome=="running",agreed=d.Outcome=="agreed",expanded=OpenDiscussions.Contains(report.Id);
            string ink=running?Ui.Blue:agreed?Ui.Green:Amber;
            string bg=running?Ui.Light:agreed?Mint:Warm;
            var panel=Ui.Col();
            var header=Ui.G("a,*,a");
            header.Put(Ui.Box(Ui.Glyph(running?"\uE716":agreed?"\uE73E":"\uE946",16,ink),bg,9,Ui.M(9,9,9,9)));
            var label=d.Adopted?"群主已采纳":d.Heading();
            var summary=Ui.T(label,16,ink,true,true);
            string count=(running?"第 ":"")+d.Rounds.Count+" 轮  ·  "+d.Calls+" 次调用";
            header.Put(Ui.Col(summary,Ui.T("自主讨论  ·  "+count,11.5,Ui.Muted).Space(0,2)).Space(11,0,8),1);
            if(!running){
                var copy=Ui.Icon("\uE8C8","复制讨论纪要",()=>{Ui.ToClipboard(report.Text);Notify("已复制讨论纪要。");},Ui.Muted,14);
                header.Put(copy,2);
            }
            panel.Children.Add(header);
            var current=d.Rounds.LastOrDefault();
            if(current!=null){
                var badges=new WrapPanel();
                foreach(var t in current.Turns){
                    var color=t.Position=="agree"||t.Position=="plan"&&t.Issue==""?Ui.Green:
                        t.Issue!=""?Amber:t.AgentId==C.ActiveAgent&&running?Ui.Blue:Ui.Muted;
                    var tag=Ui.Row(Ui.Avatar(t.Name,t.Color,21),Ui.T(t.Name,12,Ui.Ink,true).Space(6),Ui.T(t.Status,12,color).Space(6));
                    badges.Children.Add(tag.Space(0,5,18,3));
                }
                panel.Children.Add(badges.Space(0,9,0,10));
                panel.Children.Add(Ui.HRule());
            }
            if(running){
                if(!expanded&&current!=null)foreach(var turn in current.Turns.Where(t=>t.Position!=""))
                    panel.Children.Add(DiscussionVoice(turn));
            }else{
                var plan=d.LastPlan();
                if(plan!=null){
                    panel.Children.Add(Ui.T(plan==current.Turns[0]?"方案":"上一轮方案",12,Ui.Muted,true).Space(0,13,0,4));
                    panel.Children.Add(Ui.Rich(plan.Text,C.Settings.Size));
                    panel.Children.Add(Ui.T("验收方法",12,Ui.Muted,true).Space(0,11,0,4));
                    panel.Children.Add(Ui.Rich(plan.Checks,C.Settings.Size));
                }
                var issues=d.OpenPoints().ToList();
                if(issues.Count>0){
                    var notes=Ui.Col(Ui.T("待解决",12.5,Amber,true));
                    foreach(var t in issues)notes.Children.Add(Ui.T(t.Name+"  ·  "+t.Issue,13,Ui.Ink,false,true).Space(0,4));
                    panel.Children.Add(Ui.Box(notes,Warm,8,Ui.M(12,9,12,10)).Space(0,11));
                }
            }
            if(current!=null){
                var actions=new WrapPanel();
                var toggle=Ui.Btn(expanded?"收起过程":"展开过程",()=>{
                    if(expanded)OpenDiscussions.Remove(report.Id);else OpenDiscussions.Add(report.Id);
                    DrawMessages(false);
                },"",Ui.Blue).Padded(6,5);
                actions.Children.Add(toggle.Space(0,2,8,2));
                if(!running){
                    var more=Ui.Btn("继续讨论",()=>StartFromReport(report,false),Ui.White,Ui.Muted,Ui.Line).Padded(11,6);
                    more.IsEnabled=!C.Busy;actions.Children.Add(more.Space(0,2,8,2));
                    if(agreed){
                        var approve=Ui.Btn(d.Adopted?"撤回采纳":"采纳方案",()=>{
                            C.Adopt(report,!d.Adopted);DrawMessages(false);
                        },d.Adopted?Ui.White:Ui.Accent,d.Adopted?Ui.Muted:Ui.White,d.Adopted?Ui.Line:"").Padded(12,6);
                        approve.IsEnabled=!C.Busy;
                        approve.ToolTip="仅更新本地决定，不会发送消息或修改文件。";
                        actions.Children.Add(approve.Space(0,2,8,2));
                        if(d.Adopted){
                            var tasks=Ui.Btn("转为任务",()=>TaskCenter(report),Ui.Light,Ui.Blue).Padded(10,6);
                            var pin=Ui.Btn("存为记忆",()=>MemoryCenter(report),Ui.Light,Ui.Blue).Padded(10,6);
                            tasks.IsEnabled=pin.IsEnabled=!C.Busy;
                            actions.Children.Add(tasks.Space(0,2,8,2));actions.Children.Add(pin.Space(0,2,8,2));
                            var change=Ui.Btn("准备修改",()=>StartFromReport(report,true),Ui.Accent,Ui.White).Padded(12,6);
                            change.ToolTip="把方案引用到协作修改草稿，保留原参与成员。";
                            change.IsEnabled=!C.Busy;actions.Children.Add(change.Space(0,2,0,2));
                        }
                    }
                    foreach(var t in current.Turns.Where(t=>t.Retry!=null)){
                        var target=t;
                        var retry=Ui.Btn((t.Position=="waiting"?"补充复核 · ":"重试 · ")+t.Name,()=>RunAction(()=>C.RetryDiscussion(report,target)),Ui.Light,Ui.Blue).Padded(9,6);
                        retry.IsEnabled=!C.Busy&&d.Calls<d.CallLimit;
                        retry.ToolTip=d.Calls>=d.CallLimit?"调用上限已到，可继续讨论并重新设置预算。":"只请求这一位，消耗一次调用。";
                        actions.Children.Add(retry.Space(0,2,8,2));
                    }
                    if(current.Turns.Any(t=>t.Retry!=null)&&d.Calls>=d.CallLimit)
                        panel.Children.Add(Ui.T("本次调用预算已用完，可选择「继续讨论」重新设置预算。",12,Amber,false,true).Space(0,10));
                }
                panel.Children.Add(actions.Space(0,13));
                if(expanded){
                    for(int i=0;i<d.Rounds.Count;i++){
                        var round=d.Rounds[i];
                        panel.Children.Add(Ui.HRule().Space(0,12));
                        panel.Children.Add(Ui.T("第 "+(i+1)+" 轮  ·  "+(i==0?"初稿":"修订"),12.5,Ui.Blue,true).Space(0,12));
                        foreach(var turn in round.Turns)panel.Children.Add(DiscussionVoice(turn));
                    }
                }
            }
            var card=Ui.Box(panel,Ui.White,14,Ui.M(18,16,18,15),Ui.Line).Space(0,0,4,20);
            card.Uid=report.Id;
            return card;
        }

        FrameworkElement DiscussionVoice(DiscussionTurn turn){
            var title=Ui.G("a,*,a");
            title.Put(Ui.Avatar(turn.Name,turn.Color,24));
            title.Put(Ui.T(turn.Name+"  ·  "+turn.Status,12.5,Ui.Ink,true).Space(8,0,6),1);
            if(C.Settings.ShowUsage&&turn.Tokens>0)title.Put(Ui.T(turn.Tokens+" tokens",11,Ui.Faint),2);
            var body=Ui.Col(title);
            if(turn.Text!="")body.Children.Add(Ui.T(turn.Text,13.5,Ui.Ink,false,true).Space(0,5));
            if(turn.Checks!="")body.Children.Add(Ui.T("验收方法  "+turn.Checks,13,Ui.Muted,false,true).Space(0,4));
            if(turn.Issue!="")body.Children.Add(Ui.T(turn.Issue,13,Amber,true,true).Space(0,5));
            return Ui.Box(body,Ui.Surface,9,Ui.M(12,10,12,11)).Space(0,9);
        }

        void StartFromReport(Message report,bool change){
            if(!String.IsNullOrEmpty(Input.Text)){Notify("请先处理当前草稿。");return;}
            try{
                string note=C.PrepareFromDiscussion(report,change);
                UpdatingDraft=true;Input.Text=C.Active.Draft;UpdatingDraft=false;
                DrawComposer();Input.Focus();Input.CaretIndex=Input.Text.Length;Notify(note);
            }catch(Exception ex){Notify(Util.Message(ex));}
        }
    }
}
