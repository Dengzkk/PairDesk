using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace PairDesk {
    partial class Tests {
        static async Task RevisionUi(){
            var c=await RevisionRoom();
            c.Attach("订单.cs",2,2);
            Script(c,RevisionAnswer("sum = 1","sum = 2"),"结论：通过\n暂未发现回归。","结论：反对\n空订单应返回 0，请补充边界用例。");
            await c.Ask("核对订单初始值，保留其他计算规则。");
            var source=c.Active.Messages.Single(m=>m.Proposal!=null);
            c.Active.Draft="下一条聊天草稿";c.Active.QuoteId=source.Id;
            c.State.Page="chat";c.Save();c.SaveSettings();
            bool priorTheme=main!=null&&main.C.Settings.DarkMode;
            var window=new MainWindow(c){Width=850,Height=600};
            try{
                window.Show();await window.Start(c.Project.Root);window.Timer.Stop();await WaitUi();
                window.SwitchRoom(c.Active.Id);c.Attach("说明.md",1,1);window.RefreshAll(true);await WaitUi();
                source=c.Active.Messages.Single(m=>m.Proposal!=null);
                var calls=Script(c,RevisionAnswer("sum = 1","sum = 0"),"结论：通过","结论：通过");
                await TestSheetAsync(()=>Click(FindBtn(window,"按意见修订")),async sheet=>{
                    for(int i=0;i<30&&!Find<TextBox>(sheet).Any(b=>b.Name=="RevisionInstruction");i++)await WaitUi();
                    var instruction=Find<TextBox>(sheet).Single(b=>b.Name=="RevisionInstruction");
                    var end=Find<TextBox>(sheet).Single(b=>b.Name=="RevisionLast0");
                    Pass(end.Text=="2"&&Find<CheckBox>(sheet).Any(b=>b.Name=="RevisionOpinion1"&&b.IsChecked==true)&&calls.Count==0,
                        "The real revision sheet restores the exact lines and final dissent without making calls");
                    instruction.Text="空订单应返回零，同时保留其他选区。";
                    Ui.SetAppearance(true);await WaitUi();
                    Capture(sheet,"revision-dark-compact");
                    Pass(instruction.Text.Contains("空订单")&&end.Text=="2"&&Find<Button>(sheet).Single(b=>b.Name=="RevisionPreview").IsVisible,
                        "Theme switching preserves the compact revision form, selected lines and primary action");
                    Click(FindBtn(sheet,"保存草稿"));
                });
                Pass(c.Active.Draft=="下一条聊天草稿"&&c.Active.QuoteId==source.Id&&c.Files.Single().Path=="说明.md"&&calls.Count==0,
                    "Saving a revision leaves the live chat draft, attachment and quote unchanged");
                window.Width=1340;window.Height=860;Ui.SetAppearance(false);await WaitUi();
                await TestSheetAsync(()=>window.OpenProposalRevision(source),async sheet=>{
                    for(int i=0;i<30&&!Find<TextBox>(sheet).Any(b=>b.Name=="RevisionInstruction");i++)await WaitUi();
                    Pass(Find<TextBox>(sheet).Single(b=>b.Name=="RevisionInstruction").Text.Contains("空订单"),
                        "Reopening the same proposal recovers its saved independent draft");
                    Click(FindBtn(sheet,"核对发送"));await WaitUi();Capture(sheet,"revision-preview");
                    var payload=Find<TextBox>(sheet).Single(b=>b.Name=="RevisionPayload").Text;
                    Pass(payload.Contains("sum = 1")&&payload.Contains("sum = 2")&&!payload.Contains("NEVER_SHARE")&&calls.Count==0&&
                        Find<TextBox>(sheet).Any(b=>b.Name=="RevisionNew0"&&b.IsVisible&&b.Text.Contains("sum = 2")),
                        "Native delivery preview shows the approved slice and prior edit without surrounding source");
                    Click(FindBtn(sheet,"返回编辑"));await WaitUi();
                    Click(FindBtn(sheet,"核对发送"));await WaitUi();
                    Click(FindBtn(sheet,"确认发起修订"));
                    for(int i=0;i<50&&sheet.IsVisible;i++)await Task.Delay(20);
                    if(sheet.IsVisible)throw new Exception("Revision was not accepted: "+sheet.Status.Text);
                });
                for(int i=0;i<50&&c.AnyBusy;i++)await WaitUi();
                var next=c.Active.Messages.Last(m=>m.Proposal!=null);
                Pass(calls.Count==3&&next.Proposal.PreviousId==source.Id&&next.Proposal.Status=="pending"&&
                    window.Input.Text=="下一条聊天草稿"&&c.Files.Single().Path=="说明.md"&&File.ReadAllText(Path.Combine(c.Project.Root,"订单.cs")).Contains("sum = 1"),
                    "Native revision creates one new independently reviewed proposal and keeps the original file and draft");
                var path=Path.Combine(c.Project.Root,"订单.cs");
                var bytes=File.ReadAllBytes(path);
                File.AppendAllText(path,"// external edit before opening");
                await TestSheetAsync(()=>window.Review(next),async s=>{
                    for(int n=0;n<30&&s.Status.Text=="";n++)await WaitUi();
                    Pass(s.Status.Text.Contains("订单.cs")&&!Find<CheckBox>(s).Single().IsEnabled&&!FindBtn(s,"确认写入").IsEnabled,
                        "Opening the native confirmation re-reads changed selections even before the next workspace scan");
                });
                File.WriteAllBytes(path,bytes);
                await TestSheetAsync(()=>window.Review(next),async s=>{
                    var check=Find<CheckBox>(s).Single();
                    for(int n=0;n<30&&!check.IsEnabled;n++)await WaitUi();
                    Pass(check.IsEnabled&&!FindBtn(s,"确认写入").IsEnabled,"Valid preflight still requires the owner's separate consent");
                    File.AppendAllText(path,"// external edit during confirmation");
                    check.IsChecked=true;check.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    for(int n=0;n<30&&s.Status.Text=="";n++)await WaitUi();
                    Pass(s.Status.Text.Contains("订单.cs")&&check.IsChecked==false&&!FindBtn(s,"确认写入").IsEnabled,
                        "Checking consent revalidates the file and withdraws the checkbox after an external save");
                });
                File.WriteAllBytes(path,bytes);
                c.Active.Members.Remove(next.Proposal.FinalIds.Single());c.Save();
                await TestSheet(()=>window.Review(next),s=>{
                    Pass(!Find<Button>(s).Any(b=>(b.Content as string)=="确认写入"&&b.IsEnabled),
                        "The native write sheet blocks a proposal whose required final reviewer left");
                });
            }finally{
                window.Timer.Stop();window.Close();Ui.SetAppearance(priorTheme);
            }
        }
    }
}
