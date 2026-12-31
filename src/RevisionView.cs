using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;

namespace PairDesk {
    public partial class MainWindow {
        internal void OpenProposalRevision(Message source){
            OpenRevisionSheet(source,null,null,null);
        }
        internal void OpenReviewRevision(ReviewReport report,GitScan scan,IEnumerable<ReviewIssue> selected){
            OpenRevisionSheet(null,report,scan,selected);
        }
        static T RevisionControl<T>(T control,string id,string name) where T:FrameworkElement {
            control.Name=id;AutomationProperties.SetAutomationId(control,id);AutomationProperties.SetName(control,name);return control;
        }
        static TextBox RevisionText(string value,string id,string label,double height,bool code=false){
            var box=RevisionControl(Ui.Selectable(value,13,code),id,label);
            box.MaxHeight=height;box.Padding=Ui.M(10,8,10,8);box.Background=Ui.B(Ui.Surface);box.IsTabStop=true;
            box.VerticalScrollBarVisibility=ScrollBarVisibility.Auto;
            if(code){box.TextWrapping=TextWrapping.NoWrap;box.HorizontalScrollBarVisibility=ScrollBarVisibility.Auto;}
            return box;
        }
        static CheckBox RevisionCheck(string id,string label,bool selected,Action<bool> change){
            var box=RevisionControl(new CheckBox{IsChecked=selected,Content=Ui.T(label,13,Ui.Ink,false,true),
                VerticalContentAlignment=VerticalAlignment.Center,MinHeight=28},id,label);
            box.Checked+=(s,e)=>change(true);box.Unchecked+=(s,e)=>change(false);return box;
        }
        static void RevisionToggle(List<string> list,string id,bool include){
            if(!include)list.RemoveAll(x=>x==id);
            else if(!list.Contains(id))list.Add(id);
        }
        static FrameworkElement RevisionFold(string caption,FrameworkElement content,bool expanded=false){
            var section=Ui.Col();
            var toggle=Ui.Btn("",null,"",Ui.Blue).Padded(0,4);
            toggle.HorizontalAlignment=HorizontalAlignment.Left;
            Action draw=()=>{
                toggle.Content=Ui.Row(Ui.Glyph(expanded?"\uE70D":"\uE76C",11,Ui.Blue),Ui.T(caption,13,Ui.Blue,true).Space(6));
                AutomationProperties.SetName(toggle,(expanded?"收起":"展开")+caption);
                content.Visibility=expanded?Visibility.Visible:Visibility.Collapsed;
            };
            toggle.Click+=(s,e)=>{expanded=!expanded;draw();};
            section.Children.Add(toggle);section.Children.Add(content);draw();return section;
        }
        static void RevisionTop(Sheet sheet){
            sheet.Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(()=>{
                var sc=sheet.Layout.Children.OfType<ScrollViewer>().FirstOrDefault();
                if(sc!=null)sc.ScrollToHome();
            }));
        }
        void OpenRevisionSheet(Message parent,ReviewReport report,GitScan scan,IEnumerable<ReviewIssue> selected){
            if(!LoadedProject||Switching)return;
            var sheet=new Sheet(this,parent==null?"发起修订 · Git 审查":"按意见修订 · 提议 v"+parent.Proposal.Version,
                Math.Max(720,Math.Min(900,ActualWidth-28)),Math.Max(520,Math.Min(820,ActualHeight-28)));
            sheet.Body.Children.Add(Ui.T("正在核对原选区与当前文件…",14,Ui.Muted));
            sheet.AddAction("取消",sheet.Close);
            bool validating=false,accepted=false;
            RevisionDraft draft=null;
            sheet.Closing+=(s,e)=>{
                if(validating&&!accepted&&draft!=null){
                    var run=C.RoomState(draft.Room).Running;
                    if(run!=null)run.Cancel();
                }
            };
            sheet.Loaded+=async(s,e)=>{
                try{
                    draft=await C.PrepareRevision(parent,report,scan,selected);
                    if(!sheet.IsVisible)return;
                    var editor=RevisionEditor(draft);
                    Action edit=null;
                    Action preview=()=>{
                        try{
                            var view=C.PreviewRevision(draft);
                            var summary=RevisionDelivery(view);
                            sheet.Body.Children.Clear();sheet.Actions.Children.Clear();sheet.Status.Text="";
                            sheet.Body.Children.Add(summary);
                            sheet.AddAction("返回编辑",edit);
                            var send=RevisionControl(sheet.AddAction("确认发起修订",null,true),"RevisionSend","确认发起修订");
                            send.Click+=async(_,args)=>{
                                if(validating)return;
                                var before=C.RoomState(draft.Room).Running;
                                if(before!=null){sheet.Fail("原群正在运行，请稍后重试。");return;}
                                validating=true;sheet.Actions.IsEnabled=false;sheet.Status.Foreground=Ui.B(Ui.Blue);
                                sheet.Fail("正在核对文件、共享材料与成员权限…");
                                try{
                                    await C.SendRevision(view,true,()=>{
                                        accepted=true;sheet.Close();SwitchRoom(draft.Room.Id);
                                        Notify("已在「"+draft.Room.Title+"」发起修订，原聊天草稿已保留。");
                                    });
                                }catch(Exception ex){
                                    if(sheet.IsVisible){
                                        sheet.Status.Foreground=Ui.B(Ui.Red);
                                        sheet.Fail(Util.Message(ex)+" 请返回编辑后重新核对。");send.IsEnabled=false;
                                    }else if(!(ex is OperationCanceledException))Notify(Util.Message(ex));
                                }finally{
                                    validating=false;sheet.Actions.IsEnabled=true;
                                    if(CloseAfterStop&&!C.AnyBusy&&IsVisible)Close();
                                }
                            };
                            RevisionTop(sheet);
                        }catch(Exception ex){sheet.Fail(Util.Message(ex));}
                    };
                    edit=()=>{
                        sheet.Body.Children.Clear();sheet.Actions.Children.Clear();sheet.Status.Text="";
                        sheet.Status.Foreground=Ui.B(Ui.Red);sheet.Body.Children.Add(editor);
                        sheet.AddAction("取消",sheet.Close);
                        RevisionControl(sheet.AddAction("保存草稿",()=>{
                            try{
                                C.SaveRevision(draft);sheet.Close();
                                if(report!=null&&CurrentPage=="report"&&currentReport==report){
                                    revisionSelection.Clear();
                                    foreach(var opinion in draft.Opinions.Where(o=>o.Selected))revisionSelection.Add(opinion.Id);
                                    DrawEvidence();
                                }
                                Notify("已保存独立草稿。下次从原记录发起修订时可继续编辑。");
                            }
                            catch(Exception ex){sheet.Fail(Util.Message(ex));}
                        }),"RevisionSave","保存修订草稿");
                        RevisionControl(sheet.AddAction("核对发送",preview,true),"RevisionPreview","预览修订内容与费用");
                        RevisionTop(sheet);
                    };
                    edit();
                }catch(Exception ex){
                    if(sheet.IsVisible){sheet.Body.Children.Clear();sheet.Fail(Util.Message(ex));}
                }
            };
            sheet.ShowDialog();
        }
        FrameworkElement RevisionEditor(RevisionDraft draft){
            var panel=Ui.Col();
            var title=Ui.G("*,a");
            title.Put(Ui.T("修订要求",16,Ui.Ink,true));
            title.Put(Ui.T("发送到「"+Util.Clip(draft.Room.Title,22)+"」 · 不覆盖聊天草稿",12,Ui.Muted),1);
            panel.Children.Add(title);
            if(draft.Warnings.Count>0)panel.Children.Add(Ui.Box(Ui.T(String.Join("\n",draft.Warnings),13,Amber,false,true),
                Warm,8,Ui.M(12,8,12,8)).Space(0,8));
            var instruction=RevisionControl(Ui.Field(draft.Text,true),"RevisionInstruction","修订要求");
            instruction.Height=80;instruction.MaxLength=8000;
            instruction.TextChanged+=(s,e)=>draft.Text=instruction.Text;
            panel.Children.Add(instruction.Space(0,8));
            panel.Children.Add(Ui.T("仅向下列成员发送所选材料。@ 文本不会改变接收人。新提议需要重新复核并由你确认写入。",12,Ui.Muted,false,true).Space(0,6));
            var selectedCount=Ui.T("",12,Ui.Muted,true);
            var files=Ui.Col();
            var split=RevisionCheck("RevisionSplit","我只处理本批文件，其余文件留在原记录中另行处理",false,v=>draft.Split=v);
            Action update=()=>{
                int n=draft.Files.Count(f=>f.Selected);
                selectedCount.Text="本批 "+n+" / "+draft.Files.Count+" 个文件";
                selectedCount.Foreground=Ui.B(n==0||n>4?Ui.Red:Ui.Blue);
                split.Visibility=n<draft.Files.Count?Visibility.Visible:Visibility.Collapsed;
                split.IsChecked=false;
            };
            var rangeHeader=Ui.G("*,a");rangeHeader.Put(Ui.T("工作区选区",15,Ui.Ink,true));rangeHeader.Put(selectedCount,1);
            panel.Children.Add(rangeHeader.Space(0,16,0,4));
            panel.Children.Add(Ui.T("每批限 1–4 个可修改文件。下列行号对应当前工作区，旧版差异和未选代码不会整份附上。",12,Ui.Muted,false,true));
            for(int n=0;n<draft.Files.Count;n++)files.Children.Add(RevisionFileRow(draft.Files[n],n,update));
            panel.Children.Add(files);panel.Children.Add(split.Space(0,6));
            update();
            if(draft.Opinions.Count>0){
                panel.Children.Add(Ui.HRule().Space(0,12,0,12));
                panel.Children.Add(Ui.T("带入修订的意见",15,Ui.Ink,true).Space(0,0,0,4));
                int i=0;
                foreach(var op in draft.Opinions){
                    var row=Ui.G("*,a");
                    var original=RevisionText(op.Text,"RevisionOpinionText"+i,op.Label+" 原文",150);
                    original.Visibility=Visibility.Collapsed;
                    var toggle=Ui.Btn("展开原文",null,"",Ui.Blue).Padded(8,4);
                    toggle.Click+=(s,e)=>{
                        bool open=original.Visibility==Visibility.Visible;
                        toggle.Content=open?"展开原文":"收起原文";original.Visibility=open?Visibility.Collapsed:Visibility.Visible;
                    };
                    row.Put(RevisionCheck("RevisionOpinion"+i,op.Label+"   "+Util.Compact(op.Text,72),op.Selected,v=>op.Selected=v).Space(0,0,8));
                    row.Put(toggle,1);panel.Children.Add(row.Space(0,4));panel.Children.Add(original.Space(0,4));i++;
                }
            }
            panel.Children.Add(Ui.HRule().Space(0,12,0,12));
            var members=C.Members(draft.Room);
            var authors=members.Where(a=>a.CanModify&&!a.FinalApprover).ToList();
            var author=RevisionControl(Ui.Options(authors.Select(a=>a.Name+"  ·  "+(a.Model==""?"默认模型":a.Model)),
                authors.FindIndex(a=>a.Id==draft.LeadId)),"RevisionLead","拟改主笔");
            var level=RevisionControl(Ui.Options(Clients.Levels,draft.Level),"RevisionLevel","修订调用档位");
            level.SelectionChanged+=(s,e)=>draft.Level=level.SelectedIndex;
            var roles=Ui.G("2*,16,*");
            roles.Put(Ui.Col(Ui.T("拟改主笔",13,Ui.Ink,true).Space(0,0,0,6),author));
            roles.Put(Ui.Col(Ui.T("调用档位",13,Ui.Ink,true).Space(0,0,0,6),level),2);
            panel.Children.Add(roles);
            var reviewers=Ui.Col();
            Action drawReviewers=()=>{
                reviewers.Children.Clear();
                int n=0;
                foreach(var a in members.Where(x=>x.CanReview&&x.Id!=draft.LeadId)){
                    var item=RevisionCheck("RevisionReviewer"+n++,(a.FinalApprover?"终审 · ":"复核 · ")+a.Name+"   "+a.Provider+
                        "  /  "+(a.Model==""?"默认模型":a.Model),draft.ReviewerIds.Contains(a.Id),v=>RevisionToggle(draft.ReviewerIds,a.Id,v));
                    if(a.FinalApprover){item.IsChecked=true;item.IsEnabled=false;}
                    reviewers.Children.Add(item);
                }
                if(n==0||authors.Count==0)reviewers.Children.Add(Ui.T("请先保存草稿，再到原群设置添加一位主笔和至少一位复核者。",13,Amber,false,true));
            };
            author.SelectionChanged+=(s,e)=>{
                draft.LeadId=author.SelectedIndex<0?"":authors[author.SelectedIndex].Id;
                draft.ReviewerIds.Remove(draft.LeadId);drawReviewers();
            };
            panel.Children.Add(Ui.T("独立复核 · 所需终审员必须全部参加",13,Ui.Ink,true).Space(0,12,0,4));
            panel.Children.Add(reviewers);drawReviewers();
            var rules=Ui.Col();int ruleNo=0;
            foreach(var item in C.State.Board.Where(x=>x.Enabled)){
                var id=item.Id;
                rules.Children.Add(RevisionCheck("RevisionBoard"+ruleNo++,"黑板 · "+item.Title+"  v"+item.Version,
                    draft.BoardIds.Contains(id),v=>RevisionToggle(draft.BoardIds,id,v)));
            }
            if(C.State.UseMemory)foreach(var note in C.State.Memory.Where(x=>x.Enabled)){
                var id=note.Id;
                rules.Children.Add(RevisionCheck("RevisionMemory"+ruleNo++,"记忆 · "+note.Title,
                    draft.MemoryIds.Contains(id),v=>RevisionToggle(draft.MemoryIds,id,v)));
            }
            if(ruleNo>0){
                panel.Children.Add(Ui.T("本次共享 · 只包含已勾选条目",13,Ui.Ink,true).Space(0,12,0,4));
                panel.Children.Add(rules);
            }else panel.Children.Add(Ui.T("不附带黑板或项目记忆。",12,Ui.Muted).Space(0,12));
            return panel;
        }
        FrameworkElement RevisionFileRow(RevisionFile item,int index,Action update){
            var body=Ui.Col();
            var row=Ui.G("*,a,a,a,a");
            var choose=RevisionCheck("RevisionFile"+index,item.Path,item.Selected,v=>{item.Selected=v;update();});
            choose.IsEnabled=item.Current!=null;row.Put(choose.Space(0,0,12));
            if(item.Current==null){
                body.Children.Add(row);body.Children.Add(Ui.T(item.Blocked,12,Ui.Red,false,true));
                return body.Space(0,8);
            }
            var first=RevisionControl(Ui.Field(item.First>0?item.First.ToString():""),"RevisionFirst"+index,item.Path+" 起始行");
            var last=RevisionControl(Ui.Field(item.Last>0?item.Last.ToString():""),"RevisionLast"+index,item.Path+" 结束行");
            foreach(var field in new[]{first,last}){field.Width=74;field.MinHeight=30;field.Padding=Ui.M(8,4,8,4);field.MaxLength=8;}
            row.Put(Ui.T("第",12,Ui.Muted).Space(0,0,8),1);row.Put(first,2);row.Put(Ui.T("至",12,Ui.Muted).Space(8,0,8),3);
            row.Put(Ui.Row(last,Ui.T("行  /  "+item.Current.LineCount,12,Ui.Muted).Space(6)),4);
            body.Children.Add(row);
            if(item.Note!="")body.Children.Add(Ui.T(item.Note,12,Amber,true,true).Space(0,4));
            if(item.Comparison!=null){
                string diff=String.Join("\n",item.Comparison.Rows.Select(r=>(r.Old==0?"":r.Old.ToString()).PadLeft(5)+" "+
                    (r.New==0?"":r.New.ToString()).PadLeft(5)+"  "+r.Op+"  "+r.Text));
                if(diff=="")diff="未发现可见的逐行差异，编码、换行或版本标识可能已变化。";
                if(item.Comparison.Clipped)diff+="\n… 两版差异过长，本地仅显示部分行，请在下方查看当前文件。";
                body.Children.Add(Ui.T("仅本机对照　− 被审版本　+ 当前工作区",12,Ui.Blue,true).Space(0,8,0,4));
                body.Children.Add(RevisionText(diff,"RevisionComparison"+index,"被审版与当前工作区差异",150,true));
            }
            var code=RevisionText("","RevisionLocalCode"+index,item.Path+" 当前文件",180,true);
            var pageText=Ui.T("",12,Ui.Muted);var prev=Ui.Btn("上一页",null,Ui.Light,Ui.Blue).Padded(8,4);
            var next=Ui.Btn("下一页",null,Ui.Light,Ui.Blue).Padded(8,4);
            var lines=item.Current.Text.Replace("\r\n","\n").Split('\n');
            int page=Math.Max(0,item.First-1)/100;
            Action paint=()=>{
                int start=page*100;
                code.Text=String.Join("\n",lines.Skip(start).Take(100).Select((line,n)=>
                    (start+n+1>=item.First&&start+n+1<=item.Last?"› ":"  ")+(start+n+1).ToString().PadLeft(5)+"   "+line));
                code.ScrollToHome();
                pageText.Text=(start+1)+"–"+Math.Min(start+100,lines.Length)+"  /  "+lines.Length+" 行";
                prev.IsEnabled=page>0;next.IsEnabled=start+100<lines.Length;
            };
            prev.Click+=(s,e)=>{page--;paint();};next.Click+=(s,e)=>{page++;paint();};
            first.TextChanged+=(s,e)=>{Int32.TryParse(first.Text,out item.First);page=Math.Max(0,Math.Min(lines.Length,item.First)-1)/100;paint();update();};
            last.TextChanged+=(s,e)=>{Int32.TryParse(last.Text,out item.Last);paint();update();};
            paint();
            var view=Ui.Col(code,Ui.Row(prev,pageText.Space(10,0,10),next).Space(0,6));
            body.Children.Add(RevisionFold("当前文件 · › 标明所选行",view,item.Reselect));
            return Ui.Box(body,"",6,Ui.M(10,8,10,6),Ui.Line).Space(0,8);
        }
        FrameworkElement RevisionDelivery(RevisionPreview view){
            var draft=view.Draft;
            var box=Ui.Col(Ui.T("核对本次修订",17,Ui.Ink,true),
                Ui.T(view.Budget,13,Ui.Blue,true,true).Space(0,6),
                Ui.T("主笔先拟改，复核者会收到相同材料和新提议。费用估算尚未包含新提议，实际调用前仍逐笔检查预算。",12,Ui.Muted,false,true).Space(0,6));
            for(int n=0;n<view.Agents.Count;n++){
                var a=view.Agents[n];string role=n==0?"主笔":a.FinalApprover?"终审":"复核";
                box.Children.Add(RevisionFold(role+" · "+a.Name+"  /  "+a.Provider+"  /  "+(a.Model==""?"默认模型":a.Model),
                    RevisionText(view.Systems[n],"RevisionSystem"+n,a.Name+" 角色与系统指令",130)).Space(0,4));
            }
            box.Children.Add(Ui.HRule().Space(0,12,0,12));
            box.Children.Add(Ui.T("将发送的当前文件选区",15,Ui.Ink,true));
            int i=0;
            foreach(var file in view.Files){
                box.Children.Add(Ui.T(file.Path+" · 第 "+file.First+"–"+file.Last+" 行",13,Ui.Blue,true,true).Space(0,8,0,4));
                box.Children.Add(RevisionText(file.Text,"RevisionSelected"+i++,file.Path+" 发送内容",160,true));
            }
            var omitted=draft.Files.Where(f=>!f.Selected).Select(f=>f.Path).ToList();
            if(omitted.Count>0)box.Children.Add(Ui.T("本批不附上  "+String.Join("、",omitted),12,Amber,false,true).Space(0,8));
            if(draft.Parent!=null){
                var previous=Ui.Col();int count=0;
                foreach(var part in draft.Parent.Proposal.Parts()){
                    var edits=Controller.SelectedPriorEdits(part,view.Files).ToList();
                    if(edits.Count==0)continue;
                    previous.Children.Add(Ui.T(part.File,12,Ui.Muted,true,true).Space(0,4));
                    foreach(var edit in edits){
                        string before="−  "+edit.Before.Replace("\r\n","\n").Replace("\n","\n−  ");
                        string after="+  "+edit.After.Replace("\r\n","\n").Replace("\n","\n+  ");
                        var minus=RevisionText(before,"RevisionOld"+count,"上一版替换前",110,true);
                        var plus=RevisionText(after,"RevisionNew"+count,"上一版拟改后",110,true);
                        minus.Background=Ui.B(Ui.Removed);minus.Foreground=Ui.B(Ui.Ink);
                        plus.Background=Ui.B(Ui.Added);plus.Foreground=Ui.B(Ui.Ink);
                        previous.Children.Add(minus.Space(0,4));previous.Children.Add(plus);count++;
                    }
                }
                if(count>0)box.Children.Add(RevisionFold("带入上一版差异 · "+count+" 处替换",previous,true).Space(0,8));
                else box.Children.Add(Ui.T("当前选区未包含上版替换的完整原文，不附带上版代码。",12,Amber,false,true).Space(0,8));
            }
            box.Children.Add(Ui.T("共 "+view.Request.ChangeScope.OpinionIds.Count+" 条意见、"+draft.BoardIds.Count+" 条黑板、"+
                draft.MemoryIds.Count+" 条记忆。不会附加聊天历史、原草稿或引用。",13,Ui.Muted,false,true).Space(0,12));
            int opinionNo=0;
            foreach(var opinion in draft.Opinions.Where(o=>o.Selected)){
                bool outside=opinion.Path!=null&&omitted.Contains(opinion.Path);
                box.Children.Add(Ui.T(opinion.Label+(outside?" · 只发送意见，不含文件附件":""),13,outside?Amber:Ui.Ink,true,true).Space(0,8,0,4));
                box.Children.Add(RevisionText(opinion.Text,"RevisionFeedback"+opinionNo++,opinion.Label+" 选中意见",130));
            }
            box.Children.Add(RevisionFold("完整发送材料 · "+view.Payload.Length.ToString("N0")+" 字",
                RevisionText(view.Payload,"RevisionPayload","主笔实际发送材料",220)));
            box.Children.Add(Ui.T("确认后将调用上述助手。只有你在新版差异中再次确认才会写入。",12,Ui.Blue,true,true).Space(0,10));
            return box;
        }
    }
}
