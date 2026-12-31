using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Input;
using System.Windows.Threading;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace PairDesk {
    public partial class MainWindow {
        internal void DrawMessages(bool bottom){
            double pos=FeedScroll.VerticalOffset;
            bool pinned=FeedScroll.ScrollableHeight-pos<88;
            Feed.Children.Clear();
            var room=C.Active;
            if(room.Messages.Count==0){
                var p=Ui.Col();p.VerticalAlignment=VerticalAlignment.Center;p.HorizontalAlignment=HorizontalAlignment.Center;p.MaxWidth=585;
                var faces=Ui.Row();faces.HorizontalAlignment=HorizontalAlignment.Center;
                var members=C.Members();
                var users=members.Select(x=>Ui.Avatar(x.Name,x.Color,52)).ToList();users.Insert((users.Count+1)/2,Ui.Avatar("我","user",61));
                foreach(var av in users.Take(5))faces.Children.Add(av.Space(5,0,5));
                p.Children.Add(faces.Space(0,5,0,19));
                var title=Ui.T(room.Title+"，开聊吧",22,Ui.Ink,true,true);title.TextAlignment=TextAlignment.Center;p.Children.Add(title);
                var intro=Ui.T(members.Count>1?"直接提问，让成员依次接话。也可以 @ 一位助手。":members.Count==1?
                    "可以直接提问。再添加一位助手，就能发起自主讨论。":"还没有可用成员。添加 API 助手，或在「管理助手」中配置本机 CLI。",14,Ui.Muted,false,true);
                intro.TextAlignment=TextAlignment.Center;p.Children.Add(intro.Space(8,8,8,23));
                var choices=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Center};
                if(members.Count>1)choices.Children.Add(Ui.LabelBtn("\uE8F2","发起讨论",ConfigureDiscussion,Ui.Accent,Ui.White).Space(4,4,4,4));
                choices.Children.Add(Ui.LabelBtn("\uE723","一起看文件",Attach,Ui.White,Ui.Blue,Ui.Line).Space(4,4,4,4));
                choices.Children.Add(Ui.LabelBtn("\uE716","选择群成员",()=>GroupDialog(C.Active),Ui.White,Ui.Blue,Ui.Line).Space(4,4,4,4));
                choices.Children.Add(Ui.LabelBtn("\uE710","添加 API 助手",()=>EditAgent(null),members.Count<2?Ui.Accent:Ui.White,members.Count<2?Ui.White:Ui.Blue,Ui.Line).Space(4,4,4,4));
                p.Children.Add(choices);
                var helper=Ui.Box(Ui.Col(Ui.T("试试这样问",12,Ui.Muted,true),Example("请分别从实现和测试的角度，评审我的方案。"),Example("先列出两个最需要澄清的问题，再给出最小改法。")),Ui.White,13,Ui.M(17,14,17,12),Ui.Line);
                p.Children.Add(helper.Space(4,23,4));
                p.Margin=Ui.M(0,Math.Max(9,Math.Min(90,((FeedScroll.ActualHeight>10?FeedScroll.ActualHeight:Height-300)-362)*.36)),0,5);
                Feed.Children.Add(p);
            }else{
                var chunk=room.Messages.Skip(Math.Max(0,room.Messages.Count-PageLimit));
                if(room.Messages.Count>PageLimit){
                    var older=Ui.Btn("查看更早消息",()=>{PageLimit+=65;DrawMessages(false);},Ui.Light,Ui.Blue);
                    older.HorizontalAlignment=HorizontalAlignment.Center;Feed.Children.Add(older.Space(0,3,0,15));
                }
                DateTime last=DateTime.MinValue;
                foreach(var m in chunk) {
                    DateTime time=new DateTime(m.At,DateTimeKind.Utc).ToLocalTime();
                    if(time.Date!=last.Date){
                        string caption=time.Date==DateTime.Today?"今天":time.Date==DateTime.Today.AddDays(-1)?"昨天":time.ToString("yyyy 年 M 月 d 日");
                        var separator=Ui.G("*,a,*");separator.Put(Ui.HRule());separator.Put(Ui.T(caption,11.5,Ui.Faint).Space(15,0,15),1);separator.Put(Ui.HRule(),2);
                        Feed.Children.Add(separator.Space(0,7,0,18));last=time;
                    }
                    Feed.Children.Add(MessageElement(m));
                }
            }
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(()=>{if(bottom&&pinned||bottom&&C.Busy&&String.IsNullOrEmpty(C.Progress))FeedScroll.ScrollToEnd();else FeedScroll.ScrollToVerticalOffset(pos);}));
        }
        Button Example(string question){
            var item=Ui.G("*,a");item.Put(Ui.T(question,13,Ui.Ink,false,true));item.Put(Ui.Glyph("\uE76C",12,Ui.Muted).Space(15),1);
            var b=Ui.Btn(item,()=>{Input.Text=question;Input.CaretIndex=question.Length;Input.Focus();}).Padded(0,6);
            b.HorizontalContentAlignment=HorizontalAlignment.Stretch;return b.Space(0,5);
        }
        FrameworkElement MessageElement(Message m) {
            if(m.Discussion!=null)return DiscussionCard(m);
            bool mine=m.Sender=="user";
            if(m.Kind=="test"){
                bool ok=m.Test!=null&&m.Test.Status=="passed";
                bool failed=m.Test!=null&&m.Test.Status=="failed";
                bool unknown=m.Test==null||m.Test.ResultLabel()=="未验证";
                var info=Ui.G("a,*,a");info.Put(Ui.Glyph(ok?"\uE73E":failed?"\uEA39":"\uE946",14,ok?Ui.Green:failed?Ui.Red:Ui.Muted));
                info.Put(Ui.T((unknown?"未验证 · 旧记录缺少执行状态\n":"")+m.Text,12.5,failed?Ui.Red:Ui.Muted,false,true).Space(7,0,5),1);
                if(m.Test!=null&&m.Test.Status=="failed"&&!m.Test.Redacted){
                    var fix=Ui.Btn("让主笔修复报错",()=>RunAction(()=>C.RepairTestFailure(m)),Ui.White,Ui.Blue,"","主笔根据报错拟修，其他成员复核；不会自动写入，可能计费").Padded(8,4);
                    fix.IsEnabled=!C.Busy;info.Put(fix,2);
                }
                var box=Ui.Box(info,failed?Ui.Surface:"",9,Ui.M(10,7,10,7));box.Uid=m.Id;box.HorizontalAlignment=HorizontalAlignment.Center;return box.Space(0,3,0,18);
            }
            if(m.Kind=="notice"||m.Kind=="error"){
                bool err=m.Kind=="error";
                var info=Ui.G("a,*,a");info.Put(Ui.Glyph(err?"\uEA39":"\uE73E",14,err?Ui.Red:Ui.Green));info.Put(Ui.T(m.Text,12.5,err?Ui.Red:Ui.Muted,false,true).Space(7,0,5),1);
                if(err&&m.Request.Length>0){
                    var original=C.Active.Messages.FirstOrDefault(x=>x.Id==m.Request);
                    var options=Ui.Row();
                    if(m.Retry!=null){
                        var retry=Ui.Btn(m.Text.Contains("等待补充复核")?"补充复核":"单独重试",()=>RunAction(()=>C.RetryOne(m)),Ui.White,Ui.Blue,"","仅请求 "+m.Name+" 一次，可能计费。").Padded(7,3);
                        retry.IsEnabled=!C.Busy;options.Children.Add(retry);
                    }
                    if(original!=null)options.Children.Add(Ui.Btn("重新编辑",()=>{if(Input.Text.Trim().Length>0){Notify("请先处理当前草稿。");return;}Input.Text=original.Text;Input.Focus();if(original.File!="")Notify("请重新核对并选择附件。");},"",Ui.Blue).Padded(5,0));
                    info.Put(options,2);
                }
                var box=Ui.Box(info,err?Ui.Surface:"",9,Ui.M(10,7,10,7));box.Uid=m.Id;box.HorizontalAlignment=HorizontalAlignment.Center;return box.Space(0,3,0,18);
            }
            var row=Ui.G(mine?"*,a,a":"a,a,*");
            var stack=Ui.Col();stack.MaxWidth=Math.Max(230,Math.Min(775,(MainArea.ActualWidth>0?MainArea.ActualWidth:690)-132));row.Tag=stack;
            row.Uid=m.Id;
            var av=Ui.Btn(Ui.Avatar(m.Name,m.Color,40),()=>{if(!mine&&C.Members().Any(x=>x.Id==m.Sender))InsertMention(m.Name);else if(mine)OpenSettings();},"","","",m.Name).Padded(0,0);
            av.VerticalAlignment=VerticalAlignment.Top;av.MinHeight=38;
            row.Put(av,mine?2:0);
            var meta=Ui.Row();
            var author=Ui.T(m.Name,13.5,Ui.Ink,true);var time=Ui.T(Storage.LocalTime(m.At),11,Ui.Faint);
            var actions=Ui.Row();
            var cite=Ui.Icon("\uE97A","引用",()=>Quote(m),Ui.Muted,13);
            var copy=Ui.Icon("\uE8C8","复制",()=>{Ui.ToClipboard(m.Text);Notify("消息已复制。");},Ui.Muted,13);
            foreach(var b in new[]{cite,copy}){b.Width=25;b.MinHeight=20;b.Height=21;actions.Children.Add(b);}
            actions.Opacity=0;
            row.MouseEnter+=(s,e)=>actions.Opacity=1;row.MouseLeave+=(s,e)=>actions.Opacity=0;
            if(mine){meta.Children.Add(actions);meta.Children.Add(time.Space(7,0,9));}
            meta.Children.Add(author);
            if(!mine)meta.Children.Add(time.Space(9,0,7));
            if(!mine&&C.Settings.ShowUsage&&m.Tokens>0)meta.Children.Add(Ui.T(m.Tokens.ToString("N0")+" tokens",11,Ui.Muted).Space(1,0,6));
            string tag=m.Kind=="review"?"复核":m.Kind=="proposal"?"修改提议":m.Source=="import"?"历史":m.Mode;
            if(!String.IsNullOrWhiteSpace(tag))meta.Children.Add(Ui.Box(Ui.T(tag,10.5,m.Source=="import"?Ui.Muted:Ui.Blue),m.Source=="import"?Ui.Light:Ui.Light,5,Ui.M(6,2,6,2)).Space(5,0,5));
            if(!mine)meta.Children.Add(actions);
            meta.HorizontalAlignment=mine?HorizontalAlignment.Right:HorizontalAlignment.Left;
            stack.Children.Add(meta.Space(1,0,0,6));
            var inside=Ui.Col();
            if(m.Quote.Length>0)inside.Children.Add(Ui.Box(Ui.T(Util.Compact(m.Quote,135),12,Ui.Muted,false,true),Ui.Line,7,Ui.M(9,5,9,5)).Space(0,0,0,8));
            bool isLong=m.Text.Length>850;
            bool open=ExpandedMessages.Contains(m.Id);
            var text=Ui.Rich(isLong&&!open?Util.Clip(m.Text,480):m.Text,C.Settings.Size);
            inside.Children.Add(text);
            if(isLong) {
                var show=Ui.Btn(open?"收起长消息":"展开完整消息",()=>{if(open)ExpandedMessages.Remove(m.Id);else ExpandedMessages.Add(m.Id);DrawMessages(false);},"",Ui.Blue).Padded(0,0);
                show.HorizontalAlignment=HorizontalAlignment.Left;inside.Children.Add(show);
            }
            if(m.File.Length>0&&m.Proposal==null)inside.Children.Add(Ui.T("附件  "+m.File,12,Ui.Blue,false,true).Space(0,7));
            if(m.Proposal!=null){
                var plan=m.Proposal;
                if(plan.Version>1||!String.IsNullOrEmpty(plan.ReviewId)){
                    var source=C.Active.Messages.FirstOrDefault(x=>x.Id==plan.PreviousId&&x.Proposal!=null);
                    var lineage=Ui.Row(Ui.T("提议 v"+plan.Version+(String.IsNullOrEmpty(plan.ReviewId)?"":"  ·  来自 Git 审查"),12,Ui.Blue,true));
                    if(source!=null)lineage.Children.Add(Ui.Btn("查看上一版",()=>Review(source),"",Ui.Blue).Padded(8,2).Space(4));
                    inside.Children.Add(lineage.Space(0,8));
                }
                var button=Ui.G("a,*,a,a");
                button.Put(Ui.Glyph("\uE8A5",14,Ui.Blue));button.Put(Ui.T(Path.GetFileName(plan.Label()),13,Ui.Ink,true).Space(9,0,10),1);
                button.Put(Stats(plan.Totals()),2);button.Put(Ui.Glyph("\uE76C",12,Ui.Muted).Space(12),3);
                var view=Ui.Btn(button,()=>Review(m),Ui.Surface,Ui.Muted,Ui.Line).Padded(12,11);view.HorizontalContentAlignment=HorizontalAlignment.Stretch;
                inside.Children.Add(view.Space(0,11));
                inside.Children.Add(Ui.T(PlanStatus(plan),11.5,plan.Status=="applied"?Ui.Green:((plan.Status=="pending"||plan.Status=="incomplete")&&(plan.Rejected>0||!plan.FinalReady))?Ui.Red:Ui.Muted,false,true).Space(0,6));
                var planActions=new WrapPanel();
                if(CandidateAvailable(plan)){
                    if(plan.Candidate!=null)inside.Children.Add(Ui.T(CandidateSummary(plan),12,Ui.Muted,false,true).Space(0,4));
                    planActions.Children.Add(CandidateButton(m,this,"CandidateFromChat").Space(0,4,8,0));
                }
                if(plan.Status=="pending"||plan.Status=="incomplete"||plan.Status=="superseded"){
                    var reviseBtn=Ui.Btn("按意见修订",()=>OpenProposalRevision(m),"",Ui.Blue,"","恢复选区与成员，在独立的修订草稿中核对意见").Padded(4,2);
                    reviseBtn.IsEnabled=!C.Busy;
                    planActions.Children.Add(reviseBtn.Space(0,4,0,0));
                }
                if(planActions.Children.Count>0)inside.Children.Add(planActions);
                if(plan.Status=="applied"&&!C.Project.Personal&&!String.IsNullOrWhiteSpace(C.State.TestCommand)){
                    var runTest=Ui.Btn("运行测试",()=>RunAction(async()=>{await C.VerifyWrite(m,C.State.AutoRepair);}),"",Ui.Blue,"","在工程目录执行："+C.State.TestCommand).Padded(0,2);
                    runTest.IsEnabled=!C.Busy;runTest.HorizontalAlignment=HorizontalAlignment.Left;inside.Children.Add(runTest.Space(0,4));
                }
            }else if(m.Kind=="review"){
                var src=C.Active.Messages.FirstOrDefault(a=>a.Proposal!=null&&a.Request==m.Request);
                if(src!=null){
                    var click=Ui.Btn("查看差异与复核意见  ›",()=>Review(src),"",Ui.Blue).Padded(0,1);click.HorizontalAlignment=HorizontalAlignment.Left;
                    inside.Children.Add(click.Space(0,5));
                }
            }
            var wrap=Ui.Box(inside,mine?Ui.Light:Ui.White,14,Ui.M(16,12,16,13),mine?Ui.Line:Ui.Line);
            wrap.CornerRadius=mine?new CornerRadius(14,4,14,14):new CornerRadius(4,14,14,14);
            wrap.HorizontalAlignment=mine?HorizontalAlignment.Right:HorizontalAlignment.Left;
            var context=new ContextMenu();
            var itemCopy=new MenuItem{Header="复制消息"};itemCopy.Click+=(s,e)=>Ui.ToClipboard(m.Text);context.Items.Add(itemCopy);
            var itemBoard=new MenuItem{Header="放到共享黑板"};
            itemBoard.Click+=(s,e)=>{try{string body=m.Text;if(m.Proposal!=null)body="修改提议："+m.Proposal.Summary+"\n涉及文件："+String.Join("、",m.Proposal.Parts().Select(x=>x.File))+"\n\n"+m.Text;
                string title=Util.Clip(m.Proposal!=null?m.Proposal.Summary:m.Text.Replace("\r"," ").Replace("\n"," "),36).Trim();if(title.Length==0)title="来自群聊的记录";
                BoardEditor(null,m.Kind=="discussion"?"决策":"产物",title,body);}catch(Exception ex){Ui.Warn(Util.Message(ex));}};
            context.Items.Add(itemBoard);
            var itemReply=new MenuItem{Header="引用消息"};itemReply.Click+=(s,e)=>Quote(m);context.Items.Add(itemReply);wrap.ContextMenu=context;
            stack.Children.Add(wrap);
            if(mine&&m.Round!=null){
                var trail=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right};
                foreach(var member in m.Round){
                    string label=member.Name+" · "+member.Status;
                    if(String.IsNullOrEmpty(member.ReplyId)){
                        bool active=C.CurrentRound==m.Round&&member.AgentId==C.ActiveAgent;
                        trail.Children.Add(Ui.T(label,12,active?Ui.Blue:Ui.Muted,active).Space(10,6,4,3));
                    }else{
                        var link=Ui.Btn(label+" ›",()=>{
                            var reply=C.Active.Messages.FirstOrDefault(x=>x.Id==member.ReplyId&&x.Request==m.Id);
                            if(reply!=null)JumpTo(reply);else Notify("这条回复已不在当前记录中。");
                        },Ui.Light,member.Status=="失败"?Ui.Red:Ui.Blue).Padded(8,3);
                        link.MinHeight=24;
                        trail.Children.Add(link.Space(5,3,0,0));
                    }
                }
                stack.Children.Add(trail.Space(0,3));
            }
            row.Put(stack.Space(mine?0:11,0,mine?11:0),1);
            return row.Space(0,0,0,22);
        }
        string PlanStatus(Proposal p,Room room=null) {
            if(p.Status=="applied"){
                room=room??C.Active;
                var source=room.Messages.FirstOrDefault(m=>m.Proposal==p);
                var test=source==null?null:room.Messages.LastOrDefault(m=>m.Request==source.Id&&m.Test!=null);
                return "你已批准写入 · "+(test==null?"尚未运行写后测试":test.Test.Summary)+" · 点开可撤销";
            }
            if(p.Status=="reverted")return "已撤销 · 已还原原始文件";
            if(p.Status=="discarded")return "已放弃，原文件未改动";
            if(p.Status=="superseded")return "已发起新版提议 · 此版只供对照";
            if(p.Status=="incomplete")return "复核未完成，不能写入";
            if(p.Need!=p.Reviewed)return "正在复核  "+p.Reviewed+" / "+p.Need;
            if(p.FinalNeed>0&&!p.FinalReady)return "终审未全部通过（通过 "+p.FinalPass+" / "+p.FinalNeed+"）· 暂不能写入";
            if(p.Rejected>0)return "有 "+p.Rejected+" 位复核者明确反对 · 点开后慎重决定";
            if(p.Approved+p.Rejected<p.Reviewed)return "已收到 "+p.Reviewed+" 份意见（含未标明结论），等你决定";
            return "模型同意 "+p.Approved+" / "+p.Need+(p.Candidate==null?" · 仅静态复核 · 未验证":"")+
                (C.State.CandidateStrict&&C.CandidateBlock(p)!=""?" · 严格模式暂不能写入":" · 等你确认写入");
        }
        void InsertMention(string who) {
            if(!LoadedProject)return;
            if(Suggestions!=null)Suggestions.IsOpen=false;
            int start=Input.SelectionStart;
            string value=Input.Text;
            if(start>0&&value[start-1]=='@'){value=value.Remove(start-1,1);start--;}
            string token=(start>0&&!Char.IsWhiteSpace(value[start-1])?" ":"")+"@"+who+" ";
            Input.Text=value.Insert(start,token);
            Input.Focus();Input.CaretIndex=start+token.Length;
        }
        void Quote(Message m){
            if(Util.Sensitive(m.Text)){Notify("不能引用可能含有敏感内容的记录。");return;}
            C.Active.QuoteId=m.Id;DrawComposer();Input.Focus();C.Save();
        }
        void DrawRecipients(){
            if(!LoadedProject)return;
            List<Agent> recipients;
            string note="",error="";
            try{recipients=C.Route(Input.Text,out note);}catch(UserError ex){recipients=new List<Agent>();error=ex.Message;}
            string caption=recipients.Count==1?recipients[0].Name:recipients.Count>1?recipients.Count+" 位助手":"选成员";
            DrawModelShortcut(recipients);
            string tip=recipients.Count>0?String.Join(" → ",recipients.Select(x=>x.Name+" · "+ModelLabel(x))):"请添加助手";
            if(note.Length>0)tip+="\n"+note;
            if(error.Length>0)tip=error;
            Audience.Content=Ui.Row(Ui.T(Util.Clip(caption,12),12,Ui.Muted).Space(0,0,5),Ui.Glyph("\uE70D",10,Ui.Faint));Audience.ToolTip=tip;
            Audience.MaxWidth=MainArea.ActualWidth>0&&MainArea.ActualWidth<590?83:155;
            int calls=recipients.Count;
            if(C.Busy){
                FooterHint.Text="停止只影响本群  ·  当前有 "+C.ActiveCount+" 个群在运行";
                FooterHint.ToolTip="切换群聊后仍会继续运行。";return;
            }
            if(C.Active.Mode==Discussion.Mode){
                ShowDiscussionBudget(recipients,tip);
                return;
            }
            FooterHint.Text=C.Active.Mode==2?"一人拟改  ·  其他人复核  ·  确认后才写入":
              "本轮最多 "+calls+" 次回复  ·  "+(C.Active.Mode==1?"只读评审":"只读群聊")+"  ·  "+(C.Settings.EnterSend?"Enter 发送，Shift + Enter 换行":"Ctrl + Enter 发送");
            FooterHint.ToolTip=tip;
            if(error.Length>0)FooterHint.Text=error;
        }
        void DrawComposer() {
            var r=C.Active;
            ModeButton.Content=Ui.Row(Ui.Glyph(r.Mode==0?"\uE8F2":r.Mode==1?"\uE9D5":r.Mode==Discussion.Mode?"\uE716":"\uE70F",14,Ui.Blue).Space(0,0,6),Ui.T(Clients.Modes[r.Mode],12.5,Ui.Blue,true),Ui.Glyph("\uE70D",10,Ui.Blue).Space(6));
            ModeButton.Background=Ui.B(Ui.Light);ModeButton.ToolTip="工作模式";
            LevelButton.Content=Ui.Row(Ui.Glyph("\uE9D9",13,Ui.Muted).Space(0,0,6),Ui.T(Clients.Levels[r.Level],12.5,Ui.Muted),Ui.Glyph("\uE70D",10,Ui.Faint).Space(6));
            LevelButton.ToolTip="调用档位  ·  "+LevelHelp(r.Level)+"\n更换型号请点击「模型」或按 Ctrl+L。";
            InputHint.Text=r.Mode==2?"说明要怎么改，@ 一位成员来拟改…":r.Mode==Discussion.Mode?"说说要讨论的问题，或 @ 两位以上成员…":"发消息，输入 @ 指定助手…";
            InputHint.FontSize=Input.FontSize=C.Settings.Size;
            ChipList.Children.Clear();
            DiscussionOptions.Visibility=r.Mode==Discussion.Mode&&!C.Busy?Visibility.Visible:Visibility.Collapsed;
            ChipList.Children.Add(DiscussionOptions.Space(3,2,3,1));
            Message q=r.Messages.FirstOrDefault(m=>m.Id==r.QuoteId);
            if(q!=null)ChipList.Children.Add(Chip("\uE97A",q.Name+"  "+Util.Compact(q.Text,100),()=>{r.QuoteId="";C.Save();DrawComposer();}));
            foreach(var file in C.Files.ToList()){
                var f=file;
                ChipList.Children.Add(Chip("\uE8A5",f.Path+"  ·  "+f.First+"–"+f.Last+" 行",()=>{C.Files.Remove(f);DrawComposer();}));
            }
            DrawRecipients();SendState();
        }
        FrameworkElement Chip(string glyph,string text,Action remove) {
            var row=Ui.G("a,*,a");row.Put(Ui.Glyph(glyph,13,Ui.Blue));row.Put(Ui.T(text,12,Ui.Blue).Space(7,0,9),1);
            var btn=Ui.Icon("\uE711","移除",remove,Ui.Blue,11);btn.Width=22;btn.Height=22;btn.MinHeight=21;row.Put(btn,2);
            return Ui.Box(row,Ui.Light,7,Ui.M(8,3,4,3)).Space(4,4,5,1);
        }
        string LevelHelp(int n){
            return "上下文 "+Clients.History[n]+" 条 · 附件 "+(Clients.Context[n]/1000)+"k 字符 · API 输出上限 "+Clients.Budgets[n]+" tokens";
        }
        void ChooseMode(){
            if(!LoadedProject)return;
            string[] sub={"按顺序接话，适合问答和商量方案","独立判断风险、证据和测试方案","首位拟改，其余成员复核，由你确认写入","主笔出方案，成员独立复核。有异议时自动修订"};
            Choices("选择工作模式",Clients.Modes,sub,C.Active.Mode,i=>{
                if(i==Discussion.Mode){ConfigureDiscussion();return;}
                if(i==2&&C.Files.Any(f=>!C.Project.Read(f.Path).Writable)){Notify("有只读附件，请先移除再切换。");return;}
                C.Active.Mode=i;DrawComposer();C.Save();
                if(i==2&&C.Files.Count==0)Attach();
            });
        }
        void ChooseLevel(){
            if(!LoadedProject)return;
            Choices("工作档位",Clients.Levels,Enumerable.Range(0,3).Select(LevelHelp).ToArray(),C.Active.Level,
                i=>{C.Active.Level=i;C.Save();DrawComposer();},"档位调整上下文、回答详略和 API 输出上限。更换模型请点输入框下的「模型」或按 Ctrl+L。CLI 输出限制由客户端控制。");
        }
        void Choices(string title,string[] opts,string[] sub,int selected,Action<int> choose,string hint=""){
            var d=new Sheet(this,title,510,hint==""?Math.Max(380,165+opts.Length*76):436);
            for(int i=0;i<opts.Length;i++){
                int index=i;
                var row=Ui.G("*,a");
                row.Put(Ui.Col(Ui.T(opts[i],14,i==selected?Ui.Blue:Ui.Ink,true),Ui.T(sub[i],12,Ui.Muted,false,true).Space(0,4)));
                if(i==selected)row.Put(Ui.Glyph("\uE73E",16,Ui.Blue),1);
                var btn=Ui.Btn(row,()=>{d.Close();choose(index);},i==selected?Ui.Light:"",Ui.Ink,i==selected?Ui.Line:Ui.Line).Padded(14,10);
                btn.HorizontalContentAlignment=HorizontalAlignment.Stretch;d.Body.Children.Add(btn.Space(0,0,0,9));
            }
            if(hint!="")d.Body.Children.Add(Ui.T(hint,12,Ui.Muted,false,true).Space(2,4));
            d.AddAction("取消",d.Close);d.ShowDialog();
        }
        void Mention(Button anchor) {
            if(!LoadedProject)return;
            var menu=new ContextMenu{PlacementTarget=anchor,Placement=PlacementMode.Top};
            foreach(var a in C.Members()){
                var choice=new MenuItem{Header=a.Name+"   ·   "+a.Provider,Icon=Ui.Avatar(a.Name,a.Color,20)};
                choice.Click+=(s,e)=>InsertMention(a.Name);menu.Items.Add(choice);
            }
            var everyone=new MenuItem{Header="@所有人"};everyone.Click+=(s,e)=>InsertMention("所有人");menu.Items.Add(everyone);
            var edit=new MenuItem{Header="管理群成员…"};edit.Click+=(s,e)=>GroupDialog(C.Active);menu.Items.Add(edit);
            menu.IsOpen=true;
        }
        internal void DeliveryPreview(){
            if(!LoadedProject||C.Busy){Notify("请先选择工作区，并等当前回复结束。");return;}
            var group=C.Active;
            string permNote;
            List<Agent> list;
            try{list=C.Route(Input.Text,out permNote);}catch(UserError ex){Notify(ex.Message);return;}
            var d=new Sheet(this,"发送预览",630,676);
            int level=group.Level;
            var hist=Clients.Recent(group,level);
            bool debate=group.Mode==Discussion.Mode;
            int cycles=debate?Discussion.AffordableRounds(list.Count,group.DiscussionRounds,group.DiscussionBudget):1;
            int maxCalls=list.Count*cycles;
            string summary=Clients.Modes[group.Mode]+"   ·   "+Clients.Levels[level]+"   ·   最多 "+maxCalls+" 次调用";
            d.Body.Children.Add(Ui.T(summary,15,Ui.Ink,true).Space(0,0,0,10));
            if(permNote!="")d.Body.Children.Add(Ui.T(permNote,12,Ui.Blue,false,true).Space(0,0,0,8));
            if(debate)d.Body.Children.Add(Ui.T(cycles==0?"参与人数或调用预算不够一轮，无法发送。":
                "最多 "+cycles+" 轮，每位成员每轮调用一次。所有复核者对照同一版方案，上一轮反馈会随修订请求发送。",12,cycles==0?Ui.Red:Ui.Muted,false,true).Space(0,0,0,12));
            foreach(var a in list){
                string role=debate?(a==list[0]?"主笔":"独立复核"):group.Mode==2?(a==list[0]?"拟改":"独立复核"):group.Mode==1?"独立评审":"接话";
                if(group.Mode==2&&a.FinalApprover)role="终审";
                string model=String.IsNullOrEmpty(a.Model)?"默认模型":a.Model;
                string dest=a.Cli?"本机客户端":Clients.Address(a).Host;
                var line=Ui.G("a,*,a");line.Put(Ui.Avatar(a.Name,a.Color,34));
                line.Put(Ui.Col(Ui.T(a.Name+"   ·   "+role,13,Ui.Ink,true),Ui.T(dest+"  /  "+model,12,Ui.Muted,false,true).Space(0,2)).Space(10,0,6),1);
                line.Put(Ui.T(a.Cli?"由 CLI 决定":"每次 ≤ "+Clients.Budgets[level]+" tokens",12,Ui.Blue),2);
                d.Body.Children.Add(Ui.Box(line,Ui.Surface,9,Ui.M(11,10,11,10)).Space(0,0,0,7));
            }
            d.Body.Children.Add(Ui.T("消息与材料",14,Ui.Ink,true).Space(0,12,0,7));
            d.Body.Children.Add(Ui.T("当前输入 "+Input.Text.Trim().Length+" 字 · 最近 "+hist.Count+" 条本群消息摘录 · "+(group.QuoteId.Length>0?"1 条引用":"无引用")+" · "+C.Files.Count+" 份附件",13,Ui.Muted,false,true).Space(0,0,0,5));
            foreach(var f in C.Files)d.Body.Children.Add(Ui.T(f.Path+"   第 "+f.First+"–"+f.Last+" 行   "+f.Text.Length+" 字符",12,Ui.Blue,false,true).Space(0,3));
            foreach(var boardItem in C.SharedBoard())
                d.Body.Children.Add(Ui.T("共享黑板  ·  "+boardItem.title+"  /  "+boardItem.content.Length+" 字",12,Ui.Blue,false,true).Space(0,4));
            if(C.State.UseMemory)foreach(var n in C.State.Memory.Where(n=>n.Enabled))
                d.Body.Children.Add(Ui.T("项目记忆  ·  "+n.Title+"  /  "+n.Body.Length+" 字",12,Ui.Blue,false,true).Space(0,4));
            var quote=group.Messages.FirstOrDefault(m=>m.Id==group.QuoteId);
            if(quote!=null)d.Body.Children.Add(Ui.T("引用  ·  "+Util.Compact(Controller.Quotation(group,quote),250),12,Ui.Muted,false,true).Space(0,6));
            string peers=debate?"每轮会重新发送所选材料，复核者只能看到本轮候选和上轮反馈。":
                group.Mode==0?"后发言的成员还会看到前面成员在本轮的答复。":
                group.Mode==1?"各位评审互相看不到本轮的答复。":"复核者将收到同一份候选差异，互相看不到本轮意见。";
            d.Body.Children.Add(Ui.T("会向上述成员提供当前问题、角色指令、列出的近期上下文、附件和引用。"+peers+"导入历史默认排除，手动引用除外。",12,Ui.Muted,false,true).Space(0,12));
            d.Body.Children.Add(Ui.T("本页不请求模型。输出上限不包含输入费用，也不是总费用估计。",12,Ui.Green,false,true).Space(0,10));
            d.AddAction("返回编辑",d.Close,true);d.ShowDialog();
        }
        void SearchMessages(){
            if(!LoadedProject)return;
            var d=new Sheet(this,"搜索 · "+C.Active.Title,630,620);
            var filter=Ui.Field();d.Body.Children.Add(Ui.Placeholder(filter,"输入消息内容、成员或文件名"));
            var results=Ui.Col();d.Body.Children.Add(results.Space(0,12));
            Action draw=()=>{
                results.Children.Clear();
                var hits=C.Active.Messages.Where(m=>(m.Name+" "+m.Text+" "+m.File).IndexOf(filter.Text.Trim(),StringComparison.OrdinalIgnoreCase)>=0).Reverse().Take(100).ToList();
                if(hits.Count==0)results.Children.Add(Ui.T("没有匹配的消息。",13,Ui.Muted));
                foreach(var item in hits) {
                    string text=Util.Compact(item.Text,130);
                    var row=Ui.Col(Ui.T(item.Name+"   "+Storage.LocalTime(item.At),12,Ui.Blue,true),Ui.T(text,13,Ui.Ink,false,true).Space(0,5));
                    var btn=Ui.Btn(row,()=>{d.Close();JumpTo(item);},"",Ui.Ink).Padded(10,10);
                    btn.HorizontalContentAlignment=HorizontalAlignment.Stretch;results.Children.Add(btn);
                }
            };
            filter.TextChanged+=(s,e)=>draw();draw();d.AddAction("关闭",d.Close);d.Loaded+=(s,e)=>filter.Focus();d.ShowDialog();
        }
        void JumpTo(Message item) {
            if(!ChatVisible)SwitchRoom(C.Active.Id);
            PageLimit=Math.Max(PageLimit,C.Active.Messages.Count-C.Active.Messages.IndexOf(item)+2);
            ExpandedMessages.Add(item.Id);DrawMessages(false);
            Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle,new Action(()=>{
                var selected=Feed.Children.OfType<FrameworkElement>().FirstOrDefault(el=>el.Uid==item.Id);
                if(selected!=null)selected.BringIntoView();
            }));
        }
    }
}
