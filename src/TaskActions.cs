using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace PairDesk {
    public partial class MainWindow {
        void ReopenGoal(ProjectTask task,Message request){
            var state=C.State;string goal=request==null?task.Title:request.Text;
            Action use=()=>{
                // An attachment to a different draft must never follow a restored goal.
                selectedScope=state.ProjectSelection=null;includeShared=false;
                state.ProjectDraft=goal;goalInput=null;ShowHome(task.ReadOnly);
            };
            if(String.IsNullOrWhiteSpace(state.ProjectDraft)&&state.ProjectSelection==null&&!includeShared){use();return;}
            var d=new Sheet(this,"选择要编辑的需求",555,410);
            d.Body.Children.Add(Ui.T("项目里还有一份未发送的草稿。",16,Ui.Ink,true,true));
            d.Body.Children.Add(Ui.T("当前草稿",13,Ui.Muted,true).Space(0,16,0,4));
            d.Body.Children.Add(Ui.T(String.IsNullOrWhiteSpace(state.ProjectDraft)?"尚未输入文字":Util.Compact(state.ProjectDraft,180),14,Ui.Ink,false,true));
            d.Body.Children.Add(Ui.T("之前的需求",13,Ui.Muted,true).Space(0,16,0,4));
            d.Body.Children.Add(Ui.T(Util.Compact(goal,180),14,Ui.Ink,false,true));
            d.Body.Children.Add(Ui.T("改用之前的需求会替换当前草稿并清除已选附件。不会发送请求。",13,Ui.Muted,false,true).Space(0,16));
            Named(d.AddAction("改用之前的需求",()=>{d.Close();use();}),"UseEarlierGoal","改用之前的需求");
            Named(d.AddAction("保留当前草稿",()=>{d.Close();ShowHome(state.DiscussOnly);},true),"KeepProjectDraft","保留当前草稿");
            d.ShowDialog();
        }
        void ContinueTaskReview(ProjectTask task,Message candidate,Message failure){
            if(!SameTask(task,candidate)||C.Busy)return;
            var d=new Sheet(this,"继续复核",Math.Min(620,ActualWidth-36),Math.Min(530,ActualHeight-36));
            var p=candidate.Proposal;
            d.Body.Children.Add(Ui.T("单独请求 "+failure.Name+" 复核第 "+p.Version+" 版",18,Ui.Ink,true,true));
            d.Body.Children.Add(Ui.T(failure.Text,14,Ui.Ink,false,true).Space(0,12,0,12));
            d.Body.Children.Add(Ui.T("保留已收到的意见。只把原材料和这版修改交给这一位复核者，不附上其他人的结论。不会运行测试或写入项目。",13,Ui.Muted,false,true));
            d.Body.Children.Add(Ui.HRule().Space(0,15,0,14));
            d.AddAction("取消",d.Close);
            var send=Named(d.AddAction("确认继续复核",null,true),"ConfirmReviewRetry","确认继续复核");
            send.IsEnabled=false;
            d.Loaded+=async(s,e)=>{
                try{
                    d.Fail("正在核对原材料、连接和费用…");
                    var preview=await C.PreviewMissingReview(task,candidate,failure);
                    if(!d.IsVisible||!SameTask(task,candidate))return;
                    d.Status.Text="";
                    d.Body.Children.Add(Ui.T(TaskAddress(preview.Agents[0]),13,Ui.Ink,true,true));
                    d.Body.Children.Add(Ui.T(String.Join("、",preview.Files.Select(f=>f.Path+"   第 "+f.First+"–"+f.Last+" 行")),13,Ui.Muted,false,true).Space(0,9));
                    d.Body.Children.Add(Ui.T(preview.Budget,13,Ui.Ink,false,true).Space(0,10,0,8));
                    var detail=Ui.Selectable(preview.Systems[0]+"\r\n\r\n"+preview.Payload,12,true);detail.Height=180;
                    detail.VerticalScrollBarVisibility=ScrollBarVisibility.Auto;
                    d.Body.Children.Add(new Expander{Header="查看实际发送内容",Content=detail,Foreground=Ui.B(Ui.Ink)});
                    send.IsEnabled=true;
                    send.Click+=(sender,args)=>{
                        if(!send.IsEnabled||!SameTask(task,candidate))return;
                        send.IsEnabled=false;d.Close();RunAction(()=>C.ResumeReview(task,candidate,failure,preview,true));
                    };
                }catch(Exception ex){if(d.IsVisible)d.Fail(Util.Message(ex));}
            };
            d.ShowDialog();
        }
        void TaskHistory(){
            var d=new Sheet(this,"历史版本",Math.Min(720,ActualWidth-40),Math.Min(645,ActualHeight-40));
            var versions=C.State.ProjectTasks.SelectMany(t=>{
                return C.TaskVersions(t)
                    .Select(m=>new{Task=t,Message=m,Plan=m.Proposal});
            }).OrderByDescending(x=>x.Message.At).ToList();
            if(versions.Count==0)d.Body.Children.Add(Ui.T("这里会按任务保留候选、采用和撤销记录。",14,Ui.Muted,false,true));
            foreach(var item in versions){
                var status=item.Plan.Status=="superseded"?"已修订":item.Plan.Status=="applied"?"已采用":item.Plan.Status=="reverted"?"已撤销":
                    item.Plan.Status=="discarded"?"已放弃":"未应用";
                var title=Ui.G("*,a");title.Put(Ui.T(item.Task.Title,15,Ui.Ink,true,true).Space(0,0,10));
                title.Put(Ui.T(status+"   ·   第 "+item.Plan.Version+" 版",13,Ui.Muted),1);
                var facts=Ui.Col(title,Ui.T(FileImpact(item.Plan),13,Ui.Muted,false,true).Space(0,7),
                    Ui.T(LocalStamp(item.Message.At)+"    "+(item.Plan.Status=="applied"?"可在任务中撤销，文件需保持不变":status=="已撤销"?"已恢复原文件":""),12,Ui.Muted).Space(0,5));
                var row=ItemButton(facts,()=>{
                    d.Close();ShowTask(item.Task);if(C.TaskProposal(item.Task)!=item.Message)Review(item.Message);
                },item.Task.Title+" · "+status);
                d.Body.Children.Add(row.Space(0,4,0,4));d.Body.Children.Add(Ui.HRule());
            }
            d.AddAction("改动记录",()=>{d.Close();OpenProjectFiles();Tab=1;DrawTray();});
            d.AddAction("Git 恢复点",()=>{d.Close();GitCenter();});d.AddAction("关闭",d.Close,true);d.ShowDialog();
        }
        void TaskProcess(ProjectTask task){
            var room=C.TaskRoom(task);if(room==null||room!=C.Active)return;
            var d=new Sheet(this,"任务过程",Math.Min(745,ActualWidth-40),Math.Min(720,ActualHeight-40));
            foreach(var msg in room.Messages.ToList()){
                var text=Ui.T(msg.Name==""?"任务记录":msg.Name,13,Ui.Ink,true);
                var head=Ui.G("*,a");head.Put(text);head.Put(Ui.T(LocalStamp(msg.At),12,Ui.Muted),1);
                d.Body.Children.Add(head.Space(0,10,0,5));
                d.Body.Children.Add(Ui.T(msg.Text,13.5,Ui.Ink,false,true));
                if(msg.File!="")d.Body.Children.Add(Ui.T(msg.File,12,Ui.Muted,false,true).Space(0,4));
                if(msg.Proposal!=null){
                    var controls=Ui.Row(DeskLink("TaskDiff","查看第 "+msg.Proposal.Version+" 版代码",()=>{d.Close();Review(msg);}));
                    if(CandidateAvailable(msg.Proposal))controls.Children.Add(CandidateButton(msg,d,"TaskAdvancedCases"));
                    d.Body.Children.Add(controls.Space(0,6));
                }
                if(msg.Retry!=null&&!C.Busy){
                    var original=room.Messages.FirstOrDefault(x=>x.Id==msg.Request);
                    if(msg.Retry.Stage=="propose"&&original!=null&&!C.CurrentAuthorRetry(room,original))continue;
                    var current=C.TaskProposal(task);
                    d.Body.Children.Add(DeskLink("RetryTaskMember","单独重试 "+msg.Name+"（可能计费）",()=>{
                        d.Close();
                        if(C.MissingReviews(current).Contains(msg))ContinueTaskReview(task,current,msg);
                        else RunAction(()=>C.RetryOne(msg));
                    }));
                }
                d.Body.Children.Add(Ui.HRule().Space(0,14));
            }
            d.AddAction("用量",()=>{d.Close();UsageCenter();});
            d.AddAction("打开原会话",()=>{d.Close();SwitchRoom(room.Id);});
            d.AddAction("关闭",d.Close,true);d.ShowDialog();
        }
        static FrameworkElement RunDetails(CandidatePreview preview){
            var text=Ui.Selectable(preview.Scope+"\r\n\r\n"+preview.Files+"\r\n\r\n"+preview.Command+"\r\n\r\n"+preview.Driver,12,true);
            text.Height=210;text.VerticalScrollBarVisibility=ScrollBarVisibility.Auto;
            return new Expander{Header="查看执行目录、文件、命令和测试代码",Foreground=Ui.B(Ui.Ink),Content=text,IsExpanded=false};
        }
        void VerifyTask(ProjectTask task,Message message){
            if(!SameTask(task,message)||C.Busy)return;
            string spec=C.CandidateTemplate(message);List<CandidateCheck> checks;
            string origin="项目模板或已保存的用例";
            try{checks=CandidateChecks.Parse(spec);}
            catch(UserError){
                if(!String.IsNullOrEmpty(message.Proposal.CandidateSpec)||spec.Split('\n').Any(line=>
                    !String.IsNullOrWhiteSpace(line)&&!line.TrimStart().StartsWith("//"))){OpenCandidate(message);return;}
                var suggestions=C.SuggestedCases(message);
                if(suggestions.Count==0){OpenCandidate(message);return;}
                spec=String.Join("\n",suggestions.Select(x=>x.Line));
                try{checks=CandidateChecks.Parse(spec);}catch(UserError){OpenCandidate(message);return;}
                origin="复核者提供的反例，已在本机转换成用例";
            }
            var sheet=new Sheet(this,"验证修改",Math.Min(696,ActualWidth-32),Math.Min(700,ActualHeight-32));
            sheet.Body.Children.Add(Ui.T("原版和修改后使用同一组输入与预期。",15,Ui.Ink,true,true));
            sheet.Body.Children.Add(Ui.T("来源    "+origin+"。请确认预期符合业务规则，或选择“编辑用例”。",13,Ui.Muted,false,true).Space(0,6,0,15));
            foreach(var check in checks){
                var row=Ui.G("*,a");row.Put(Ui.Col(Ui.T(check.Name,14,Ui.Ink,true,true),
                    Ui.T(check.Input,13,Ui.Muted,false,true).Space(0,3)).Space(0,0,14));
                row.Put(Ui.T("预期   "+check.Expected,14,Ui.Ink,true,true),1).MaxWidth=210;
                sheet.Body.Children.Add(row.Space(0,8,0,8));sheet.Body.Children.Add(Ui.HRule());
            }
            var detail=Ui.Col();sheet.Body.Children.Add(detail.Space(0,16,0,8));
            var consent=Named(new CheckBox{IsEnabled=false,Content="授权本次在两个临时副本中编译和运行"},"AllowLocalRun","授权本次在两个临时副本中编译和运行");
            sheet.Actions.Children.Add(consent.Space(0,0,8));
            sheet.AddAction("编辑用例",()=>{sheet.Close();OpenCandidate(message);});
            var execute=Named(sheet.AddAction("开始验证",null,true),"RunTaskCases","开始验证");execute.IsEnabled=false;
            CandidatePreview ready=null;
            consent.Checked+=(s,e)=>execute.IsEnabled=ready!=null&&ready.Block=="";
            consent.Unchecked+=(s,e)=>execute.IsEnabled=false;
            sheet.Loaded+=async(s,e)=>{
                try{
                    sheet.Fail("正在核对本地文件…");
                    var preview=await C.PreviewCandidate(message,spec,false);
                    if(!sheet.IsVisible||!SameTask(task,message))return;
                    sheet.Status.Text="";ready=preview;
                    detail.Children.Add(Ui.T(preview.Scope.Split('\r')[0],13,Ui.Ink,false,true));
                    detail.Children.Add(Ui.T(preview.Warning,12.5,Ui.Muted,false,true).Space(0,8,0,12));
                    detail.Children.Add(RunDetails(preview));
                    if(preview.Block!=""){sheet.Fail(preview.Block);return;}
                    consent.IsEnabled=true;
                }catch(Exception ex){if(sheet.IsVisible)sheet.Fail(Util.Message(ex));}
            };
            execute.Click+=(s,e)=>{
                if(!SameTask(task,message)||!execute.IsEnabled||consent.IsChecked!=true||ready==null)return;
                execute.IsEnabled=false;sheet.Close();RunAction(()=>C.RunCandidate(message,ready,true));
            };
            sheet.ShowDialog();
        }
        void ConfirmTaskDecision(ProjectTask task,Message m,bool adopt){
            if(!SameTask(task,m)||C.AnyBusy)return;
            var p=m.Proposal;
            var d=new Sheet(this,adopt?"采用修改":"放弃修改",Math.Min(625,ActualWidth-36),adopt?Math.Min(573,ActualHeight-30):324);
            d.Body.Children.Add(Ui.T(task.Title,18,Ui.Ink,true,true));
            d.Body.Children.Add(Ui.T("第 "+p.Version+" 版    ·    "+FileImpact(p),13,Ui.Muted,false,true).Space(0,8,0,16));
            if(!adopt){
                d.Body.Children.Add(Ui.T("这批修改不会写入原项目，任务过程和验证记录仍会保留。",14,Ui.Ink,false,true));
                d.AddAction("取消",d.Close);
                d.AddAction("放弃本批修改",()=>{try{C.Decide(m,false,true);d.Close();}catch(Exception ex){d.Fail(Util.Message(ex));}},true);
                d.ShowDialog();return;
            }
            d.Body.Children.Add(Ui.T("主笔说明    "+Util.Compact(p.Summary,240),13,Ui.Ink,false,true).Space(0,0,0,12));
            var proof=Ui.Col(Ui.T("正在核对文件和验证记录…",14,Ui.Muted,false,true));
            d.Body.Children.Add(proof);
            if(p.Approved<p.Reviewed){
                d.Body.Children.Add(Ui.T("仍有未通过的复核意见",14,Ui.Ink,true).Space(0,9));
                foreach(var opinion in C.Active.Messages.Where(x=>x.Kind=="review"&&x.Request==m.Request&&Util.ReviewVerdict(x.Text)!="approve"))
                    d.Body.Children.Add(Ui.T(opinion.Name+"    "+opinion.Text,13,Ui.Ink,false,true).Space(0,7));
            }
            d.Body.Children.Add(Ui.HRule().Space(0,12,0,14));
            d.Body.Children.Add(Ui.T(RecoveryNote(p),13,Ui.Muted,false,true));
            bool after=C.State.AutoTest&&!String.IsNullOrWhiteSpace(C.State.TestCommand);
            d.Body.Children.Add(Ui.T(after?"采用后将执行已配置的写后测试命令："+C.State.TestCommand+
                (C.State.AutoRepair?"。失败时最多再拟修一轮，可能计费，不会自动写入。":""):"不会自动运行写后测试。",13,Ui.Muted,false,true).Space(0,7,0,15));
            string label=p.Rejected>0?"已了解反对意见，仍同意应用这批修改":"同意将这批修改应用到项目";
            var agree=Named(new CheckBox{Content=Ui.T(label,14,Ui.Ink,true,true),IsEnabled=false},"AdoptConsent",label);
            d.Body.Children.Add(agree.Space(0,6,0,4));d.AddAction("取消",d.Close);
            var apply=Named(d.AddAction("确认采用",null,true),"ApplyTask","确认采用");apply.IsEnabled=false;
            int gate=0;string displayed=null;
            Func<bool,Task> refresh=async write=>{
                int seq=++gate;apply.IsEnabled=false;
                string reason,problem=null;
                try{reason=await C.CheckProposalVersion(m,value=>problem=value);}catch(Exception ex){reason=Util.Message(ex);}
                if(seq!=gate||!d.IsVisible||!SameTask(task,m))return;
                bool strictBlock=C.State.CandidateStrict&&problem!=null&&reason==problem;
                if(problem==null)problem=reason;
                bool changed=displayed!=null&&displayed!=problem;
                displayed=problem;
                proof.Children.Clear();
                string explanation=problem==""?"已实测    "+p.Candidate.Summary:"未确认通过    "+problem;
                proof.Children.Add(Ui.T(explanation,14,Ui.Ink,true,true).Space(0,0,0,9));
                if(problem==""&&p.Candidate!=null)foreach(var check in p.Candidate.Cases.Where(x=>x.Outcome=="修复"))
                    proof.Children.Add(Ui.T(check.Name+"    "+check.Before+"  →  "+check.After+"    预期 "+check.Expected,14,Ui.Ink,false,true).Space(0,0,0,7));
                agree.IsEnabled=reason=="";
                if(reason!=""||changed){
                    agree.IsChecked=false;
                    d.Fail(reason!=""?(strictBlock?"严格模式下需要重新验证后才能采用。":reason):"验证状态已变化，请重新确认。");
                    return;
                }
                d.Status.Text="";
                if(agree.IsChecked!=true)return;
                if(!write){apply.IsEnabled=true;return;}
                try{
                    C.Decide(m,true,true);d.Close();
                    if(after)RunAction(()=>C.VerifyWrite(m,C.State.AutoRepair));
                }catch(Exception ex){agree.IsChecked=false;d.Fail(Util.Message(ex));}
            };
            agree.Checked+=async(s,e)=>await refresh(false);
            agree.Unchecked+=(s,e)=>{gate++;apply.IsEnabled=false;};
            d.Loaded+=async(s,e)=>await refresh(false);
            apply.Click+=async(s,e)=>{
                if(apply.IsEnabled&&agree.IsChecked==true&&SameTask(task,m))await refresh(true);
            };
            d.ShowDialog();
        }
        void UndoTask(ProjectTask task,Message m){
            if(!SameTask(task,m))return;
            var d=new Sheet(this,"撤销本次修改",515,332);
            d.Body.Children.Add(Ui.T(task.Title,16,Ui.Ink,true,true));
            d.Body.Children.Add(Ui.T(FileImpact(m.Proposal),13,Ui.Muted,false,true).Space(0,8,0,12));
            d.Body.Children.Add(Ui.T("仅还原这批文件。若文件已被其他人修改，会停止并保留新内容。单独保存的回归用例不受影响。",14,Ui.Ink,false,true));
            d.AddAction("取消",d.Close);
            Named(d.AddAction("确认撤销",()=>{
                try{if(!SameTask(task,m))throw new UserError("版本已变化。");C.Undo(m,true);d.Close();}
                catch(Exception ex){d.Fail(Util.Message(ex));}
            },true),"ConfirmUndo","确认撤销");
            d.ShowDialog();
        }
    }
}
