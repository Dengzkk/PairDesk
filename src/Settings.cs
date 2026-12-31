using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using System.Threading;
using System.Threading.Tasks;

namespace PairDesk {
    public partial class MainWindow {
        internal void GroupDialog(Room room) {
            if(room!=null)C.EnsureFree();if(!LoadedProject)return;
            var dialog=new Sheet(this,room==null?"新建群聊":"群聊设置",560,665);
            var name=Ui.Field(room==null?"":room.Title);name.MaxLength=38;
            dialog.Field("群聊名称",Ui.Placeholder(name,"例如  下一版交易界面"));
            var order=room==null?C.Enabled().Where(a=>a.Configured()).Take(8).Select(a=>a.Id).ToList():C.Members(room).Select(a=>a.Id).ToList();
            var top=Ui.G("*,a");top.Put(Ui.T("参与成员与发言顺序",13,Ui.Ink,true));
            top.Put(Ui.LabelBtn("\uE710","添加助手",()=>{dialog.Close();EditAgent(null);},"",Ui.Blue),1);
            dialog.Body.Children.Add(top);
            dialog.Body.Children.Add(Ui.T("可选择 1–8 位助手。协作修改按「角色权限」分工：有改码权的拟改、有复核权的审查。终审确认人必须全部通过才能写入。",12,Ui.Muted,false,true).Space(0,3,0,10));
            var list=Ui.Col();dialog.Body.Children.Add(list);
            Action draw=null;
            draw=()=>{
                list.Children.Clear();
                var all=C.Settings.Agents.OrderBy(a=>order.Contains(a.Id)?order.IndexOf(a.Id):100).ToList();
                foreach(var a in all){
                    int idx=order.IndexOf(a.Id);
                    var row=Ui.G("a,a,*,a,a,a");
                    var enabled=new CheckBox{IsChecked=idx>=0,VerticalAlignment=VerticalAlignment.Center,IsEnabled=a.Enabled,ToolTip=a.Enabled?"加入此群":"请先到助手设置启用"};
                    enabled.Click+=(s,e)=>{
                        if(enabled.IsChecked==true){if(order.Count>=8){enabled.IsChecked=false;dialog.Fail("每组最多 8 位助手。");return;}order.Add(a.Id);}
                        else order.Remove(a.Id);draw();
                    };
                    row.Put(enabled.Space(0,0,13));
                    row.Put(Ui.Avatar(a.Name,a.Color,34),1);
                    row.Put(Ui.Col(Ui.T(a.Name,14,Ui.Ink,true),Ui.T(a.Provider+(!a.Enabled?" · 尚未启用":!a.Configured()?" · 待配置":""),11.5,Ui.Muted).Space(0,2)).Space(11),2);
                    if(idx>=0){
                        row.Put(Ui.T((idx+1).ToString(),12,Ui.Blue,true).Space(10,0,5),3);
                        var up=Ui.Icon("\uE74A","提前发言",()=>{order.RemoveAt(idx);order.Insert(idx-1,a.Id);draw();},Ui.Muted,13);
                        var down=Ui.Icon("\uE74B","稍后发言",()=>{order.RemoveAt(idx);order.Insert(idx+1,a.Id);draw();},Ui.Muted,13);
                        up.IsEnabled=idx>0;down.IsEnabled=idx<order.Count-1;
                        row.Put(up,4);row.Put(down,5);
                    }else if(!a.Enabled||!a.Configured())row.Put(Ui.Btn("配置",()=>{dialog.Close();EditAgent(a);},Ui.Light,Ui.Blue),5);
                    list.Children.Add(Ui.Box(row,idx>=0?Ui.Surface:Ui.White,10,Ui.M(13,11,12,11),idx>=0?Ui.Line:Ui.Line).Space(0,0,0,8));
                }
            };draw();
            dialog.AddAction("取消",dialog.Close);
            Action save=()=>{
                try {
                    if(room!=null)C.EnsureFree();
                    string n=name.Text.Trim();
                    Util.Require(n.Length>0&&n.Length<=38,"请填写群名。");Util.CheckShare(n);
                    Util.Require(order.Count>0&&order.Count<=8,"至少选择一位已启用的助手。");
                    if(room==null){RememberDraft();C.NewRoom(n,order);SelectPage("chat");UpdatingDraft=true;Input.Clear();UpdatingDraft=false;PageLimit=65;}
                    else{room.Title=n;room.Members=order;C.Save();}
                    dialog.Close();RefreshAll(true);Input.Focus();
                }catch(Exception ex){dialog.Fail(Util.Message(ex));}
            };
            dialog.AddAction(room==null?"创建群聊":"保存群设置",save,true);
            dialog.Loaded+=(s,e)=>{name.Focus();name.SelectAll();};dialog.ShowDialog();
        }
        internal void ManageAgents(){
            C.EnsureIdle();
            var d=new Sheet(this,"管理助手",600,640);
            d.Body.Children.Add(Ui.T("每位助手拥有独立的角色、模型和连接设置。使用同一模型也可以创建不同分工的成员。",13,Ui.Muted,false,true).Space(0,0,0,15));
            foreach(var a in C.Settings.Agents){
                var row=Ui.G("a,*,a");
                row.Put(Ui.Avatar(a.Name,a.Color,39));
                var caption=Ui.Row(Ui.T(a.Name,14,Ui.Ink,true),Ui.T(a.Enabled?"已启用":"未启用",11.5,a.Enabled?Ui.Green:Ui.Faint).Space(10));
                var text=Ui.Col(caption,Ui.T(a.Provider+"  ·  "+(a.Model==""?"默认模型":a.Model)+"  ·  "+a.PermSummary(),12,Ui.Muted).Space(0,3));
                row.Put(text.Space(12,0,7),1);
                row.Put(Ui.Glyph("\uE76C",14,Ui.Muted),2);
                var btn=Ui.Btn(row,()=>{d.Close();EditAgent(a);},Ui.White,Ui.Ink,Ui.Line).Padded(14,13);
                btn.HorizontalContentAlignment=HorizontalAlignment.Stretch;
                var slot=Ui.G("*,a,a");slot.Put(btn);
                var choose=Named(Ui.Btn("换型号",()=>{d.Close();PickAgentModel(a);},Ui.Light,Ui.Blue).Padded(9,6),"ManageAgentModel","选择 "+a.Name+" 的模型型号");
                choose.Tag=a.Id;choose.VerticalAlignment=VerticalAlignment.Center;slot.Put(choose.Space(8),1);
                if(!a.Cli&&a.HasKey)slot.Put(Ui.Icon("\uE8C8","复制同一连接并新建角色",()=>{d.Close();EditAgent(null,a);},Ui.Blue).Space(7),2);
                d.Body.Children.Add(slot.Space(0,0,0,9));
            }
            d.AddAction("关闭",d.Close);
            d.AddAction("添加 API 助手",()=>{d.Close();EditAgent(null);},true);d.ShowDialog();
        }
        internal void EditAgent(Agent existing,Agent source=null){
            C.EnsureIdle();
            bool create=existing==null;
            Agent data=create?new Agent{Provider="DeepSeek",Model="deepseek-flash",Endpoint=Agent.DefaultUrl("DeepSeek"),Color=Agent.Colors[C.Settings.Agents.Count%Agent.Colors.Length]}:existing.Copy();
            if(source!=null){
                data.Name=UniqueName(source.Name.Length>17?source.Name.Substring(0,17):source.Name);
                data.Model=source.Model;data.Provider=source.Provider;data.Endpoint=source.Endpoint;
                data.Role="请独立复核上一位成员的结论，先寻找反例，再给出可验证的建议。";
            }
            Agent keyOwner=existing??source;
            var d=new Sheet(this,source!=null?"复制连接 · 新建独立角色":create?"添加 API 助手":"设置助手 · "+existing.Name,620,807);
            var name=Ui.Field(data.Name);name.MaxLength=22;name.Name="AgentName";
            var provider=Ui.Options(Agent.Kinds,Array.IndexOf(Agent.Kinds,data.Provider));provider.Name="Provider";
            var model=Named(Ui.Field(data.Model),"ModelId","模型型号或自定义模型 ID");model.MaxLength=160;
            var url=Ui.Field(data.Endpoint);url.Name="ServiceUri";
            var password=new PasswordBox{MinHeight=36,MaxLength=4095,Name="Credential"};
            var saveKey=new CheckBox{IsChecked=source==null&&!String.IsNullOrEmpty(data.Vault),Content="在此电脑记住密钥，使用当前 Windows 账户加密"};
            var role=Ui.Field(data.Role,true);role.Height=78;role.MaxLength=1800;role.Name="Role";
            var group=new CheckBox{IsChecked=LoadedProject&&(ChatVisible?(create||C.Active.Members.Contains(data.Id)||!data.Enabled):C.Active.Members.Contains(data.Id)),IsEnabled=LoadedProject&&ChatVisible,Content="加入当前群聊",Visibility=ChatVisible?Visibility.Visible:Visibility.Collapsed};
            var enabled=new CheckBox{IsChecked=create||data.Enabled||!data.HasKey&&!data.Cli,Content="启用助手"};
            var top=Ui.G("1*,12,1*");
            top.Put(Ui.Col(Ui.T("显示名称",13,Ui.Ink,true).Space(0,0,0,6),Ui.Placeholder(name,"例如  产品评审")));
            top.Put(Ui.Col(Ui.T("接入方式",13,Ui.Ink,true).Space(0,0,0,6),provider),2);
            d.Body.Children.Add(top.Space(0,0,0,13));
            var endpoint=Ui.Col(Ui.T("API 地址",13,Ui.Ink,true).Space(0,0,0,6),Ui.Placeholder(url,"https://…/v1"));
            var urlHint=Ui.T("",11.5,Ui.Muted,false,true).Space(0,4);
            endpoint.Children.Add(urlHint);d.Body.Children.Add(endpoint.Space(0,0,0,12));
            var modelTitle=Ui.T("模型型号",13,Ui.Ink,true);
            var modelHint=Ui.T("",11.5,Ui.Muted,false,true);
            var chooseModel=Named(Ui.LabelBtn("\uE70D","选择型号",null,Ui.Light,Ui.Blue).Padded(12,8),"PickAgentModel","选择型号");
            var modelRow=Ui.G("*,a");modelRow.Put(Ui.Placeholder(model,"也可手动输入模型 ID"));modelRow.Put(chooseModel.Space(8),1);
            d.Body.Children.Add(Ui.Col(modelTitle.Space(0,0,0,6),modelRow,modelHint.Space(0,4)).Space(0,0,0,12));
            var keyBlock=Ui.Col();
            var keyInfo=Ui.T("API 密钥",13,Ui.Ink,true);
            keyBlock.Children.Add(keyInfo.Space(0,0,0,6));
            keyBlock.Children.Add(password);keyBlock.Children.Add(saveKey.Space(0,8));
            var note=Ui.T("不勾选时只在内存中使用，关闭应用即失效。",11.5,Ui.Muted,false,true);
            keyBlock.Children.Add(note.Space(0,5));d.Body.Children.Add(keyBlock.Space(0,0,0,12));
            d.Field("角色指令",Ui.Placeholder(role,"希望这位助手关注什么？例如，只复核风险与边界条件。"));
            var permP=new CheckBox{Content="可提案（参与讨论、给方案）",IsChecked=data.CanPropose,Name="PermPropose"};
            var permM=new CheckBox{Content="可改码（协作修改、修复时担任拟改主笔）",IsChecked=data.CanModify,Name="PermModify"};
            var permR=new CheckBox{Content="可复核（审查别人的修改提议）",IsChecked=data.CanReview,Name="PermReview"};
            var permF=new CheckBox{Content="终审确认人（必须明确给出「结论：通过」才允许写入）",IsChecked=data.FinalApprover,Name="PermFinal"};
            permF.Checked+=(s,e)=>{permR.IsChecked=true;permM.IsChecked=false;};
            permR.Unchecked+=(s,e)=>permF.IsChecked=false;
            permM.Checked+=(s,e)=>permF.IsChecked=false;
            var roles=RoleControls(d,data,name,role,permP,permM,permR,permF);
            d.Body.Children.Insert(2,roles.Space(0,0,0,12));
            var permBox=Ui.Col(Ui.T("角色权限（至少勾选提案/改码/复核一项）",12,Ui.Muted,true).Space(0,0,0,6),permP,permM.Space(0,3),permR.Space(0,3),permF.Space(0,3));
            d.Body.Children.Add(permBox.Space(0,0,0,10));
            var stream=new CheckBox{IsChecked=data.AllowStreaming,Content="这个助手允许流式回复（需要全局开关与 API 支持）"};
            d.Body.Children.Add(stream.Space(0,0,0,12));
            var inputRate=Ui.Field(PriceText(data.InputPrice));inputRate.Name="InputPrice";
            var outputRate=Ui.Field(PriceText(data.OutputPrice));outputRate.Name="OutputPrice";
            var currency=Ui.Options(new[]{"人民币 CNY","美元 USD"},data.Currency=="USD"?1:0);
            var rates=Ui.G("*,10,*,10,*");
            rates.Put(Ui.Placeholder(inputRate,"输入单价"));rates.Put(Ui.Placeholder(outputRate,"输出单价"),2);rates.Put(currency,4);
            d.Field("每百万 tokens 的单价（选填）",rates,"从左到右是输入价、输出价和币种。留空不估价，缓存、折扣等以实际账单为准。");
            d.Body.Children.Add(Ui.Row(enabled,group.Space(25)).Space(0,0,0,10));
            var info=Ui.T("",12,Ui.Muted,false,true);
            d.Body.Children.Add(Ui.Box(info,Ui.Surface,8,Ui.M(11,9,11,9)));
            string prior=data.Provider;bool changedEndpoint=false;
            var connections=new Dictionary<string,Tuple<string,string>>();
            Func<Agent> currentTarget=()=>{
                var target=new Agent{Id=data.Id,Name=name.Text.Trim(),Model=model.Text.Trim(),Provider=provider.SelectedItem as string,Endpoint=url.Text.Trim().TrimEnd('/')};
                if(target.Cli)target.Endpoint="";
                if(ModelCatalog.SameTarget(keyOwner,target))target.ModelHistory=ModelCatalog.Remember(keyOwner,target);
                return target;
            };
            chooseModel.Click+=(s,e)=>{
                var agent=currentTarget();
                ChooseModelDialog(d,new List<Agent>{agent},agent,chosen=>model.Text=chosen,()=>{
                    if(password.Password.Length>0)return password.Password;
                    return ModelCatalog.SameTarget(keyOwner,agent)&&keyOwner.HasKey?keyOwner.Secret():"";
                });
            };
            bool switchingProvider=false;
            Action refreshRates=()=>{
                var target=currentTarget();
                var profile=ModelCatalog.SameTarget(existing,target)?ModelCatalog.Prices(existing,target.Model):null;
                inputRate.Text=profile==null?"":PriceText(profile.InputPrice);
                outputRate.Text=profile==null?"":PriceText(profile.OutputPrice);
                if(profile!=null)currency.SelectedIndex=profile.Currency=="USD"?1:0;
            };
            model.TextChanged+=(s,e)=>{if(!switchingProvider)refreshRates();};
            Action update=()=>{
                var current=provider.SelectedItem as string;
                if(current==null)return;
                if(current!=prior) {
                    connections[prior]=Tuple.Create(url.Text,model.Text);
                    prior=current;password.Clear();changedEndpoint=true;
                    Tuple<string,string> priorFields;
                    if(!connections.TryGetValue(current,out priorFields))
                        priorFields=Tuple.Create(Agent.DefaultUrl(current),current=="DeepSeek"?"deepseek-flash":"");
                    switchingProvider=true;
                    try{url.Text=priorFields.Item1;model.Text=priorFields.Item2;}
                    finally{switchingProvider=false;}
                    refreshRates();
                }
                bool cli=current=="Claude Code"||current=="Codex CLI";
                stream.IsEnabled=!cli;
                endpoint.Visibility=keyBlock.Visibility=cli?Visibility.Collapsed:Visibility.Visible;
                url.IsReadOnly=current=="DeepSeek";
                url.Background=Ui.B(url.IsReadOnly?Ui.Surface:Ui.White);
                modelTitle.Text=cli?"模型型号（可用客户端默认）":"模型型号";
                modelHint.Text=cli?"点击「选择型号」查看本机候选，也可手填。留空时不指定 --model。":
                    current=="火山方舟"?"可填模型 ID 或你的推理接入点 ID（ep- 开头）。":"填写密钥后可在「选择型号」里获取列表，也可直接填写服务商的模型 ID。";
                urlHint.Text=current=="DeepSeek"?"官方固定地址。兼容网关或 Coding 套餐请选择「OpenAI 兼容」或对应预设。":current=="Anthropic Messages"?"默认追加 /messages，使用 x-api-key。":
                    current=="OpenAI Responses"?"默认追加 /responses，使用 Bearer 认证。":(current=="OpenAI 兼容"||current.StartsWith("OpenAI"))?"默认追加 /chat/completions，使用 Bearer 认证。":
                    "已预填官方 OpenAI 兼容地址，可改填 Coding 套餐的专属地址，自动追加 /chat/completions。";
                keyInfo.Text=keyOwner!=null&&keyOwner.HasKey&&!changedEndpoint&&current==keyOwner.Provider?(source==null?"API 密钥（留空沿用）":"API 密钥（留空使用 "+source.Name+" 的同地址连接）"):"API 密钥";
                note.Text=changedEndpoint&&keyOwner!=null&&keyOwner.HasKey?"地址或接口已变更。原密钥不会转交给新地址，请重新填写。":"不勾选时只在内存中使用，关闭应用即失效。";
                info.Text=cli?"订阅套餐请走这条官方 CLI 路线：在你本机用 codex / claude 自己登录，这里直接调用，不读取或复制网页版 token。":
                    "填你自己的 API Key 或 Coding 套餐专属 Key。请勿粘贴网页版登录 token。保存不发请求；点「试发问候」会发一条短消息，可能消耗额度。";
            };
            provider.SelectionChanged+=(s,e)=>update();
            url.TextChanged+=(s,e)=>{if(password.Password.Length>0)password.Clear();changedEndpoint=keyOwner!=null&&(!String.Equals(url.Text.Trim().TrimEnd('/'),keyOwner.Endpoint,StringComparison.Ordinal)||(provider.SelectedItem as string)!=keyOwner.Provider);if(!switchingProvider)refreshRates();update();};
            update();
            Func<Agent> read=()=>{
                var a=data.Copy();a.Name=name.Text.Trim();a.Model=model.Text.Trim();a.Provider=provider.SelectedItem as string;
                a.InputPrice=ReadPrice(inputRate.Text);a.OutputPrice=ReadPrice(outputRate.Text);a.Currency=currency.SelectedIndex==1?"USD":"CNY";
                a.AllowStreaming=stream.IsChecked==true;
                a.Endpoint=a.Cli?"":url.Text.Trim().TrimEnd('/');a.Role=role.Text.Trim();a.Enabled=enabled.IsChecked==true;
                a.CanPropose=permP.IsChecked==true;a.CanModify=permM.IsChecked==true;a.CanReview=permR.IsChecked==true;a.FinalApprover=permF.IsChecked==true;
                Util.Require(a.CanPropose||a.CanModify||a.CanReview,"角色权限至少要勾选一项：提案、改码或复核。");
                if(a.Name=="")a.Name=UniqueName(a.Provider=="DeepSeek"?"DeepSeek":"助手");
                bool same=keyOwner!=null&&keyOwner.Provider==a.Provider&&keyOwner.Endpoint==a.Endpoint;
                string secret=password.Password;
                if(!a.Cli&&secret==""&&same&&keyOwner.HasKey)secret=keyOwner.Secret();
                a.SetKey(secret,saveKey.IsChecked==true);a.Validate(false);
                a.ModelHistory=ModelCatalog.Remember(keyOwner,a);
                Util.Require(!C.Settings.Agents.Any(x=>x.Id!=a.Id&&String.Equals(x.Name,a.Name,StringComparison.OrdinalIgnoreCase)),"已有同名助手，请换一个名称。");
                if(a.Enabled&&!a.Cli)Util.Require(a.HasKey||Clients.Address(a).IsLoopback,"请输入 API 密钥，或取消勾选「启用助手」后先保存配置。");
                return a;
            };
            if(!create){
                var remove=d.AddAction("移除助手",()=>{
                    if(MessageBox.Show(d,"移除 "+data.Name+" 的配置和本地密钥？各群历史发言会保留。","移除助手",MessageBoxButton.YesNo,MessageBoxImage.Question)!=MessageBoxResult.Yes)return;
                    C.Settings.Agents.Remove(existing);C.SaveSettings();
                    if(LoadedProject){foreach(var r in C.State.Rooms)r.Members.Remove(existing.Id);C.Save();RefreshAll(false);}
                    d.Close();
                });remove.Foreground=Ui.B(Ui.Red);
            }
            var testBtn=d.AddAction("试发问候",null);
            var testCancel=new CancellationTokenSource();
            d.Closed+=(s,e)=>{testCancel.Cancel();password.Clear();};
            testBtn.Click+=async(s,e)=>{
                try{
                    var temp=read();temp.Validate(true);
                    string dest=temp.Cli?temp.Provider:Clients.Address(temp).Host;
                    if(MessageBox.Show(d,"将向 "+dest+" 的 "+(temp.Model==""?"默认模型":temp.Model)+" 试发一条简短问候，可能消耗额度。继续吗？","测试连接",MessageBoxButton.YesNo,MessageBoxImage.Question)!=MessageBoxResult.Yes)return;
                    testBtn.IsEnabled=false;testBtn.Content="测试中…";d.Status.Foreground=Ui.B(Ui.Muted);d.Fail("等待模型服务回复…");
                    var answer=await C.TestConnection(temp,testCancel.Token);
                    d.Status.Foreground=Ui.B(Ui.Green);d.Fail("已收到 "+answer.Model+" 的回复 · "+Util.Compact(answer.Text,70));
                }catch(Exception ex){d.Status.Foreground=Ui.B(Ui.Red);d.Fail(Util.Message(ex));}
                finally{testBtn.IsEnabled=true;testBtn.Content="试发问候";}
            };
            d.AddAction("取消",d.Close);
            d.AddAction(create?"创建助手":"保存助手",()=>{
                try {
                    if(!testBtn.IsEnabled){d.Fail("请先等连接测试完成。");return;}
                    C.EnsureIdle();
                    var a=read();
                    if(LoadedProject&&group.IsChecked==true&&a.Enabled&&!C.Active.Members.Contains(a.Id))Util.Require(C.Active.Members.Count<8,"当前群已有 8 个成员名额，请先在群设置中调整。");
                    int oldIndex=create?-1:C.Settings.Agents.IndexOf(existing);
                    if(create)C.Settings.Agents.Add(a);else C.Settings.Agents[oldIndex]=a;
                    try{C.SaveSettings();}catch{if(create)C.Settings.Agents.Remove(a);else C.Settings.Agents[oldIndex]=existing;throw;}
                    if(LoadedProject){
                        if(ChatVisible){
                            if(group.IsChecked==true&&a.Enabled){if(!C.Active.Members.Contains(a.Id))C.Active.Members.Add(a.Id);}
                            else C.Active.Members.Remove(a.Id);
                        }
                        C.Save();RefreshAll(false);
                    }
                    d.Close();Notify("已保存 "+a.Name+"。");
                }catch(Exception ex){d.Status.Foreground=Ui.B(Ui.Red);d.Fail(Util.Message(ex));}
            },true);
            d.Loaded+=(s,e)=>{if(create)name.Focus();else if(!data.Cli&&!data.HasKey)password.Focus();else name.Focus();};
            d.ShowDialog();
        }
        string UniqueName(string prefix){
            int n=1;string candidate=prefix;
            while(C.Settings.Agents.Any(a=>String.Equals(candidate,a.Name,StringComparison.OrdinalIgnoreCase)))candidate=prefix+(++n).ToString();
            return candidate;
        }
        internal void OpenSettings(){
            if(C.AnyBusy){Notify("请等所有群完成后再修改全局设置。");return;}
            var d=new Sheet(this,"设置  ·  PairDesk "+Community.VersionText,630,780);
            var root=Ui.G("*,a");
            root.Put(Ui.T(LoadedProject?(C.Project.Personal?"自由聊天 · 未绑定文件夹":C.Project.Root):"未选择工作区",13,Ui.Muted,false,true).Space(0,0,9));
            root.Put(Ui.LabelBtn("\uE8B7","切换工作区",()=>{d.Close();WorkspaceChooser();},Ui.Light,Ui.Blue),1);
            d.Field("当前工作区",root,"切换文件夹后，群聊和改动记录按工作区独立保存。");
            var members=Ui.G("*,a");
            members.Put(Ui.T(C.Settings.Agents.Count+" 位助手已配置，"+C.Enabled().Count+" 位已启用。",13,Ui.Muted));
            var management=members.Put(Ui.LabelBtn("\uE716","管理助手",()=>{d.Close();ManageAgents();},Ui.Light,Ui.Blue),1);management.IsEnabled=!C.Busy;
            d.Field("连接与角色",members);
            d.Body.Children.Add(Ui.Row(Ui.Btn("连接 AI",()=>{d.Close();Connections();},"",Ui.Ink,Ui.Line),
                Ui.Btn("使用帮助",()=>{d.Close();Help();},"",Ui.Ink,Ui.Line).Space(8)).Space(0,0,0,16));
            var choices=Ui.Options(new[]{"小号 · 13","常规 · 14","默认 · 15","中号 · 16","大号 · 17","较大 · 18","特大 · 19"},C.Settings.Size-13);
            var keys=Ui.Options(new[]{"Enter 发送，Shift + Enter 换行","Ctrl + Enter 发送，Enter 换行"},C.Settings.EnterSend?0:1);
            var seconds=Ui.Field(C.Settings.Timeout.ToString());
            var grid=Ui.G("*,14,*");
            grid.Put(Ui.Col(Ui.T("消息字号",13,Ui.Ink,true).Space(0,0,0,5),choices));
            grid.Put(Ui.Col(Ui.T("等待上限（秒 / 成员）",13,Ui.Ink,true).Space(0,0,0,5),seconds),2);d.Body.Children.Add(grid.Space(0,0,0,15));
            var appearance=Ui.Options(new[]{"浅色","深色"},C.Settings.DarkMode?1:0);appearance.Name="Appearance";
            var controls=Ui.G("*,14,150");
            controls.Put(Ui.Col(Ui.T("发送快捷键",13,Ui.Ink,true).Space(0,0,0,6),keys));
            controls.Put(Ui.Col(Ui.T("外观",13,Ui.Ink,true).Space(0,0,0,6),appearance),2);
            d.Body.Children.Add(controls.Space(0,0,0,14));
            var parallel=Ui.Options(Enumerable.Range(1,6).Select(i=>i+" 个群聊"),C.Settings.MaxParallel-1);
            parallel.Name="ParallelLimit";
            d.Field("同时运行上限",parallel,"可在群间切换。停止只影响当前群，关闭程序会提示结束全部任务。");
            var dailyCny=Ui.Field(PriceText(C.Settings.DailyCny));dailyCny.Name="DailyCny";
            var dailyUsd=Ui.Field(PriceText(C.Settings.DailyUsd));dailyUsd.Name="DailyUsd";
            var limits=Ui.G("*,14,*");
            limits.Put(Ui.Col(Ui.T("每日 API 预算 · 人民币",13,Ui.Ink,true).Space(0,0,0,6),Ui.Placeholder(dailyCny,"留空不限，0 暂停")));
            limits.Put(Ui.Col(Ui.T("每日 API 预算 · 美元",13,Ui.Ink,true).Space(0,0,0,6),Ui.Placeholder(dailyUsd,"留空不限，0 暂停")),2);
            d.Body.Children.Add(limits);
            d.Body.Children.Add(Ui.T("所有工作区共用，每天按本地日期重置。启用后要先填写助手单价。发出前按输入字节数和最大输出预留，缺少明细时保留预留额。CLI 订阅不计入，实际费用以服务商为准。",12,Ui.Muted,false,true).Space(0,6,0,14));
            var prefs=Ui.G("*,14,*");
            var taskLimit=Ui.Options(Enumerable.Range(1,12).Select(n=>n+" 项"),C.Settings.TaskLimit-1);taskLimit.Name="TaskLimit";
            var panel=new CheckBox{Content="显示右侧工作区",IsChecked=C.Settings.ShowPanel};
            var live=new CheckBox{Content="启用 API 流式回复",IsChecked=C.Settings.Streaming,Name="Streaming"};
            var usage=new CheckBox{Content="在回复中显示用量",IsChecked=C.Settings.ShowUsage};
            var auto=new CheckBox{Content="启动时检查 GitHub 新版",IsChecked=C.Settings.CheckUpdates};
            prefs.Put(Ui.Col(Ui.T("每次最多拆分",13,Ui.Ink,true).Space(0,0,0,6),taskLimit,panel.Space(0,10)));
            prefs.Put(Ui.Col(live,usage.Space(0,10),auto.Space(0,10)),2);
            d.Body.Children.Add(prefs.Space(0,0,0,13));
            d.Body.Children.Add(Ui.T("讨论轮数与调用预算在群聊顶部「讨论」中调整。单价和流式兼容性在「管理助手」中设置。",12,Ui.Muted,false,true).Space(0,0,0,11));
            var check=Ui.Btn("检查更新",null,Ui.Light,Ui.Blue);
            check.Click+=async(s,e)=>{check.IsEnabled=false;try{await CheckVersion(true,d);}finally{check.IsEnabled=true;}};
            d.Body.Children.Add(Ui.Row(check,Ui.Btn("查看最新版本",()=>Community.Open("release"),Ui.Light,Ui.Blue).Space(8),
                Ui.Btn("反馈信箱",()=>{d.Close();FeedbackCenter();},Ui.Light,Ui.Blue).Space(8)).Space(0,0,0,10));
            var import=Ui.LabelBtn("\uE81C","导入已有群聊及结对记录",()=>{
                try{
                    int count=C.ImportHistory(true);RefreshAll(false);d.Status.Foreground=Ui.B(Ui.Green);d.Fail("导入 "+count+" 条新消息，已有内容不会重复导入。");
                }catch(Exception ex){d.Fail(Util.Message(ex));}
            },Ui.Surface,Ui.Blue,Ui.Line);
            import.IsEnabled=LoadedProject&&!C.Busy;
            var export=Ui.LabelBtn("\uE74E","导出当前群聊",ExportRoom,Ui.Surface,Ui.Blue,Ui.Line);
            export.IsEnabled=LoadedProject&&!C.Busy;
            d.Body.Children.Add(Ui.Row(import,export.Space(9)).Space(0,3,0,10));
            var testCmd=Ui.Field(LoadedProject?C.State.TestCommand:"");testCmd.Name="TestCommand";
            var strict=Named(new CheckBox{IsChecked=LoadedProject&&C.State.CandidateStrict,IsEnabled=LoadedProject&&!C.Project.Personal,
                Content="严格模式 · 必须通过写入前验证"},"CandidateStrict","严格模式，必须通过写入前验证");
            d.Body.Children.Add(Ui.HRule().Space(0,0,0,12));
            d.Body.Children.Add(Ui.T("候选改动验证",14,Ui.Ink,true).Space(0,0,0,8));
            d.Body.Children.Add(strict);
            d.Body.Children.Add(Ui.T("本项目启用后，未验证、失败或过期的提议不能写入。支持可独立编译的本地 C# 源文件，验证需要另行授权，和下方写入后测试独立。",12,Ui.Muted,false,true).Space(0,6,0,14));
            var gitPrefs=Ui.LabelBtn("\uE81C","本地 Git 分支与恢复点",()=>{d.Close();GitCenter();},Ui.Light,Ui.Blue);
            gitPrefs.IsEnabled=LoadedProject&&!C.Project.Personal;d.Body.Children.Add(gitPrefs.Space(0,0,0,12));
            testCmd.IsEnabled=LoadedProject&&!C.Project.Personal;
            d.Field("项目测试命令（当前工作区专用，选填）",testCmd,"例如 dotnet test、py -m unittest 或 .\\build.ps1。写入确认后可在工作区目录运行；命令和报错会回传给主笔，请勿写密钥。");
            var autoTest=new CheckBox{Content="确认写入后自动运行上面的测试命令",IsChecked=LoadedProject&&C.State.AutoTest,Name="AutoTest",IsEnabled=testCmd.IsEnabled};
            var autoRepair=new CheckBox{Content="测试失败时让主笔自动拟修一轮并交大家复核（仍需你确认后才写入）",IsChecked=LoadedProject&&C.State.AutoRepair,Name="AutoRepair",IsEnabled=testCmd.IsEnabled};
            d.Body.Children.Add(autoTest.Space(0,0,0,7));d.Body.Children.Add(autoRepair.Space(0,0,0,12));
            int[] tokenBudgets=new[]{50000,100000,200000,500000,0};
            int tbIdx=Array.IndexOf(tokenBudgets,LoadedProject?C.State.RunTokenBudget:200000);if(tbIdx<0)tbIdx=2;
            var tokenBox=Ui.Options(new[]{"5 万 tokens（最严格）","10 万 tokens","20 万 tokens（默认）","50 万 tokens","不限（自行承担费用风险）"},tbIdx);tokenBox.Name="TokenBudgetBox";
            d.Field("单轮运行 token 预算（防多助手互聊失控）",tokenBox,"单轮运行累计消耗超过该额度时自动停止继续调用模型；讨论还有轮次与调用次数上限。");
            d.Body.Children.Add(Ui.T("只读导入本项目 collab 中的记录，不自动发送给新助手。历史与测试记录明文保存在本机数据目录（默认 %LOCALAPPDATA%\\PairDesk，目录内有配对钥匙加密的密钥，请勿分享）。订阅套餐请优先用 CLI 助手或填官方 Coding 套餐专属地址。",12,Ui.Muted,false,true));
            d.AddAction("取消",d.Close);
            d.AddAction("保存设置",()=>{
                int value;if(!Int32.TryParse(seconds.Text,out value)||value<15||value>900){d.Fail("超时范围为 15 到 900 秒。");return;}
                decimal? cny,usd;
                try{Controller.ValidateTestCommand(testCmd.Text.Trim());cny=ReadPrice(dailyCny.Text);usd=ReadPrice(dailyUsd.Text);}
                catch(Exception ex){d.Fail(Util.Message(ex));return;}
                C.Settings.DailyCny=cny;C.Settings.DailyUsd=usd;
                C.Settings.Size=13+choices.SelectedIndex;C.Settings.EnterSend=keys.SelectedIndex==0;C.Settings.Timeout=value;
                C.Settings.MaxParallel=parallel.SelectedIndex+1;
                C.Settings.DarkMode=appearance.SelectedIndex==1;
                  C.Settings.Streaming=live.IsChecked==true;C.Settings.TaskLimit=taskLimit.SelectedIndex+1;
                  C.Settings.CheckUpdates=auto.IsChecked==true;C.Settings.ShowUsage=usage.IsChecked==true;
                  if(LoadedProject){
                      if(!C.Project.Personal){
                          if(C.State.CandidateStrict!=(strict.IsChecked==true))C.SetCandidateStrict(strict.IsChecked==true);
                          C.State.TestCommand=testCmd.Text.Trim();C.State.AutoTest=autoTest.IsChecked==true;
                          C.State.AutoRepair=autoRepair.IsChecked==true&&C.State.AutoTest;
                      }
                      C.State.RunTokenBudget=tokenBudgets[Math.Max(0,Math.Min(4,tokenBox.SelectedIndex))];C.Save();
                  }
                  ShowRight=C.Settings.ShowPanel=panel.IsChecked==true;ArrangePanels();
                C.SaveSettings();d.Close();Ui.SetAppearance(C.Settings.DarkMode);if(LoadedProject)RefreshAll(false);
            },true);
            d.ShowDialog();
        }
        internal string Transcript(){
            var r=C.Active;
            var body=new System.Text.StringBuilder("# "+r.Title+"\n\n");
            foreach(var m in r.Messages) {
                body.Append("## ").Append(m.Name==""?"群通知":m.Name).Append(" · ").Append(new DateTime(m.At,DateTimeKind.Utc).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss")).Append("\n\n");
                if(m.Quote!="")body.Append("> ").Append(Util.Compact(m.Quote,650)).Append("\n\n");
                body.Append(m.Text).Append("\n\n");
                if(m.Discussion!=null)body.Append(m.Discussion.Transcript()).Append("\n");
                if(m.File!="")body.Append("相关文件  ").Append(m.File).Append("\n\n");
                if(m.Proposal!=null) {
                    body.Append(PlanStatus(m.Proposal)).Append("\n\n");
                    foreach(var part in m.Proposal.Parts()){
                        body.Append(part.File).Append("\n\n~~~diff\n");
                        foreach(var row in part.Diff.Rows)body.Append(row.Op).Append(" ").Append(row.Text).Append("\n");
                        body.Append("~~~\n\n");
                    }
                }
            }
            string text=body.ToString();Util.CheckShare(text);return text;
        }
        void ExportRoom() {
            C.EnsureFree();
            var dialog=new Microsoft.Win32.SaveFileDialog{Title="导出聊天和已显示的修改片段",Filter="Markdown 文件 (*.md)|*.md",DefaultExt=".md",AddExtension=true,
                FileName="PairDesk-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+".md",OverwritePrompt=true};
            if(dialog.ShowDialog(this)!=true)return;
            string file=Path.GetFullPath(dialog.FileName);
            Util.Require(file.EndsWith(".md",StringComparison.OrdinalIgnoreCase)&&!File.Exists(file),"请选择新的 Markdown 文件，避免覆盖已有资料。");
            string body=Transcript();
            using(var fs=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                var bytes=Util.Utf.GetBytes(body);fs.Write(bytes,0,bytes.Length);fs.Flush(true);
            }
            Notify("聊天已导出，文件包含本群消息与提议中的改动片段。");
        }
        void Help(){
            var d=new Sheet(this,"使用说明 · PairDesk",585,640);
            Action<string,string> entry=(t,p)=>{d.Body.Children.Add(Ui.T(t,14,Ui.Ink,true).Space(0,0,0,4));d.Body.Children.Add(Ui.T(p,13,Ui.Muted,false,true).Space(0,0,0,15));};
            entry("项目与任务   Ctrl + Home","打开文件夹，输入需求，点「开始」查看建议文件、分工和费用。确认后才发送。任务里可按意见修订、单独授权测试、采用或撤销。顶部的太阳按钮切换深浅主题。");
            entry("先试一次","在首次打开页或项目菜单中选择「离线示例」。走完模拟修订后可点「用本机验证」，单独授权编译内置订单示例。无需模型账号。");
            entry("停止与恢复","任务页点「停止」可取消本轮，已发出的请求可能计费。复核中途停止后，点「继续复核」，核对接收人和费用，每次只补一份缺失的意见。重新打开不会自行发送。");
            entry("连接 AI","可检查本机客户端已有登录，或填写 API 密钥。连接后返回原草稿，只有明确确认发送才会调用模型。");
            entry("检查当前改动   Ctrl + R","只在本机读取差异。已暂存比较 HEAD 与暂存区，未暂存比较暂存区与工作区。未跟踪文件请逐个勾选。可选连续差异行，再用 Ctrl+P 核对正文和各助手的系统指令。至少选择一位复核者，确认后才会调用。");
            entry("选择模型   Ctrl + L","点击输入框下方「模型」选择要更换的助手和型号。也可从助手设置或审查预览进入。更换会影响使用该助手的所有群。轻量、标准和深入只调节调用档位。");
            entry("报告与修订","按问题查看原版本行号、依据与建议用例。Git 报告仅做静态复核，模型意见不代表实际测试通过。重试与挑战会额外调用助手。发起修订会打开独立草稿，保留原聊天输入。暂存版与工作文件不同时需要按现有文件重新选行。");
            entry("写入前验证","在提议卡上点「验证候选改动」。核对本地 C# 用例、工作副本与执行命令，授权运行后比较原版和候选。可在设置启用严格模式。保留回归用例与写入提议各需单独确认。");
            entry("设置群聊成员","左下角「管理助手」可添加多个 API 助手。有密钥的 API 助手右边有复制按钮，可用同一接口创建不同角色。在群设置里勾选并调整顺序。直接发送会让成员依次回复，@名字 后加空格可点名。");
            entry("群聊、评审、协作修改","群聊用于问答。评审和协作修改中的复核者独立判断。协作修改可附 1–4 个文件。@ 一位指定提议人，其他成员复核。所需终审员全部明确同意且你核对并确认后才能写入。只在已配置并开启时执行写入后测试。");
            entry("任务、记忆和用量","Ctrl+T 打开任务中心，拆分后可调整分工再执行。Ctrl+M 管理项目记忆，默认不共享。项目菜单里的「用量与预算」可查看当前项目各成员的 token 数和估算费用。");
            entry("先讨论   Ctrl + D","只分析和答复。不会拟改或运行候选。历史群聊仍可从讨论菜单调整旧版讨论设置。");
            entry("历史会话中的自主讨论","至少选择两位助手。第一位提出完整方案，其余成员独立复核。有人提出异议时，主笔带着反馈修订，直到全员同意或达到轮数、调用上限。点击「采纳方案」只在本机记录决定。确定后可转为任务、存为记忆或准备修改。");
            entry("工作区和档位","从右侧挑选文件和行号。普通模式最多 4 份附件。档位决定上下文、附件和 API 输出预算，不代表精确费用。使用本机 CLI 或 API 都可能产生费用。");
            entry("记录与隐私","发送、拆分或执行任务、单独重试和测试连接可能计费。新任务默认不附历史、黑板或项目记忆，可在「调整范围」选择共享资料。历史群聊仍按各自的共享设置发送上下文。密钥只填在连接或助手设置里。");
            entry("快捷键","Ctrl+N 新任务，Ctrl+O 切换工作区，Ctrl+K 搜索消息，Ctrl+B 显示或收起右侧栏，Ctrl+P 预览收件人与材料，Ctrl+, 打开设置。");
            d.AddAction("知道了",d.Close,true);d.ShowDialog();
        }
    }
}
