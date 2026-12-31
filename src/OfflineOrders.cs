using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace PairDesk {
    // The demo only accepts built-in source and tests. There is no model transport,
    // settings store, workspace reader or write operation in this path.
    internal sealed class OfflineOrders {
        const string FileName="OrderAmounts.cs";
        const string Source=@"using System;
using System.Collections.Generic;
using System.Linq;
public static class CalcService {
    public static double AveragePositive(List<int> values) {
        var pos = values.Where(v => v > 0).ToList();
        if (pos.Count == 0) return 0;
        return Math.Round(pos.Average(), 2, MidpointRounding.AwayFromZero);
    }
}";
        static readonly string Revised=Source.Replace("Math.Round(pos.Average(),", "(double)Math.Round(pos.Average(v => (decimal)v),");
        readonly CandidateReport report=new CandidateReport{Id=Util.Id(),TimeoutSeconds=30};
        readonly List<CandidateCheck> checks;
        int used;
        internal IEnumerable<CandidateCheck> Inputs {get{return checks.AsReadOnly();}}
        internal string Folder {get{return report.Folder;}}
        internal string Warning {get{return Controller.ExecutionWarning(report.TimeoutSeconds);}}
        internal string Details {get{
            return "原版    "+Path.Combine(Folder,"before",FileName)+"\r\n"+Source+
                "\r\n\r\n修改后    "+Path.Combine(Folder,"after",FileName)+"\r\n"+Revised+
                "\r\n\r\n"+report.Command+"\r\n\r\n"+report.Driver;
        }}
        static SortedDictionary<string,byte[]> Files(string code){
            return new SortedDictionary<string,byte[]>(StringComparer.Ordinal){{FileName,Util.Utf.GetBytes(code)}};
        }
        internal OfflineOrders(string project){
            report.Project=project;
            report.Folder=CandidateCopies.Folder(report.Id,project);
            report.Spec=String.Join("\r\n",CandidateChecks.Example.Take(3));
            checks=CandidateChecks.Parse(report.Spec);
            report.Driver=CandidateChecks.Driver(checks,report.Id);
            report.Command=CandidateRunner.Describe(new[]{FileName},CandidateTree.DriverName);
            report.BeforeTree=CandidateTree.VersionStamp(Files(Source));
            report.AfterTree=CandidateTree.VersionStamp(Files(Revised));
        }
        internal async Task<CandidateReport> Run(bool confirmed,CancellationToken token){
            Util.Require(confirmed&&Interlocked.Exchange(ref used,1)==0,"请先预览并单独授权这次示例运行。");
            return await Task.Run(()=>{
                token.ThrowIfCancellationRequested();
                string unavailable=CandidateRunner.Availability();
                Util.Require(unavailable=="",unavailable);
                token.ThrowIfCancellationRequested();
                var right=new CandidateObservation();
                using(var copies=new CandidateCopies(report)){
                    var left=copies.Run(report,Files(Source),false,checks,token);
                    token.ThrowIfCancellationRequested();
                    if(left.Complete)right=copies.Run(report,Files(Revised),true,checks,token);
                    token.ThrowIfCancellationRequested();
                    CandidateChecks.Compare(report,checks,left,right);
                }
                return report;
            },token);
        }
    }

    public partial class MainWindow {
        void PreviewOfflineOrders(Sheet owner){
            OfflineOrders sample;
            try{sample=new OfflineOrders(C.Project.Root);}catch(Exception ex){owner.Fail(Util.Message(ex));return;}
            var d=new Sheet(owner,"离线示例 · 本机验证",Math.Min(704,ActualWidth-32),Math.Min(625,ActualHeight-32));
            d.Body.Children.Add(Ui.T("在这台电脑上验证订单金额",20,Ui.Ink,true,true));
            d.Body.Children.Add(Ui.T("只运行内置示例。助手意见为模拟内容，计算结果由本机生成。不会连接 AI、读取项目文件或保存到任务历史。",13.5,Ui.Muted,false,true).Space(0,8,0,16));
            d.Body.Children.Add(Ui.T("用同样的输入检查两个版本",14,Ui.Ink,true));
            foreach(var item in sample.Inputs){
                var row=Ui.G("104,*,a");row.Put(Ui.T(item.Name,14,Ui.Ink,true));
                row.Put(Ui.T(item.Input,13,Ui.Muted,false,true),1);row.Put(Ui.T("预期    "+item.Expected,14,Ui.Ink,true),2);
                d.Body.Children.Add(row.Space(0,10,0,10));d.Body.Children.Add(Ui.HRule());
            }
            d.Body.Children.Add(Ui.T(sample.Warning,12.5,Ui.Muted,false,true).Space(0,14,0,10));
            var source=Ui.Selectable(sample.Details,12,true);source.Height=190;source.VerticalScrollBarVisibility=ScrollBarVisibility.Auto;
            d.Body.Children.Add(new Expander{Header="查看临时目录、两版源码、命令和测试代码",Foreground=Ui.B(Ui.Ink),Content=source});
            var consent=Named(new CheckBox{Content="授权本次编译和运行内置示例"},"AllowOfflineCheck","授权本次编译和运行内置示例");
            d.Actions.Children.Add(consent.Space(0,0,14));
            d.AddAction("取消",d.Close);
            var start=Named(d.AddAction("开始实测",null,true),"RunOfflineCheck","开始实测");start.IsEnabled=false;
            consent.Checked+=(s,e)=>start.IsEnabled=true;consent.Unchecked+=(s,e)=>start.IsEnabled=false;
            CancellationTokenSource active=null;bool closing=false;
            d.Closing+=(s,e)=>{if(active!=null){e.Cancel=true;closing=true;active.Cancel();}};
            start.Click+=async(s,e)=>{
                if(!start.IsEnabled||consent.IsChecked!=true||active!=null)return;
                start.IsEnabled=false;
                using(var stop=active=new CancellationTokenSource()){
                    d.Body.Children.Clear();d.Actions.Children.Clear();
                    var progress=Ui.T("正在临时副本中编译和运行两版示例…",16,Ui.Ink,true,true);
                    d.Body.Children.Add(progress);
                    d.AddAction("停止",()=>{stop.Cancel();progress.Text="正在停止并清理临时文件…";});
                    try{
                        var result=await sample.Run(true,stop.Token);
                        stop.Token.ThrowIfCancellationRequested();
                        d.Body.Children.Clear();
                        string heading=result.Passed?"本机实测结果":"本机验证未通过";
                        d.Body.Children.Add(Named(Ui.T(heading,20,Ui.Ink,true,true),result.Passed?"OfflineMeasured":"OfflineUnverified",heading));
                        d.Body.Children.Add(Ui.T("内置订单示例    ·    "+result.Summary,13.5,Ui.Muted,false,true).Space(0,8,0,16));
                        d.Body.Children.Add(ComparisonRow("用例与输入","","原版","修改后","预期","结果",true));
                        foreach(var row in result.Cases.OrderBy(x=>x.Outcome=="持续通过"?1:0))
                            d.Body.Children.Add(ComparisonRow(row.Name,row.Input,row.Before,row.After,row.Expected,row.Outcome));
                        string note=result.Passed?"修改后的三项结果都符合预期。仅验证了这个示例。":
                            "原版"+Controller.CandidateStatus(result.BeforeStatus)+"，修改后"+Controller.CandidateStatus(result.AfterStatus)+"。";
                        d.Body.Children.Add(Ui.T(note+"临时副本已清理。",13,Ui.Muted,false,true).Space(0,14,0,10));
                        var log=Ui.Selectable("原版\r\n"+result.BeforeOutput+"\r\n\r\n修改后\r\n"+result.AfterOutput,12,true);
                        log.MaxHeight=175;log.VerticalScrollBarVisibility=ScrollBarVisibility.Auto;
                        d.Body.Children.Add(new Expander{Header="查看两版运行输出",Content=log,Foreground=Ui.B(Ui.Ink)});
                    }catch(OperationCanceledException){progress.Text="实测已停止，未确认结果。";}
                    catch(Exception ex){progress.Text="未完成本机验证";d.Fail(Util.Message(ex));}
                    finally{
                        active=null;d.Actions.Children.Clear();Named(d.AddAction("关闭",d.Close,true),"RunResultClose","关闭实测结果");
                        if(closing)d.Close();
                    }
                }
            };
            d.ShowDialog();
        }
    }
}
