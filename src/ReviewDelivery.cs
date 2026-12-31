using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace PairDesk {
    public partial class MainWindow {
        TextBox outboundText;
        ComboBox outboundTabs;
        string[] outboundIds=new string[0];
        bool syncingOutbound;
        string outboundPart="";
        string choiceSignature="";
        string ChoiceSignature(){
            return Util.Digest(Util.Json.Serialize(new{
                agents=C.Settings.Agents.Select(a=>new{a.Id,a.Name,a.Enabled,a.CanReview,a.FinalApprover,a.Provider,a.Endpoint,a.Model,a.Role,a.HasKey,a.Currency,a.InputPrice,a.OutputPrice}),
                board=C.State.Board.Select(b=>new{b.Id,b.Enabled,b.Version,b.Title}),C.State.UseMemory,C.AnyBusy,
                memory=C.State.Memory.Select(n=>new{n.Id,n.Enabled,n.Updated})
            }));
        }
        static void ToggleValue(List<string> list,string id,bool enabled){
            if(enabled&&!list.Contains(id))list.Add(id);
            if(!enabled)list.Remove(id);
        }
        FrameworkElement MaterialChoice(string type,string id,string title,string caption,string detail,List<string> chosen,bool available,Agent recipient=null){
            var draft=reviewDraft;
            var row=Ui.G("a,*,a");
            var check=new CheckBox{IsChecked=chosen.Contains(id),IsEnabled=available||chosen.Contains(id),VerticalAlignment=VerticalAlignment.Center,Tag=id};
            AutomationProperties.SetName(check,(type=="agent"?"接收助手 ":"分享 ")+title);
            AutomationProperties.SetAutomationId(check,"ReviewChoice_"+type);
            row.Put(check.Space(0,0,9));
            var titleBand=Ui.G("*,a");titleBand.Put(Ui.T(title,13,Ui.Ink,true));
            if(recipient!=null){
                var select=Named(Ui.Btn("换型号",()=>PickAgentModel(recipient),"",Ui.Blue).Padded(4,2),"ReviewModel","切换 "+recipient.Name+" 的型号");
                select.MinHeight=24;select.FontSize=12;select.Tag=recipient.Id;select.IsEnabled=!C.AnyBusy;
                titleBand.Put(select,1);
            }
            var description=Ui.Col(titleBand,Ui.T(caption,12,available?Ui.Muted:Ui.Warning,false,true).Space(0,3));
            var key=type+"-"+id;
            var body=Ui.T(detail,12.5,Ui.Muted,false,true);body.Visibility=draft.Expanded.Contains(key)?Visibility.Visible:Visibility.Collapsed;
            var button=Ui.Icon(draft.Expanded.Contains(key)?"\uE70E":"\uE70D","查看 "+title,null,Ui.Muted,12);
            Action toggle=()=>{
                bool opening=body.Visibility!=Visibility.Visible;
                if(opening)draft.Expanded.Add(key);else draft.Expanded.Remove(key);
                body.Visibility=opening?Visibility.Visible:Visibility.Collapsed;
                button.Content=Ui.Glyph(opening?"\uE70E":"\uE70D",12,Ui.Muted);
            };
            description.Cursor=Cursors.Hand;description.MouseLeftButtonUp+=(s,e)=>toggle();
            button.Click+=(s,e)=>toggle();row.Put(description,1);row.Put(button,2);
            check.Click+=(s,e)=>{
                if(draft!=reviewDraft)return;
                ToggleValue(chosen,id,check.IsChecked==true);draft.SeenDelivery=false;UpdateDeliveryState();
            };
            return Ui.Col(row,body.Space(22,5,2,2)).Space(0,6,0,6);
        }
        void BuildDelivery(){
            if(CurrentPage!="review"||reviewDraft==null)return;
            var draft=reviewDraft;var opts=draft.Options;
            choiceSignature=ChoiceSignature();
            var body=Ui.Col();
            var roster=Ui.G("*,a");
            roster.Put(Ui.T("发送预览",16,Ui.Ink,true));
            var edit=Ui.Btn("管理助手",()=>{ManageAgents();if(CurrentPage=="review"){BuildDelivery();UpdateDeliveryState();}},"",Ui.Blue).Padded(5,4);
            edit.IsEnabled=!C.AnyBusy;roster.Put(edit,1);
            body.Children.Add(roster);
            body.Children.Add(Ui.T("每位复核者只看所选材料，独立给出意见。",12,Ui.Muted,false,true).Space(0,4,0,12));
            body.Children.Add(Ui.T("复核者",13,Ui.Ink,true));
            var eligible=C.Settings.Agents.Where(a=>a.Enabled&&a.CanReview||opts.AgentIds.Contains(a.Id)).ToList();
            foreach(var agent in eligible){
                bool available=agent.Enabled&&agent.CanReview&&agent.Configured();
                string model=ModelLabel(agent);
                string info=agent.Name+(agent.FinalApprover?" · 终审":" · 复核");
                string price=agent.Cli?"使用订阅额度":!agent.InputPrice.HasValue||!agent.OutputPrice.HasValue?"费用未知":agent.Currency+" 按量计费";
                string extra=(available?"":"待配置或无复核权限  ·  ")+model+"  ·  "+price;
                string role=agent.Provider+(agent.Cli?"":"\n"+agent.Endpoint)+"\n"+(agent.Role==""?"没有额外角色指令。":agent.Role);
                body.Children.Add(MaterialChoice("agent",agent.Id,info,extra,role,opts.AgentIds,available,agent));
            }
            if(!eligible.Any(a=>a.Enabled&&a.CanReview&&a.Configured())){
                body.Children.Add(Ui.T("可先看差异。配置一位复核者即可开始。",12,Ui.Warning,false,true).Space(0,6,0,6));
                var add=Ui.Btn("添加复核者",()=>{EditAgent(null);if(CurrentPage=="review"){BuildDelivery();UpdateDeliveryState();}},Ui.Light,Ui.Blue);
                add.IsEnabled=!C.AnyBusy;body.Children.Add(add.Space(0,0,0,6));
            }
            body.Children.Add(Ui.HRule().Space(0,8,0,12));
            var shared=C.State.Board.Where(b=>b.Enabled).ToList();
            var notes=C.State.Memory.Where(n=>C.State.UseMemory&&n.Enabled).ToList();
            body.Children.Add(Ui.T("共享黑板与项目记忆",13,Ui.Ink,true).Space(0,0,0,4));
            foreach(var item in shared)
                body.Children.Add(MaterialChoice("board",item.Id,item.Title,"黑板  ·  "+item.Kind+"  v"+item.Version,item.Content,opts.BoardIds,true));
            foreach(var item in notes)
                body.Children.Add(MaterialChoice("memory",item.Id,item.Title,"项目记忆",item.Body,opts.MemoryIds,true));
            if(shared.Count+notes.Count==0)body.Children.Add(Ui.T("没有启用共享的条目。",12,Ui.Muted).Space(0,4,0,5));
            var invalid=opts.AgentIds.Except(eligible.Select(a=>a.Id)).Concat(opts.BoardIds.Except(shared.Select(b=>b.Id)))
                .Concat(opts.MemoryIds.Except(notes.Select(m=>m.Id))).Distinct().ToList();
            if(invalid.Count>0){
                body.Children.Add(Ui.T(invalid.Count+" 项已被移除或关闭共享。",12,Ui.Red,false,true));
                body.Children.Add(Ui.Btn("移除失效的选择",()=>{
                    foreach(var id in invalid){opts.AgentIds.Remove(id);opts.MemoryIds.Remove(id);opts.BoardIds.Remove(id);}
                    BuildDelivery();UpdateDeliveryState();
                },Ui.Light,Ui.Blue));
            }
            body.Children.Add(Ui.HRule().Space(0,9,0,12));
            var objective=Named(Ui.Field(opts.Question,true),"ReviewObjective","审查目标");
            objective.Height=82;objective.MaxLength=4000;objective.FontSize=13;
            objective.TextChanged+=(s,e)=>{if(draft==reviewDraft){opts.Question=objective.Text;draft.SeenDelivery=false;UpdateDeliveryState();}};
            var setting=Ui.G("*,a");
            setting.Put(Ui.T("审查目标",13,Ui.Ink,true));
            var level=Named(Ui.Options(Clients.Levels,opts.Level),"ReviewLevel","独立审查档位");
            level.Width=90;level.FontSize=12;
            level.SelectionChanged+=(s,e)=>{if(draft==reviewDraft&&level.SelectedIndex>=0){opts.Level=level.SelectedIndex;UpdateDeliveryState();}};
            setting.Put(level,1);body.Children.Add(setting.Space(0,0,0,7));body.Children.Add(objective);
            deliveryInfo=Ui.Col();body.Children.Add(deliveryInfo.Space(0,12,0,6));
            reviewDetails=Named(Ui.Scroll(body.Space(16,12,14,14)),"DeliveryPanel","发送预览与预算");
            rightPane.Child=reviewDetails;reviewDetails.ScrollToVerticalOffset(draft.DetailsY);
        }
        void UpdateDeliveryState(){
            if(CurrentPage!="review"||reviewDraft==null||deliveryInfo==null||Switching)return;
            if(choiceSignature!=ChoiceSignature()){
                reviewDraft.SeenDelivery=false;
                if(reviewDetails!=null)reviewDraft.DetailsY=reviewDetails.VerticalOffset;
                BuildDelivery();
            }
            var opts=reviewDraft.Options;
            var files=ProjectScan==null?new List<GitReviewFile>():ProjectScan.ScopeEntries(opts.Scope).ToList();
            int skipped=files.Count(x=>x.Skip!="");
            int partial=opts.Files.Count(f=>f.FirstRow>0&&files.Any(g=>g.Path==f.Path&&g.Scope==f.Scope&&g.Diff.Rows.Count>f.LastRow-f.FirstRow+1));
            int missed=Math.Max(0,files.Count-opts.Files.Count)+partial;
            coverageLabel.Text="已选 "+opts.Files.Count+"   ·   已跳过 "+skipped+"   ·   未覆盖 "+missed+(partial>0?"（含部分选区）":"");
            coverageLabel.ToolTip="未覆盖包括跳过、未选择和仅共享部分差异的文件。";
            outbound=ReadingGit?new ReviewPreview{Error="正在读取本机改动，请稍候。"}:C.PreviewReview(ProjectScan,opts);
            var block=outbound.Error;
            if(reviewDraft.RangeOpen)block="正在编辑片段。请先点「只发选区」或「取消编辑」。";
            if(block==""&&(reviewDraft.RoomId!=C.Active.Id||C.Busy))block="发起群正在运行其他任务，结束后可以开始审查。";
            if(block==""&&C.ActiveCount>=C.Settings.MaxParallel)block="已达到同时运行的群聊上限。等待一项任务结束后重试。";
            if(block==""&&files.Count==0)block="此范围没有可审内容。";
            startReview.IsEnabled=block==""&&!sendingReviews.Contains(C.Active.Id);
            if(rightPane.Visibility==Visibility.Visible)reviewDraft.SeenDelivery=true;
            string costs=outbound.Recipients.Count==0?"":String.Join("、",outbound.Recipients.Select(r=>r.Budget).Distinct());
            deliveryWarning.Text=block==""?"待确认发送  ·  "+opts.AgentIds.Count+" 位复核者  ·  "+costs:block;
            deliveryWarning.ToolTip=block==""?outbound.Budget:block;
            deliveryWarning.Foreground=Ui.B(block!=""&&!ReadingGit?Ui.Warning:Ui.Muted);
            deliveryInfo.Children.Clear();
            deliveryInfo.Children.Add(Ui.T("材料与预算",13,Ui.Ink,true));
            if(outbound.Budget!="")deliveryInfo.Children.Add(Ui.T(outbound.Budget,12,Ui.Muted,false,true).Space(0,5));
            actualDelivery.Visibility=String.IsNullOrEmpty(outbound.Payload)||reviewDraft.RangeOpen?Visibility.Collapsed:Visibility.Visible;
            actualDelivery.ToolTip="查看共同材料和各自系统指令  ·  正文 "+outbound.Payload.Length.ToString("N0")+" 字  Ctrl+P";
            if(block!="")deliveryInfo.Children.Add(Ui.T(block,12,Ui.Red,false,true).Space(0,7));
            if(outboundText!=null)RefreshOutboundText();
        }
        void RefreshOutboundText(){
            if(outboundText==null||outbound==null)return;
            var ids=new[]{""}.Concat(outbound.Recipients.Select(r=>r.AgentId)).ToArray();
            var names=new[]{"共同材料 · JSON"}.Concat(outbound.Recipients.Select(r=>r.Name+" · 系统指令")).ToArray();
            if(!ids.SequenceEqual(outboundIds)||!names.SequenceEqual(outboundTabs.Items.Cast<string>())){
                syncingOutbound=true;
                try{
                    outboundIds=ids;outboundTabs.ItemsSource=names;
                    outboundTabs.SelectedIndex=Math.Max(0,Array.IndexOf(ids,outboundPart));
                    outboundPart=ids[outboundTabs.SelectedIndex];
                }finally{syncingOutbound=false;}
            }
            var recipient=outbound.Recipients.FirstOrDefault(r=>r.AgentId==outboundPart);
            outboundText.Text=outboundPart==""?outbound.Payload:recipient!=null?recipient.System:"该复核者未选中。";
        }
        void ShowOutbound(){
            if(CurrentPage!="review"||outbound==null||outbound.Payload==""||reviewDraft.RangeOpen)return;
            RememberDiff();RevealReviewDetails();
            var panel=Ui.G("*","a,a,*");var header=Ui.G("*,a");
            header.Put(Ui.T("实际发送内容",15,Ui.Ink,true));
            header.Put(Ui.Btn("返回差异",()=>{outboundText=null;DrawSelectedDiff();},Ui.Light,Ui.Blue),1);
            panel.Put(header.Space(16,13,16,8));
            outboundTabs=Named(Ui.Options(new[]{"共同材料 · JSON"}),"OutboundTabs","切换共同材料与复核者系统指令");
            outboundIds=new[]{""};outboundPart="";
            var chooser=outboundTabs;
            chooser.SelectionChanged+=(s,e)=>{if(!syncingOutbound&&chooser==outboundTabs&&chooser.SelectedIndex>=0){
                outboundPart=outboundIds[chooser.SelectedIndex];RefreshOutboundText();
            }};
            panel.Put(chooser.Space(16,4,16,12),0,1);
            outboundText=Named(Ui.Selectable("",13,true),"ReviewPayload","实际发送正文");
            outboundText.IsTabStop=true;outboundText.VerticalScrollBarVisibility=ScrollBarVisibility.Auto;
            panel.Put(outboundText.Space(16,4,10,14),0,2);
            centerPane.Child=panel;RefreshOutboundText();outboundText.Focus();
        }
        void ConfirmReview(){
            if(CurrentPage!="review"||outbound==null||!startReview.IsEnabled||sendingReviews.Contains(C.Active.Id))return;
            if(!reviewDraft.SeenDelivery&&rightPane.Visibility!=Visibility.Visible){
                RevealReviewDetails();Notify("请先核对接收人、共享材料和预算，再点击开始。");return;
            }
            BeginReview(outbound);
        }
        internal async void BeginReview(ReviewPreview preview){
            if(preview==null||preview.Error!=""||Switching||!LoadedProject)return;
            var original=C.State;var draft=reviewDraft;var previous=currentReport;
            string roomId=preview.Action=="start"||previous==null?C.Active.Id:previous.RoomId;
            if(!sendingReviews.Add(roomId))return;
            if(startReview!=null)startReview.IsEnabled=false;
            try{
                var running=C.RunReview(preview,true);
                var report=original.Reviews.FirstOrDefault(r=>r.Id==preview.Id);
                if(report!=null&&C.State==original&&ReviewVisible)ShowRunningReport(report);
                var finished=await running;
                if(C.State==original&&CurrentPage=="report"&&currentReport==finished){
                    if(finished.Status!="running"){SelectFirstIssue(finished);DrawReport();}
                }
            }catch(Exception ex){
                if(C.State==original){
                    string reason=Util.Message(ex);
                    if(CurrentPage=="report"&&currentReport!=null&&currentReport.Id==preview.Id&&preview.Action=="start"&&draft!=null&&!original.Reviews.Contains(currentReport)){
                        SelectPage("review");reviewDraft=draft;currentReport=null;draft.Notice=reason;LoadProjectGit();
                    }else if(previous!=null&&currentReport==previous&&CurrentPage=="report")LoadProjectGit();
                    Notify(reason);
                }
            }finally{
                sendingReviews.Remove(roomId);
                if(LoadedProject&&C.State==original&&CurrentPage=="review")UpdateDeliveryState();
                if(CloseAfterStop&&!C.AnyBusy&&IsVisible)Close();
            }
        }
    }
}
