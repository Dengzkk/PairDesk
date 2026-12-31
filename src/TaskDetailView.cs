using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace PairDesk {
    public partial class MainWindow {
        internal void ShowTask(ProjectTask task){
            if(!LoadedProject||Switching)return;
            var room=C.TaskRoom(task);
            if(room==null){ShowHome(C.State.DiscussOnly);return;}
            CancelTaskPreview();
            if(ChatVisible){RememberDraft();UpdatingDraft=true;}
            try{
                if(C.Active!=room)C.Choose(room.Id);
                C.State.CurrentTask=task.Id;
                SelectPage("task");
            }
            finally{UpdatingDraft=false;}
            C.Save();DrawTask();
        }
        bool SameTask(ProjectTask task,Message m){
            return LoadedProject&&!Switching&&CurrentPage=="task"&&SelectedTask==task&&C.TaskRoom(task)==C.Active&&C.TaskProposal(task)==m;
        }
        static string OpinionText(string text){
            return String.Join("\n",(text??"").Replace("\r","").Split('\n').Where(x=>!x.TrimStart().StartsWith("反例 |")&&
                !x.TrimStart().StartsWith("结论：")&&!x.TrimStart().StartsWith("结论:"))).Trim();
        }
        static string DisplayValue(string value){return String.IsNullOrEmpty(value)?"（空）":Util.Compact(value,180);}
        static string FileImpact(Proposal p){
            return p.Parts().Count()+" 个文件    "+String.Join("、",p.Parts().Select(f=>f.File));
        }
        string RecoveryNote(Proposal p){
            if(p.Status=="reverted")return "已还原这一批文件。单独保存的回归用例会保留。";
            if(p.Status=="discarded")return "未写入原项目。";
            return (p.Status=="applied"?"写入后":"采用后")+"可撤销本批修改。文件被再次编辑时会阻止覆盖。"+
                (C.State.GitCheckpoints?(p.Status=="applied"?"已启用 Git 恢复点。":"写入前将创建 Git 恢复点。"):"未启用 Git 恢复点。");
        }
        bool shortTask;
        FrameworkElement ComparisonRow(string name,string input,string before,string after,string expected,string outcome,bool heading=false){
            var row=Ui.G("2.4*,1*,1*,1*,1*");
            var label=Ui.Col(Ui.T(name,heading?12.5:14,heading?Ui.Muted:Ui.Ink,!heading,true));
            if(!String.IsNullOrEmpty(input))label.Children.Add(Ui.T(input,12,Ui.Muted,false,true).Space(0,3));
            row.Put(label.Space(0,0,10));
            int i=1;
            foreach(var value in new[]{before,after,expected,outcome}){
                string hue=heading?Ui.Muted:i==4?Ui.OutcomeColor(outcome):i==2?Ui.Blue:Ui.Ink;
                var text=Ui.T(value,heading?12.5:i==4?13.5:15,hue,!heading&&(i==2||i==4),true);
                text.TextAlignment=TextAlignment.Left;
                if(!heading&&i<4)text.FontFamily=Ui.Mono;
                row.Put(text.Space(4,0,6),i++);
            }
            int pad=shortTask?5:heading?8:11;
            return new Border{Child=row,Background=Ui.B(heading?Ui.Surface:outcome=="修复"?Ui.Added:Ui.Paper),Padding=Ui.M(14,pad,10,pad),
                BorderBrush=Ui.B(Ui.Line),BorderThickness=Ui.M(0,0,0,heading?0:1),CornerRadius=new CornerRadius(heading?6:0)};
        }
        static string ResultHeadline(Proposal p,bool verified,string goal){
            if(p.Status=="reverted")return "已撤销这次修改";
            if(p.Status=="discarded")return "已放弃这次修改";
            if(verified){
                var fixes=p.Candidate.Cases.Where(x=>x.Outcome=="修复").ToList();
                if(fixes.Count==1&&goal.Contains("平均金额")){
                    decimal before,after;
                    if(Decimal.TryParse(fixes[0].Before,System.Globalization.NumberStyles.Number,System.Globalization.CultureInfo.InvariantCulture,out before)&&
                        Decimal.TryParse(fixes[0].After,System.Globalization.NumberStyles.Number,System.Globalization.CultureInfo.InvariantCulture,out after)&&
                        before>=0&&after>=0&&after-before==0.01m)return "这笔订单的平均金额不再少算一分";
                }
                if(fixes.Count==1)return fixes[0].Name+"已修复";
                if(fixes.Count>1)return fixes.Count+" 项用例已修复";
                return "本次必测用例均通过";
            }
            if(p.Status=="applied")return "修改已应用到项目";
            if(p.Status=="incomplete")return "还缺少复核结果";
            if(!p.FinalReady)return p.Rejected>0?"终审提出了异议":"终审尚未明确通过";
            if(p.Rejected>0)return "有待处理的复核意见";
            if(p.Candidate!=null)return "需要检查验证结果";
            return "修改已提出，等待验证";
        }
        void DrawTask(){
            if(CurrentPage!="task"||Switching)return;
            shortTask=ActualHeight<680;
            var task=SelectedTask;
            var room=C.TaskRoom(task);
            if(room==null||room!=C.Active)return;
            int version=++deskVersion;shownRevision=null;
            DrawTaskRail();
            var message=C.TaskProposal(task);var p=message==null?null:message.Proposal;
            var request=room.Messages.FirstOrDefault(x=>x.Id==task.RequestId);
            var body=Ui.Col();var top=Ui.G("a,*,a,a");
            top.Put(Named(Ui.Icon("\uE72B","返回项目",()=>ShowHome(C.State.DiscussOnly)),"ToProject","返回项目"));
            var label=Ui.T(task.Title,14,Ui.Muted,true);label.ToolTip=request==null?task.Title:request.Text;
            top.Put(label.Space(5,0,6),1);
            top.Put(Named(Ui.Icon("\uE70F","重命名任务",()=>RenameTask(task),Ui.Muted,14),"RenameTask","重命名任务"),2);
            top.Put(DeskLink("TaskProcess","查看过程",()=>TaskProcess(task)),3);
            body.Children.Add(top.Space(-7,0,0,shortTask?6:22));
            var bar=Ui.G("*,a");var actions=Ui.Row();bar.Put(actions,1);
            var bottom=bar.Put(Ui.T("",13,Ui.Muted,false,true).Space(0,0,14));
            if(C.Busy){
                body.Children.Add(Ui.T("正在处理",25,Ui.Ink,true));
                string progress=String.IsNullOrWhiteSpace(C.Progress)?"正在准备本次任务":C.Progress;
                body.Children.Add(Ui.T(progress,16,Ui.Ink,true,true).Space(0,22,0,8));
                if(!String.IsNullOrEmpty(C.ProgressNote))body.Children.Add(Ui.T(C.ProgressNote,13,Ui.Muted,false,true));
                if(request!=null&&request.Round!=null){
                    body.Children.Add(Ui.HRule().Space(0,24,0,8));
                    var current=room.Messages.LastOrDefault(x=>x.Round!=null);
                    foreach(var member in current.Round){
                        var line=Ui.G("*,a");line.Put(Ui.T(member.Name,14,Ui.Ink));line.Put(Ui.T(member.Status,13,Ui.Muted),1);
                        body.Children.Add(line.Space(0,8,0,8));
                    }
                }
                bottom.Text=p!=null&&p.Status=="applied"?"已采用，正在检查写入结果。":"完成后会在这里展示结果。";
                var stop=DeskButton("StopTask","停止",()=>{C.Stop();DrawTask();});
                stop.IsEnabled=!C.Running.IsCancellationRequested;actions.Children.Add(stop);
            }else if(p==null){
                var answer=room.Messages.LastOrDefault(m=>m.Request==task.RequestId&&m.Sender!="user"&&m.Sender!="system");
                var error=room.Messages.LastOrDefault(m=>m.Request==task.RequestId&&m.Kind=="error");
                bool stopped=C.TaskStatus(task)=="已停止";
                body.Children.Add(Ui.T(stopped?"任务已停止":answer==null?"任务尚未完成":task.ReadOnly?"讨论结果":"没有提出修改",25,Ui.Ink,true));
                if(request!=null)body.Children.Add(Ui.T(request.Text,14,Ui.Muted,false,true).Space(0,14,0,12));
                body.Children.Add(Ui.T(error!=null?error.Text:answer!=null?answer.Text:"没有收到完整答复，项目文件保持原样。",15,Ui.Ink,false,true).Space(0,8));
                bottom.Text=stopped?"已经发出的请求可能已计费。不会自动重发。":"未写入项目，未执行代码。";
                if(error!=null)actions.Children.Add(DeskLink("RepairConnection","检查连接",()=>Connections()));
                actions.Children.Add(DeskButton("RestartTask","调整需求",()=>ReopenGoal(task,request),true));
            }else{
                bool pending=p.Status=="pending"||p.Status=="incomplete";
                bool applied=p.Status=="applied";
                bool dissent=p.Status=="pending"&&(p.Rejected>0||!p.FinalReady);
                var evidence=p.Candidate;string problem=C.CandidateBlock(p);
                bool verified=evidence!=null&&problem==""&&evidence.Passed;
                var notice=pending?C.RevisionNotice(task,message):"";
                if(notice!="")body.Children.Add(Ui.Box(Ui.T(notice,13,Ui.Ink,true,true),Ui.Surface,8,new Thickness(12)).Space(0,0,0,12));
                var headline=Ui.G("*,a");
                headline.Put(Ui.T(ResultHeadline(p,verified,request==null?"":request.Text),24,Ui.Ink,true,true));
                var status=C.TaskStatus(task);
                headline.Put(Ui.T("第 "+p.Version+" 版   /   "+status,12.5,Ui.StatusColor(status),true).Space(12),1);
                body.Children.Add(headline);
                if(p.Status=="reverted"||p.Status=="discarded")headline.Margin=Ui.M(0,0,0,14);
                else{
                    var fix=verified?evidence.Cases.FirstOrDefault(x=>x.Outcome=="修复"):null;
                    string summary=fix!=null?"“"+Util.Compact(fix.Input,82)+"” 的结果从 "+DisplayValue(fix.Before)+" 变为 "+DisplayValue(fix.After)+"，符合预期。":
                        "主笔说明    "+Util.Compact(p.Summary,300);
                    body.Children.Add(Ui.T(summary,14.5,Ui.Muted,false,true).Space(0,shortTask?4:9,0,shortTask?5:16));
                }
                if(pending&&dissent){
                    foreach(var opinion in room.Messages.Where(m=>m.Kind=="review"&&m.Request==message.Request&&Util.ReviewVerdict(m.Text)!="approve")){
                        string text=OpinionText(opinion.Text);
                        var note=Ui.Col(Ui.T(opinion.Name+(p.FinalIds.Contains(opinion.Sender)?"   ·   终审":"   ·   复核"),13,Ui.Warning,true),
                            Ui.T(String.IsNullOrEmpty(text)?"未明确通过，请查看原始意见。":Util.Compact(text,420),14,Ui.Ink,false,true).Space(0,7));
                        body.Children.Add(Ui.Box(note,Ui.Warm,8,new Thickness(16)).Space(0,0,0,12));
                    }
                }
                if(evidence!=null&&p.Status!="discarded"&&p.Status!="reverted"){
                    var intro=Ui.G("*,a");intro.Put(Ui.T(problem.Contains("过期")?"历史实测 · 结果已过期":
                        evidence.BeforeStatus=="unverified"||evidence.BeforeStatus=="environment"?"本次验证未完成":"本机实测",15,Ui.Ink,true));
                    intro.Put(DeskLink("EvidenceDetails","查看测试与输出",()=>OpenCandidate(message)),1);
                    body.Children.Add(intro.Space(0,0,0,6));
                    body.Children.Add(ComparisonRow("用例与输入","",evidence.Previous?"上一版":"原版","修改后","预期","结果",true));
                    foreach(var check in evidence.Cases.OrderBy(x=>x.Outcome=="持续通过"?1:0)){
                        body.Children.Add(ComparisonRow(check.Name,Util.Compact(check.Input,86),DisplayValue(check.Before),DisplayValue(check.After),
                            DisplayValue(check.Expected),check.Outcome));
                    }
                    if(!verified)body.Children.Add(Ui.T(problem,13,Ui.Warning,true,true).Space(0,10,0,4));
                }else if(pending){
                    body.Children.Add(Ui.HRule());
                    body.Children.Add(DetailLine("复核进度",Ui.T(PlanStatus(p),14,dissent?Ui.Warning:Ui.Ink,false,true)));
                    if(!dissent)body.Children.Add(DetailLine("本机验证",Ui.T("未验证。可在两个临时副本上，用相同输入比较结果。",14,Ui.Ink,false,true)));
                }
                if((pending&&evidence!=null)||applied){
                    string limitation=verified?"仅覆盖表中的 "+evidence.Cases.Count+" 项用例。其他业务流程和界面未验证。":
                        "尚无可确认的通过结果。静态复核不能证明运行正确。";
                    if(applied){
                        var after=room.Messages.LastOrDefault(x=>x.Request==message.Id&&x.Test!=null);
                        limitation+=after==null?" 未运行写后测试。":" 写后命令结果 · "+after.Test.Summary;
                    }
                    body.Children.Add(DetailLine("验证范围",Ui.T(limitation,13,Ui.Muted,false,true)));
                }
                body.Children.Add(Ui.HRule());
                body.Children.Add(DetailLine("影响范围",Ui.Col(Ui.T(FileImpact(p),13.5,Ui.Ink,false,true),
                    Ui.T(RecoveryNote(p),12.5,Ui.Muted,false,true).Space(0,shortTask?1:5))));
                if(pending){
                    var missing=C.MissingReviews(message).ToList();
                    string block=p.Status!="pending"||p.Reviewed<p.Need?
                        (missing.Count==0?"复核未完成，请核对过程或重新拟改。":"已收到 "+p.Reviewed+" / "+p.Need+" 份复核。下一位是 "+missing[0].Name+"，继续可能计费。"):C.ProposalBlock(p);
                    if(C.AnyBusy)block="其他任务仍在运行，结束后可以采用或放弃。";
                    if(p.Parts().Any(x=>x.Diff==null||x.Diff.Clipped))block="差异记录不完整，请缩小本批修改。";
                    bottom.Text=block==""?"尚未应用到项目":block;
                    var discard=DeskLink("DiscardTask","放弃",()=>ConfirmTaskDecision(task,message,false));
                    discard.IsEnabled=!C.AnyBusy;actions.Children.Add(discard);
                    if(missing.Count>0){
                        actions.Children.Add(DeskLink("AdjustTask","继续调整",()=>AdjustTask(task,message)));
                        actions.Children.Add(DeskButton("ContinueReview","继续复核",()=>ContinueTaskReview(task,message,missing[0]),true).Space(8));
                    }else if(dissent){
                        var revise=DeskButton("ReviseTask","按意见修订",null,true);revise.IsEnabled=false;
                        if(block=="")actions.Children.Add(DeskLink("AdoptTask","仍要采用",()=>ConfirmTaskDecision(task,message,true)));
                        actions.Children.Add(revise.Space(8));
                        var note=Ui.T("正在核对原选区与修订范围…",12.5,Ui.Muted,false,true);
                        body.Children.Add(note.Space(0,6,0,4));
                        var material=DeskLink("RevisionMaterial","查看修订材料",TaskOutbound);
                        material.HorizontalAlignment=HorizontalAlignment.Left;body.Children.Add(material.Space(-8,2));
                        PrepareOneClick(task,message,revise,note,version);
                    }else{
                        actions.Children.Add(DeskLink("AdjustTask","继续调整",()=>AdjustTask(task,message)));
                        if(!verified){
                            if(block=="")actions.Children.Add(DeskLink("AdoptTask","采用修改",()=>ConfirmTaskDecision(task,message,true)));
                            if(p.Status=="incomplete")actions.Children.Add(DeskButton("CompleteReview","查看过程",()=>TaskProcess(task),true));
                            else actions.Children.Add(DeskButton("VerifyTask",evidence==null?"验证修改":"重新验证",()=>VerifyTask(task,message),true).Space(8));
                        }else{
                            var adopt=DeskButton("AdoptTask","采用修改",()=>ConfirmTaskDecision(task,message,true),true);
                            adopt.IsEnabled=block=="";actions.Children.Add(adopt.Space(8));
                        }
                    }
                }else{
                    bottom.Text=applied?"已采用   ·   本批修改已写入":p.Status=="reverted"?"已撤销   ·   原文件已恢复":"未应用到项目";
                    actions.Children.Add(DeskLink("TaskHistory","历史版本",TaskHistory));
                    if(applied)actions.Children.Add(DeskButton("UndoTask","撤销本次修改",()=>UndoTask(task,message)).Space(8));
                    else actions.Children.Add(DeskButton("NextTask","新任务",()=>ShowHome(C.State.DiscussOnly),true).Space(8));
                }
            }
            ProjectPage.Child=DeskFrame(body,bar,790,shortTask);
        }
        async void PrepareOneClick(ProjectTask task,Message m,Button revise,TextBlock status,int version){
            try{
                var preview=await C.TaskRevision(task,m);
                if(!SameTask(task,m)||deskVersion!=version)return;
                shownRevision=preview;
                status.Text="将原选区、上版修改和异议退回 "+preview.Agents[0].Name+"，并重新复核。\n"+preview.Budget;
                revise.IsEnabled=true;
                revise.Click+=(s,e)=>{
                    if(!SameTask(task,m)||shownRevision!=preview||!revise.IsEnabled)return;
                    revise.IsEnabled=false;shownRevision=null;
                    RunAction(async()=>{try{await C.SendRevision(preview,true);}finally{if(SameTask(task,m))DrawTask();}});
                };
            }catch(Exception ex){
                if(!SameTask(task,m)||deskVersion!=version)return;
                status.Text=Util.Message(ex);revise.Content="检查修订范围";revise.IsEnabled=true;revise.Click+=(s,e)=>OpenProposalRevision(m);
            }
        }
        void RenameTask(ProjectTask task){
            var d=new Sheet(this,"重命名任务",450,238);var field=Ui.Field(task.Title);field.MaxLength=80;
            d.Field("任务名称",field);
            d.AddAction("取消",d.Close);d.AddAction("保存",()=>{try{C.RenameProjectTask(task,field.Text);d.Close();}catch(Exception ex){d.Fail(Util.Message(ex));}},true);
            d.ShowDialog();
        }
        void AdjustTask(ProjectTask task,Message m){
            var d=new Sheet(this,"继续调整",560,380);var field=Ui.Field("",true);field.Height=102;
            d.Field("还希望怎么改？",field,"保留原任务和修改范围。核对新一轮的材料与费用后，再决定是否发送。");
            var next=d.AddAction("预览修订",null,true);
            next.Click+=async(s,e)=>{
                if(!SameTask(task,m)||!next.IsEnabled)return;
                try{
                    next.IsEnabled=false;
                    var preview=await C.TaskRevision(task,m,field.Text);
                    if(!d.IsVisible||!SameTask(task,m))return;
                    d.Body.Children.Clear();d.Actions.Children.Clear();
                    d.Body.Children.Add(TeamSummary(preview.Agents,false));d.Body.Children.Add(Ui.T(preview.Budget,13,Ui.Muted,false,true).Space(0,12));
                    d.Body.Children.Add(Ui.T("仅生成新版本，重新复核。原文件不会被改写。",13,Ui.Muted,false,true).Space(0,9));
                    d.AddAction("查看材料",()=>ShowTaskPayload(preview.Agents,preview.Systems,preview.Payload));
                    d.AddAction("取消",d.Close);d.AddAction("确认发送",()=>{d.Close();RunAction(()=>C.SendRevision(preview,true));},true);
                }catch(Exception ex){d.Fail(Util.Message(ex));next.IsEnabled=true;}
            };
            d.AddAction("详细选区",()=>{d.Close();OpenProposalRevision(m);});d.ShowDialog();
        }
    }
}
