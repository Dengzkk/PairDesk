using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Threading.Tasks;
using System.IO;

namespace PairDesk {
    partial class Tests {
        static async Task V060Ui(Controller c){
            var ids=c.Members().Select(a=>a.Id).ToList();
            var first=c.NewRoom("交易规则",ids);
            var second=c.NewRoom("交付检查",ids);
            main.RefreshAll(false);await WaitUi();
            main.SwitchRoom(first.Id);await WaitUi();
            var reply=new TaskCompletionSource<Answer>();
            c.Send=(a,s,p,l,t,k)=>reply.Task;
            main.Input.Text="@Codex 请梳理库存的变化。";Click(main.SendButton);await WaitUi();
            main.SwitchRoom(second.Id);await WaitUi();
            Pass(c.Active==second&&!c.Busy&&c.AnyBusy&&main.SendButton.IsEnabled==false,"Switch rooms while a response is in progress");
            main.Input.Text="未发送的独立草稿";
            Pass(Find<TextBlock>(main.RoomList).Any(t=>t.Text=="运行中"),"Background state is visible in the room list");
            main.ToastBox.Visibility=Visibility.Collapsed;
            Capture(main,"parallel-active");
            reply.SetResult(new Answer{Text="先检查可用库存，再核对预占数量。",Tokens=52});
            await WaitUi();
            Pass(!c.AnyBusy&&main.Input.Text=="未发送的独立草稿"&&Find<TextBlock>(main.RoomList).Any(t=>t.Text=="新回复"),"A late response marks the other room without overwriting this draft");
            main.SwitchRoom(first.Id);await WaitUi();
            Pass(main.Input.Text==""&&first.Messages.Last().Text.Contains("预占数量")&&second.Draft=="未发送的独立草稿","Returning to a background conversation reveals the completed answer");
            await TestSheet(()=>main.EditAgent(c.Members()[0]),s=>{
                var templates=Find<ComboBox>(s).FirstOrDefault(b=>b.Name=="RoleTemplates");
                Pass(templates!=null,"Agent settings offer a role template library");
                templates.SelectedItem="终审员";Click(FindBtn(s,"应用模板"));
                Pass(Find<CheckBox>(s).First(x=>x.Name=="PermFinal").IsChecked==true&&
                    Find<CheckBox>(s).First(x=>x.Name=="PermModify").IsChecked==false,"Template actions synchronize role instructions and permissions");
                Capture(s,"roles");
            });
            Pass(!c.Members()[0].FinalApprover,"Closing the editor leaves existing permissions intact");
            await TestSheetAsync(()=>Click(ReviewControl<Button>(main,"ChatTools")),async menu=>{
            await TestSheetAsync(()=>Click(FindBtn(menu,"知识库")),async s=>{
                var field=Find<TextBox>(s).First(x=>x.Name=="KnowledgeQuery");field.Text="TradeTip";
                Click(FindBtn(s,"搜索"));
                for(int i=0;i<20&&!Find<TextBlock>(s).Any(t=>t.Text.Contains("TradeTip.cs"));i++)await WaitUi();
                Pass(Find<TextBlock>(s).Any(t=>t.Text.Contains("TradeTip.cs")),"Knowledge results include the matching path and line");
                Capture(s,"knowledge");Click(FindBtn(s,"附上片段"));
            });
            });
            Pass(c.Files.Count==1&&c.Files[0].Text.Contains("TradeTip")&&!c.Busy,"Attaching a search result prepares a draft without sending");
            c.Files.Clear();main.RefreshAll(false);
            await TestSheet(()=>main.OpenSettings(),s=>{
                Find<TextBox>(s).Single(x=>x.Name=="DailyCny").Text="16.5";
                Find<TextBox>(s).Single(x=>x.Name=="DailyUsd").Text="0";
                Find<ComboBox>(s).Single(x=>x.Name=="ParallelLimit").SelectedIndex=3;
                Click(FindBtn(s,"保存设置"));
            });
            Pass(c.Settings.DailyCny==16.5m&&c.Settings.DailyUsd==0m&&c.Settings.MaxParallel==4,"Settings retain independent currency limits and the parallel cap");
            await TestSheet(()=>main.UsageCenter(),s=>{
                Pass(Find<TextBlock>(s).Any(x=>x.Text.Contains("每日上限 16.5")),"Usage screen exposes today's shared budget");
                Capture(s,"limits");
            });
            var original=main.MainArea.Background.ToString();
            await TestSheet(()=>main.OpenSettings(),s=>{
                var modes=Find<ComboBox>(s).FirstOrDefault(x=>x.Name=="Appearance");
                Pass(modes!=null,"Settings expose a light/dark appearance picker");
                modes.SelectedIndex=1;Click(FindBtn(s,"保存设置"));
            });
            await WaitUi();
            Pass(main.MainArea.Background.ToString()!=original&&main.Input.Foreground.ToString()!=main.Input.Background.ToString(),"Dark palette changes the open window and preserves input contrast");
            c.Settings.DailyCny=null;
            var existing=main.C.Active;
            c.SaveBoardItem(null,"契约","报价接口","库存为零时返回缺货状态，价格字段为空。","接口约定",true);
            c.SaveBoardItem(null,"目标","交易提示","玩家应能区分缺货、提交失败和成交成功。","验收范围",true);
            var active=c.NewRoom("库存规则评审",ids);active.Mode=Discussion.Mode;main.Tab=4;main.DrawTray();main.RefreshAll(true);
            Script(c,Plan("缺货时继续展示昨日价格。"),Vote("历史价格可能误导玩家。"),Vote(),
                Util.Json.Serialize(new{plan="库存为零时显示「暂时缺货」，隐藏现价并停用购买按钮。补货后重新获取价格，恢复下单。",checks="将库存从 1 调到 0，再补到 1，核对报价、购买按钮和成交记录。",open=""}),Vote(),Vote());
            await c.Ask("商品卖完了，还应该显示昨天的价格吗？请结合接口约定讨论。");
            main.SwitchRoom(existing.Id);await WaitUi();
            var pending=new TaskCompletionSource<Answer>();
            c.Send=(a,s,p,l,t,k)=>pending.Task;
            var run=c.Ask("@Codex 请核对异常订单。");
            main.SwitchRoom(active.Id);main.ToastBox.Visibility=Visibility.Collapsed;
            await WaitUi();main.FeedScroll.ScrollToEnd();await WaitUi();Capture(main,"dark-chat");
            pending.SetResult(new Answer{Text="已核对。",Tokens=55});await run;
            Pass(active.Messages.Last().Discussion.Outcome=="agreed"&&c.RoomState(existing).Unread,"Dark mode and the shared board retain a background room's unread state");
            await TestSheet(()=>main.DeliveryPreview(),s=>Pass(Find<TextBlock>(s).Any(t=>t.Text.Contains("报价接口")),"Delivery preview identifies shared board entries by title"));
            var old=c.Members()[0];old.CanPropose=false;
            main.RefreshAll(false);await WaitUi();
            Pass(Find<TextBlock>(main.DiscussionOptions).Any(t=>t.Text.Contains("主笔  Claude")),"Composer names the eligible proposer, not simply the first entered member");
            await TestSheet(()=>main.DeliveryPreview(),s=>Pass(Find<TextBlock>(s).Any(t=>t.Text.Contains("Claude   ·   主笔")),"Preview and composer agree on permission-based routing"));
            old.CanPropose=true;main.RefreshAll(false);
            await TestSheet(()=>main.OpenSettings(),s=>{
                Capture(s,"dark-settings");var modes=Find<ComboBox>(s).Single(x=>x.Name=="Appearance");
                Pass(modes.SelectedIndex==1,"Theme selection survives reopening settings");
                modes.SelectedIndex=0;Click(FindBtn(s,"保存设置"));
            });
            await WaitUi();Pass(main.MainArea.Background.ToString()==original,"Theme switches back without restarting or discarding messages");
            if(GitHistory.FindGit()!=null){
                var entry=Find<Button>(main).Any(b=>Find<TextBlock>(b).Any(t=>t.Text=="Git 版本"));
                main.Tab=1;main.DrawTray();await WaitUi();
                Pass(entry||Find<TextBlock>(main).Any(t=>t.Text=="Git 版本"),"The changes tab exposes local version control");
                await TestSheet(()=>Click(FindBtn(main,"Git 版本")),s=>{
                    var enabled=Find<CheckBox>(s).Single(x=>x.Name=="GitCheckpoints");
                    enabled.IsChecked=true;Click(FindBtn(s,"保存设置"));
                });
                Pass(c.State.GitCheckpoints,"Enabling local snapshots applies only to the current workspace");
                main.SwitchRoom(first.Id);c.Active.Mode=2;c.Settings.DailyCny=null;
                const string path="Assets/Scripts/MarketChart.cs";
                c.Attach(path,1,1);
                var json=Util.Json.Serialize(new{summary="增加报价图的时间范围。",edits=new[]{new{before="class MarketChart {}",after="class MarketChart { int days = 7; }"}}});
                Script(c,json,"结论：通过\n范围明确。","结论：通过\n需要再验证显示效果。");await c.Ask("添加一周的报价视图。");
                var change=first.Messages.Last(x=>x.Proposal!=null);c.Decide(change,true,true);await WaitUi();
                await TestSheet(()=>Click(FindBtn(main,"Git 版本")),s=>{
                    Capture(s,"git-history");
                    Pass(Find<TextBlock>(s).Any(t=>t.Text.Contains("MarketChart.cs")),"Saved checkpoints list their files and branch in the desktop client");
                });
            }
        }
    }
}
