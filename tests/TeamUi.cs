using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;

namespace PairDesk {
    partial class Tests {
        static Task OpenChatTool(string name,Action<Sheet> check){
            return TestSheetAsync(()=>Click(ReviewControl<Button>(main,"ChatTools")),async menu=>{
                var button=FindBtn(menu,name);button.BringIntoView();await WaitUi();
                if(!button.IsVisible||!button.IsEnabled)throw new Exception("Project menu action not available: "+name);
                await TestSheet(()=>Click(button),check);
            });
        }
        static async Task TeamUi(Controller c,string rel){
            main.Width=1400;main.Height=900;
            var team=c.Members();
            c.NewRoom("版本发布",team.Select(a=>a.Id).ToList());main.RefreshAll(true);
            await WaitUi();
            var smoke=Script(c,"先做一次普通回复测试。");
            await c.Ask("@Codex 测试用量显示。");await WaitUi();
            Pass(smoke.Count==1&&Find<TextBlock>(main.Feed).Any(t=>t.Text.Contains("83 tokens")),"A response shows its recorded usage when enabled");
            c.Settings.ShowUsage=false;main.RefreshAll(false);await WaitUi();
            Pass(!Find<TextBlock>(main.Feed).Any(t=>t.Text.Contains("83 tokens")),"Hiding inline usage leaves the conversation uncluttered");
            c.Settings.ShowUsage=true;
            c.NewRoom("交易版本交付",team.Select(a=>a.Id).ToList());main.RefreshAll(true);await WaitUi();
            await TestSheet(()=>Click(ReviewControl<Button>(main,"ChatTools")),menu=>
                Pass(ReviewText(menu,"反馈信箱")&&ReviewText(menu,"设置"),"Feedback and settings have visible text buttons in the project menu"));
            await OpenChatTool("反馈信箱",s=>{
                Capture(s,"feedback");
                Pass(Find<TextBlock>(s).Any(t=>t.Text.Contains("公开"))&&Find<Button>(s).Any(b=>b.Content as string=="报告问题"),"Feedback warns about public visibility before opening GitHub");
            });
            await OpenChatTool("设置",s=>{
                Capture(s,"settings");
                var stream=Find<CheckBox>(s).Single(x=>x.Name=="Streaming");
                stream.IsChecked=false;Find<ComboBox>(s).Single(x=>x.Name=="TaskLimit").SelectedIndex=3;
                Click(FindBtn(s,"保存设置"));
            });
            Pass(!c.Settings.Streaming&&c.Settings.TaskLimit==4,"Streaming and task limit settings take effect");
            await TestSheet(()=>main.EditAgent(team[0]),s=>{
                Find<TextBox>(s).Single(x=>x.Name=="InputPrice").Text="3.25";
                Find<TextBox>(s).Single(x=>x.Name=="OutputPrice").Text="6.5";
                Click(FindBtn(s,"保存助手"));
            });
            Pass(c.Members()[0].InputPrice==3.25m&&c.Members()[0].OutputPrice==6.5m,"Agent editor saves both token rates");
            await OpenChatTool("项目记忆",s=>{
                Find<TextBox>(s).Single(x=>x.Name=="MemoryTitle").Text="交付要求";
                Find<TextBox>(s).Single(x=>x.Name=="MemoryBody").Text="使用中文输出，列出验收条件。";
                Click(FindBtn(s,"保存记忆"));
                Capture(s,"memory");
            });
            Pass(c.State.Memory.Count==1&&!c.State.UseMemory,"Saving a note does not enable automatic sharing");
            await OpenChatTool("项目记忆",s=>{
                var share=Find<CheckBox>(s).Single(x=>x.Name=="ShareMemory");share.IsChecked=true;
                Click(FindBtn(s,"保存共享设置"));
            });
            Pass(c.State.UseMemory,"Users explicitly opt into project context");
            await TestSheet(()=>main.DeliveryPreview(),s=>Pass(Find<TextBlock>(s).Any(t=>t.Text.Contains("交付要求")),"Delivery preview lists the enabled memory titles"));
            var split=Util.Json.Serialize(new{tasks=new[]{
                new{title="整理变更说明",owner="Codex",instruction="总结改动范围和上线风险。"},
                new{title="核对验收项",owner="Claude",instruction="检查回退方案和边界条件。"},
                new{title="编写发布文案",owner="产品评审",instruction="给用户一份简明的操作说明。"}
            }});
            var calls=Script(c,split,"新版支持缺货时暂停报价。",null,"缺货的商品会提示补货后再试。");
            await OpenChatTool("历史任务中心",s=>{
                Find<TextBox>(s).Single(x=>x.Name=="Goal").Text="安排城市贸易功能的上线检查与发布说明。";
                Capture(s,"task-center");Click(FindBtn(s,"拆分任务"));
            });
            while(c.Busy)await Task.Delay(30);
            await WaitUi();
            Pass(calls.Count==1&&main.Tab==3&&c.State.Jobs.First().Items.Count==3,"Goal generates a reviewable task board without auto-dispatch");
            await TestSheet(()=>Click(FindBtn(main,"编辑分工")),s=>{
                var title=Find<TextBox>(s).First(x=>x.Name=="WorkTitle");title.Text="整理版本变化";
                Click(FindBtn(s,"保存分工"));
            });
            Click(FindBtn(main,"执行待办"));while(c.Busy)await Task.Delay(30);
            await WaitUi();main.ToastBox.Visibility=Visibility.Collapsed;main.FeedScroll.ScrollToEnd();await WaitUi();Capture(main,"tasks");
            Pass(calls.Count==4&&calls[1].Contains("整理版本变化")&&calls[2].Contains("交付要求"),"Work executes the edited assignments with enabled project notes");
            calls=Script(c,"还需要测试恢复库存。");Click(FindBtn(main,"重试此项"));while(c.Busy)await Task.Delay(30);await WaitUi();
            Pass(calls.Count==1&&c.State.Jobs.First().Items.All(t=>t.Status=="done"),"One-click task retry only runs a failed assignment");
            await OpenChatTool("用量与预算",s=>{
                Capture(s,"usage");Pass(Find<TextBlock>(s).Any(t=>t.Text.Contains("tokens")),"Usage screen displays per-member token counts");
            });
            calls=Script(c,null,"我来补充。");await c.Ask("@Codex @Claude 限定重试范围。");await WaitUi();
            calls=Script(c,"已补上这一条。");Click(FindBtn(main,"单独重试"));while(c.Busy)await Task.Delay(30);await WaitUi();
            Pass(calls.Count==1&&c.Active.Messages.Last().Text=="已补上这一条。","Inline retry resends only a failed chat turn");
            c.Active.Mode=2;c.Attach(rel,1,5);c.Attach("Assets/Scripts/Portfolio.cs",1,1);
            string raw=Util.Json.Serialize(new{summary="调整提交确认并增加持仓数量。",files=new object[]{
                new{path=rel,edits=new[]{new{before="委托提交",after="委托已提交"}}},
                new{path="Assets/Scripts/Portfolio.cs",edits=new[]{new{before="class Portfolio {}",after="class Portfolio { int count; }"}}}
            }});
            calls=Script(c,raw,"两处修改范围明确。","建议执行回归测试。");
            await c.Ask("同时修改两处。");var m=c.Active.Messages.Last(x=>x.Proposal!=null);
            await TestSheet(()=>main.Review(m),s=>{
                Capture(s,"batch-review");
                Pass(Find<TextBlock>(s).Any(t=>t.Text.Contains("int count"))&&Find<TextBlock>(s).Any(t=>t.Text.Contains("委托已提交"))&&!FindBtn(s,"确认写入").IsEnabled,"Combined review displays every diff and starts unchecked");
            });
            c.Active.Mode=Discussion.Mode;c.Active.DiscussionRounds=1;
            calls=Script(c,Plan("缺货时继续显示昨日价格。"),Vote("应注明已缺货。"),Vote());
            await c.Ask("缺货商品怎样标价？");await WaitUi();
            main.Width=900;main.Height=630;await WaitUi();main.FeedScroll.ScrollToEnd();await WaitUi();Capture(main,"discussion-compact");
            Pass(main.Input.ActualWidth>275&&main.SendButton.ActualWidth>40&&main.FeedScroll.ViewportHeight>175,"Narrow discussion preserves reading and sending space");
            main.Width=1400;main.Height=880;main.Tab=0;main.DrawTray();await WaitUi();
            await LiveWindowTest(c);
        }
        static async Task LiveWindowTest(Controller c){
            var socket=new TcpListener(IPAddress.Loopback,0);socket.Start();
            var agent=c.Members()[0];string old=agent.Endpoint;
            try{
                var connected=new TaskCompletionSource<bool>();var release=new TaskCompletionSource<bool>();
                agent.Endpoint="http://127.0.0.1:"+((IPEndPoint)socket.LocalEndpoint).Port+"/v1";
                c.NewRoom("对话预览",c.Members().Select(a=>a.Id).ToList());
                c.Settings.Streaming=true;c.Send=Clients.Send;
                main.RefreshAll(true);await WaitUi();
                string body="data: {\"choices\":[{\"delta\":{\"content\":\"我会先检查库存为零的情况。\"}}]}\n\n: halfway\ndata: [DONE]\n\n";
                var server=Task.Run(()=>ServeOne(socket,200,body,true,async ()=>{connected.TrySetResult(true);await Task.WhenAny(release.Task,Task.Delay(6500));}));
                main.Input.Text="@Codex 帮我检查报价方案。";Click(main.SendButton);
                await Task.WhenAny(connected.Task,Task.Delay(3000));
                for(int n=0;n<20&&c.Preview=="";n++)await Task.Delay(60);
                await WaitUi();Capture(main,"streaming");
                Pass(c.Busy&&c.Preview.Contains("为零")&&main.LiveBox.IsVisible&&c.Active.Messages.Count==1,"The native window shows a live, unsaved partial response");
                Click(main.SendButton);
                for(int n=0;n<35&&c.Busy;n++)await Task.Delay(60);
                bool stopped=!c.Busy;
                release.TrySetResult(true);
                try{await server;}catch(IOException){}
                await WaitUi();
                Pass(stopped&&!main.LiveBox.IsVisible&&c.Active.Messages.Last().Kind=="notice"&&!main.Transcript().Contains("我会先检查"),"Stop promptly closes a stalled stream without saving partial text");
            }finally{agent.Endpoint=old;socket.Stop();}
        }
    }
}
