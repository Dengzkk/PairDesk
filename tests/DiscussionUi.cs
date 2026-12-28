using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace PairDesk {
    partial class Tests {
        static async Task DiscussionUi(Controller c,string rel,string full,string edit){
            c.NewRoom("城市贸易讨论",c.Enabled().Take(3).Select(a=>a.Id).ToList());
            main.RefreshAll(true);await WaitUi();
            var enter=Find<Button>(main).FirstOrDefault(b=>Find<TextBlock>(b).Any(t=>t.Text=="发起讨论"));
            Pass(enter!=null,"New group exposes a direct discussion entry");
            var initial=File.ReadAllBytes(full);
            var calls=Script(c,Plan("以基础价格除以当前库存比例，计算城市报价。"),Vote("库存为零时可能除零。"),Vote("玩家需要看到缺货原因。"),
                Util.Json.Serialize(new{plan="按城市库存分档定价。库存为零时暂停出售，显示「暂时缺货」，补货后恢复报价。",checks="分别用 0、1 和满库存下单，核对缺货提示、成交价格和补货后的恢复状态。",open=""}),
                Util.Json.Serialize(new{vote="agree",comment="零库存会提前返回，避免除零。",issue=""}),
                Util.Json.Serialize(new{vote="agree",comment="缺货原因明确，补货后也有恢复路径。",issue=""}));
            main.Input.Text="城市贸易里，缺货时怎么处理报价？请先讨论再给我方案。";
            await TestSheet(()=>Click(enter),sheet=>{
                var rounds=Find<ComboBox>(sheet).Single(b=>b.Name=="DiscussionRounds");
                var callsBox=Find<ComboBox>(sheet).Single(b=>b.Name=="DiscussionBudget");
                rounds.SelectedIndex=2;callsBox.SelectedItem="2 次";
                Pass(!FindBtn(sheet,"使用自主讨论").IsEnabled,"Too little budget disables the discussion switch");
                callsBox.SelectedItem="9 次";
                sheet.UpdateLayout();Capture(sheet,"discussion-settings");
                Click(FindBtn(sheet,"使用自主讨论"));
            });
            Pass(c.Active.Mode==Discussion.Mode&&c.Active.DiscussionRounds==3&&c.Active.DiscussionBudget==9&&calls.Count==0,"Settings configure this group without sending");
            c.Attach(rel,1,5);main.RefreshAll(false);await WaitUi();
            await TestSheet(()=>main.DeliveryPreview(),sheet=>{
                Capture(sheet,"discussion-preview");
                Pass(Find<TextBlock>(sheet).Any(b=>b.Text.Contains("9 次调用"))&&Find<TextBlock>(sheet).Any(b=>b.Text.Contains("主笔"))&&calls.Count==0,"Preview shows the actual worst-case calls and who drafts");
            });
            Click(main.SendButton);while(c.Busy)await Task.Delay(30);
            await WaitUi();
            var result=c.Active.Messages.Last();
            Pass(calls.Count==6&&result.Discussion.Outcome=="agreed"&&main.Input.Text==""&&main.Feed.Children.OfType<FrameworkElement>().Any(el=>el.Uid==result.Id),"Send button produces an in-feed consensus in two rounds");
            main.FeedScroll.ScrollToEnd();await WaitUi();Capture(main,"discussion-agreed");
            Click(FindBtn(main,"展开过程"));await WaitUi();
            Pass(Find<TextBlock>(main.Feed).Any(t=>t.Text.Contains("库存为零时可能除零")),"Expanding the process reveals superseded objections");
            main.FeedScroll.ScrollToEnd();await WaitUi();Capture(main,"discussion-detail");
            Click(FindBtn(main,"收起过程"));await WaitUi();
            Click(FindBtn(main,"采纳方案"));await WaitUi();
            Pass(calls.Count==6&&c.Files.Count==0&&File.ReadAllBytes(full).SequenceEqual(initial),"Adoption is local, incurs no extra calls and writes no code");
            Pass(Find<TextBlock>(main).Any(t=>t.Text=="转为任务")&&Find<TextBlock>(main).Any(t=>t.Text=="存为记忆"),"Accepted decision connects to tasks and project memory");
            await TestSheet(()=>Click(FindBtn(main,"转为任务")),s=>{
                Pass(Find<TextBox>(s).Single(b=>b.Name=="Goal").Text.Contains("补货后恢复报价"),"Accepted plan pre-fills a task goal without invoking an assistant");
            });
            await TestSheet(()=>Click(FindBtn(main,"存为记忆")),s=>{
                Pass(Find<TextBox>(s).Single(b=>b.Name=="MemoryBody").Text.Contains("补货后恢复报价"),"Project decision is editable before saving to memory");
            });
            Pass(c.State.Jobs.Count==0&&c.State.Memory.Count==0&&calls.Count==6,"Closing either handoff leaves no tasks, notes or charges");
            main.Input.Text="先保留这段草稿";Click(FindBtn(main,"准备修改"));await WaitUi();
            Pass(main.Input.Text=="先保留这段草稿"&&c.Active.Mode==Discussion.Mode,"Handoff refuses to replace unsent input");
            main.Input.Clear();main.ToastBox.Visibility=Visibility.Collapsed;Click(FindBtn(main,"准备修改"));await WaitUi();
            Pass(c.Active.Mode==2&&c.Active.QuoteId==result.Id&&c.Files.Count==1&&c.Files[0].Path==rel&&c.Files[0].First==1&&c.Files[0].Last==5&&calls.Count==6,"Approved handoff prepares a quoted draft and restores the exact unchanged selection");
            Pass(main.Transcript().Contains("库存为零时可能除零")&&main.Transcript().Contains("已采纳"),"Markdown export includes earlier objections and local adoption");
            main.FeedScroll.ScrollToEnd();await WaitUi();Capture(main,"discussion-handoff");
            var changes=Script(c,edit,"应补充一个失败分支用例。","无其他问题。");
            Click(main.SendButton);while(c.Busy)await Task.Delay(30);await WaitUi();
            Pass(changes.Count==3&&changes[0].Contains("补货后恢复报价")&&c.Active.Messages.Any(m=>m.Proposal!=null&&m.Proposal.Reviewed==2)&&File.ReadAllBytes(full).SequenceEqual(initial),"Prepared change is reviewed and still needs the owner's separate write confirmation");
            c.Save();
        }
    }
}
