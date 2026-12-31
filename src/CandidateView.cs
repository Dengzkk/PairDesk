using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Win32;

namespace PairDesk {
    public partial class MainWindow {
        bool CandidateAvailable(Proposal p){
            return !C.Project.Personal&&(p.Candidate!=null||p.Status=="pending"||p.Status=="incomplete");
        }
        string CandidateResultLabel(Proposal p){
            var report=p.Candidate;
            if(report==null)return "未验证";
            if(report.Status=="running")return "验证中";
            string block=C.CandidateBlock(p);
            if(block.Contains("过期"))return "验证已过期";
            if(block==""&&report.Passed)return "必测通过 · "+report.Cases.Count+" 项";
            return Controller.CandidateStatus(report.Status=="passed"?"unverified":report.Status);
        }
        string CandidateSummary(Proposal p){
            var report=p.Candidate;
            if(report==null){
                if(p.Baseline==null)return "写入前未验证 · 旧提议缺少发起时的文件记录，请重新发起修改。";
                if(!String.IsNullOrEmpty(p.Baseline.Block))return "写入前未验证 · "+p.Baseline.Block;
                return "写入前未验证"+(C.State.CandidateStrict?" · 严格模式要求本批必测项全部通过":" · 可在临时副本中比较两版");
            }
            if(report.Status=="running")return "写入前验证中 · 等待两版实测结果";
            string block=C.CandidateBlock(p);
            if(block.Contains("过期"))return "写入前"+block;
            return "写入前验证 · "+(String.IsNullOrWhiteSpace(report.Summary)?"未验证":report.Summary);
        }
        Button CandidateButton(Message message,Window owner,string id,Action onReturn=null){
            string label=message.Proposal.Candidate==null?"验证候选改动":"查看测试与输出";
            var button=Named(Ui.Btn(label,null,Ui.Light,Ui.Blue).Padded(10,5),id,label+" · "+message.Proposal.Label());
            button.Click+=(s,e)=>{
                OpenCandidate(message,owner);
                if(message.Proposal.Candidate!=null){
                    button.Content="查看测试与输出";
                    AutomationProperties.SetName(button,"查看测试与输出 · "+message.Proposal.Label());
                }
                if(onReturn!=null)onReturn();
            };
            button.IsEnabled=!C.Busy||message.Proposal.Candidate!=null;
            return button;
        }
        internal void OpenCandidate(Message m,Window owner=null){
            if(!LoadedProject||Switching||m==null||m.Proposal==null||!C.Active.Messages.Contains(m)){
                Notify("请回到提议所属的群聊。");return;
            }
            var state=C.State;var room=C.Active;
            new CandidateSheet(this,owner??this,m).ShowDialog();
            if(LoadedProject&&C.State==state&&C.Active==room){
                DrawMessages(false);
                if(Tab==1)DrawTrayContent();
                ProjectUpdated();
            }
        }

        // A preview is a one-use authorization boundary. Leaving the preview discards
        // its checkbox, including when returning from a completed or cancelled run.
        sealed partial class CandidateSheet:Sheet {
            readonly MainWindow host;
            readonly Controller ctl;
            readonly WorkspaceState workspace;
            readonly Room room;
            readonly Message message;
            readonly Proposal plan;
            readonly ScrollViewer scroll;
            readonly DispatcherTimer poll=new DispatcherTimer{Interval=TimeSpan.FromSeconds(4)};
            readonly DispatcherTimer clock=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(360)};
            CancellationTokenSource running;
            bool busy,closeRequested,dirty;
            int page;
            string spec;
            bool previous;
            bool Current {get{return host.LoadedProject&&workspace==ctl.State&&room==ctl.Active&&
                room.Messages.Contains(message)&&message.Proposal==plan;}}
            bool Editable {get{return Current&& !ctl.Busy&&(plan.Status=="pending"||plan.Status=="incomplete");}}
            internal CandidateSheet(MainWindow host,Window owner,Message message)
                :base(owner,"验证候选改动 · 提议 v"+message.Proposal.Version,
                    Math.Max(680,Math.Min(1000,host.ActualWidth-28)),Math.Max(480,Math.Min(790,host.ActualHeight-28))){
                this.host=host;ctl=host.C;workspace=ctl.State;room=ctl.Active;
                this.message=message;plan=message.Proposal;
                Named(this,"CandidateSheet","验证候选改动 · 提议 v"+plan.Version);
                scroll=Layout.Children.OfType<ScrollViewer>().Single();
                Named(scroll,"CandidateScroll","候选验证内容");
                Named(Status,"CandidateNotice","验证状态");
                Loaded+=(s,e)=>{
                    try{
                        spec=ctl.CandidateTemplate(message);
                        previous=plan.CandidatePrevious&&ctl.CanComparePrevious(message);
                        if(plan.Candidate!=null)Report();else Edit();
                    }catch(Exception ex){Reset();CloseButton();Problem(ex);}
                };
                Closing+=(s,e)=>{
                    if(busy){
                        e.Cancel=true;closeRequested=true;
                        StopRun();
                        return;
                    }
                    if(dirty&&Current){
                        try{ctl.Save();dirty=false;}
                        catch(Exception ex){Problem(ex);host.Notify("用例草稿未保存。"+Util.Message(ex));}
                    }
                };
                Closed+=(s,e)=>{poll.Stop();clock.Stop();page++;};
                poll.Tick+=async(s,e)=>await CheckEvidence();
                clock.Tick+=(s,e)=>UpdateRun();
            }
            void Reset(){
                page++;poll.Stop();clock.Stop();
                Body.Children.Clear();Actions.Children.Clear();
                Status.Text="";Status.Margin=Ui.M(23,0,23);Status.Foreground=Ui.B(Ui.Red);
                scroll.ScrollToHome();
            }
            Button ActionButton(string id,string label,Action action,bool primary=false){
                var button=Named(AddAction(label,action,primary),id,label);
                return button;
            }
            void CloseButton(){ActionButton("CandidateClose","关闭",Close);}
            void Problem(Exception ex){
                Status.Foreground=Ui.B(Ui.Red);
                Fail(ex is OperationCanceledException?"已停止，未完成的用例均未验证。":Util.Message(ex));
            }
            void EndBusy(){
                busy=false;running=null;clock.Stop();
                if(closeRequested&&IsVisible)Close();
            }
            static TextBox Code(string id,string label,string value,double height,bool wrap=false){
                var box=Named(Ui.Field(value,true),id,label);
                box.IsReadOnly=true;box.IsReadOnlyCaretVisible=true;box.FontFamily=Ui.Mono;box.FontSize=13;
                box.MaxHeight=height;box.MinHeight=32;box.Padding=Ui.M(10,7,10,7);
                box.Background=Ui.B(Ui.Surface);box.BorderBrush=Ui.B(Ui.Line);
                box.TextWrapping=wrap?TextWrapping.Wrap:TextWrapping.NoWrap;
                box.HorizontalScrollBarVisibility=wrap?ScrollBarVisibility.Disabled:ScrollBarVisibility.Auto;
                box.VerticalScrollBarVisibility=ScrollBarVisibility.Auto;
                return box;
            }
            static CheckBox Choice(string id,string label,bool selected=false){
                return Named(new CheckBox{Content=Ui.T(label,13,Ui.Ink,false,true),IsChecked=selected,MinHeight=30,
                    VerticalContentAlignment=VerticalAlignment.Center},id,label);
            }
            static FrameworkElement Fold(string id,string label,FrameworkElement element){
                var b=Named(Ui.Btn("",null,"",Ui.Blue).Padded(2,4),id,label);
                b.HorizontalAlignment=HorizontalAlignment.Left;
                Action<bool> draw=open=>{
                    element.Visibility=open?Visibility.Visible:Visibility.Collapsed;
                    b.Content=Ui.Row(Ui.Glyph(open?"\uE70D":"\uE76C",11,Ui.Blue),Ui.T(label,13,Ui.Blue,true).Space(8));
                    AutomationProperties.SetName(b,(open?"收起":"展开")+label);
                };
                b.Click+=(s,e)=>draw(element.Visibility!=Visibility.Visible);
                draw(false);return Ui.Col(b,element);
            }
            void TitleLine(string title,string note){
                var row=Ui.G("*,a");
                row.Put(Ui.T(title,19,Ui.Ink,true,true).Space(0,0,10));
                row.Put(Ui.T(note,12,Ui.Muted),1);
                Body.Children.Add(row.Space(0,0,0,8));
            }
            void VersionLine(string before,string after){
                var versions=Ui.G("*,32,*");
                versions.Put(Ui.T(before,14,Ui.Ink,true,true));
                versions.Put(Ui.Glyph("\uE72A",14,Ui.Blue),1);
                versions.Put(Ui.T(after,14,Ui.Ink,true,true).Space(8),2);
                Body.Children.Add(Ui.Box(versions,Ui.Light,6,Ui.M(12,9,12,9)).Space(0,0,0,8));
            }
            void Edit(){
                Reset();CloseButton();
                if(plan.Candidate!=null)ActionButton("CandidateHistory","查看上次结果",Report);
                if(!Editable){
                    Body.Children.Add(Ui.T("当前提议无法开始验证。请确认原群空闲并核对最新提议。",14,Amber,false,true));
                    return;
                }
                TitleLine("编辑验收用例",workspace.CandidateStrict?"严格模式 · 全部必测":"本机验证 · 全部必测");
                var files=String.Join("、",plan.Parts().Select(p=>p.File));
                Body.Children.Add(Ui.T(files+"  ·  "+plan.Summary,13,Ui.Muted,false,true).Space(0,0,0,12));
                if(plan.Baseline==null||!String.IsNullOrEmpty(plan.Baseline.Block)){
                    var block=plan.Baseline==null?"原提议没有发起时的版本记录，请按当前文件重新发起修改。":plan.Baseline.Block;
                    Body.Children.Add(Ui.T("未验证 · "+block,14,Amber,true,true));
                    Body.Children.Add(Ui.T("可继续查看静态复核意见。严格模式下，未验证的提议不能写入。",13,Ui.Muted,false,true).Space(0,8));
                    return;
                }
                var parent=room.Messages.FirstOrDefault(m=>m.Id==plan.PreviousId&&m.Proposal!=null);
                var comparison=Named(Ui.T("",13,Ui.Blue,true,true),"CandidateComparison","对照版本");
                Body.Children.Add(comparison);
                CheckBox compare=null;
                bool rejected=parent!=null&&parent.Proposal.Rejected>0;
                if(parent!=null&&ctl.CanComparePrevious(message)){
                    compare=Choice("CandidatePrevious","改用"+(rejected?"被退回的提议":"上版提议")+" v"+parent.Proposal.Version+" 作为对照，核实上一轮意见",previous);
                    Body.Children.Add(compare.Space(0,4));
                }else if(parent!=null){
                    Body.Children.Add(Ui.T("上版不符合对照条件，本次仅比较本机原版和当前候选。",12,Ui.Muted,false,true).Space(0,4));
                }
                Body.Children.Add(Ui.HRule().Space(0,12,0,12));
                Body.Children.Add(Ui.T("每行一项，用 | 分隔以下四列",13,Ui.Ink,true));
                Body.Children.Add(Ui.T("用例名  |  输入说明  |  预期字符串  |  C# 表达式",13,Ui.Blue,true,true).Space(0,4,0,8));
                var field=Named(Ui.Field(spec,true),"CandidateSpec","必测用例与反例，每行用竖线分隔名称、输入、预期值和 C# 表达式");
                field.Height=Height<620?132:180;field.FontFamily=Ui.Mono;field.FontSize=13;
                field.TextWrapping=TextWrapping.NoWrap;field.HorizontalScrollBarVisibility=ScrollBarVisibility.Auto;
                Body.Children.Add(field);
                var suggestions=ctl.SuggestedCases(message);
                if(suggestions.Count>0){
                    var candidates=Ui.Col();
                    candidates.Children.Add(Ui.T("这些输入和预期来自复核意见，尚未验证。请核对方法、参数及预期，再逐项加入草稿。",12,Amber,false,true).Space(0,3,0,5));
                    foreach(var proposed in suggestions){
                        var item=proposed;
                        var line=Ui.G("*,a");
                        line.Put(Ui.T(item.Label+"   ·   "+item.Author,13,Ui.Ink,true));
                        var add=Named(Ui.Btn("加入草稿",()=>{
                            try{
                                string draft=field.Text.TrimEnd();
                                var text=draft+(draft.Length==0?"":"\r\n")+item.Line;
                                CandidateChecks.Parse(text);
                                field.Text=text;field.CaretIndex=text.Length;field.Focus();field.ScrollToEnd();
                            }catch(Exception ex){Problem(ex);}
                        },Ui.Light,Ui.Blue).Padded(10,4),"AddSuggestedCase","加入草稿 · "+item.Label);
                        line.Put(add,1);
                        var suggestion=Code("SuggestedCaseLine","复核建议 · "+item.Label,item.Line,86,true);
                        candidates.Children.Add(suggestion.Space(0,6));
                        candidates.Children.Add(line.Space(0,3,0,6));
                    }
                    Body.Children.Add(Fold("SuggestedCases","从复核意见添加反例  ·  "+suggestions.Count+" 项",candidates).Space(0,4));
                }
                Body.Children.Add(Ui.T("每项使用可转换为表达式树的 C# 5 表达式，实际调用本项目的方法或读取属性、字段。空行和 // 注释跳过。改动用例或对照版本会使旧结果过期。",12,Ui.Muted,false,true).Space(0,6));
                if(parent!=null&&!String.IsNullOrWhiteSpace(parent.Proposal.Review))
                    Body.Children.Add(Fold("CandidatePriorOpinions","查看上一版复核意见，补充反例",
                        Code("CandidatePriorReviewText","上一版复核原文",parent.Proposal.Review,160,true)).Space(0,6));
                if(!String.IsNullOrWhiteSpace(plan.Review))Body.Children.Add(Fold("CandidateOpinions","查看当前提议的复核意见",
                    Code("CandidateReviewText","当前提议复核原文",plan.Review,160,true)).Space(0,4));
                Body.Children.Add(Ui.T("下一步将生成测试代码和命令供你核对。此处不会执行代码、调用助手或写入原项目。",12,Ui.Muted,false,true).Space(0,8));
                ActionButton("CandidateLoad","载入回归用例",LoadCases);
                var next=ActionButton("CandidatePreview","预览测试与命令",()=>Preview(),true);
                Action change=()=>{
                    previous=compare!=null&&compare.IsChecked==true;
                    comparison.Text=(previous?(rejected?"被退回版 v":"上版提议 v")+parent.Proposal.Version:"本机原版 · 发起提议时的文件")+"    →    候选版 v"+plan.Version;
                    next.IsEnabled=!String.IsNullOrWhiteSpace(field.Text);
                    try{
                        if(field.Text!=spec||plan.CandidatePrevious!=previous||dirty&&field.Text!=plan.CandidateSpec){
                            dirty=true;ctl.EditCandidateSpec(message,field.Text,previous);spec=field.Text;
                        }
                        Status.Text="";
                    }catch(Exception ex){next.IsEnabled=false;Problem(ex);}
                };
                field.TextChanged+=(s,e)=>change();
                if(compare!=null){compare.Checked+=(s,e)=>change();compare.Unchecked+=(s,e)=>change();}
                change();
                field.Focus();
            }
            async void LoadCases(){
                if(busy||!Editable)return;
                var dialog=new OpenFileDialog{Filter="PairDesk 回归用例|*.pairdeskcase",InitialDirectory=ctl.Project.Root,
                    Title="选择项目根目录中的回归用例",Multiselect=false,CheckFileExists=true,RestoreDirectory=true};
                if(dialog.ShowDialog(this)!=true)return;
                busy=true;Actions.IsEnabled=false;Body.IsEnabled=false;
                try{
                    var text=await ctl.LoadCandidateSpec(message,dialog.FileName);
                    if(closeRequested||!Current)return;
                    Reset();ActionButton("CandidateEdit","返回编辑",Edit);
                    TitleLine("核对回归用例","仅载入 · 不执行");
                    Body.Children.Add(Ui.T(dialog.FileName,13,Ui.Muted,false,true));
                    Body.Children.Add(Code("CandidateImportText","将要载入的回归用例",text,250).Space(0,8,0,8));
                    Body.Children.Add(Ui.T("确认后会替换本提议的用例草稿，已有运行结果可能过期。原回归文件保持不变。",13,Amber,false,true));
                    ActionButton("CandidateReplace","替换当前用例",()=>{
                        try{
                            ctl.EditCandidateSpec(message,text,previous);spec=text;dirty=true;Edit();
                        }catch(Exception ex){Problem(ex);}
                    },true);
                }catch(Exception ex){Problem(ex);}
                finally{Body.IsEnabled=true;Actions.IsEnabled=true;EndBusy();}
            }
            async void Preview(){
                if(busy||!Editable)return;
                busy=true;Actions.IsEnabled=false;Body.IsEnabled=false;
                Status.Foreground=Ui.B(Ui.Blue);Fail("正在核对项目基线、候选补丁和必测用例…");
                try{
                    var preview=await ctl.PreviewCandidate(message,spec,previous);
                    if(closeRequested||!Current)return;
                    dirty=true;Confirm(preview);
                }catch(Exception ex){Problem(ex);}
                finally{Actions.IsEnabled=true;Body.IsEnabled=true;EndBusy();}
            }
            void Confirm(CandidatePreview preview){
                Reset();ActionButton("CandidateEdit","返回编辑",Edit);
                TitleLine("核对本次运行",preview.Count+" 项必测 · 超时 "+preview.TimeoutSeconds+" 秒");
                VersionLine(preview.BeforeLabel,preview.AfterLabel);
                if(!String.IsNullOrEmpty(preview.Block)){
                    Body.Children.Add(Ui.T("未验证 · "+preview.Block,14,Ui.Red,true,true).Space(0,4,0,8));
                    Body.Children.Add(Ui.T("未运行测试。仍可查看静态复核，解决上述问题后重新预览。",13,Ui.Muted,false,true));
                    CloseButton();return;
                }
                Body.Children.Add(Ui.Box(Ui.T(preview.Warning,12,Amber,false,true),Warm,6,Ui.M(12,8,12,8)).Space(0,0,0,8));
                Body.Children.Add(Ui.T(preview.Scope,12,Ui.Muted,false,true).Space(0,0,0,8));
                Body.Children.Add(Ui.T("执行命令",13,Ui.Ink,true));
                Body.Children.Add(Code("CandidateCommand","执行命令",preview.Command,132,true).Space(0,4,0,4));
                var inputs=Ui.Col(Code("CandidateFolder","临时工作目录",preview.Folder,76,true).Space(0,2,0,4),
                    Code("CandidateFiles","参与编译的文件与 SHA-256",preview.Files,168));
                Body.Children.Add(Fold("CandidateShowFiles","查看临时根目录、编译文件与版本指纹",inputs));
                Body.Children.Add(Ui.T("两版共用的 C# 测试代码",13,Ui.Ink,true).Space(0,8,0,4));
                Body.Children.Add(Code("CandidateDriver","完整测试代码",preview.Driver,220));
                string label="我已核对代码和命令，授权在两份副本中运行，不写入原项目。";
                var consent=Choice("CandidateConsent",label);
                consent.MaxWidth=Math.Max(180,Width-300);consent.VerticalAlignment=VerticalAlignment.Center;
                Actions.Children.Insert(0,consent.Space(0,0,12));
                var run=ActionButton("CandidateRun","授权并运行",null,true);
                run.IsEnabled=false;
                consent.Checked+=(s,e)=>run.IsEnabled=Editable;
                consent.Unchecked+=(s,e)=>run.IsEnabled=false;
                run.Click+=(s,e)=>{if(!busy&&consent.IsChecked==true&&Editable)Run(preview);};
            }
            TextBlock runningText;
            void UpdateRun(){
                var state=ctl.RoomState(room);
                if(runningText==null||running==null||state.Running!=running)return;
                runningText.Text=running.IsCancellationRequested?"正在停止并清理临时副本…":
                    (String.IsNullOrEmpty(state.Progress)?"正在运行两版测试…":state.Progress)+"  ·  "+
                    Math.Max(0,(int)(DateTime.UtcNow-state.StartTime).TotalSeconds)+" 秒";
            }
            void StopRun(){
                if(running!=null&&ctl.RoomState(room).Running==running&&!running.IsCancellationRequested){
                    running.Cancel();UpdateRun();
                }
            }
            async void Run(CandidatePreview preview){
                if(busy||!Editable)return;
                busy=true;Reset();
                TitleLine("正在对照验证",preview.Count+" 项必测");
                VersionLine(preview.BeforeLabel,preview.AfterLabel);
                runningText=Named(Ui.T("正在核对刚才授权的内容…",14,Ui.Blue,true,true),"CandidateProgress","执行进度");
                Body.Children.Add(runningText.Space(0,8,0,8));
                Body.Children.Add(Ui.T("原项目保持不变。停止后将清理本次临时工作目录。",13,Ui.Muted,false,true));
                var stop=ActionButton("CandidateStop","停止验证",null);
                stop.Foreground=Ui.B(Ui.Red);stop.Click+=(s,e)=>{stop.IsEnabled=false;StopRun();};
                try{
                    var task=ctl.RunCandidate(message,preview,true);
                    running=ctl.RoomState(room).Running;clock.Start();UpdateRun();
                    var report=await task;
                    if(!closeRequested&&Current&&plan.Candidate==report)Report();
                    else if(!closeRequested)throw new UserError("提议或所属群已变化，请返回原记录查看结果。");
                }catch(Exception ex){
                    if(!closeRequested){
                        Reset();CloseButton();
                        if(Editable)ActionButton("CandidateEdit","返回编辑",Edit);
                        Body.Children.Add(Ui.T("本次未完成验证",16,Ui.Ink,true));Problem(ex);
                    }
                }finally{EndBusy();}
            }
        }
    }
}
