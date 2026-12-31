using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace PairDesk {
    public partial class MainWindow {
        FrameworkElement RoleControls(Sheet d,Agent data,TextBox name,TextBox instruction,CheckBox propose,CheckBox modify,CheckBox review,CheckBox final){
            var row=Ui.G("*,a,a,a");
            var choice=Ui.Options(new[]{"选择角色模板"});choice.Name="RoleTemplates";
            var desc=Ui.T("只填入角色指令与权限。连接、模型和密钥保持原样。",12,Ui.Muted,false,true);
            row.Put(choice);
            RoleTemplate selected=null;
            var apply=Ui.Btn("应用模板",()=>{
                if(selected==null)return;
                var preview=selected.Apply(data);
                if(String.IsNullOrWhiteSpace(name.Text))name.Text=UniqueName(selected.Title);
                instruction.Text=preview.Role;
                propose.IsChecked=preview.CanPropose;modify.IsChecked=preview.CanModify;
                review.IsChecked=preview.CanReview;final.IsChecked=preview.FinalApprover;
                desc.Text="已填入「"+selected.Title+"」 · "+preview.PermSummary()+"。保存助手后生效。";
            },Ui.Light,Ui.Blue);
            row.Put(apply.Space(7),1);
            var remove=Ui.Icon("\uE74D","删除自定义模板",null,Ui.Red,13);
            Action<string> refresh=title=>{
                choice.ItemsSource=new[]{"选择角色模板"}.Concat(RoleLibrary.BuiltIn.Concat(C.Settings.Templates).Select(t=>t.Title)).ToArray();
                choice.SelectedItem=title;
            };
            choice.SelectionChanged+=(s,e)=>{
                selected=RoleLibrary.BuiltIn.Concat(C.Settings.Templates).FirstOrDefault(t=>t.Title==(choice.SelectedItem as string));
                apply.IsEnabled=selected!=null;
                remove.IsEnabled=selected!=null&&C.Settings.Templates.Contains(selected);
                desc.Text=selected==null?"只填入角色指令与权限。连接、模型和密钥保持原样。":
                    selected.Apply(data).PermSummary()+"  ·  "+selected.Instruction;
            };
            refresh("选择角色模板");
            row.Put(Ui.Btn("存为模板",()=>{
                var sheet=new Sheet(d,"保存自定义角色",460,310);
                var title=Ui.Field();title.MaxLength=32;
                sheet.Field("模板名",title,"仅保存当前指令和权限，不保存模型、连接和凭据。");
                sheet.AddAction("取消",sheet.Close);
                sheet.AddAction("保存模板",()=>{
                    try{
                        var edited=new Agent{Role=instruction.Text,CanPropose=propose.IsChecked==true,CanModify=modify.IsChecked==true,
                            CanReview=review.IsChecked==true,FinalApprover=final.IsChecked==true};
                        var template=C.SaveTemplate(title.Text,edited);
                        refresh(template.Title);sheet.Close();
                    }catch(Exception ex){sheet.Fail(Util.Message(ex));}
                },true);sheet.ShowDialog();
            },Ui.Surface,Ui.Blue).Space(5),2);
            remove.Click+=(s,e)=>{
                if(selected!=null&&MessageBox.Show(d,"删除「"+selected.Title+"」模板？已经创建的助手不会变化。","删除模板",MessageBoxButton.YesNo,MessageBoxImage.Question)==MessageBoxResult.Yes){
                    C.RemoveTemplate(selected);refresh("选择角色模板");
                }
            };
            row.Put(remove.Space(4),3);
            return Ui.Box(Ui.Col(row,desc.Space(2,7)),Ui.Surface,10,Ui.M(10,10,10,9));
        }

        internal void SearchProject(){
            if(!LoadedProject||Switching)return;
            if(C.Project.Personal){Notify("请先选择项目文件夹。");WorkspaceChooser();return;}
            var d=new Sheet(this,"项目知识库",780,730);
            var query=Ui.Field();query.Name="KnowledgeQuery";query.MaxLength=150;
            var scope=Ui.Options(new[]{"全部文件","仅代码与配置","仅文档"});
            var search=Ui.Btn("搜索",null,Ui.Accent,Ui.White).Padded(19,7);
            var top=Ui.G("*,10,150,10,a");
            top.Put(Ui.Placeholder(query,"输入符号、文件名或多组关键词，例如  库存 报价"));
            top.Put(scope,2);top.Put(search,4);
            d.Body.Children.Add(top);
            var status=Ui.T("本机索引包含 "+C.Project.Index.Count+" 份文件。空格分隔多个关键词，最多使用 10 个。",12,Ui.Muted,false,true);
            d.Body.Children.Add(status.Space(0,10,0,12));
            var results=Ui.Col();d.Body.Children.Add(results);
            var privacy=Ui.T("检索不会调用模型。可先查看原文、调整选区，附到输入框后由你决定是否发送。",12,Ui.Green,false,true);
            d.Body.Children.Add(privacy.Space(0,10));
            CancellationTokenSource work=null;
            Action cancel=()=>{if(work!=null)work.Cancel();};
            d.Closed+=(s,e)=>cancel();
            Func<Task> run=async()=>{
                cancel();
                var current=work=new CancellationTokenSource();
                try{
                    var text=query.Text.Trim();int type=scope.SelectedIndex;
                    results.Children.Clear();d.Status.Text="";
                    if(text==""){status.Text="请输入至少一个关键词。";return;}
                    status.Text="正在搜索本机文件…";
                    var sources=C.Project.Index.Values.ToArray();
                    var found=await Task.Run(()=>Knowledge.Find(sources,text,type,current.Token));
                    if(current.IsCancellationRequested||!d.IsVisible)return;
                    status.Text=found.Count==0?"没有匹配项，试试更短的词或切换范围。":
                        "找到 "+found.Select(h=>h.Path).Distinct().Count()+" 份文件，显示 "+found.Count+" 处匹配  ·  每份最多 4 处";
                    foreach(var hit in found){
                        var head=Ui.G("*,a");head.Put(Ui.T(hit.Path,13,Ui.Blue,true,true).Space(0,0,10));head.Put(Ui.T("第 "+hit.Line+" 行",12,Ui.Muted),1);
                        var action=Ui.G("*,a,a");action.Put(Ui.T("选区 "+hit.First+"–"+hit.Last+" 行",12,Ui.Muted));
                        action.Put(Ui.Btn("查看原文",()=>{d.Close();FileDialog(hit.Path,hit);},"",Ui.Blue),1);
                        var use=Ui.Btn("附上片段",()=>{
                    try{C.AttachHit(hit);d.Close();if(!ChatVisible)SwitchRoom(C.Active.Id);DrawComposer();Input.Focus();Notify("已添加所选片段，尚未发送。");}
                            catch(Exception ex){d.Fail(Util.Message(ex));}
                        },Ui.Light,Ui.Blue);
                        use.IsEnabled=!C.Busy;action.Put(use.Space(5),2);
                        var excerpt=Ui.T(hit.Snippet,13,Ui.Ink,false,true).Space(0,7,0,7);
                        results.Children.Add(Ui.Box(Ui.Col(head,excerpt,action),Ui.White,10,Ui.M(14,10,14,10),Ui.Line).Space(0,0,0,9));
                    }
                }catch(OperationCanceledException){}
                catch(Exception ex){if(d.IsVisible)d.Fail(Util.Message(ex));}
                finally{if(current==work)work=null;current.Dispose();}
            };
            search.Click+=async(s,e)=>await run();
            query.KeyDown+=async(s,e)=>{if(e.Key==Key.Enter){e.Handled=true;await run();}};
            query.TextChanged+=(s,e)=>{cancel();results.Children.Clear();status.Text="按 Enter 搜索，结果仅在本机显示。";};
            scope.SelectionChanged+=async(s,e)=>{if(query.Text.Length>0)await run();};
            var rescan=d.AddAction("刷新索引",null);
            rescan.Click+=async(s,e)=>{rescan.IsEnabled=false;try{await C.Refresh(true);if(d.IsVisible)await run();}catch(Exception ex){d.Fail(Util.Message(ex));}finally{rescan.IsEnabled=true;}};
            d.AddAction("关闭",d.Close);d.Loaded+=(s,e)=>query.Focus();d.ShowDialog();
        }
    }
}
