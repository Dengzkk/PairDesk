using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace PairDesk {
    partial class Tests {
        static T ReviewControl<T>(DependencyObject root,string name) where T:FrameworkElement {
            var found=Find<T>(root).FirstOrDefault(b=>b.Name==name&&b.IsVisible);
            if(found==null)throw new Exception("Visible control missing: "+name);
            return found;
        }
        static async Task UntilReview(Func<bool> ready,string label){
            var limit=DateTime.UtcNow.AddSeconds(35);
            while(!ready()&&DateTime.UtcNow<limit)await Task.Delay(75);
            if(!ready())throw new TimeoutException("Waiting for "+label);
            await WaitUi();
        }
        static bool ReviewText(DependencyObject element,string text){
            return Find<TextBlock>(element).Any(t=>t.IsVisible&&t.Text.Contains(text));
        }
        static void CheckReviewBox(CheckBox box){
            if(!box.IsEnabled)throw new Exception("Expected an enabled choice: "+AutomationProperties.GetName(box));
            box.IsChecked=box.IsChecked!=true;box.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        static void CaptureAt(Window w,string name,double factor){
            w.UpdateLayout();
            int width=(int)Math.Ceiling(w.ActualWidth*factor),height=(int)Math.Ceiling(w.ActualHeight*factor);
            var pixel=new RenderTargetBitmap(width,height,96*factor,96*factor,PixelFormats.Pbgra32);
            pixel.Render(w);var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(pixel));
            using(var file=File.Create(Path.Combine(output,name+".png")))png.Save(file);
        }
        static bool OnWindow(Window window,FrameworkElement control){
            if(!control.IsVisible||control.ActualWidth<22||control.ActualHeight<18)return false;
            var p=control.TranslatePoint(new Point(0,0),window);
            return p.X>=-1&&p.Y>=-1&&p.X+control.ActualWidth<=window.ActualWidth+1&&p.Y+control.ActualHeight<=window.ActualHeight+1;
        }
        const string ServicePath="Services/OrderTotals.cs",PagePath="Services/PageQuery.cs";
        static string ServiceVersion(string expression){
            return "using System;\nusing System.Linq;\n\nnamespace Greenfield.Orders {\n    public static class OrderTotals {\n"+
                "        public static decimal Mean(int[] amounts) {\n            var values = amounts.Where(x => x > 0).ToArray();\n"+
                "            if (values.Length == 0) return 0m;\n            "+expression+
                "\n        }\n    }\n}\n";
        }
        static string GitUiFixture(string workspace,params string[] args){
            var options=new[]{"-c","user.name=Example","-c","user.email=offline@localhost","-c","core.autocrlf=false","-c","core.hooksPath=NUL",
                "-c","core.fsmonitor=false","-c","commit.gpgSign=false","-c","core.excludesFile=.git/info/exclude"};
            var cap=ProcessTree.Run(GitHistory.FindGit(),options.Concat(args).ToArray(),workspace,"",15000,CancellationToken.None);
            if(cap.ExitCode!=0)throw new Exception("UI repository fixture failed "+args.First()+": "+cap.Error);
            return cap.Output.Trim();
        }
        static string MockReview(bool final){
            if(!final)return ReviewReply("approve","普通金额输入看起来符合要求，极端页码和中点舍入仍需实测。");
            return ReviewReply("reject","需要先明确中点规则，并检查分页边界。",new{
                severity="阻断",path=ServicePath,side="new",line=9,cause="均值在中点时可能少算一分",
                trigger="199 笔金额为 1，另 1 笔为 2。平均值恰好为 1.005。",
                expected="按金额约定保留两位小数，中点远离零，应得到 1.01。",
                basis="先用 double 计算均值，二进制近似值可能略小于中点，舍入后可能得到 1.00。",
                test="用相同输入比较 decimal 与 double 路径，并断言结果为 1.01。",rule="金额精度与舍入 v1"},
                new{severity="风险",path=PagePath,side="new",line=4,cause="分页偏移量可能溢出",trigger="页码为 int.MaxValue，每页 2 条。",
                expected="返回空页。",basis="两个 int 相乘可能产生负值。",test="核对首尾页和超大页码。",rule="分页边界 v1"});
        }
        static async Task V070Ui(){
            var priorWindow=main;bool darkBefore=priorWindow!=null&&priorWindow.C.Settings.DarkMode;
            string workspace=Path.Combine(dir,"青禾订单"),data=Path.Combine(dir,"review-ui-data");
            Directory.CreateDirectory(Path.Combine(workspace,"Services"));
            var c=new Controller(data);c.Settings.Agents.Clear();c.Settings.CheckUpdates=false;
            int calls=0;var requests=new List<string>();
            var gate=new TaskCompletionSource<Answer>();
            c.Send=(a,sys,body,level,timeout,ct)=>{
                calls++;requests.Add(body);
                return calls==1?gate.Task:Task.FromResult(new Answer{Text=MockReview(a.FinalApprover),Model=a.Model,Tokens=384});
            };
            var w=new MainWindow(c){Width=1440,Height=900,Left=15,Top=15,WindowStartupLocation=WindowStartupLocation.Manual,ShowActivated=false,ShowInTaskbar=false};
            try{
                w.Show();await w.Start(workspace);w.Timer.Stop();await w.LastGitRead;await WaitUi();
                Click(ReviewControl<Button>(w,"ProjectOverview"));await w.LastGitRead;await WaitUi();
                Pass(w.CurrentPage=="overview"&&ReviewText(w.ProjectPage,"查看文件")&&calls==0&&
                    !Find<Button>(w.ProjectPage).Any(b=>b.Name=="ContinueReview"),"Non-Git overview offers files and no fake history, with zero model calls");
                Capture(w,"v070-no-repo");
                if(GitHistory.FindGit()==null){Console.WriteLine("SKIP native Git review requires Git");return;}
                GitUiFixture(workspace,"init","-q","-b","main","--template=");
                Click(ReviewControl<Button>(w,"RefreshGit"));await w.LastGitRead;await WaitUi();
                Pass(w.ProjectScan.Error==""&&w.ProjectScan.Head==""&&ReviewText(w.ProjectPage,"没有 Git 改动")&&calls==0,"Empty branch is actionable without model configuration");
                string service=Path.Combine(workspace,ServicePath),page=Path.Combine(workspace,PagePath);
                File.WriteAllText(service,ServiceVersion("return values.Sum() / values.Length;"),Util.Utf);
                string oldPage="namespace Greenfield.Orders {\n    public static class PageQuery {\n        public static long Skip(int page, int size) {\n            return page * size;\n        }\n    }\n}\n";
                File.WriteAllText(page,oldPage,Util.Utf);
                File.WriteAllText(Path.Combine(workspace,"README.md"),"# 青禾订单\n",Util.Utf);
                GitUiFixture(workspace,"add","--",".");GitUiFixture(workspace,"commit","-qm","baseline");
                Click(ReviewControl<Button>(w,"RefreshGit"));await w.LastGitRead;await WaitUi();
                Pass(w.ProjectScan.Files.Count==0&&!Find<Button>(w.ProjectPage).Any(b=>b.Name=="CheckChanges"),"Clean repository has refresh without an empty review command");
                var staged=ServiceVersion("return decimal.Round(values.Average(x => (decimal)x), 2);");
                var working=ServiceVersion("return (decimal)Math.Round(values.Average(), 2, MidpointRounding.AwayFromZero);");
                File.WriteAllText(service,staged,Util.Utf);GitUiFixture(workspace,"add","--",ServicePath);
                File.WriteAllText(service,working,Util.Utf);File.WriteAllText(page,oldPage.Replace("page * size","(page - 1) * size"),Util.Utf);
                File.WriteAllText(Path.Combine(workspace,"本机备忘.md"),"LOCAL_NOTE_MUST_NOT_BE_SENT",Util.Utf);
                File.WriteAllText(Path.Combine(workspace,".env"),"SECRET_UI_FIXTURE",Util.Utf);
                File.WriteAllText(Path.Combine(workspace,"Services","新规则.cs"),"class NewRule {}\n",Util.Utf);
                string beforeIndex=Util.Digest(File.ReadAllBytes(Path.Combine(workspace,".git","index")));
                string beforeHead=GitUiFixture(workspace,"rev-parse","HEAD");
                await c.Refresh(true);Click(ReviewControl<Button>(w,"RefreshGit"));await w.LastGitRead;await WaitUi();
                Click(ReviewControl<Button>(w,"CheckChanges"));await w.LastGitRead;await WaitUi();
                Pass(w.CurrentPage=="review"&&w.ReviewCode!=null&&!w.startReview.IsEnabled&&w.reviewDraft.Options.Files.Count==2&&
                    w.outbound.Error!=""&&calls==0,"Zero reviewers can inspect tracked diffs locally, untracked files stay unchecked");
                Capture(w,"v070-no-agent");
                var lead=new Agent{Name="开发助手",Provider="OpenAI 兼容",Endpoint="http://127.0.0.1:1/v1",Model="local-writer",CanReview=false};
                var api=new Agent{Name="边界检查",Provider="OpenAI 兼容",Endpoint=lead.Endpoint,Model="local-review",Role="核对业务边界与异常输入",CanModify=false};
                var final=new Agent{Name="质量终审",Provider="OpenAI 兼容",Endpoint=lead.Endpoint,Model="local-final",Role="独立检查数值与分页规则",FinalApprover=true,CanModify=false};
                c.Settings.Agents.AddRange(new[]{lead,api,final});c.Active.Members=c.Settings.Agents.Select(a=>a.Id).ToList();
                var room=c.Active;room.Title="订单金额复核";room.Draft="请保留我正在写的消息。";
                var quote=new Message{Sender="user",Name="我",Text="仅留在原群的引用"};room.Messages.Add(quote);room.QuoteId=quote.Id;
                var board1=c.SaveBoardItem(null,"契约","金额精度与舍入","金额使用十进制，保留两位小数，中点远离零。","",true);
                var board2=c.SaveBoardItem(null,"契约","分页边界","页码从 1 开始，超出范围返回空页。","",true);
                c.State.UseMemory=true;var memory=c.SaveMemory(null,"接口兼容","保持已发布的调用签名不变。",true);
                w.SwitchRoom(room.Id);await WaitUi();c.Attach(ServicePath,7,10);w.RefreshAll(false);await WaitUi();
                Pass(w.ChatVisible&&w.Input.Text==room.Draft&&w.Input.Text.Length>0&&w.SendButton.IsEnabled,"Selecting the current group leaves review and restores its composer");
                var another=c.NewRoom("库存核算",room.Members.ToList());another.Draft="另一群的草稿";c.Choose(room.Id);
                Click(w.OverviewButton);await w.LastGitRead;await WaitUi();
                Pass(!w.ChatVisible&&!w.SendButton.IsEnabled&&!w.Input.IsVisible&&c.Files.Count==1&&room.QuoteId==quote.Id,"Hidden chat input is disabled without losing attachments or the quote");
                var key=new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(w),0,Key.Enter){RoutedEvent=Keyboard.PreviewKeyDownEvent};
                w.Input.RaiseEvent(key);await WaitUi();
                Pass(calls==0&&room.Draft.Contains("保留"),"An Enter routed to the hidden composer cannot start an assistant");
                w.Tab=1;w.DrawTray();await WaitUi();
                Click(ReviewControl<Button>(w,"InspectorReview"));await w.LastGitRead;await WaitUi();
                Click(ReviewControl<Button>(w,"ReviewStaged"));await WaitUi();
                Pass(w.outbound.Payload.Contains("decimal.Round")&&!w.outbound.Payload.Contains("Math.Round")&&
                    w.outbound.Payload.Contains("金额精度")&&w.outbound.Payload.Contains("接口兼容")&&w.outbound.Budget.Contains("费用未知")&&
                    w.startReview.IsEnabled,"Inspector starts the same review and staged preview contains only the index and selected shared rules");
                Click(ReviewControl<Button>(w,"ReviewUnstaged"));await WaitUi();
                foreach(string id in new[]{api.Id,final.Id,board1.Id,board2.Id,memory.Id}){
                    var chooser=Find<CheckBox>(w.ProjectPage).FirstOrDefault(b=>(b.Tag as string)==id);
                    if(chooser!=null&&chooser.IsChecked!=true)CheckReviewBox(chooser);
                }
                var share=Find<CheckBox>(w.rightPane).First(b=>(b.Tag as string)==memory.Id);
                CheckReviewBox(share);await WaitUi();
                Pass(!w.outbound.Payload.Contains("接口兼容")&&!w.outbound.Payload.Contains("LOCAL_NOTE")&&!w.outbound.Payload.Contains("SECRET_UI_FIXTURE")&&calls==0,
                    "Narrowing project memory and switching scope incurs no cost and excludes private material");
                var search=ReviewControl<TextBox>(w,"FilterReviewFiles");search.Text="本机备忘";await WaitUi();
                var local=Find<CheckBox>(w.leftPane).Single(b=>b.Tag is GitReviewFile);
                CheckReviewBox(local);await WaitUi();
                Pass(w.outbound.Payload.Contains("LOCAL_NOTE_MUST_NOT_BE_SENT")&&w.reviewDraft.Options.Files.Count==3,"Untracked content appears only after explicit selection");
                Click(ReviewControl<Button>(w,"ReviewClearAll"));search.Clear();Click(ReviewControl<Button>(w,"ReviewSelectAll"));await WaitUi();
                Pass(!w.outbound.Payload.Contains("LOCAL_NOTE")&&w.reviewDraft.Options.Files.Count==2,"Select-all never opts into untracked files");
                var target=w.ProjectScan.Files.First(f=>f.Path==ServicePath&&f.Scope=="unstaged");
                Click(Find<Button>(w.leftPane).Single(b=>b.Tag==target));await WaitUi();
                Click(ReviewControl<Button>(w,"NarrowReview"));await WaitUi();
                int row=target.Diff.Rows.FindIndex(r=>r.Op=="+")+1;
                ReviewControl<TextBox>(w,"ReviewFrom").Text=row.ToString();ReviewControl<TextBox>(w,"ReviewTo").Text=row.ToString();
                Pass(!w.startReview.IsEnabled&&!w.actualDelivery.IsVisible&&calls==0,"An unfinished row edit cannot accidentally send the previous complete diff");
                Click(ReviewControl<Button>(w,"ApplyReviewRange"));await WaitUi();
                Pass(w.outbound.Payload.Contains("Math.Round")&&!w.outbound.Payload.Contains("decimal.Round")&&!w.outbound.Payload.Contains("values.Length")&&calls==0,
                    "Single-row selection removes deleted code and context from the actual outbound payload");
                Click(ReviewControl<Button>(w,"ReadGitAgain"));await w.LastGitRead;await WaitUi();
                Pass(w.reviewDraft.Options.Files.Single(f=>f.Path==ServicePath).FirstRow==row,"Refreshing unchanged diffs preserves selected rows");
                Click(FindBtn(w.centerPane,"全部差异"));await WaitUi();
                Click(ReviewControl<Button>(w,"ShowReviewPayload"));await WaitUi();
                Pass(ReviewControl<TextBox>(w,"ReviewPayload").Text==w.outbound.Payload&&calls==0,"Actual payload viewer is byte-for-byte the confirmed JSON before transport");
                var outboundTabs=ReviewControl<ComboBox>(w,"OutboundTabs");
                outboundTabs.SelectedIndex=2;await WaitUi();
                Pass(ReviewControl<TextBox>(w,"ReviewPayload").Text==w.outbound.Recipients[1].System,
                    "Each actual system instruction is visible separately from the common payload");
                var recipientBox=Find<CheckBox>(w.rightPane).Single(b=>(b.Tag as string)==final.Id);
                CheckReviewBox(recipientBox);await WaitUi();
                Pass(outboundTabs.Items.Count==2&&outboundTabs.SelectedIndex==0&&ReviewControl<TextBox>(w,"ReviewPayload").Text==w.outbound.Payload,
                    "Removing a recipient immediately removes its system tab from an open preview");
                CheckReviewBox(recipientBox);await WaitUi();
                Pass(outboundTabs.Items.Count==3&&calls==0,"Re-selecting a reviewer refreshes the open preview without charging");
                Click(FindBtn(w.centerPane,"返回差异"));await WaitUi();
                w.ToastBox.Visibility=Visibility.Collapsed;Capture(w,"v070-scope-light");
                var payload=w.outbound.Payload;Click(ReviewControl<Button>(w,"ToggleTheme"));await WaitUi();
                Pass(w.outbound.Payload==payload&&w.reviewDraft.Options.Files.Count==2&&calls==0,"Live theme change retains exact preview and recipients");
                Capture(w,"v070-scope-dark");
                w.Width=850;w.Height=600;await WaitUi();
                Pass(OnWindow(w,w.startReview)&&w.centerPane.ActualWidth>350&&w.CompactMenu.IsVisible&&w.Side.Visibility==Visibility.Collapsed,
                    "850x600 keeps the main diff, start action and project navigation reachable");
                if(!w.leftPane.IsVisible){Click(w.filesSwitch);await WaitUi();}
                Pass(w.leftPane.IsVisible&&!w.rightPane.IsVisible,"Compact file switch can return to the list after viewing the outbound payload");
                Click(w.detailsSwitch);await WaitUi();
                Pass(w.rightPane.IsVisible&&w.centerPane.ActualWidth>=350&&OnWindow(w,w.startReview),"Compact preview can open beside the diff without covering consent");
                Capture(w,"v070-compact");CaptureAt(w,"v070-compact-125",1.25);CaptureAt(w,"v070-compact-150",1.5);
                w.Width=1440;w.Height=900;await WaitUi();
                Click(w.startReview);await UntilReview(()=>calls==1,"first independent review call");
                Pass(w.CurrentPage=="report"&&c.Busy&&c.State.Reviews.Count==1&&w.currentReport.Status=="running","Confirmed review opens a bound running report");
                Click(ReviewControl<Button>(w,"ToggleTheme"));await WaitUi();
                Pass(c.Busy&&ReviewText(w.ProjectPage,"独立复核"),"Theme remains switchable during a live review with progress visible");
                w.SwitchRoom(another.Id);await WaitUi();w.Input.Text="另一群继续编辑";await WaitUi();
                Click(w.OverviewButton);await w.LastGitRead;await WaitUi();
                Pass(ReviewText(w.ProjectPage,"订单金额复核")&&ReviewText(w.ProjectPage,"停止")&&calls==1,"Overview exposes a live task in its originating group with independent stop");
                w.SwitchRoom(another.Id);await WaitUi();
                gate.SetResult(new Answer{Text=MockReview(false),Model=api.Model,Tokens=268});
                await UntilReview(()=>!c.AnyBusy,"all independent reviewers");
                var report=c.State.Reviews.Single();
                Pass(another.Draft=="另一群继续编辑"&&w.Input.Text==another.Draft&&c.RoomState(room).Unread&&room.QuoteId==quote.Id&&
                    c.RoomState(room).Files.Count==1&&report.RoomId==room.Id&&report.Turns.Count==2&&report.Issues.Count==2&&calls==2,
                    "Late review responses never overwrite another group, original quote or attachments");
                Pass(requests.All(body=>body==payload)&&report.Status=="incomplete"&&report.Uncovered.Count>=3&&report.CanChallenge(),
                    "Both reviewers receive one identical authorized candidate; missing files and disagreement remain visible");
                Click(w.OverviewButton);await w.LastGitRead;await WaitUi();
                w.Tab=4;w.DrawTray();w.ToastBox.Visibility=Visibility.Collapsed;await WaitUi();Capture(w,"v070-overview");
                Click(ReviewControl<Button>(w,"ContinueReview"));await w.LastGitRead;await WaitUi();
                Pass(c.Active==room&&w.CurrentPage=="report"&&w.currentIssue.Severity=="阻断"&&ReviewText(w.ProjectPage,"仅静态复核")&&
                    Find<Grid>(w.centerPane).Any(el=>el.Name=="LocatedReviewLine")&&!Find<Button>(w.ProjectPage).Any(b=>(b.Content as string)=="确认写入"),
                    "Report prioritizes blockers, locates the reviewed line and exposes no external write affordance");
                w.ToastBox.Visibility=Visibility.Collapsed;Capture(w,"v070-report-light");
                await TestSheet(()=>Click(ReviewControl<Button>(w,"ReportScope")),s=>{
                    Pass(ReviewText(s,"未覆盖")&&ReviewText(s,"分页边界")&&ReviewText(s,"未跟踪"),"Scope details distinguish excluded files and the exact shared board");
                    Capture(s,"v070-coverage");
                });
                await TestSheet(()=>Click(ReviewControl<Button>(w,"ChallengeReview")),s=>{
                    Pass(ReviewText(s,"费用未知")&&calls==2,"Dispute follow-up requires an additional explicit budget confirmation");
                    Click(FindBtn(s,"取消"));
                });
                Click(ReviewControl<Button>(w,"ToggleTheme"));await WaitUi();Capture(w,"v070-report-dark");
                Click(Find<Button>(w.leftPane).First(b=>b.Tag is ReviewIssue&&((ReviewIssue)b.Tag).Severity=="风险"));await WaitUi();
                Pass(w.currentIssue.Path==PagePath&&ReviewText(w.centerPane,PagePath)&&ReviewText(w.rightPane,"负值"),
                    "Selecting a different finding updates both reviewed location and evidence");
                Click(ReviewControl<Button>(w,"ResolveIssue"));await WaitUi();
                Pass(w.currentIssue.Handled&&ReviewText(w.rightPane,"重新打开"),"Issue handling is reversible and persists without another call");
                await TestSheetAsync(()=>Click(ReviewControl<Button>(w,"StartReviewRevision")),async s=>{
                    await UntilReview(()=>Find<TextBox>(s).Any(b=>b.Name=="RevisionInstruction"),"revision draft");
                    Pass(Find<TextBox>(s).Any(b=>b.Name=="RevisionFirst0")&&calls==2&&room.Draft.Contains("保留"),
                        "A report opens an independent editable revision draft without touching existing chat text");
                    Capture(s,"v070-revision");
                    ReviewControl<TextBox>(s,"RevisionInstruction").Text="请只核对我这次明确选择的部分。";
                    foreach(var option in Find<CheckBox>(s).Where(b=>b.Name.StartsWith("RevisionOpinion")))option.IsChecked=false;
                    Click(ReviewControl<Button>(s,"RevisionSave"));
                });
                w.ToastBox.Visibility=Visibility.Collapsed;
                w.Width=850;w.Height=600;await WaitUi();
                Pass(OnWindow(w,ReviewControl<Button>(w,"StartReviewRevision"))&&OnWindow(w,ReviewControl<Button>(w,"RecheckReview"))&&w.centerPane.ActualWidth>320,
                    "Small report preserves revision, recheck and a usable code column");
                Capture(w,"v070-report-compact");w.Width=1280;w.Height=760;await WaitUi();
                Capture(w,"v070-laptop");CaptureAt(w,"v070-laptop-125",1.25);
                Pass(File.ReadAllText(service,Util.Utf)==working&&beforeIndex==Util.Digest(File.ReadAllBytes(Path.Combine(workspace,".git","index")))&&
                    beforeHead==GitUiFixture(workspace,"rev-parse","HEAD")&&calls==2,"Full desktop review leaves tracked content, branch tip and raw index bytes intact");
                await w.SwitchProject(workspace);await w.LastGitRead;await WaitUi();
                Pass(w.CurrentPage=="report"&&w.currentReport.Id==report.Id&&w.currentReport.Issues.Any(i=>i.Handled)&&calls==2,"Reopening the last report restores decisions without an API call");
                await TestSheetAsync(()=>Click(ReviewControl<Button>(w,"StartReviewRevision")),async s=>{
                    await UntilReview(()=>Find<TextBox>(s).Any(b=>b.Name=="RevisionInstruction"),"saved external draft");
                    Pass(ReviewControl<TextBox>(s,"RevisionInstruction").Text.Contains("明确选择")&&
                        Find<CheckBox>(s).Where(b=>b.Name.StartsWith("RevisionOpinion")).All(b=>b.IsChecked==false)&&calls==2,
                        "A saved Git revision restores its independent instructions and never reselects excluded feedback");
                });
                string revised=working.Replace("values.Average()","values.Average(x => (decimal)x)");
                File.WriteAllText(service,revised,Util.Utf);
                Click(ReviewControl<Button>(w,"ReadGitAgain"));await w.LastGitRead;await WaitUi();
                Pass(ReviewText(w.ProjectPage,"过期")&&ReviewText(w.centerPane,"原版差异已不可用")&&!ReviewText(w.centerPane,revised)&&calls==2,
                    "Stale reports keep their historical location and never substitute current source");
                Capture(w,"v070-stale");
                Click(ReviewControl<Button>(w,"RecheckReview"));await w.LastGitRead;await WaitUi();
                Pass(w.CurrentPage=="review"&&w.reviewDraft.Options.Files.All(f=>f.Path!=ServicePath)&&!w.outbound.Payload.Contains("values.Average")&&calls==2,
                    "Re-review requires explicit reselection after the reviewed version changes");
                Click(ReviewControl<Button>(w,"ReturnReviewChat"));await WaitUi();
                Pass(w.ChatVisible&&w.Input.Text.Contains("保留")&&c.Active.QuoteId==quote.Id,"Returning to the same group after refresh restores persisted draft and quote");
            }finally{
                if(!gate.Task.IsCompleted)gate.TrySetResult(new Answer{Text=MockReview(false)});
                w.Timer.Stop();
                if(c.AnyBusy){w.CloseAfterStop=true;c.StopAll();}else w.Close();
                Ui.SetAppearance(darkBefore);
            }
        }
    }
}
