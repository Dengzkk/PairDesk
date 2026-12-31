using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Automation;

namespace PairDesk {
    partial class Tests {
        static Color ThemeColor(Brush brush){
            var solid=brush as SolidColorBrush;
            if(solid==null||solid.Color.A!=255||solid.Opacity!=1)throw new Exception("Expected an opaque theme brush");
            return solid.Color;
        }
        static double ThemeContrast(Color a,Color b){
            // WPF scRGB components are already linear, unlike the byte-valued sRGB channels.
            Func<Color,double> luminance=c=>.2126*c.ScR+.7152*c.ScG+.0722*c.ScB;
            double x=luminance(a),y=luminance(b);
            return (Math.Max(x,y)+.05)/(Math.Min(x,y)+.05);
        }
        static void CheckProjectTheme(Window w,string surface,string primaryName,bool night){
            var controls=Find<Button>(w).Where(b=>b.IsVisible&&b.IsEnabled).ToList();
            Pass(controls.Count>0&&controls.All(b=>
                !String.IsNullOrWhiteSpace(AutomationProperties.GetName(b))||b.Content is string&&!String.IsNullOrWhiteSpace((string)b.Content)),
                surface+" exposes accessible names for all enabled actions");
            var action=ReviewControl<Button>(w,primaryName);
            Color fill=ThemeColor(action.Background),caption=ThemeColor(action.Foreground);
            Color canvas=ThemeColor(Ui.B(Ui.White)),ink=ThemeColor(Ui.B(Ui.Ink));
            if(SystemParameters.HighContrast){
                Pass(fill==SystemColors.HighlightColor&&caption==SystemColors.HighlightTextColor&&
                    ink==SystemColors.WindowTextColor&&canvas==SystemColors.WindowColor,
                    surface+" honors Windows high contrast instead of forcing brand colors");
                return;
            }
            var accent=night?Color.FromRgb(0x99,0xB1,0xFF):Color.FromRgb(0x40,0x54,0xD6);
            Pass(fill==accent&&ThemeContrast(fill,caption)>=4.5&&ThemeContrast(ink,canvas)>=4.5&&
                ThemeContrast(ThemeColor(Ui.B(Ui.Muted)),canvas)>=4.5,
                surface+" uses the expected indigo action and readable primary and secondary text");
            Color success=ThemeColor(Ui.B(Ui.Green)),warning=ThemeColor(Ui.B(Ui.Warning)),error=ThemeColor(Ui.B(Ui.Red));
            Pass(new[]{fill,success,warning,error}.Distinct().Count()==4&&success.G>success.R&&success.G>success.B&&
                warning.R>warning.G&&warning.G>warning.B&&error.R>error.B&&error.R>error.G&&
                ThemeContrast(success,ThemeColor(Ui.B(Ui.Added)))>=4.5&&
                ThemeContrast(warning,ThemeColor(Ui.B(Ui.Warm)))>=4.5&&ThemeContrast(error,canvas)>=4.5,
                surface+" keeps success, warning and error colors distinct from the primary action and readable on their backgrounds");
        }
        static async Task ProjectAccess(){
            string file,root=Path.Combine(dir,"项目连接与迁移");
            var c=OrderFixture(root,out file);await c.Open(root);
            var calls=Script(c);
            var endpoint="http://127.0.0.1:1/loopback";
            var link=new Agent{Provider="OpenAI 兼容",Model="local-v9",Endpoint=endpoint};
            c.Settings.Agents.Clear();
            var writer=c.SaveQuickConnection(link,"offline-sample-secret",false);
            var reused=c.SaveQuickConnection(link,"offline-sample-secret",false);
            Pass(writer.Id==reused.Id&&c.Settings.Agents.Count==1&&calls.Count==0&&
                !File.ReadAllText(Path.Combine(c.Store.Folder,"settings.json")).Contains("offline-sample-secret"),
                "Repeated quick-connect reuses a profile without storing session credentials or generating a request");
            Reject(()=>c.SaveQuickConnection(link,"another-secret",false),"Quick connect never replaces the credential of a shared profile");
            await RejectTask(()=>c.PlanProject(OrderGoal,false,null),"A second independent role needs an explicit project decision");
            c.SetIndependentReview(reused.Id,true);
            var plan=await c.PlanProject(OrderGoal,false,null);
            Pass(plan.Agents.Count==2&&plan.Agents[1].Id!=plan.Agents[0].Id&&!plan.Agents[1].CanModify&&!plan.Agents[1].FinalApprover&&
                plan.Agents[1].Model==plan.Agents[0].Model&&plan.Agents[1].Secret()=="offline-sample-secret"&&c.Settings.Agents.Count==1,
                "A project may explicitly reuse one connection for an isolated reviewer without adding an approver or global role");
            var pair=Script(c,OrderAnswers()[0],"结论：反对\n需处理舍入。");
            var task=await c.StartProject(plan,true);var proposal=c.TaskProposal(task);
            var next=await c.TaskRevision(task,proposal);
            Pass(pair.Count==2&&proposal.Proposal.Rejected==1&&next.Agents.Count==2&&next.Agents[1].Id==plan.Agents[1].Id&&
                !File.ReadAllText(Path.Combine(c.Store.Folder,c.Store.WorkFile(root))).Contains("offline-sample-secret"),
                "The independent reviewer is available for revision and never serializes its source credential");
            c.SetIndependentReview(reused.Id,false);
            Reject(()=>c.Decide(proposal,true,true),"Revoking the project role invalidates the proposal's write gate");
            await RejectTask(()=>c.SendRevision(next,true),"Revoking a projected role blocks a prepared revision");
            await RejectTask(()=>c.PlanProject(OrderGoal,false,null),"A revoked same-model role cannot be reused for later proposals");
            c.UnlinkClient(reused);
            Pass(!reused.Enabled&&!c.ProjectConnected(reused)&&c.State.ProjectTasks.Count==1,"Disconnect leaves old task records intact");

            var record=c.Store.WorkFile(root);
            var legacy=Util.Obj(Util.Json.DeserializeObject(Util.Json.Serialize(c.State)));
            foreach(var key in new[]{"ProjectSchema","CurrentTask","ProjectDraft","ProjectTasks","ProjectSelection","IndependentReview"})legacy.Remove(key);
            legacy["Page"]="chat";c.Store.Save(record,legacy);
            var path=Path.Combine(c.Store.Folder,record);var original=File.ReadAllBytes(path);
            var migrated=new Controller(c.Store.Folder);var noCalls=Script(migrated);
            await migrated.Open(root);await migrated.Open(root);
            Pass(migrated.State.ProjectTasks.Count==0&&migrated.Active.Messages.Any(x=>x.Proposal!=null)&&noCalls.Count==0&&
                File.ReadAllBytes(path+".pre-v090").SequenceEqual(original),"Migration keeps an untouched v0.8 backup and reopening does not rewrite history into new tasks");
            var root2=Path.Combine(dir,"未写入和停止");
            var other=OrderFixture(root2,out file);await other.Open(root2);var original2=File.ReadAllBytes(file);
            var stalled=new TaskCompletionSource<Answer>();var entered=new TaskCompletionSource<bool>();int sends=0;
            other.Send=(a,s,p,l,t,token)=>{sends++;entered.TrySetResult(true);return stalled.Task;};
            var candidate=await other.PlanProject(OrderGoal,false,null);
            var run=other.StartProject(candidate,true);
            await Task.WhenAny(run,entered.Task,Task.Delay(8000));
            Pass(sends==1&&other.Busy,"A blocked author is bound to the accepted task");
            await RejectTask(()=>other.StartProject(candidate,true),"Double clicking while a request is running cannot create a second task");
            other.Stop();stalled.SetResult(new Answer{Text=OrderAnswers()[0],Tokens=10});
            var stopped=await run;
            Pass(other.State.ProjectTasks.Count==1&&other.TaskProposal(stopped)==null&&sends==1&&!other.AnyBusy&&
                File.ReadAllBytes(file).SequenceEqual(original2),"Stop rejects a late author response and dispatches no reviewer");
            var retryPlan=await other.PlanProject(OrderGoal,false,null);
            var retries=Script(other,OrderAnswers());
            var retryTask=await other.StartProject(retryPlan,true);
            var first=other.TaskProposal(retryTask);other.Decide(first,false,true);
            Pass(first.Proposal.Status=="discarded"&&other.TaskStatus(retryTask)=="已放弃"&&
                retries.Count==3&&File.ReadAllBytes(file).SequenceEqual(original2),"Discard leaves the original byte-identical after real review routing");
            if(GitHistory.FindGit()!=null){
                string project=Path.Combine(dir,"任务范围 Git");
                var g=OrderFixture(project,out file);
                File.WriteAllText(Path.Combine(project,".gitignore"),"Ignored.cs\n",Util.Utf);
                File.WriteAllText(Path.Combine(project,"Ignored.cs"),"class Ignored { int AverageAmount; }",Util.Utf);
                File.WriteAllText(Path.Combine(project,"Untracked.cs"),"class Untracked { int AverageAmount; }",Util.Utf);
                GitUiFixture(project,"init","-q","--template=","-b","main");
                GitUiFixture(project,"add","--","OrderAmounts.cs");await g.Open(project);var silent=Script(g);
                var auto=await g.PlanProject(OrderGoal,false,null);
                Pass(auto.Files.Count==1&&auto.Files[0].Path=="OrderAmounts.cs"&&auto.Choices.All(x=>x.File.Path!="Ignored.cs")&&
                    auto.Choices.Any(x=>x.File.Path=="Untracked.cs"&&x.Untracked)&&!auto.Payload.Contains("class Untracked"),
                    "Git ignore rules remove choices and untracked files never join automatic material");
                var one=auto.Choices.Single(x=>x.File.Path=="Untracked.cs");
                var explicitPick=await g.PlanProject(OrderGoal,false,new List<Attachment>{one.File});
                Pass(explicitPick.Payload.Contains("class Untracked")&&!explicitPick.Payload.Contains("class CalcService")&&silent.Count==0,
                    "Only the individually selected untracked source is previewed");
                var draftRefs=Util.Json.Deserialize<List<Attachment>>(Util.Json.Serialize(new[]{auto.Choices.Single(x=>x.File.Path=="OrderAmounts.cs").File}));
                GitUiFixture(project,"rm","--cached","--","OrderAmounts.cs");
                await RejectTask(()=>g.PlanProject(OrderGoal,false,draftRefs),"A saved tracked selection cannot turn into untracked-file consent on the next preview");
                var reselect=await g.PlanProject(OrderGoal,false,null);
                var selectedAgain=await g.PlanProject(OrderGoal,false,new List<Attachment>{reselect.Choices.Single(x=>x.File.Path=="OrderAmounts.cs").File});
                Pass(reselect.Files.Count==0&&selectedAgain.Files.Single().Path=="OrderAmounts.cs"&&silent.Count==0,
                    "A new individual selection restores only that file, without an automatic request");
                await RejectTask(()=>g.StartProject(auto,true),"A tracked file becoming untracked invalidates consent even with identical bytes");
                Pass(silent.Count==0,"Git permission changes stop before the first request");
                GitUiFixture(project,"add","--","OrderAmounts.cs");
                await RejectTask(()=>g.PlanProject(OrderGoal,false,selectedAgain.Files),"A change back to tracked status also requires a fresh selection");
                var staged=await g.PlanProject(OrderGoal,false,null);
                var requestLog=Script(g,OrderAnswers());
                var work=await g.StartProject(staged,true);
                var revision=await g.TaskRevision(work,g.TaskProposal(work));
                GitUiFixture(project,"rm","--cached","--","OrderAmounts.cs");
                await RejectTask(()=>g.SendRevision(revision,true),"Revision cannot reuse a removed tracked-file permission");
                Pass(requestLog.Count==3,"Rechecking Git permission before revision never leaks newly untracked content");
            }
        }
        static async Task ProjectFirstUse(){
            var c=new Controller(Path.Combine(dir,"首次使用-"+Util.Id()));c.Settings.Agents.Clear();c.Settings.CheckUpdates=false;
            var calls=Script(c);
            string personal=Path.Combine(c.Store.Folder,"ChatOnly");Directory.CreateDirectory(personal);
            var w=new MainWindow(c){Width=1366,Height=768,ShowInTaskbar=false,ShowActivated=false};
            try{
                w.Show();await w.Start(personal);w.Timer.Stop();await WaitUi();
                Pass(OnWindow(w,ReviewControl<Button>(w,"OpenProject"))&&OnWindow(w,ReviewControl<Button>(w,"OfflineExample"))&&
                    !w.Tray.IsVisible&&calls.Count==0,"First launch offers a local folder and an offline sample without login");
                Capture(w,"v090-welcome");
                CheckProjectTheme(w,"First launch","OpenProject",false);
                await TestSheetAsync(()=>Click(ReviewControl<Button>(w,"OfflineExample")),async sheet=>{
                    Click(FindBtn(sheet,"查看复核意见"));Click(FindBtn(sheet,"模拟按意见修订"));
                    Pass(ReviewText(sheet,"模拟数据")&&ReviewText(sheet,"1.01")&&calls.Count==0,"Offline walkthrough is explicitly simulated and never calls an assistant");
                    Capture(sheet,"v090-offline");
                    await TestSheetAsync(()=>Click(ReviewControl<Button>(sheet,"PreviewOfflineCheck")),async preview=>{
                        var consent=ReviewControl<CheckBox>(preview,"AllowOfflineCheck");
                        var run=ReviewControl<Button>(preview,"RunOfflineCheck");
                        Pass(!run.IsEnabled&&consent.IsChecked!=true&&ReviewText(preview,"内置示例")&&
                            !ReviewText(preview,"本机实测结果")&&OnWindow(preview,run),"The optional offline run needs fresh consent before creating either executable");
                        Capture(preview,"v090-offline-consent");
                        CheckReviewBox(consent);Click(run);
                        await UntilReview(()=>ReviewText(preview,"本机实测结果")||preview.Status.Text!="","offline verification");
                        Pass(ReviewText(preview,"本机实测结果")&&ReviewText(preview,"1.00")&&ReviewText(preview,"1.01")&&
                            ReviewText(preview,"修复")&&ReviewText(preview,"持续通过")&&calls.Count==0&&c.State.Usage.Count==0&&
                            c.State.ProjectTasks.Count==0&&c.State.Rooms.All(r=>r.Messages.Count==0)&&Directory.GetFiles(personal).Length==0,
                            "Running the built-in sample compares real local outputs without generating, writing to a project or modifying history");
                        Capture(preview,"v090-offline-result");Click(FindBtn(preview,"关闭"));
                    });
                    await TestSheetAsync(()=>Click(ReviewControl<Button>(sheet,"PreviewOfflineCheck")),async preview=>{
                        var consent=ReviewControl<CheckBox>(preview,"AllowOfflineCheck");
                        var run=ReviewControl<Button>(preview,"RunOfflineCheck");
                        Pass(consent.IsChecked!=true&&!run.IsEnabled,"The last offline verification never authorizes another execution");
                        CheckReviewBox(consent);Click(run);Click(FindBtn(preview,"停止"));
                        await UntilReview(()=>ReviewText(preview,"实测已停止"),"stop offline compilation");
                        Pass(!ReviewText(preview,"本机实测结果")&&calls.Count==0,"Stopping the offline comparison never displays simulated numbers as evidence");
                    });
                });
                var folder=Path.Combine(dir,"首次使用项目");Directory.CreateDirectory(folder);
                File.WriteAllText(Path.Combine(folder,"Order.cs"),"class Order { public int Amount; }",Util.Utf);
                await w.SwitchProject(folder);await WaitUi();
                var input=ReviewControl<TextBox>(w,"ProjectGoal");input.Text="帮我修复订单计算问题，保留既有规则。";
                input.Select(3,4);string draft=input.Text;
                await TestSheetAsync(()=>Click(ReviewControl<Button>(w,"PlanTask")),async d=>{
                    Pass(ReviewText(d,"本机客户端")&&ReviewText(d,"使用 API")&&calls.Count==0,
                        "A missing connection opens in place without sending a probe");
                    Capture(d,"v090-connect");
                    CheckProjectTheme(d,"Connection sheet","QuickSave",false);
                    var provider=ReviewControl<ComboBox>(d,"QuickProvider");var key=ReviewControl<PasswordBox>(d,"QuickKey");
                    key.Password="sample-test";provider.SelectedIndex=1;
                    Pass(key.Password==""&&calls.Count==0,"Changing the selected provider clears the typed secret");
                    ReviewControl<Expander>(d,"QuickAdvanced").IsExpanded=true;await WaitUi();
                    key.Password="another-test";ReviewControl<TextBox>(d,"QuickAddress").Text="http://127.0.0.1:1/v1";
                    Pass(key.Password=="","Changing a quick-connect endpoint also clears typed credentials");
                    Click(FindBtn(d,"取消"));
                });
                Pass(ReviewControl<TextBox>(w,"ProjectGoal").Text==draft&&input.SelectionStart==3&&input.SelectionLength==4&&calls.Count==0,
                    "Cancelling login preserves the exact goal and selection");
                w.Width=850;w.Height=600;Click(ReviewControl<Button>(w,"ToggleTheme"));await WaitUi();
                Pass(w.CompactMenu.IsVisible&&!w.Side.IsVisible&&OnWindow(w,ReviewControl<Button>(w,"PlanTask"))&&
                    input.Text==draft&&AutomationProperties.GetName(input)!="","Compact home keeps its accessible composer, action and navigation");
                CaptureAt(w,"v090-home-dark-compact",1.25);
                CheckProjectTheme(w,"Compact dark home","PlanTask",true);
                w.Width=1920;w.Height=1080;await WaitUi();CaptureAt(w,"v090-home-dark-wide",1.5);
                Click(ReviewControl<Button>(w,"ToggleTheme"));w.Width=1366;w.Height=768;await WaitUi();
                await TestSheet(()=>Click(ReviewControl<Button>(w,"ConnectAI")),d=>{
                    ReviewControl<ComboBox>(d,"QuickProvider").SelectedIndex=1;
                    var advanced=ReviewControl<Expander>(d,"QuickAdvanced");advanced.IsExpanded=true;d.UpdateLayout();
                    ReviewControl<TextBox>(d,"QuickAddress").Text="http://127.0.0.1:1/v1";
                    ReviewControl<TextBox>(d,"QuickModel").Text="local-review";Click(ReviewControl<Button>(d,"QuickSave"));
                });
                Pass(c.Settings.Agents.Count==1&&calls.Count==0&&input.Text==draft,"One explicit API profile is saved without a trial generation or lost input");
                await TestSheet(()=>Click(ReviewControl<Button>(w,"PlanTask")),d=>{
                    var pair=ReviewControl<Button>(d,"EnableIndependent");
                    Pass(ReviewText(d,"同模型独立复核")&&calls.Count==0,"The one-connection choice explains its review limits and awaits consent");
                    Capture(d,"v090-one-connection");Click(pair);
                });
                await UntilReview(()=>ReviewText(w.ProjectPage,"同模型独立复核")&&Find<Button>(w.ProjectPage).Any(b=>b.Name=="SendTask"),"single-provider review preview");
                Pass(calls.Count==0&&c.State.Usage.Count==0&&c.State.ProjectTasks.Count==0,"Choosing a role never authorizes a request");
                Click(ReviewControl<Button>(w,"BackToGoal"));await WaitUi();
                var goal=ReviewControl<TextBox>(w,"ProjectGoal");goal.Text="如何修复订单计算？";
                Click(ReviewControl<Button>(w,"PlanTask"));await UntilReview(()=>ReviewText(w.ProjectPage,"确认讨论内容"),"read-only preview");
                var read=Script(c,"先检查金额单位。");Click(ReviewControl<Button>(w,"SendTask"));
                await UntilReview(()=>ReviewText(w.ProjectPage,"先检查金额单位。"),"read-only answer");
                Pass(read.Count==1&&c.Active.Messages.All(x=>x.Proposal==null)&&!Find<Button>(w.ProjectPage).Any(x=>x.Name=="AdoptTask"),
                    "An ordinary question only produces a read-only answer without a write action");
                var saved=c.State.ProjectTasks.Single();c.Active.Draft="保留原会话草稿";
                c.Active.Messages.Add(new Message{Request=Util.Id(),Text="无关的后续回复",Sender="new-conversation"});
                w.ShowTask(saved);await WaitUi();
                Pass(ReviewText(w.ProjectPage,"先检查金额单位。")&&!ReviewText(w.ProjectPage,"无关的后续回复"),
                    "Unrelated later chat never replaces a saved task answer");
                Click(ReviewControl<Button>(w,"NewTask"));await WaitUi();
                var newGoal=ReviewControl<TextBox>(w,"ProjectGoal");
                newGoal.Text="修正订单金额计算";newGoal.Select(1,3);
                Click(ReviewControl<Button>(w,"PlanTask"));
                await UntilReview(()=>ReviewText(w.ProjectPage,"Order.cs"),"preview before manual scope");
                await TestSheet(()=>Click(ReviewControl<Button>(w,"EditTaskScope")),d=>{
                    Pass(ReviewControl<CheckBox>(d,"TaskFile").IsChecked==true,"The scope editor makes the current suggestion inspectable");
                    Click(FindBtn(d,"使用所选范围"));
                });
                await UntilReview(()=>ReviewText(w.ProjectPage,"手动选择"),"manual scope confirmation");
                Click(ReviewControl<Button>(w,"BackToGoal"));await WaitUi();
                var returned=ReviewControl<TextBox>(w,"ProjectGoal");
                Pass(returned.Text=="修正订单金额计算"&&returned.SelectionStart==1&&returned.SelectionLength==3&&
                    c.State.ProjectSelection!=null&&c.State.ProjectSelection.Single().Text==""&&read.Count==1,
                    "Returning from a preview restores the exact selection. Only attachment references are saved");
                var second=c.NewRoom("旧对话",new List<string>{c.Settings.Agents.Single().Id});
                w.SwitchRoom(second.Id);await WaitUi();w.Input.Text="另一份草稿";await WaitUi();
                w.ShowTask(saved);await WaitUi();
                Pass(c.Active.Draft=="保留原会话草稿"&&second.Draft=="另一份草稿","Opening a task from chat cannot overwrite the target room's draft");
                await w.SwitchProject(folder);await WaitUi();Click(ReviewControl<Button>(w,"NewTask"));await WaitUi();
                Pass(ReviewControl<TextBox>(w,"ProjectGoal").Text=="修正订单金额计算"&&ReviewText(w.ProjectPage,"1 个文件")&&read.Count==1,
                    "Reopening a project restores draft attachments without restoring any prior send consent");
                var reopened=c.State.ProjectTasks.Single();
                c.State.DiscussOnly=true;w.ShowTask(reopened);await WaitUi();
                await TestSheet(()=>Click(ReviewControl<Button>(w,"RestartTask")),d=>{
                    Pass(ReviewText(d,"修正订单金额计算")&&ReviewText(d,"如何修复订单计算？")&&read.Count==1,
                        "Editing an earlier task first identifies the existing draft and the replacement");
                    Click(ReviewControl<Button>(d,"KeepProjectDraft"));
                });
                Pass(ReviewControl<TextBox>(w,"ProjectGoal").Text=="修正订单金额计算"&&c.State.DiscussOnly&&
                    c.State.ProjectSelection.Count==1&&read.Count==1,"Keeping a draft preserves its mode, goal and selected files");
                w.ShowTask(reopened);await WaitUi();Click(ReviewControl<Button>(w,"ToProject"));await WaitUi();
                Pass(c.State.DiscussOnly&&ReviewText(w.ProjectPage,"先讨论"),"Returning from a task never upgrades an unfinished read-only draft to a change request");
                w.ShowTask(reopened);await WaitUi();
                await TestSheet(()=>Click(ReviewControl<Button>(w,"RestartTask")),d=>Click(ReviewControl<Button>(d,"UseEarlierGoal")));
                Pass(ReviewControl<TextBox>(w,"ProjectGoal").Text=="如何修复订单计算？"&&c.State.DiscussOnly&&
                    c.State.ProjectSelection==null&&!ReviewText(w.ProjectPage,"1 个文件")&&read.Count==1,
                    "Switching to the earlier goal clears the unrelated draft attachment without sending");
            }finally{w.Timer.Stop();w.Close();Ui.SetAppearance(false);}
        }
        static async Task ProjectResumeUi(){
            string file,root=Path.Combine(dir,"复核中断与恢复");
            var c=OrderFixture(root,out file);var bytes=File.ReadAllBytes(file);var answers=OrderAnswers();
            var wait=new TaskCompletionSource<Answer>();var incoming=new List<string>();
            c.Send=(a,s,p,l,t,token)=>{
                incoming.Add(p);
                if(incoming.Count==3)return wait.Task;
                return Task.FromResult(new Answer{Text=answers[incoming.Count==4?2:incoming.Count-1],Tokens=20});
            };
            var w=new MainWindow(c){Width=850,Height=600,ShowInTaskbar=false,ShowActivated=false};
            try{
                w.Show();await w.Start(root);w.Timer.Stop();await WaitUi();
                ReviewControl<TextBox>(w,"ProjectGoal").Text=OrderGoal;
                Click(ReviewControl<Button>(w,"PlanTask"));await UntilReview(()=>ReviewText(w.ProjectPage,"确认本次任务"),"review stop preview");
                Click(ReviewControl<Button>(w,"SendTask"));await UntilReview(()=>incoming.Count==3,"pending final review");
                Click(ReviewControl<Button>(w,"StopTask"));wait.SetResult(new Answer{Text=answers[5],Tokens=20});
                await UntilReview(()=>!c.AnyBusy,"final review stopped");
                var task=c.State.ProjectTasks.Single();var m=c.TaskProposal(task);
                Pass(m.Proposal.Reviewed==1&&!m.Proposal.FinalReady&&incoming.Count==3&&
                    OnWindow(w,ReviewControl<Button>(w,"ContinueReview"))&&!Find<Button>(w.ProjectPage).Any(x=>x.Name=="AdoptTask"&&x.IsEnabled),
                    "A stopped final review offers a visible recovery action while adoption remains blocked");
                Capture(w,"v090-review-stopped");
                await TestSheetAsync(()=>Click(ReviewControl<Button>(w,"ContinueReview")),async d=>{
                    await UntilReview(()=>Find<Button>(d).Any(x=>x.Name=="ConfirmReviewRetry"&&x.IsEnabled),"resume review consent");
                    Pass(ReviewText(d,"知微")&&ReviewText(d,"可能已计费")&&ReviewText(d,"1 次调用")&&
                        ReviewText(d,"OrderAmounts.cs")&&incoming.Count==3,"Review resume shows the recipient, material and possible duplicate charge before a request");
                    Capture(d,"v090-review-resume");Click(FindBtn(d,"取消"));
                });
                Pass(incoming.Count==3&&m.Proposal.Reviewed==1,"Dismissing the retry preview has no side effects");
                await TestSheetAsync(()=>Click(ReviewControl<Button>(w,"ContinueReview")),async d=>{
                    await UntilReview(()=>Find<Button>(d).Any(x=>x.Name=="ConfirmReviewRetry"&&x.IsEnabled),"reopened retry preview");
                    Click(ReviewControl<Button>(d,"ConfirmReviewRetry"));
                });
                await UntilReview(()=>!c.AnyBusy&&m.Proposal.Reviewed==2,"explicit final review retry");
                Pass(incoming.Count==4&&incoming[3]==incoming[2]&&!incoming[3].Contains(FirstReviewerMarker)&&
                    !m.Proposal.FinalReady&&m.Proposal.Rejected==1&&ReviewText(w.ProjectPage,"终审提出了异议")&&
                    File.ReadAllBytes(file).SequenceEqual(bytes),"Resume only resends the missing review and returns to the original task without writing");
                var failed=Script(c,new string[]{null});
                await UntilReview(()=>Find<Button>(w.ProjectPage).Any(x=>x.Name=="ReviseTask"&&x.IsEnabled),"ready to test interrupted revision");
                Click(ReviewControl<Button>(w,"ReviseTask"));
                await UntilReview(()=>failed.Count==1&&!c.AnyBusy,"failed author revision");
                var missed=c.Active.Messages.Last(x=>x.Kind=="error"&&x.Retry!=null);
                Pass(c.TaskProposal(task)==m&&ReviewText(w.ProjectPage,"上次修订未完成")&&ReviewText(w.ProjectPage,"服务暂不可用")&&
                    ReviewText(w.ProjectPage,"第 1 版")&&File.ReadAllBytes(file).SequenceEqual(bytes),
                    "The previous candidate stays visible with the failed revision reason instead of appearing to be a new result");
                Capture(w,"v090-revision-failed");
                var success=Script(c,answers.Skip(3).ToArray());
                await UntilReview(()=>Find<Button>(w.ProjectPage).Any(x=>x.Name=="ReviseTask"&&x.IsEnabled),"fresh revision after failure");
                Click(ReviewControl<Button>(w,"ReviseTask"));
                await UntilReview(()=>success.Count==3&&!c.AnyBusy,"completed replacement revision");
                Pass(c.TaskProposal(task).Proposal.Version==2&&!ReviewText(w.ProjectPage,"上次修订未完成")&&m.Proposal.Status=="superseded",
                    "A completed replacement revision clears the interruption notice and supersedes the previous version");
                await RejectTask(()=>c.RetryOne(missed),"An obsolete failed author cannot re-create an already superseded version");
                Pass(success.Count==3&&File.ReadAllBytes(file).SequenceEqual(bytes),"Obsolete retry rejection does not cost another call or touch the project");
            }finally{w.Timer.Stop();w.Close();Ui.SetAppearance(false);}
        }
    }
}
