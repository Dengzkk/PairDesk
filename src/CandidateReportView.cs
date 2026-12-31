using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace PairDesk {
    public partial class MainWindow {
        sealed partial class CandidateSheet {
            TextBlock evidenceState,decisionState;
            Button keep;
            bool checking;
            void Report(){
                var r=plan.Candidate;
                if(r==null){Edit();return;}
                Reset();CloseButton();
                string when=r.At>0&&r.At<=DateTime.MaxValue.Ticks?
                    new DateTime(r.At,DateTimeKind.Utc).ToLocalTime().ToString("yyyy-MM-dd HH:mm"):"时间未知";
                TitleLine("两版运行结果","本机执行 · "+when);
                evidenceState=Named(Ui.T("正在核对文件和用例版本…",13,Ui.Muted,true,true),"CandidateEvidenceState","验证时效与写入条件");
                Body.Children.Add(evidenceState.Space(0,0,0,8));
                var summary=Ui.G("*,a");
                summary.Put(Ui.T(String.IsNullOrEmpty(r.Summary)?"未验证":r.Summary,15,Ui.Ink,true,true).Space(0,0,12));
                summary.Put(Named(Ui.Btn("查看测试与输出",()=>Outputs(r),"",Ui.Blue).Padded(0,4),
                    "CandidateOutputs","查看测试与输出"),1);
                Body.Children.Add(summary.Space(0,0,0,8));
                var side=Ui.G("*,16,*");
                side.Put(Execution(r.BeforeLabel,r.BeforeStatus,r.BeforeExitCode,r.BeforeMilliseconds));
                side.Put(Execution(r.AfterLabel,r.AfterStatus,r.AfterExitCode,r.AfterMilliseconds),2);
                Body.Children.Add(side.Space(0,0,0,12));
                var grid=Ui.G("2.1*,1*,1.1*,1.1*,1*");
                string[] labels={"用例与输入","预期",r.BeforeLabel,r.AfterLabel,"结论"};
                for(int i=0;i<labels.Length;i++)grid.Put(Ui.T(labels[i],12,Ui.Muted,true,true).Space(8,6,4,6),i);
                Body.Children.Add(Ui.Box(grid,Ui.Surface,4));
                if(r.Cases!=null)foreach(var check in r.Cases){
                    var row=Ui.G("2.1*,1*,1.1*,1.1*,1*");
                    row.Put(Ui.Col(Ui.T(check.Name,13,Ui.Ink,true,true),
                        Ui.T(check.Input,12,Ui.Muted,false,true).Space(0,2)).Space(8,8,4,8));
                    row.Put(Value(check.Expected,Ui.Ink),1);
                    row.Put(Value(check.Before,ActualColor(check.Before,check.BeforePassed)),2);
                    row.Put(Value(check.After,ActualColor(check.After,check.AfterPassed)),3);
                    string outcome=String.IsNullOrWhiteSpace(check.Outcome)?"未验证":check.Outcome;
                    string color=outcome=="修复"||outcome=="持续通过"?Ui.Green:outcome=="未验证"?Amber:Ui.Red;
                    row.Put(Ui.T(outcome,13,color,true,true).Space(8,6,4,6),4);
                    Body.Children.Add(row);Body.Children.Add(Ui.HRule());
                }
                if(r.Cases==null||r.Cases.Count==0)Body.Children.Add(Ui.T("未验证 · 没有可对照的执行记录。",13,Amber,true,true).Space(8,12));
                Body.Children.Add(Ui.T("本批 "+plan.Parts().Count()+" 个文件 · "+String.Join("、",plan.Parts().Select(p=>p.File)),
                    12,Ui.Muted,false,true).Space(0,12));
                decisionState=Ui.T(host.PlanStatus(plan),12,Ui.Muted,false,true);
                Body.Children.Add(decisionState.Space(0,4));
                if(!String.IsNullOrEmpty(r.RegressionPath))Body.Children.Add(Ui.T("已保留回归用例 · "+r.RegressionPath,13,Ui.Blue,true,true).Space(0,8));
                keep=null;
                if(r.Passed&&String.IsNullOrEmpty(r.RegressionPath)&&(Editable||plan.Status=="applied")){
                    keep=ActionButton("CandidateKeep","加入回归测试",PreviewKeep);keep.IsEnabled=false;
                }
                if(Editable){
                    ActionButton("CandidateEdit","编辑用例",Edit);
                    ActionButton("CandidateRerun","重新运行",()=>Preview(),true);
                }
                poll.Start();
                CheckReportNow();
            }
            async void CheckReportNow(){await CheckEvidence();}
            async Task CheckEvidence(){
                if(checking||!poll.IsEnabled||!Current)return;
                checking=true;var current=page;var report=plan.Candidate;
                try{
                    string block=await Task.Run(()=>ctl.CandidateBlock(plan,true));
                    if(current!=page||!Current||plan.Candidate!=report||!IsVisible)return;
                    bool stale=block.Contains("过期")||!String.IsNullOrEmpty(report.StaleReason);
                    bool passed=block==""&&report.Passed&&report.Cases!=null&&report.Cases.Count>0;
                    string gate=workspace.CandidateStrict?"严格模式 · ":"";
                    if(stale){
                        string reason=block==""?report.StaleReason:block;
                        evidenceState.Text=(reason.StartsWith("验证已过期",StringComparison.Ordinal)?
                            "结果已过期"+reason.Substring("验证已过期".Length):"结果已过期 · "+reason)+" 下方仅为历史记录。";
                    }else if(passed){
                        evidenceState.Text=gate+"候选版全部必测项通过。"+(plan.Status=="applied"?"已确认写入。":
                            !plan.FinalReady?"终审未通过，仍不能写入。":"写入仍需通过原提议的复核与确认。");
                    }else{
                        evidenceState.Text=gate+(block==""?"缺少完整的执行证据，未验证。":block);
                    }
                    decisionState.Text=stale&&workspace.CandidateStrict&&plan.Status=="pending"?
                        "严格模式下，过期结果不能用于确认写入。":host.PlanStatus(plan);
                    evidenceState.Foreground=Ui.B(stale?Amber:passed?Ui.Blue:Ui.Red);
                    if(keep!=null)keep.IsEnabled=passed&&!stale&&!ctl.AnyBusy;
                }catch(Exception ex){
                    if(current==page&&IsVisible){
                        evidenceState.Text="无法核对最新版本 · "+Util.Message(ex);
                        evidenceState.Foreground=Ui.B(Amber);if(keep!=null)keep.IsEnabled=false;
                    }
                }finally{checking=false;}
            }
            static string ActualColor(string actual,bool passed){
                return passed?Ui.Green:actual=="未验证"||String.IsNullOrEmpty(actual)?Ui.Muted:Ui.Red;
            }
            static TextBlock Value(string value,string color){
                var text=Ui.T(value==null?"未验证":value==""?"空字符串":value,14,color,true,true);
                text.FontFamily=Ui.Mono;return text.Space(8,6,4,6);
            }
            static FrameworkElement Execution(string label,string status,int exit,long ms){
                string detail=Controller.CandidateStatus(status);
                if(exit!=-1)detail+="  ·  退出码 "+exit;
                if(ms>0)detail+="  ·  "+ms+" ms";
                var line=Ui.Col(Ui.T(label,13,Ui.Ink,true,true),
                    Ui.T(detail,12,status=="passed"?Ui.Green:status=="failed"||status=="compile"?Ui.Red:Amber,false,true).Space(0,4));
                return Ui.Box(line,Ui.Surface,6,Ui.M(12,8,12,8));
            }
            void Outputs(CandidateReport report){
                Reset();ActionButton("CandidateBack","返回结果",Report,true);
                TitleLine("测试与输出","本次执行记录 · 只读");
                foreach(bool first in new[]{true,false}){
                    string label=first?report.BeforeLabel:report.AfterLabel;
                    var output=first?report.BeforeOutput:report.AfterOutput;
                    Body.Children.Add(Execution(label,first?report.BeforeStatus:report.AfterStatus,
                        first?report.BeforeExitCode:report.AfterExitCode,first?report.BeforeMilliseconds:report.AfterMilliseconds));
                    Body.Children.Add(Code(first?"CandidateBeforeOutput":"CandidateAfterOutput",label+" 执行输出",
                        String.IsNullOrWhiteSpace(output)?"没有可显示的输出。":output,168).Space(0,4,0,12));
                }
                Body.Children.Add(Ui.T(report.Scope,12,Ui.Muted,false,true).Space(0,0,0,8));
                Body.Children.Add(Ui.T("命令与运行目录",13,Ui.Ink,true));
                Body.Children.Add(Code("CandidateRunCommand","已授权的命令和目录",report.Command+"\n"+report.Folder,168,true).Space(0,4,0,8));
                Body.Children.Add(Fold("CandidateReportFiles","编译文件与版本指纹",
                    Code("CandidateRunFiles","本次文件指纹",report.Files,180)));
                Body.Children.Add(Ui.T("本次验收用例",13,Ui.Ink,true).Space(0,8,0,4));
                Body.Children.Add(Code("CandidateRunSpec","本次验收用例",report.Spec,156));
                Body.Children.Add(Ui.T("本次运行的 C# 测试代码",13,Ui.Ink,true).Space(0,8,0,4));
                Body.Children.Add(Code("CandidateRunDriver","本次运行的 C# 测试代码",report.Driver,240));
            }
            void PreviewKeep(){
                if(busy||!Current||ctl.AnyBusy)return;
                try{
                    var preview=ctl.PreviewRegression(message);
                    Reset();ActionButton("CandidateBack","返回结果",Report);
                    TitleLine("保留回归用例","单独确认 · 新增一个文件");
                    if(!String.IsNullOrEmpty(preview.Block)){
                        Body.Children.Add(Ui.T(preview.Block,14,Ui.Red,true,true));return;
                    }
                    Body.Children.Add(Ui.T("将在原项目中新增以下文件。已有文件不会被覆盖，候选代码仍需另行确认写入。",13,Ui.Muted,false,true));
                    Body.Children.Add(Code("CandidateRegressionPath","回归文件路径",preview.Path,76,true).Space(0,8,0,12));
                    Body.Children.Add(Ui.T("新增内容",13,Ui.Ink,true));
                    Body.Children.Add(Code("CandidateRegressionCode","回归文件完整内容",preview.Content,260).Space(0,4,0,8));
                    Body.Children.Add(Ui.T("以后可从「编辑用例」载入此文件。每次执行前都需重新核对并授权。",12,Ui.Muted,false,true));
                    var consent=Choice("CandidateKeepConsent","我已核对路径和内容，同意在原项目中新增这份回归用例。");
                    Body.Children.Add(consent.Space(0,12));
                    var write=ActionButton("CandidateWriteRegression","确认新增文件",null,true);write.IsEnabled=false;
                    consent.Checked+=(s,e)=>write.IsEnabled=Current&&!ctl.AnyBusy;
                    consent.Unchecked+=(s,e)=>write.IsEnabled=false;
                    write.Click+=async(s,e)=>{
                        if(busy||!Current||ctl.AnyBusy||consent.IsChecked!=true)return;
                        busy=true;Actions.IsEnabled=false;consent.IsChecked=false;consent.IsEnabled=false;
                        try{
                            await ctl.KeepRegression(message,preview,true);
                            if(!closeRequested&&Current)Report();
                        }catch(Exception ex){Problem(ex);}
                        finally{Actions.IsEnabled=true;EndBusy();}
                    };
                }catch(Exception ex){Problem(ex);}
            }
        }
    }
}
