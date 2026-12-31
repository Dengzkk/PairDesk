using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace PairDesk {
    partial class Tests {
        static async Task CandidateUi(){
            // Only the two model exchanges are scripted. The UI runs the installed
            // Windows compiler, restricted test host, evidence reader and file writer.
            var c=await DiscussionRoom();c.Settings.CheckUpdates=false;
            var project=Path.Combine(dir,"订单计算 验收");Directory.CreateDirectory(project);
            const string name="CalcService.cs";
            const string original="return data.Average();";
            const string first="return Math.Round(data.Average(),2,MidpointRounding.AwayFromZero);";
            const string second="return (double)Math.Round(data.Average(v => (decimal)v),2,MidpointRounding.AwayFromZero);";
            var source="using System;\nusing System.Linq;\nusing System.Collections.Generic;\n"+
                "public static class CalcService {\n"+
                "    public static double AveragePositive(List<int> values){\n"+
                "        var data=values.Where(v=>v>0).ToList();\n        if(data.Count==0)return 0;\n        "+original+"\n    }\n"+
                "    public static int DiscountedPrice(int price,int percent){return (int)Math.Round((long)price*(100-percent)/100m,MidpointRounding.AwayFromZero);}\n"+
                "    public static List<int> Page(List<int> values,int page,int size){long i=(long)(page-1)*size;return i>=values.Count?new List<int>():values.Skip((int)i).Take(size).ToList();}\n}\n";
            string path=Path.Combine(project,name);File.WriteAllText(path,source,Util.Utf);
            await c.Open(project);c.Active.Mode=2;c.Active.Title="订单计算复核";c.State.Page="chat";
            c.Members()[2].FinalApprover=true;c.Members()[2].CanModify=false;
            c.Attach(name,1,source.Split('\n').Length-1);
            Script(c,RevisionAnswer(original,first),"结论：通过\n请补测通常输入。","结论：反对\n199 个 1 和 1 个 2 的均值应舍入为 1.01。");
            await c.Ask("只统计正数，平均值按中点远离零保留两位小数。");
            var rejected=c.Active.Messages.Single(m=>m.Proposal!=null);
            var draft=await c.PrepareRevision(rejected);
            draft.Text="改用十进制求均值，保留空输入处理。";
            Script(c,RevisionAnswer(original,second),"结论：通过\n保留了原有边界。\n反例 | 逐分舍入 | CalcService.DiscountedPrice | [101,35] | 66","结论：通过\n已核对舍入约定。");
            await c.SendRevision(c.PreviewRevision(draft),true);
            c.Active.Draft="尚未发送的说明";c.Active.QuoteId=rejected.Id;c.SaveSettings();c.Save();
            var calls=Script(c);bool previousTheme=main!=null&&main.C.Settings.DarkMode;
            var w=new MainWindow(c){Width=850,Height=600,ShowActivated=false,ShowInTaskbar=false};
            try{
                w.Show();await w.Start(project);w.Timer.Stop();w.SwitchRoom(c.Active.Id);
                c.SetCandidateStrict(true);await WaitUi();
                var m=c.Active.Messages.Last(x=>x.Proposal!=null);var p=m.Proposal;
                Pass(p.Baseline!=null&&p.FinalReady&&c.CanComparePrevious(m)&&p.Candidate==null&&c.ProposalBlock(p)!="",
                    "A revised proposal restores the rejected version without transferring any test approval");
                Pass(w.OverviewActions().Any(i=>i.Reason=="待验证"&&!i.CanWrite&&i.Next=="核对验证"),
                    "Strict pending proposals have a direct validation action, distinct from another model vote");
                var baseline=p.Baseline;
                try{
                    p.Baseline=null;
                    await TestSheet(()=>w.OpenCandidate(m),s=>{
                        Pass(ReviewText(s,"未验证")&&ReviewText(s,"没有发起时的版本记录")&&!Find<Button>(s).Any(b=>b.Name=="CandidateRun"),
                            "A legacy proposal without a captured baseline cannot be mistaken for an executable comparison");
                    });
                }finally{p.Baseline=baseline;}
                await TestSheet(()=>w.Review(m),sheet=>{
                    Pass(ReviewControl<Button>(sheet,"CandidateFromDiff").IsEnabled&&!Find<Button>(sheet).Any(b=>b.Content as string=="确认写入"),
                        "Strict projects expose validation but no write consent before execution");
                });
                bool supported=true;
                await TestSheetAsync(()=>Click(ReviewControl<Button>(w.Feed,"CandidateFromChat")),async s=>{
                    var edit=ReviewControl<TextBox>(s,"CandidateSpec");
                    var comparison=ReviewControl<TextBlock>(s,"CandidateComparison");
                    Pass(comparison.Text.Contains("本机原版")&&edit.Text.Contains("AveragePositive")&&
                        !String.IsNullOrEmpty(AutomationProperties.GetName(edit))&&edit.IsTabStop&&
                        OnWindow(s,ReviewControl<Button>(s,"CandidatePreview")),"Compact WPF editor defaults to the actual local baseline and keeps the preview action accessible");
                    Pass(!edit.Text.Contains("逐分舍入")&&p.Candidate==null,"Model-suggested data is not automatically included or executed");
                    Click(ReviewControl<Button>(s,"SuggestedCases"));await WaitUi();
                    var add=ReviewControl<Button>(s,"AddSuggestedCase");add.BringIntoView();await WaitUi();
                    Pass(ReviewControl<TextBox>(s,"SuggestedCaseLine").Text.Contains("CalcService.DiscountedPrice(101, 35)"),
                        "The generated project method and literal arguments are visible before adding the suggestion");
                    Capture(s,"v080-review-example");Click(add);await WaitUi();
                    Pass(edit.Text.Contains("逐分舍入")&&p.Candidate==null&&calls.Count==0,"Adding a suggested counterexample only updates the local draft");
                    Click(ReviewControl<Button>(s,"SuggestedCases"));
                    CheckReviewBox(ReviewControl<CheckBox>(s,"CandidatePrevious"));
                    edit.Text=String.Join("\r\n",CandidateChecks.Example);
                    edit.ScrollToHome();s.Layout.Children.OfType<ScrollViewer>().Single().ScrollToHome();
                    edit.Select(2,6);Ui.SetAppearance(true);await WaitUi();Capture(s,"v080-editor-dark-compact");
                    CaptureAt(s,"v080-editor-125",1.25);
                    Pass(edit.SelectionLength==6&&comparison.Text.Contains("被退回版")&&p.CandidatePrevious&&p.Candidate==null&&calls.Count==0,
                        "Changing the comparison and theme preserves the case draft and selection without executing any code or model call");
                    Click(ReviewControl<Button>(s,"CandidatePreview"));
                    await UntilReview(()=>Find<Button>(s).Any(b=>b.Name=="CandidateEdit"),"candidate authorization preview");
                    string unavailable=CandidateRunner.Availability();
                    if(unavailable!=""){
                        Pass(ReviewText(s,"未验证")&&!Find<Button>(s).Any(b=>b.Name=="CandidateRun"),
                            "Unsupported machines visibly stay unverified and cannot grant execution");
                        Console.WriteLine("SKIP candidate desktop execution: "+unavailable);supported=false;return;
                    }
                    var run=ReviewControl<Button>(s,"CandidateRun");
                    Click(ReviewControl<Button>(s,"CandidateShowFiles"));await WaitUi();
                    Pass(!run.IsEnabled&&ReviewControl<TextBox>(s,"CandidateCommand").Text.Contains("csc.exe")&&
                        ReviewControl<TextBox>(s,"CandidateDriver").Text.Contains("Enumerable.Repeat")&&
                        !Directory.Exists(ReviewControl<TextBox>(s,"CandidateFolder").Text)&&p.Candidate==null&&
                        ReviewText(s,"临时副本")&&OnWindow(s,run)&&OnWindow(s,ReviewControl<CheckBox>(s,"CandidateConsent")),
                        "A real preview shows command, temporary location, side effects and generated code and pins consent within reach on compact screens");
                    CheckReviewBox(ReviewControl<CheckBox>(s,"CandidateConsent"));Click(ReviewControl<Button>(s,"CandidateEdit"));
                    Click(ReviewControl<Button>(s,"CandidatePreview"));
                    await UntilReview(()=>Find<Button>(s).Any(b=>b.Name=="CandidateRun"),"second authorization preview");
                    Pass(!ReviewControl<Button>(s,"CandidateRun").IsEnabled&&p.Candidate==null,
                        "Returning to the editor consumes no authorization and re-previewing resets consent");
                    CheckReviewBox(ReviewControl<CheckBox>(s,"CandidateConsent"));
                    Click(ReviewControl<Button>(s,"CandidateRun"));
                    s.UpdateLayout();
                    Click(ReviewControl<Button>(s,"CandidateStop"));
                    await UntilReview(()=>!c.AnyBusy&&p.Candidate!=null&&Find<Button>(s).Any(b=>b.Name=="CandidateRerun"),"stopped comparison");
                    Pass(!p.Candidate.Passed&&p.Candidate.Status=="cancelled"&&c.ProposalBlock(p)!=""&&File.ReadAllText(path)==source,
                        "The stop control cancels only this comparison and leaves strict write protection in place");
                });
                if(!supported)return;
                w.Width=1320;w.Height=860;Ui.SetAppearance(false);await WaitUi();
                await TestSheetAsync(()=>w.OpenCandidate(m),async s=>{
                    Click(ReviewControl<Button>(s,"CandidateRerun"));
                    await UntilReview(()=>Find<Button>(s).Any(b=>b.Name=="CandidateRun"),"re-authentication");
                    var run=ReviewControl<Button>(s,"CandidateRun");
                    Pass(!run.IsEnabled&&!c.AnyBusy,"Even a rerun requires fresh consent");
                    Capture(s,"v080-authorization");
                    CheckReviewBox(ReviewControl<CheckBox>(s,"CandidateConsent"));
                    Click(run);
                    await UntilReview(()=>!c.AnyBusy&&p.Candidate!=null&&p.Candidate.Status!="running"&&Find<Button>(s).Any(b=>b.Name=="CandidateRerun"),"real candidate comparison");
                    var r=p.Candidate;
                    if(r.Status=="environment"){
                        Capture(s,"v080-environment");
                        throw new Exception("Candidate execution unavailable after preview: "+r.BeforeOutput+" / "+r.AfterOutput);
                    }
                    var midpoint=r.Cases.Single(x=>x.Name=="中点舍入");
                    Pass(r.Passed&&r.Previous&&midpoint.Before=="1.00"&&midpoint.After=="1.01"&&midpoint.Outcome=="修复"&&
                        r.Cases.Count(x=>x.Outcome=="持续通过")==4&&File.ReadAllText(path)==source&&!Directory.Exists(r.Folder),
                        "WPF evidence comes from two real C# runs, reproducing the rejected rounding bug alongside four unchanged passes");
                    await UntilReview(()=>Find<Button>(s).Any(b=>b.Name=="CandidateKeep"&&b.IsEnabled),"proof freshness");
                    Capture(s,"v080-comparison-light");CaptureAt(s,"v080-comparison-150",1.5);
                    Click(ReviewControl<Button>(s,"CandidateOutputs"));await WaitUi();
                    Pass(ReviewControl<TextBox>(s,"CandidateBeforeOutput").Text.Contains("1.00")&&
                        ReviewControl<TextBox>(s,"CandidateAfterOutput").Text.Contains("1.01")&&ReviewControl<TextBox>(s,"CandidateRunDriver").Text==r.Driver,
                        "Output details preserve each version's readings and the exact approved harness");
                    Click(ReviewControl<Button>(s,"CandidateBack"));
                    await UntilReview(()=>Find<Button>(s).Any(b=>b.Name=="CandidateKeep"&&b.IsEnabled),"return to result");
                    Click(ReviewControl<Button>(s,"CandidateKeep"));await WaitUi();
                    string target=ReviewControl<TextBox>(s,"CandidateRegressionPath").Text;
                    var write=ReviewControl<Button>(s,"CandidateWriteRegression");
                    Pass(!write.IsEnabled&&!File.Exists(target)&&ReviewControl<TextBox>(s,"CandidateRegressionCode").Text==r.Spec,
                        "Regression preview discloses the exact path and content and starts independently unchecked");
                    Capture(s,"v080-regression-preview");
                    CheckReviewBox(ReviewControl<CheckBox>(s,"CandidateKeepConsent"));Click(write);
                    await UntilReview(()=>!c.AnyBusy&&File.Exists(target)&&r.RegressionPath!="","explicit regression retention");
                    Pass(File.ReadAllText(target)==r.Spec&&File.ReadAllText(path)==source&&p.Status=="pending"&&c.CandidateBlock(p,true)=="",
                        "Only the explicitly approved reusable case file was added, leaving the proposal unapplied");
                });
                await TestSheetAsync(()=>w.Review(m),async s=>{
                    await UntilReview(()=>Find<CheckBox>(s).Any(b=>b.Name=="ProposalWriteConsent"&&b.IsEnabled),"strict gate preflight");
                    var consent=ReviewControl<CheckBox>(s,"ProposalWriteConsent");
                    Pass(consent.IsChecked!=true&&!FindBtn(s,"确认写入").IsEnabled,
                        "Passed execution does not grant consent to write the proposal");
                    CheckReviewBox(consent);
                    await UntilReview(()=>FindBtn(s,"确认写入").IsEnabled,"explicit proposal consent");
                    await TestSheet(()=>Click(ReviewControl<Button>(s,"CandidateFromDiff")),child=>{
                        Pass(child.Owner==s&&ReviewText(child,"两版运行结果"),"The proposal sheet opens its own matching execution evidence");
                    });
                    await UntilReview(()=>Find<CheckBox>(s).Any(b=>b.Name=="ProposalWriteConsent"&&b.IsEnabled&&b!=consent),"renewed preflight");
                    Pass(ReviewControl<CheckBox>(s,"ProposalWriteConsent").IsChecked!=true&&!FindBtn(s,"确认写入").IsEnabled&&
                        File.ReadAllText(path)==source,"Returning from verification invalidates earlier write consent without applying a patch");
                    Capture(s,"v080-write-confirmation");
                });
                Click(w.OverviewButton);await w.LastGitRead;await WaitUi();
                Pass(w.OverviewActions().Any(i=>i.CanWrite)&&ReviewText(w.ProjectPage,"写入前验证")&&ReviewText(w.ProjectPage,"必测通过"),
                    "Overview lists real local evidence independently of model consent and the write decision");
                Capture(w,"v080-overview-evidence");
                w.SwitchRoom(c.Active.Id);await WaitUi();
                w.Width=850;w.Height=600;Ui.SetAppearance(true);await WaitUi();
                await TestSheetAsync(()=>w.OpenCandidate(m),async s=>{
                    await UntilReview(()=>ReviewText(s,"全部必测项通过"),"fresh report");
                    Capture(s,"v080-comparison-dark-compact");
                    Pass(OnWindow(s,ReviewControl<Button>(s,"CandidateRerun"))&&OnWindow(s,ReviewControl<Button>(s,"CandidateOutputs")),
                        "Compact evidence retains output navigation and the rerun action");
                    File.AppendAllText(path,"// user edit\n",Util.Utf);
                    await UntilReview(()=>ReviewText(s,"结果已过期"),"live stale evidence");
                    Capture(s,"v080-stale-dark");
                    File.WriteAllText(path,source,Util.Utf);
                    Click(ReviewControl<Button>(s,"CandidateEdit"));await WaitUi();
                    ReviewControl<TextBox>(s,"CandidateSpec").AppendText("\r\n重复边界 | 空集合 | 0 | CalcService.AveragePositive(new List<int>())");
                    Pass(c.CandidateBlock(p).Contains("过期")&&c.ProposalBlock(p)!="",
                        "An edited case suite immediately expires evidence and closes the strict gate");
                });
                Pass(calls.Count==0&&c.Active.Draft=="尚未发送的说明"&&c.Active.QuoteId==rejected.Id&&File.ReadAllText(path)==source,
                    "The candidate desktop flow keeps conversation state and never contacts a real assistant");
            }finally{
                w.Timer.Stop();if(c.AnyBusy){w.CloseAfterStop=true;c.StopAll();}else w.Close();Ui.SetAppearance(previousTheme);
            }
        }
    }
}
