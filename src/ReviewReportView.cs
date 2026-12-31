using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace PairDesk {
    public partial class MainWindow {
        internal ReviewIssue currentIssue;
        ReviewSelection reportFile;
        ReviewTurn rawTurn;
        readonly DiffPosition reportPosition=new DiffPosition();
        StackPanel reportPanel;
        TextBlock reportProgress,streamNote;
        string reportDisplayKey="";
        readonly HashSet<string> revisionSelection=new HashSet<string>();
        readonly HashSet<string> closedEvidence=new HashSet<string>();
        int reportLimit=50;
        bool reportFilesExpanded;
        string ReportStamp(ReviewReport r){
            return String.Join("|",new[]{r.Id,r.Status,r.Round.ToString(),r.Calls.ToString(),r.Turns.Count.ToString(),r.Issues.Count.ToString(),
                String.Join(",",r.Turns.Select(t=>t.Status)),String.Join(",",r.Issues.Select(i=>i.Handled.ToString())),r.Stale.ToString(),
                r.RevisionIds.Count.ToString(),r.Finished.ToString(),C.AnyBusy.ToString(),ChoiceSignature(),
                String.Join(",",r.RevisionIds.Select(id=>C.State.Rooms.Where(room=>room.Id==r.RoomId)
                    .SelectMany(room=>room.Messages).Where(m=>m.Id==id&&m.Proposal!=null&&m.Proposal.Candidate!=null)
                    .Select(m=>m.Proposal.Candidate.Id+"-"+m.Proposal.Candidate.Status+"-"+m.Proposal.Status).FirstOrDefault()))});
        }
        string ReportMismatch(){
            if(currentReport==null)return "";
            if(currentReport.Stale)return String.IsNullOrEmpty(currentReport.StaleReason)?"被审版本已过期。":currentReport.StaleReason;
            if(ProjectScan==null||ReadingGit)return "";
            return C.ReviewChanges(currentReport,ProjectScan);
        }
        static string SeverityTone(string severity){return severity=="阻断"?Ui.Red:severity=="风险"?Ui.Warning:Ui.Blue;}
        static string SeverityFill(string severity){return severity=="阻断"?Ui.Light:severity=="风险"?Ui.Light:Ui.Light;}
        static string IssueLocation(ReviewIssue issue){
            return (String.IsNullOrEmpty(issue.Path)?"路径未提供":issue.Path)+(issue.Line>0?"  ·  "+(issue.Side=="old"?"旧行 ":"新行 ")+issue.Line:"  ·  行号待核对");
        }
        void ChooseReportOwner(ReviewReport report){
            if(C.Active.Id==report.RoomId||C.State.Rooms.All(r=>r.Id!=report.RoomId))return;
            RememberDraft();C.Choose(report.RoomId);
            UpdatingDraft=true;Input.Text=C.Active.Draft;UpdatingDraft=false;
            DrawComposer();DrawRoster();DrawTrayContent();
        }
        internal void OpenReport(ReviewReport report){
            if(!LoadedProject||Switching||report==null||!C.State.Reviews.Contains(report))return;
            if(!ReviewVisible)returnPage=CurrentPage;
            SaveReviewOffsets();ChooseReportOwner(report);
            currentReport=report;C.State.ReportId=report.Id;
            SelectPage("report");C.Save();
            preferDetails=hideLeft=hideDetails=false;
            reportFilesExpanded=false;reportLimit=50;
            reviewFiles=reviewDetails=ReviewCode=null;
            SelectFirstIssue(report);LoadProjectGit();
        }
        void ShowRunningReport(ReviewReport report){
            SaveReviewOffsets();CancelProjectRead();C.State.ReportId=report.Id;currentReport=report;
            SelectPage("report");C.Save();reviewFiles=reviewDetails=ReviewCode=null;
            preferDetails=hideLeft=hideDetails=false;reportFilesExpanded=false;reportLimit=50;
            SelectFirstIssue(report);DrawReport();
        }
        void SelectFirstIssue(ReviewReport report){
            revisionSelection.Clear();closedEvidence.Clear();
            var owner=C.State.Rooms.FirstOrDefault(room=>room.Id==report.RoomId);
            var saved=owner==null?null:owner.RevisionDrafts.FirstOrDefault(d=>d.SourceId==report.Id);
            foreach(var issue in report.Issues.Where(i=>!i.Handled&&(saved==null||saved.OpinionIds.Contains(i.Id))))revisionSelection.Add(issue.Id);
            var first=SortedIssues(report).OrderBy(i=>i.Handled).FirstOrDefault();
            SetIssue(first);rawTurn=null;
        }
        static IEnumerable<ReviewIssue> SortedIssues(ReviewReport report){
            return report.Issues.OrderBy(i=>i.Severity=="阻断"?0:i.Severity=="风险"?1:2).ThenBy(i=>i.Handled).ThenBy(i=>i.Path).ThenBy(i=>i.Line);
        }
        void SetIssue(ReviewIssue issue){
            currentIssue=issue;rawTurn=null;ReviewCode=null;reportPosition.Reset();
            reportFile=(issue==null?null:currentReport.Files.FirstOrDefault(f=>f.Path==issue.Path))??currentReport.Files.FirstOrDefault();
            LocateReportRow();
        }
        GitReviewFile MatchingFile(ReviewSelection reference){
            if(reference==null||ProjectScan==null||ProjectScan.Error!="")return null;
            return ProjectScan.Files.FirstOrDefault(f=>f.Path==reference.Path&&f.Scope==reference.Scope&&
                f.Fingerprint==reference.Fingerprint&&f.Skip=="");
        }
        void LocateReportRow(){
            var file=MatchingFile(reportFile);
            if(file==null||currentIssue==null||currentIssue.LocationError!=""||currentIssue.Path!=file.Path)return;
            int index=file.Diff.Rows.FindIndex(r=>(currentIssue.Side=="old"?r.Old:r.New)==currentIssue.Line);
            if(index>=0&&SendsRow(reportFile,index)){
                reportPosition.Page=index/DiffWindow;reportPosition.Y=Math.Max(0,(index%DiffWindow-5)*26);
            }
        }
        void RefreshReport(){
            if(CurrentPage!="report"||currentReport==null||!C.State.Reviews.Contains(currentReport))return;
            if(reportDisplayKey!=ReportStamp(currentReport)){
                if(currentIssue==null&&currentReport.Issues.Count>0&&rawTurn==null)SelectFirstIssue(currentReport);
                DrawReport();
            }else UpdateReviewProgress();
        }
        void UpdateReviewProgress(){
            if(CurrentPage!="report"||currentReport==null||currentReport.Status!="running"||reportProgress==null)return;
            var room=C.State.Rooms.FirstOrDefault(r=>r.Id==currentReport.RoomId);
            if(room==null)return;
            var rt=C.RoomState(room);var token=rt.Running;
            reportProgress.Text=token!=null&&token.IsCancellationRequested?"正在停止，保留已完成的意见…":
                rt.Progress+(rt.StartTime!=DateTime.MinValue?"  ·  "+Elapsed((long)(DateTime.UtcNow-rt.StartTime).TotalMilliseconds):"");
            if(streamNote!=null)streamNote.Text=rt.ProgressNote+(rt.Preview.Length==0?"":"\n"+Util.Compact(rt.Preview,280));
        }
        void DrawReport(){
            var r=currentReport;
            if(CurrentPage!="report"||r==null)return;
            RememberDiff();
            double y=reportPanel!=null&&reviewFiles!=null&&reviewFiles.IsLoaded?reviewFiles.VerticalOffset:0;
            double evidenceY=reportPanel!=null&&reviewDetails!=null&&reviewDetails.IsLoaded?reviewDetails.VerticalOffset:0;
            reportDisplayKey=ReportStamp(r);reportProgress=streamNote=null;
            string stale=ReportMismatch();
            bool available=!ReadingGit&&ProjectScan!=null&&ProjectScan.Error=="";
            bool active=r.Status=="running";
            var summary=Ui.Col();var top=Ui.G("a,*,a");
            top.Put(TagLabel(r.Heading(),active?Ui.Blue:r.Status=="complete"?Ui.Ink:Ui.Warning,active?Ui.Light:r.Status=="complete"?Ui.White:Ui.Light));
            string prefix=active?"已选 ":r.Latest().Any(t=>t.Valid())?"已审 ":"已选 ";
            var coverage=Ui.T(prefix+r.Files.Count+" 个文件，另有 "+r.Uncovered.Count+" 项未覆盖   ·   "+r.Issues.Count(i=>!i.Handled)+" 个待处理问题",13,Ui.Ink,true);
            coverage.ToolTip=coverage.Text;top.Put(coverage.Space(10,0,10),1);
            top.Put(Named(Ui.Btn("范围与约定",ShowReviewScope,Ui.White,Ui.Blue,Ui.Line).Padded(10,5),"ReportScope","查看范围、未覆盖项和项目约定"),2);
            summary.Children.Add(top);
            var context=Ui.T(ReviewScopeText(r.Scope)+"   ·   "+r.Branch+"   ·   "+ShortHead(r.Head)+"   ·   "+LocalStamp(r.At)+
                (r.Milliseconds>0?"   ·   "+Elapsed(r.Milliseconds):"")+"   ·   "+
                (r.HasEvidence?"有本机运行证据":"仅静态复核，未运行测试"),12,Ui.Muted);
            context.ToolTip=context.Text;summary.Children.Add(context.Space(2,5,2,0));
            if(stale!=""||(r.Error!=""&&r.Error!="本次有未覆盖内容")||ReadingGit){
                string status=ReadingGit?"正在核对被审版本…":stale!=""?"报告已过期  ·  "+stale:r.Error;
                var warning=Ui.T(Util.Compact(status,140),12,ReadingGit?Ui.Muted:Ui.Warning,false,true);
                warning.ToolTip=status;summary.Children.Add(warning.Space(2,5,0,0));
            }
            var footer=Ui.G("*,a,a,a");
            if(active){
                reportProgress=footer.Put(Ui.T("",13,Ui.Blue,true,true).Space(0,0,10));
                var owner=C.State.Rooms.FirstOrDefault(x=>x.Id==r.RoomId);
                var operation=owner==null?null:C.RoomState(owner).Running;
                var stop=Named(Ui.Btn("停止审查",()=>{
                    if(operation!=null&&C.RoomState(owner).Running==operation&&r.Status=="running")operation.Cancel();
                    UpdateReviewProgress();
                },Ui.Light,Ui.Red).Padded(15,8),"CancelGitReview","停止审查");
                stop.IsEnabled=operation!=null&&!operation.IsCancellationRequested;footer.Put(stop,3);
            }else{
                int yes=r.Latest().Count(t=>t.Verdict=="approve"),no=r.Latest().Count(t=>t.Verdict=="reject"),abstain=r.Latest().Count(t=>t.Verdict=="abstain");
                int unknown=r.Latest().Count(t=>!t.Valid());
                var results=Ui.T("模型意见  ·  "+yes+" 通过   "+no+" 反对   "+abstain+" 弃权"+(unknown>0?"   "+unknown+" 未判定":""),13,Ui.Ink,true);
                results.ToolTip="模型结论不表示测试通过或用户已批准。未完成的回复请查看成员记录。";
                footer.Put(Ui.Col(results,Ui.T("只读报告   ·   "+r.Calls+" 次调用   ·   "+r.UsedTokens.ToString("N0")+" tokens（含估算）",12,Ui.Muted).Space(0,4)).Space(0,0,8));
                if(r.CanChallenge()&&stale==""){
                    var challenge=Named(Ui.Btn("挑战当前方案",()=>ConfirmFollowUp(C.PreviewChallenge(ProjectScan,r)),"",Ui.Blue,Ui.Line),"ChallengeReview","挑战当前方案");
                    challenge.IsEnabled=available&&!C.Busy;footer.Put(challenge.Space(0,0,8),1);
                }
                var rescan=Named(Ui.Btn("重新审查",()=>ReopenScope(r),Ui.Light,Ui.Blue).Padded(13,8),"RecheckReview","重新审查");
                rescan.IsEnabled=!ReadingGit;footer.Put(rescan.Space(0,0,8),2);
                var revise=Named(Ui.Primary("发起修订",()=>{
                    var selected=r.Issues.Where(i=>revisionSelection.Contains(i.Id)).ToList();
                    OpenReviewRevision(r,ProjectScan,selected);
                }),"StartReviewRevision","发起修订");
                revise.IsEnabled=available&&!C.Busy&&r.Files.Any(f=>{var file=MatchingFile(f);return file!=null&&file.Writable;});
                revise.ToolTip=revise.IsEnabled?"打开独立的修订草稿，核对当前文件选区和分工后再发送。":
                    C.Busy?"请等待发起群空闲。":"没有可核对的可写文件。删除项、受保护文件和已变化的原版不能直接作为修订附件。";
                ToolTipService.SetShowOnDisabled(revise,true);
                footer.Put(revise,3);
            }
            ReviewLayout("审查报告",summary,footer);
            DrawReportList();reviewFiles.ScrollToVerticalOffset(y);
            DrawReportDiff();DrawEvidence();reviewDetails.ScrollToVerticalOffset(evidenceY);
            UpdateReviewProgress();
        }
        void DrawReportDiff(){
            var match=MatchingFile(reportFile);ReviewCode=null;
            if(match==null){
                string location=currentIssue!=null?IssueLocation(currentIssue):reportFile==null?"":reportFile.Path;
                centerPane.Child=ReadingGit?EmptyReviewPane("正在核对快照…","正在比对 Git 版本和差异指纹。"):
                    EmptyReviewPane("原版差异已不可用",location+"\n文件或版本已经变化。这里只保留历史位置和当时的意见。",()=>ReopenScope(currentReport),"按当前版本重新选择");
                return;
            }
            if(reportPosition.Page==0&&reportPosition.Y==0&&currentIssue!=null)LocateReportRow();
            centerPane.Child=CodePane(match,reportFile,reportPosition,currentIssue,DrawReportDiff,true);
        }
        void DrawReportList(){
            var report=currentReport;
            var panel=reportPanel=Ui.Col();var issues=SortedIssues(report).ToList();
            var h=Ui.G("*,a");h.Put(Ui.T("审查问题",15,Ui.Ink,true));
            h.Put(Ui.T(issues.Count+" 项",12,Ui.Muted),1);panel.Children.Add(h.Space(6,6,8,8));
            if(issues.Count==0){
                panel.Children.Add(Ui.T(report.Status=="running"?"收到意见后会逐项显示。":report.Status=="complete"?"所选差异没有报告问题，尚未运行测试。":"没有可汇总的问题，请核对各成员状态与未覆盖范围。",13,Ui.Muted,false,true).Space(7,8,8,14));
            }
            int count=0;
            foreach(var group in issues.GroupBy(i=>i.Severity)){
                if(count>=reportLimit)break;
                var label=Ui.Row(TagLabel(group.Key,SeverityTone(group.Key),SeverityFill(group.Key)),Ui.T(group.Count().ToString(),12,Ui.Muted,true).Space(8));
                panel.Children.Add(label.Space(6,7,0,5));
                foreach(var issue in group.Take(reportLimit-count)){
                    count++;
                    string location=IssueLocation(issue);
                    var row=Ui.Col(Ui.T(Util.Compact(issue.Cause,95),13.5,Ui.Ink,true,true),Ui.T(location,12,Ui.Muted).Space(0,5),
                        Ui.T(String.Join("、",issue.Evidence.Select(e=>e.Name).Distinct())+(issue.Handled?"   ·   已处理":""),12,issue.Handled?Ui.Green:Ui.Muted).Space(0,3));
                    var select=ItemButton(row,()=>{
                        double offset=reviewFiles.VerticalOffset;
                        SetIssue(issue);DrawReportList();reviewFiles.ScrollToVerticalOffset(offset);DrawReportDiff();DrawEvidence();RevealReviewDetails();
                    },issue.Cause+" · "+location,currentIssue==issue&&rawTurn==null?Ui.Light:"");
                    select.Tag=issue;AutomationProperties.SetAutomationId(select,"ReviewIssue");
                    panel.Children.Add(select.Space(0,0,0,3));
                }
            }
            if(issues.Count>reportLimit)panel.Children.Add(Ui.Btn("更多问题",()=>{reportLimit+=50;DrawReport();},"",Ui.Blue));
            panel.Children.Add(Ui.HRule().Space(4,10,4,9));
            var files=Ui.LabelBtn(reportFilesExpanded?"\uE70E":"\uE70D","已选文件  "+report.Files.Count,()=>{reportFilesExpanded=!reportFilesExpanded;DrawReport();},"",Ui.Blue);
            files.HorizontalContentAlignment=HorizontalAlignment.Left;panel.Children.Add(files);
            if(reportFilesExpanded||issues.Count==0){
                foreach(var item in report.Files){
                    var selected=item;
                    var button=ItemButton(Ui.Col(Ui.T(item.Path,13,Ui.Ink,true),Ui.T(item.Status+" · "+DiffDescription(item),12,Ui.Muted).Space(0,3)),
                        ()=>{reportFile=selected;currentIssue=null;rawTurn=null;ReviewCode=null;reportPosition.Reset();DrawReport();},item.Path,item==reportFile&&currentIssue==null?Ui.Light:"");
                    panel.Children.Add(button);
                }
            }
            if(report.RevisionIds.Count>0){
                panel.Children.Add(Ui.T("后续修订",13,Ui.Ink,true).Space(8,12,0,5));
                foreach(var id in report.RevisionIds){
                    var room=C.State.Rooms.FirstOrDefault(x=>x.Id==report.RoomId);
                    var message=room==null?null:room.Messages.FirstOrDefault(m=>m.Id==id&&m.Proposal!=null);
                    if(message!=null){
                        var plan=message.Proposal;
                        panel.Children.Add(ItemButton(Ui.T("v"+plan.Version+"  ·  "+Util.Compact(message.Text,60),12.5,Ui.Blue,true,true),
                            ()=>{SwitchRoom(room.Id);JumpTo(message);},"查看修订 · "+message.Text));
                        if(plan.Candidate!=null){
                            var evidence=Named(Ui.Btn("写前对照 · "+CandidateResultLabel(plan),()=>{
                                if(C.Active!=room)ChooseReportOwner(report);
                                OpenCandidate(message);
                            },Ui.Light,Ui.Blue).Padded(8,5),"LinkedCandidateEvidence","查看修订 v"+plan.Version+" 的写前测试与输出");
                            evidence.IsEnabled=plan.Candidate.Status!="running";
                            panel.Children.Add(evidence.Space(8,0,8,8));
                        }
                    }
                }
            }
            reviewFiles=Named(Ui.Scroll(panel.Space(9,10,8,12)),"ReviewFindings","按严重程度分组的问题");
            leftPane.Child=reviewFiles;
        }
        void DrawEvidence(){
            var r=currentReport;var panel=Ui.Col();
            if(rawTurn!=null){
                var turn=rawTurn;
                panel.Children.Add(Ui.Btn("‹  返回问题证据",()=>{rawTurn=null;DrawEvidence();},"",Ui.Blue).Padded(6,4));
                panel.Children.Add(Ui.T(turn.Name+"  ·  "+turn.Status,15,Ui.Ink,true,true).Space(0,12,0,7));
                var text=Ui.Selectable(turn.Text!=""?turn.Text:turn.Error,13);
                text.IsTabStop=true;panel.Children.Add(text);
            }else if(currentIssue!=null){
                var issue=currentIssue;
                panel.Children.Add(PanelHeading("判断依据","",TagLabel(issue.Handled?"已处理":issue.Severity,SeverityTone(issue.Severity),SeverityFill(issue.Severity))));
                panel.Children.Add(Ui.T(issue.Cause,14,Ui.Ink,true,true).Space(0,8,0,5));
                panel.Children.Add(Ui.T(IssueLocation(issue),12,Ui.Blue,false,true));
                if(issue.LocationError!="")panel.Children.Add(Ui.T(issue.LocationError,12,Ui.Warning,false,true).Space(0,6));
                if(r.Status!="running"){
                    var controls=Ui.G("*,a");
                    var include=new CheckBox{Content="纳入修订",IsChecked=revisionSelection.Contains(issue.Id),VerticalAlignment=VerticalAlignment.Center};
                    include.Click+=(s,e)=>{if(include.IsChecked==true)revisionSelection.Add(issue.Id);else revisionSelection.Remove(issue.Id);};
                    controls.Put(Named(include,"IncludeIssue","将当前问题纳入修订"));
                    var handle=Named(Ui.Btn(issue.Handled?"重新打开":"标记处理",()=>{
                        C.MarkIssue(r,issue,!issue.Handled);if(issue.Handled)revisionSelection.Remove(issue.Id);else revisionSelection.Add(issue.Id);
                        DrawReport();
                    },Ui.Light,Ui.Blue).Padded(9,5),"ResolveIssue",issue.Handled?"重新打开":"标记处理");
                    controls.Put(handle,1);panel.Children.Add(controls.Space(0,9,0,3));
                }
                foreach(var evidence in issue.Evidence){
                    var turn=r.Turns.FirstOrDefault(t=>t.Id==evidence.TurnId);
                    panel.Children.Add(Ui.HRule().Space(0,10,0,11));
                    string attribution=evidence.Name+(turn!=null&&turn.Final?"  ·  终审":"  ·  复核")+(turn!=null?"  ·  第 "+turn.Round+" 轮":"" );
                    var parts=Ui.Col();
                    if(issue.Evidence.Count>1){
                        string key=issue.Id+"-"+evidence.TurnId;
                        var title=Ui.G("*,a");
                        title.Put(Ui.T(attribution,13,Ui.Ink,true));
                        var badge=title.Put(Ui.T("",12,SeverityTone(evidence.Severity),true),1);
                        Action present=()=>{
                            bool collapsed=closedEvidence.Contains(key);
                            parts.Visibility=collapsed?Visibility.Collapsed:Visibility.Visible;
                            badge.Text=evidence.Severity+(collapsed?"  ＋":"  −");
                        };
                        var button=ItemButton(title,()=>{if(!closedEvidence.Add(key))closedEvidence.Remove(key);present();},
                            "展开或收起 "+attribution+" 的证据").Padded(2,3);
                        panel.Children.Add(button);present();
                    }else panel.Children.Add(Ui.T(attribution,13,Ui.Ink,true));
                    panel.Children.Add(parts);
                    Action<string,string> detail=(label,body)=>{
                        if(String.IsNullOrWhiteSpace(body))return;
                        parts.Children.Add(Ui.T(label,12,Ui.Muted,true).Space(0,10,0,3));
                        parts.Children.Add(Ui.T(body,13,Ui.Ink,false,true));
                    };
                    detail("触发条件",evidence.Trigger);detail("预期行为",evidence.Expected);
                    detail("静态判断与依据",evidence.Basis);detail("关联约定",evidence.Rule);detail("建议用例 · 未运行",evidence.Test);
                }
                if(r.Rules.Count>0)panel.Children.Add(Ui.Btn("查看共享约定",ShowReviewScope,"",Ui.Blue).Space(0,6));
            }else{
                panel.Children.Add(Ui.T("复核范围",15,Ui.Ink,true));
                panel.Children.Add(Ui.T(r.Question,13,Ui.Muted,false,true).Space(0,7));
            }
            if(rawTurn==null){
                panel.Children.Add(Ui.HRule().Space(0,13,0,12));
                panel.Children.Add(Ui.T("复核记录",14,Ui.Ink,true));
                if(r.Status=="running"){
                    streamNote=Ui.T("",12,Ui.Blue,false,true);
                    panel.Children.Add(streamNote.Space(0,7,0,3));
                }
                bool canRetry=!ReadingGit&&ReportMismatch()=="";
                foreach(var turn in r.Turns.OrderByDescending(t=>t.Round)){
                    var title=Ui.G("*,a");title.Put(Ui.T(turn.Name+(turn.Final?" · 终审":"")+"  /  "+turn.Round+" 轮",13,Ui.Ink,true));
                    title.Put(Ui.T(turn.Status,12,turn.Verdict=="reject"||turn.Verdict=="failed"?Ui.Red:Ui.Blue,true),1);
                    panel.Children.Add(title.Space(0,12,0,4));
                    string price=turn.Cli?"使用订阅额度":turn.Cost.HasValue?turn.Currency+" "+turn.Cost.Value.ToString("0.########"):"费用未知";
                    panel.Children.Add(Ui.T((turn.Model==""?"默认模型":turn.Model)+"  ·  "+price+
                        (turn.Milliseconds>0?"  ·  "+Elapsed(turn.Milliseconds):"")+(turn.Tokens>0?"  ·  "+turn.Tokens+" tokens":""),12,Ui.Muted,false,true));
                    if(turn.Summary!=""||turn.Error!="")panel.Children.Add(Ui.T(turn.Error!=""?turn.Error:turn.Summary,13,Ui.Ink,false,true).Space(0,4));
                    var actions=new WrapPanel();
                    if(turn.Text!="")actions.Children.Add(Ui.Btn("查看原文",()=>{rawTurn=turn;DrawEvidence();},"",Ui.Blue).Padded(6,4));
                    if(r.CanRetry(turn)&&canRetry){
                        var retry=Named(Ui.Btn("重试复核",()=>ConfirmFollowUp(C.PreviewRetry(ProjectScan,r,turn)),Ui.Light,Ui.Blue).Padded(8,4),"RetryReviewer","重试复核 · "+turn.Name);
                        retry.IsEnabled=!C.Busy;actions.Children.Add(retry.Space(4));
                    }
                    panel.Children.Add(actions.Space(0,4));
                }
            }
            reviewDetails=Named(Ui.Scroll(panel.Space(16,12,14,16)),"ReviewEvidence","判断依据、复核原文和用量");rightPane.Child=reviewDetails;
            UpdateReviewProgress();
        }
        void ShowReviewScope(){
            var r=currentReport;var dialog=new Sheet(this,"范围与约定",730,750);
            dialog.Body.Children.Add(Ui.T(r.Question,15,Ui.Ink,true,true));
            dialog.Body.Children.Add(Ui.T(r.Root+"\n"+ReviewScopeText(r.Scope)+"   ·   "+r.Branch+"   ·   "+(r.Head==""?"空树":r.Head),12,Ui.Muted,false,true).Space(0,7,0,12));
            dialog.Body.Children.Add(Ui.T("本轮选中  "+r.Files.Count,14,Ui.Ink,true));
            foreach(var f in r.Files){
                string label=f.Path+"    ·    "+ReviewScopeText(f.Scope)+"    ·    "+DiffDescription(f);
                dialog.Body.Children.Add(ItemButton(Ui.T(label,13,Ui.Blue,false,true),()=>{
                    dialog.Close();currentIssue=null;rawTurn=null;reportFile=f;ReviewCode=null;reportPosition.Reset();DrawReport();
                },label));
            }
            dialog.Body.Children.Add(Ui.T("未覆盖  "+r.Uncovered.Count,14,Ui.Ink,true).Space(0,12,0,7));
            foreach(var f in r.Uncovered)dialog.Body.Children.Add(Ui.T(f.Path+"   ·   "+f.Reason,13,Ui.Warning,false,true).Space(0,3));
            dialog.Body.Children.Add(Ui.T("本轮共享约定  "+r.Rules.Count,14,Ui.Ink,true).Space(0,14,0,5));
            foreach(var rule in r.Rules){
                string text=C.ReviewRuleText(r,rule);
                dialog.Body.Children.Add(Ui.T((rule.Kind=="board"?"黑板  v"+rule.Version:"项目记忆")+"  ·  "+rule.Title,13,Ui.Blue,true,true).Space(0,9,0,4));
                dialog.Body.Children.Add(Ui.T(text==""?"历史原文已不可核对。":text,13,Ui.Muted,false,true));
            }
            dialog.AddAction("关闭",dialog.Close);dialog.ShowDialog();
        }
        void ConfirmFollowUp(ReviewPreview view){
            if(view.Error!=""){Notify(view.Error);return;}
            var report=currentReport;
            var dialog=new Sheet(this,view.Action=="retry"?"重试复核 · 发送预览":"挑战当前方案 · 发送预览",750,730);
            dialog.Body.Children.Add(Ui.T(view.Action=="retry"?"只重试本次未完成的复核者。":"只针对未处理的分歧继续一轮。不会附上完整对话或转交同伴投票。",14,Ui.Ink,true,true));
            dialog.Body.Children.Add(Ui.T(view.Budget,13,Ui.Blue,false,true).Space(0,8,0,15));
            foreach(var a in view.Recipients){
                dialog.Body.Children.Add(Ui.T(a.Name+(a.Final?" · 终审":" · 复核")+"   ·   "+a.Model+"   ·   "+a.Budget,13,Ui.Ink,true,true));
                dialog.Body.Children.Add(Ui.Selectable(a.System,12).Space(0,5,0,12));
            }
            dialog.Body.Children.Add(Ui.T("实际共享材料",14,Ui.Ink,true));
            dialog.Body.Children.Add(Ui.Selectable(view.Payload,12,true).Space(0,7));
            dialog.AddAction("取消",dialog.Close);
            dialog.AddAction("确认发送",()=>{dialog.Close();if(currentReport==report)BeginReview(view);},true);
            dialog.ShowDialog();
        }
        void ReopenScope(ReviewReport report){
            ChooseReportOwner(report);var options=report.Options();
            var draft=new ReviewDraft{Options=options,RoomId=C.Active.Id,Initialized=true,
                Notice="已恢复本轮选择。变化的文件需重新勾选，确认后才会生成新报告。"};
            reviewDrafts[C.Active.Id+"\n"+options.Scope]=draft;C.State.ReviewScope=options.Scope;
            OpenGitReview();
        }
    }
}
