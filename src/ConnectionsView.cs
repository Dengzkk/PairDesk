using System;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;

namespace PairDesk {
    public partial class MainWindow {
        void Connections(string reason=""){
            if(C.AnyBusy){Notify("有任务正在运行，请等结束后再改连接。");return;}
            var d=new Sheet(this,"连接 AI",Math.Min(642,ActualWidth-36),Math.Min(712,ActualHeight-36));
            var stop=new CancellationTokenSource();
            d.Closed+=(s,e)=>stop.Cancel();
            if(reason!="")d.Body.Children.Add(Ui.T(reason,14,Ui.Ink,true,true).Space(0,0,0,15));
            var only=C.Settings.Agents.Where(C.ProjectConnected).ToList();
            if(LoadedProject&&!C.Project.Personal&&!String.IsNullOrEmpty(C.State.IndependentReview)){
                var disable=DeskLink("DisableIndependent","停用本项目的同模型独立复核",()=>{C.SetIndependentReview("",false);d.Close();});
                d.Body.Children.Add(disable.Space(0,0,0,12));
            }else if(LoadedProject&&!C.Project.Personal&&only.Count==1&&only[0].CanModify&&only[0].CanReview&&!only[0].FinalApprover){
                var source=only[0];
                var option=Ui.Col(Ui.T("同模型独立复核",14,Ui.Ink,true),
                    Ui.T("仅在本项目中用 "+source.Name+" 再发一次独立的复核请求。两次判断可能相似，会额外占用额度。不会增加终审权限。",13,Ui.Muted,false,true).Space(0,6,0,10));
                var enable=DeskButton("EnableIndependent","启用独立复核",()=>{C.SetIndependentReview(source.Id,true);d.Close();});
                enable.HorizontalAlignment=HorizontalAlignment.Left;option.Children.Add(enable);
                d.Body.Children.Add(Ui.Box(option,Ui.Surface,8,new Thickness(14)).Space(0,0,0,16));
            }
            d.Body.Children.Add(Ui.T("本机客户端",16,Ui.Ink,true));
            d.Body.Children.Add(Ui.T("只检查本机登录状态，不导入凭据，不发送项目材料。使用模型可能消耗订阅或 API 额度。",13,Ui.Muted,false,true).Space(0,6,0,12));
            foreach(string provider in new[]{"Codex CLI","Claude Code"}){
                var agent=C.Settings.Agents.FirstOrDefault(a=>a.Provider==provider&&a.Enabled&&C.Settings.LinkedClients.Contains(a.Id));
                var label=Ui.T("正在查找…",12.5,Ui.Muted,false,true);
                var row=Ui.G("*,a,a");row.Put(Ui.Col(Ui.T(provider,14,Ui.Ink,true),label.Space(0,4)).Space(0,0,12));
                if(agent!=null)row.Put(DeskLink("UnlinkClient","断开",()=>{C.UnlinkClient(agent);d.Close();Notify("已解除关联，本机客户端仍保持原登录。");}),1);
                var use=row.Put(DeskButton(provider=="Codex CLI"?"UseCodex":"UseClaude",agent==null?"使用已有登录":"重新检查",null),2);
                use.IsEnabled=false;
                d.Loaded+=async(s,e)=>{
                    var exe=await System.Threading.Tasks.Task.Run(()=>Clients.Locate(provider));
                    if(!d.IsVisible)return;
                    label.Text=exe==null?"未安装或未找到":agent==null?"已发现 · 尚未检查登录":"已关联 · 登录状态待复查";
                    use.IsEnabled=exe!=null;
                    if(exe==null)use.ToolTip="请安装并在官方客户端登录，或使用下方 API。";
                };
                use.Click+=async(s,e)=>{
                    if(!use.IsEnabled)return;
                    use.IsEnabled=false;label.Text="正在检查登录…";
                    try{
                        string result=await ClientLogin.Check(provider,stop.Token);
                        if(!d.IsVisible)return;
                        if(result=="已连接"){
                            var linked=C.LinkClient(provider,result);d.Close();
                            Notify("已连接 "+provider+"，将使用"+(linked.Model==""?"客户端默认型号":"已选型号 "+linked.Model)+"。");return;
                        }
                        label.Text=(result=="待登录"&&agent!=null?"需要重新授权":result)+" · 请在客户端登录后重试";
                        if(result=="待登录"&&agent!=null)C.UnlinkClient(agent);
                    }catch(OperationCanceledException){}
                    catch(Exception ex){if(d.IsVisible)label.Text=Util.Message(ex);}
                    finally{use.IsEnabled=true;}
                };
                d.Body.Children.Add(row.Space(0,8,0,12));
            }
            d.Body.Children.Add(Ui.HRule().Space(0,6,0,16));
            d.Body.Children.Add(Ui.T("使用 API",16,Ui.Ink,true).Space(0,0,0,12));
            var types=Agent.Kinds.Where(p=>p!="Codex CLI"&&p!="Claude Code").ToArray();
            var type=Named(Ui.Options(types),"QuickProvider","服务商");
            type.Height=38;
            var password=Named(new PasswordBox{MaxLength=4095,Height=38,Padding=Ui.M(10,5,10,5)},"QuickKey","API 密钥");
            var endpoint=Named(Ui.Field(),"QuickAddress","服务地址");
            var model=Named(Ui.Field(),"QuickModel","模型型号");
            var address=Ui.T("",12,Ui.Muted,false,true);
            var remember=new CheckBox{Content="用当前 Windows 账户加密保存密钥"};
            var advanced=Ui.Col(Ui.T("服务地址",13,Ui.Ink,true),endpoint.Space(0,5,0,12),Ui.T("模型型号",13,Ui.Ink,true));
            var choose=DeskButton("QuickPickModel","选择型号",null);
            var options=Ui.G("*,a");options.Put(model.Space(0,0,8));options.Put(choose,1);
            advanced.Children.Add(options.Space(0,5,0,12));advanced.Children.Add(remember);
            var expand=Named(new Expander{Header="高级设置",Foreground=Ui.B(Ui.Ink),Content=advanced.Space(0,12)},"QuickAdvanced","高级设置");
            Action reset=()=>{
                password.Clear();string provider=types[type.SelectedIndex];
                endpoint.Text=Agent.DefaultUrl(provider);endpoint.IsReadOnly=provider=="DeepSeek";
                model.Text=provider=="DeepSeek"?"deepseek-flash":"";
                address.Text="服务地址    "+endpoint.Text+(model.Text!=""?"   ·   "+model.Text:"");
            };
            type.SelectionChanged+=(s,e)=>reset();
            endpoint.TextChanged+=(s,e)=>{password.Clear();model.Clear();address.Text="服务地址    "+endpoint.Text;};
            model.TextChanged+=(s,e)=>address.Text="服务地址    "+endpoint.Text+(model.Text!=""?"   ·   "+model.Text:"");reset();
            Func<Agent> draft=()=>new Agent{Provider=types[type.SelectedIndex],Name="API",Endpoint=endpoint.Text.Trim().TrimEnd('/'),Model=model.Text.Trim()};
            Action pick=()=>{
                var candidate=draft();
                ChooseModelDialog(d,new System.Collections.Generic.List<Agent>{candidate},candidate,id=>model.Text=id,()=>password.Password);
            };
            choose.Click+=(s,e)=>{try{pick();}catch(Exception ex){d.Fail(Util.Message(ex));}};
            var api=Ui.G("1*,12,1.3*");
            api.Put(Ui.Col(Ui.T("服务商",13,Ui.Ink,true),type.Space(0,6)));
            api.Put(Ui.Col(Ui.T("API 密钥",13,Ui.Ink,true),password.Space(0,6)),2);
            d.Body.Children.Add(api);d.Body.Children.Add(address.Space(0,7,0,6));
            d.Body.Children.Add(Ui.T("默认仅本次会话使用。保存不会发出试问。",12.5,Ui.Muted,false,true).Space(0,0,0,10));
            d.Body.Children.Add(expand);
            var configured=C.Settings.Agents.Where(a=>!a.Cli&&a.Enabled&&a.Configured()).ToList();
            if(configured.Count>0){
                d.Body.Children.Add(Ui.HRule().Space(0,14,0,14));
                d.Body.Children.Add(Ui.T("已配置的 API",14,Ui.Ink,true));
                foreach(var agent in configured){
                    var row=Ui.G("*,a,a");
                    row.Put(Ui.T(agent.Name+"  ·  "+agent.Model,13,Ui.Ink,false,true));
                    row.Put(DeskLink("EditConnection","编辑",()=>{d.Close();EditAgent(agent);}),1);
                    row.Put(DeskLink("DisableConnection","停用",()=>{C.UnlinkClient(agent);d.Close();}),2);
                    d.Body.Children.Add(row.Space(0,5));
                }
            }
            d.Closed+=(s,e)=>password.Clear();
            d.AddAction("角色与单价",()=>{d.Close();ManageAgents();});
            d.AddAction("取消",d.Close);
            Named(d.AddAction("保存 API",()=>{
                try{
                    if(model.Text.Trim()==""){expand.IsExpanded=true;pick();if(model.Text.Trim()=="")return;}
                    var agent=C.SaveQuickConnection(draft(),password.Password,remember.IsChecked==true);
                    d.Close();Notify("已配置 "+agent.Name+"。尚未发送请求验证可用性。");
                }catch(Exception ex){d.Fail(Util.Message(ex));}
            },true),"QuickSave","保存 API");
            d.ShowDialog();
        }
    }
}
