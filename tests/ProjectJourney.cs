using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;

namespace PairDesk {
    partial class Tests {
        const string OrderGoal="修复平均金额偶尔少一分的问题";
        const string MidpointOld="return Math.Round(pos.Average(), 2, MidpointRounding.AwayFromZero);";
        const string MidpointNew="return (double)Math.Round(pos.Average(v => (decimal)v), 2, MidpointRounding.AwayFromZero);";
        static Controller OrderFixture(string folder,out string file){
            Directory.CreateDirectory(folder);
            file=Path.Combine(folder,"OrderAmounts.cs");
            string service=CandidateSource.Substring(0,CandidateSource.IndexOf("    public static int DiscountedPrice",StringComparison.Ordinal))+"}";
            File.WriteAllText(file,service.Replace("LocalRule.Minimum","0"),Util.Utf);
            File.WriteAllText(Path.Combine(folder,"Shipping.cs"),"class Shipping { public string Note = \"PRIVATE_UNRELATED\"; }",Util.Utf);
            var c=new Controller(Path.Combine(dir,"data-"+Util.Id()));
            var writer=new Agent{Name="松墨",Provider="OpenAI 兼容",Endpoint="http://127.0.0.1:1/v1",Model="fixture-author",CanReview=false};
            var other=new Agent{Name="白露",Provider=writer.Provider,Endpoint=writer.Endpoint,Model="fixture-check",CanModify=false};
            var final=new Agent{Name="知微",Provider=writer.Provider,Endpoint=writer.Endpoint,Model="fixture-final",CanModify=false,FinalApprover=true};
            c.Settings.Agents=new List<Agent>{other,writer,final};
            c.Settings.CheckUpdates=false;
            return c;
        }
        static void CheckResultTheme(MainWindow w,bool night){
            CheckProjectTheme(w,night?"Compact dark results":"Business results","AdoptTask",night);
            var labels=Find<TextBlock>(w.ProjectPage).Where(t=>t.IsVisible).ToList();
            Pass(labels.Any(t=>t.Text=="修复"&&ThemeColor(t.Foreground)==ThemeColor(Ui.B(Ui.Green)))&&
                labels.Any(t=>t.Text=="持续通过"&&ThemeColor(t.Foreground)==ThemeColor(Ui.B(Ui.Green)))&&
                ThemeColor(ReviewControl<Button>(w,"DiscardTask").Foreground)==ThemeColor(Ui.B(Ui.Red)),
                "Result labels and the discard action keep their text and distinct semantic brushes in "+(night?"dark":"light")+" mode");
        }
        static async Task ProjectJourney(){
            string file,folder=Path.Combine(dir,"青禾订单");
            if(Directory.Exists(folder))folder+=" · 金额";
            var c=OrderFixture(folder,out file);
            var original=File.ReadAllBytes(file);
            var replies=OrderAnswers();var calls=new List<string>();
            var hold=new TaskCompletionSource<Answer>();
            c.Send=(agent,system,prompt,level,timeout,cancel)=>{
                calls.Add(prompt);
                if(calls.Count==1)return hold.Task;
                return Task.FromResult(new Answer{Text=replies[calls.Count-1],Model=agent.Model,Tokens=52});
            };
            var w=new MainWindow(c){Width=1366,Height=768,ShowActivated=false,ShowInTaskbar=false};
            try{
                w.Show();await w.Start(folder);w.Timer.Stop();await w.LastGitRead;await WaitUi();
                Pass(Find<TextBox>(w.ProjectPage).Any(x=>x.IsVisible&&x.Name=="ProjectGoal")&&!w.Tray.IsVisible&&
                    !w.AddGroup.IsVisible&&calls.Count==0,"Fresh project opens a single goal composer without group setup, inspector or model traffic");
                var goal=ReviewControl<TextBox>(w,"ProjectGoal");goal.Text=OrderGoal;
                var initial=goal.Foreground.ToString();
                Ui.SetAppearance(true);await WaitUi();
                Pass(goal.Text==OrderGoal&&(SystemParameters.HighContrast||goal.Foreground.ToString()!=initial)&&goal.Foreground.ToString()!=goal.Background.ToString(),
                    "An open task draft keeps its contents and visible text when switching to dark mode");
                Ui.SetAppearance(false);await WaitUi();
                CheckProjectTheme(w,"Project composer after switching back to light mode","PlanTask",false);
                c.State.CandidateStrict=true;
                await WaitUi();Capture(w,"v090-home");
                var start=System.Diagnostics.Stopwatch.StartNew();
                Click(ReviewControl<Button>(w,"PlanTask"));
                await UntilReview(()=>ReviewText(w.ProjectPage,"OrderAmounts.cs"),"local scope preview");
                Pass(calls.Count==0&&ReviewText(w.ProjectPage,"松墨")&&ReviewText(w.ProjectPage,"知微")&&
                    !ReviewText(w.ProjectPage,"Shipping.cs")&&File.ReadAllBytes(file).SequenceEqual(original),
                    "Preview selects the relevant file and independent roles without dispatching or changing sources");
                Capture(w,"v090-scope");
                Click(ReviewControl<Button>(w,"SendTask"));
                await UntilReview(()=>calls.Count==1&&ReviewText(w.ProjectPage,"正在拟改"),"first proposal");
                start.Stop();
                Console.WriteLine("OBS Project goal ready to first request, including UI waits and screenshot: "+start.ElapsedMilliseconds+" ms; 2 buttons; no group, role, round or line selection");
                Capture(w,"v090-progress");
                Pass(OnWindow(w,ReviewControl<Button>(w,"StopTask"))&&File.ReadAllBytes(file).SequenceEqual(original),
                    "While the author is running a visible stop button is available and the original is untouched");
                hold.SetResult(new Answer{Text=replies[0],Model="fixture-author",Tokens=62});
                await UntilReview(()=>!c.AnyBusy&&Find<Button>(w.ProjectPage).Any(b=>b.Name=="ReviseTask"&&b.IsEnabled),"one-click revision");
                Pass(calls.Count==3&&!calls[2].Contains(FirstReviewerMarker)&&!Find<Button>(w.ProjectPage).Any(x=>x.Name=="AdoptTask"&&x.IsEnabled)&&
                    ReviewText(w.ProjectPage,"1.005"),"Dissent is explained in business terms and blocks writing until explicitly revised");
                Capture(w,"v090-dissent");
                Pass(Find<TextBlock>(w.ProjectPage).Any(t=>t.IsVisible&&t.Text.Contains("有异议")&&
                    ThemeColor(t.Foreground)==ThemeColor(Ui.B(Ui.Warning))),
                    "The task detail keeps an explicit dissent label in the warning color");
                Click(ReviewControl<Button>(w,"ReviseTask"));
                await UntilReview(()=>calls.Count==6&&!c.AnyBusy&&ReviewText(w.ProjectPage,"未验证"),"second independent review");
                var task=c.State.ProjectTasks.Single();var m=c.TaskProposal(task);
                Pass(m.Proposal.Version==2&&m.Proposal.Candidate==null&&calls[3].Contains("1.005")&&
                    File.ReadAllBytes(file).SequenceEqual(original),"One revision click carries back the original counterexample without running or writing");
                Capture(w,"v090-verification-ready");
                await TestSheetAsync(()=>Click(ReviewControl<Button>(w,"VerifyTask")),async d=>{
                    await UntilReview(()=>Find<CheckBox>(d).Any(x=>x.Name=="AllowLocalRun"&&x.IsEnabled),"candidate preview");
                    var consent=ReviewControl<CheckBox>(d,"AllowLocalRun");
                    var confirm=ReviewControl<Button>(d,"RunTaskCases");
                    Pass(consent.IsChecked!=true&&!confirm.IsEnabled&&ReviewText(d,"199 个 1")&&m.Proposal.Candidate==null,
                        "Local execution starts unchecked and shows the actual example without a code editor");
                    Capture(d,"v090-run-consent");
                    CheckReviewBox(consent);Click(confirm);
                });
                await UntilReview(()=>!c.AnyBusy&&m.Proposal.Candidate!=null&&m.Proposal.Candidate.Status!="running","local C# comparison");
                var result=m.Proposal.Candidate;
                var midpoint=result.Cases.Single(x=>x.Name=="中点舍入");
                Pass(result.Passed&&midpoint.Before=="1.00"&&midpoint.After=="1.01"&&midpoint.Expected=="1.01"&&midpoint.Outcome=="修复"&&
                    ReviewText(w.ProjectPage,"1.00")&&ReviewText(w.ProjectPage,"1.01")&&ReviewText(w.ProjectPage,"不再少算一分")&&
                    File.ReadAllBytes(file).SequenceEqual(original),
                    "Two real isolated builds show 1.00 → 1.01 in the task result. The source is still byte-identical");
                Capture(w,"v090-result");
                CheckResultTheme(w,false);
                w.ShowOverview();await w.LastGitRead;await WaitUi();
                Pass(w.OverviewActions().Count==1&&w.OverviewActions().Single().Next=="查看成果"&&Find<TextBlock>(w.ProjectPage).Count(t=>t.IsVisible&&t.Text.Contains("写入前验证"))==1&&
                    !ReviewText(w.ProjectPage,"此版只供对照"),"The overview merges a task, its pending decision and evidence into one actionable row");
                w.OverviewActions().Single().Open();await WaitUi();
                Pass(w.CurrentPage=="task"&&ReviewText(w.ProjectPage,"1.01")&&calls.Count==6,"Overview reopens the result without a Diff or a paid request");
                Click(ReviewControl<Button>(w,"ToggleTheme"));w.Width=850;w.Height=600;await WaitUi();
                Pass(OnWindow(w,ReviewControl<Button>(w,"AdoptTask"))&&w.CompactMenu.IsVisible&&!w.Side.IsVisible&&
                    !Find<TextBox>(w.ProjectPage).Any(x=>x.IsVisible),"Small dark window retains adoption and navigation without requiring a code view");
                CaptureAt(w,"v090-result-dark-compact",1.25);
                CheckResultTheme(w,true);
                var impact=Find<TextBlock>(w.ProjectPage).First(x=>x.Text.Contains("OrderAmounts.cs")&&x.IsVisible);
                var sc=Find<ScrollViewer>(w.ProjectPage).First();
                Pass(impact.TranslatePoint(new Point(0,impact.ActualHeight),sc).Y<=sc.ViewportHeight,
                    "At 850 by 600 all three business cases and the impacted file are visible above the fixed action bar");
                w.Width=1366;w.Height=768;await WaitUi();Capture(w,"v090-result-dark");
                string helper=Path.Combine(folder,"Shipping.cs");var helperBytes=File.ReadAllBytes(helper);
                File.AppendAllText(helper,"\r\n// edited outside PairDesk",Util.Utf);
                c.State.CandidateStrict=false;
                await TestSheetAsync(()=>Click(ReviewControl<Button>(w,"AdoptTask")),async d=>{
                    await UntilReview(()=>ReviewControl<CheckBox>(d,"AdoptConsent").IsEnabled,"normal mode after a dependency edit");
                    Pass(ReviewText(d,"验证已过期")&&!ReviewText(d,"已实测")&&!ReviewControl<Button>(d,"ApplyTask").IsEnabled&&
                        File.ReadAllBytes(file).SequenceEqual(original),"Normal mode discloses stale dependency evidence even when the workspace index has not refreshed");
                    Capture(d,"v090-adopt-stale");Click(FindBtn(d,"取消"));
                });
                c.State.CandidateStrict=true;
                await TestSheetAsync(()=>Click(ReviewControl<Button>(w,"AdoptTask")),async d=>{
                    await UntilReview(()=>ReviewText(d,"验证已过期"),"strict gate after a dependency edit");
                    Pass(!ReviewControl<CheckBox>(d,"AdoptConsent").IsEnabled&&!ReviewControl<Button>(d,"ApplyTask").IsEnabled&&
                        !ReviewText(d,"已实测")&&File.ReadAllBytes(file).SequenceEqual(original),"Strict mode blocks adoption and removes outdated success language from the confirmation");
                    Click(FindBtn(d,"取消"));
                });
                File.WriteAllBytes(helper,helperBytes);
                c.State.CandidateStrict=false;
                await TestSheetAsync(()=>Click(ReviewControl<Button>(w,"AdoptTask")),async d=>{
                    var agree=ReviewControl<CheckBox>(d,"AdoptConsent");var apply=ReviewControl<Button>(d,"ApplyTask");
                    await UntilReview(()=>agree.IsEnabled&&ReviewText(d,"已实测"),"evidence valid before final click");
                    CheckReviewBox(agree);await UntilReview(()=>apply.IsEnabled,"prior consent accepted");
                    File.AppendAllText(helper,"\r\n// edited during consent",Util.Utf);
                    Click(apply);
                    await UntilReview(()=>!d.IsVisible||ReviewText(d,"验证状态已变化"),"evidence invalidated while confirming");
                    Pass(d.IsVisible&&agree.IsChecked!=true&&!apply.IsEnabled&&ReviewText(d,"验证已过期")&&
                        !ReviewText(d,"已实测")&&File.ReadAllBytes(file).SequenceEqual(original),
                        "A last-moment dependency edit withdraws the checkbox and requires new consent even outside strict mode");
                    Click(FindBtn(d,"取消"));
                });
                File.WriteAllBytes(helper,helperBytes);c.State.CandidateStrict=true;
                await TestSheetAsync(()=>Click(ReviewControl<Button>(w,"AdoptTask")),async d=>{
                    await UntilReview(()=>Find<CheckBox>(d).Any(x=>x.Name=="AdoptConsent"&&x.IsEnabled),"batch confirmation");
                    var agree=ReviewControl<CheckBox>(d,"AdoptConsent");var apply=ReviewControl<Button>(d,"ApplyTask");
                    Pass(!apply.IsEnabled&&agree.IsChecked!=true&&File.ReadAllBytes(file).SequenceEqual(original)&&
                        !ReviewText(d,"已核对全部"),"Passing tests do not grant write permission");
                    Capture(d,"v090-adopt-consent");
                    CheckReviewBox(agree);await UntilReview(()=>apply.IsEnabled,"save gate");Click(apply);
                    await UntilReview(()=>!d.IsVisible,"final evidence check before adoption");
                });
                await WaitUi();
                Pass(m.Proposal.Status=="applied"&&File.ReadAllText(file).Contains(MidpointNew)&&calls.Count==6&&
                    ReviewText(w.ProjectPage,"已采用"),"Adopt applies the verified revision through the existing batch controller");
                Capture(w,"v090-applied");
                Console.WriteLine("OBS Actual comparison: "+String.Join(" / ",result.Cases.Select(x=>x.Name+" ["+x.Input+"] "+x.Before+" -> "+x.After+" expected "+x.Expected+" "+x.Outcome))+
                    " | original exit "+result.BeforeExitCode+", candidate exit "+result.AfterExitCode+", fixture requests "+calls.Count);
                await TestSheet(()=>Click(ReviewControl<Button>(w,"TaskHistory")),d=>{
                    Pass(ReviewText(d,OrderGoal)&&ReviewText(d,"OrderAmounts.cs"),"History includes task, file and the applied version");
                    Capture(d,"v090-history");
                });
                await TestSheet(()=>Click(ReviewControl<Button>(w,"UndoTask")),d=>Click(ReviewControl<Button>(d,"ConfirmUndo")));
                await WaitUi();
                Pass(m.Proposal.Status=="reverted"&&File.ReadAllBytes(file).SequenceEqual(original)&&calls.Count==6&&
                    ReviewText(w.ProjectPage,"已撤销"),"Undo restores every byte without another model request");
                Capture(w,"v090-reverted");
                Console.WriteLine("OBS Byte comparison after undo: "+Util.Digest(File.ReadAllBytes(file))+"; original: "+Util.Digest(original));
            }finally{w.Timer.Stop();w.Close();Ui.SetAppearance(false);}
        }
    }
}
