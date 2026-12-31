using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace PairDesk {
    public partial class MainWindow {
        internal Button ModelsButton;
        internal static string ModelLabel(Agent agent){
            return String.IsNullOrEmpty(agent.Model)?agent.Cli?"客户端默认":"未选型号":agent.Model;
        }
        internal void PickRoomModel(){
            if(!LoadedProject||Switching)return;
            if(C.AnyBusy){Notify("请等所有群的任务结束后再切换型号。");return;}
            var agents=C.Members().Where(a=>a.RoleSource==null).ToList();
            if(agents.Count==0)agents=C.Settings.Agents.ToList();
            if(agents.Count==0){EditAgent(null);return;}
            Agent first=agents.First();
            try{var route=C.Recipients(Input.Text);if(route.Count>0&&agents.Contains(route[0]))first=route[0];}
            catch(UserError){}
            ChooseModelDialog(this,agents,first);
        }
        internal void PickAgentModel(Agent agent){
            if(!LoadedProject||Switching||agent==null)return;
            if(C.AnyBusy){Notify("请等所有群的任务结束后再切换型号。");return;}
            ChooseModelDialog(this,new List<Agent>{agent},agent);
        }
        void DrawModelShortcut(List<Agent> recipients){
            if(ModelsButton==null)return;
            var agents=recipients.Count>0?recipients:C.Members();
            string tip=agents.Count==0?"添加助手或选择已配置的模型":
                String.Join("\n",agents.Select(a=>a.Name+"  ·  "+ModelLabel(a)));
            string text="模型";
            if(agents.Count==1&&MainArea.ActualWidth>=730)text+="  "+Util.Clip(ModelLabel(agents[0]),17);
            ModelsButton.Content=Ui.Row(Ui.T(text,12.5,Ui.Blue,true),Ui.Glyph("\uE70D",10,Ui.Blue).Space(5));
            ModelsButton.ToolTip="选择模型型号  Ctrl+L\n"+tip;
            AutomationProperties.SetName(ModelsButton,"选择模型型号 · "+tip);
        }

        // The same picker edits an unsaved settings form or saves a single assistant's
        // model. No discovery request runs on open, on search or when switching agents.
        internal void ChooseModelDialog(Window owner,List<Agent> agents,Agent initial,Action<string> apply=null,Func<string> readKey=null){
            C.EnsureIdle();
            if(agents.Count==0||!agents.Contains(initial))return;
            bool direct=apply==null;var current=initial;
            var dialog=new Sheet(owner,"选择模型型号",660,Math.Min(730,Math.Max(530,owner.ActualHeight-24)));
            var content=Ui.G("*","a,a,a,*,a,a");
            var original=dialog.Layout.Children.OfType<ScrollViewer>().First();
            dialog.Layout.Children.Remove(original);dialog.Layout.Put(content.Space(22,14,22,10),0,1);
            var identity=Ui.G("*,a");
            var members=Named(Ui.Options(agents.Select(a=>a.Name+"   ·   "+a.Provider),agents.IndexOf(initial)),"ModelAssistant","选择要切换型号的助手");
            var fixedTitle=Ui.T("",15,Ui.Ink,true);fixedTitle.Visibility=agents.Count==1?Visibility.Visible:Visibility.Collapsed;
            members.Visibility=agents.Count>1?Visibility.Visible:Visibility.Collapsed;
            identity.Put(fixedTitle);identity.Put(members);
            var refresh=Named(Ui.LabelBtn("\uE72C","获取型号",null,Ui.Light,Ui.Blue),"FetchModels","从当前 API 获取型号");
            var local=Named(Ui.LabelBtn("\uE72C","刷新本机列表",null,Ui.Light,Ui.Blue),"ReadLocalModels","重新读取本机 Codex 型号");
            var tools=Ui.Row(refresh,local);identity.Put(tools.Space(12),1);
            var destination=Ui.T("",12,Ui.Muted,false,true);var status=Ui.T("",12,Ui.Muted,false,true);
            var query=Named(Ui.Field(),"ModelSearch","筛选型号");query.MinHeight=33;
            content.Put(Ui.Col(identity,destination.Space(0,6,0,9)),0,0);
            var search=Ui.Placeholder(query,"搜索名称或模型 ID",32);
            var icon=Ui.Glyph("\uE721",14,Ui.Muted);icon.IsHitTestVisible=false;icon.HorizontalAlignment=HorizontalAlignment.Left;
            search.Put(icon.Space(10));query.Padding=Ui.M(31,7,10,7);
            content.Put(search,0,1);
            content.Put(status.Space(0,6,0,7),0,2);
            var list=Ui.Col();var sc=Named(Ui.Scroll(list.Space(5,4,5,4)),"AvailableModels","可选模型列表");
            content.Put(Ui.Box(sc,Ui.Surface,9,Ui.M(1,1,1,1),Ui.Line),0,3);
            var chosen=Named(Ui.Field(initial.Model),"ChosenModelId","选择的型号，可输入自定义模型 ID");
            chosen.MaxLength=160;chosen.FontFamily=Ui.Mono;chosen.FontSize=14;
            var custom=Ui.G("*,a");
            var currentTitle=Ui.T("模型 ID",13,Ui.Ink,true);custom.Put(currentTitle);
            var reset=Named(Ui.Btn("恢复当前型号",()=>chosen.Text=current.Model,"",Ui.Blue).Padded(5,3),"ResetModel","恢复当前设置的型号");
            custom.Put(reset,1);
            var manual=Ui.Col(custom,Ui.Placeholder(chosen,"手动输入自定义型号或接入点 ID"));
            var info=Ui.T("",12,Ui.Muted,false,true);manual.Children.Add(info.Space(0,5));
            content.Put(manual.Space(0,7),0,4);
            var pricing=Ui.G("*,8,*,8,117");
            var input=Named(Ui.Field(),"ModelPriceIn","每百万输入 tokens 单价");
            var output=Named(Ui.Field(),"ModelPriceOut","每百万输出 tokens 单价");
            var currency=Named(Ui.Options(new[]{"人民币 CNY","美元 USD"}),"ModelCurrency","单价币种");
            pricing.Put(Ui.Placeholder(input,"输入单价"));pricing.Put(Ui.Placeholder(output,"输出单价"),2);pricing.Put(currency,4);
            var costs=Ui.Col(Ui.T("每百万 tokens 单价（选填）",12,Ui.Ink,true).Space(0,0,0,5),pricing);
            content.Put(costs.Space(0,9,0,1),0,5);
            var items=new List<ModelChoice>();int limit=45;
            var visible=new Dictionary<string,Button>(StringComparer.Ordinal);
            int generation=0;CancellationTokenSource pending=null;
            bool fetching=false;
            Action stop=()=>{generation++;if(pending!=null)pending.Cancel();pending=null;};
            Action<string,bool> show=(message,warning)=>{
                status.Text=message;status.Foreground=Ui.B(warning?Ui.Warning:Ui.Muted);
            };
            if(direct){
                var settings=Named(dialog.AddAction("助手设置",()=>{
                    stop();dialog.Close();EditAgent(current);
                }),"ModelSettings","打开当前助手的连接设置");
                settings.ToolTip="设置接口、密钥或成员权限。未保存的型号选择会被放弃。";
            }
            dialog.AddAction("取消",dialog.Close);
            var save=Named(dialog.AddAction(direct?"保存型号":"使用所选型号",null,true),"ApplyModel",direct?"保存型号":"使用所选型号");
            Action mark=()=>{
                string id=chosen.Text.Trim();
                foreach(var pair in visible){
                    bool selected=pair.Key==id;
                    pair.Value.Background=Ui.B(selected?Ui.Light:"");
                    pair.Value.BorderBrush=Ui.B(selected?Ui.Edge:"");
                    var tick=((Grid)pair.Value.Content).Children.OfType<TextBlock>().Last();
                    tick.Visibility=selected?Visibility.Visible:Visibility.Hidden;
                }
                bool valid=ModelCatalog.SafeId(id,current.Cli)||current.Cli&&id=="";
                save.IsEnabled=!fetching&&valid;
                string next=direct?"保存后，此助手所在的所有群和后续审查都会使用该型号。":"选择后回到助手设置，保存助手后生效。";
                if(direct&&!current.Enabled)next="此助手未启用。可在「助手设置」中启用并加入群聊。";
                if(current.Cli&&id=="")next="使用本机客户端默认型号。"+next;
                if(!valid)next=String.IsNullOrWhiteSpace(id)?"请选择型号或手动填写模型 ID。":"请核对 ID 格式，勿输入密钥、空行或其他参数。";
                if(direct&&!current.Cli&&id!=current.Model&&ModelCatalog.Prices(current,id)==null&&
                    (current.InputPrice.HasValue||current.OutputPrice.HasValue||C.DailyLimit(current.Currency).HasValue))
                    next+=" 新型号不沿用旧单价，已设每日上限时需补齐单价。";
                info.Text=next;info.Foreground=Ui.B(valid?Ui.Muted:Ui.Warning);
            };
            Action updatePrice=()=>{
                var p=ModelCatalog.Prices(current,chosen.Text.Trim());
                input.Text=p==null?"":PriceText(p.InputPrice);output.Text=p==null?"":PriceText(p.OutputPrice);
                currency.SelectedIndex=(p==null?current.Currency:p.Currency)=="USD"?1:0;
            };
            Action redraw=null;
            redraw=()=>{
                list.Children.Clear();visible.Clear();
                string term=query.Text.Trim();
                var matches=items.Where(item=>term==""||item.Id.IndexOf(term,StringComparison.OrdinalIgnoreCase)>=0||
                    (item.Id==""&&"客户端默认".Contains(term))).ToList();
                foreach(var item in matches.Take(limit)){
                    var entry=item;string label=item.Id==""?"客户端默认":item.Id;
                    var row=Ui.G("*,a,a");
                    var id=Ui.T(label,13.5,Ui.Ink,true);id.FontFamily=item.Id==""?Ui.MainFont:Ui.Mono;
                    row.Put(id.Space(0,0,8));
                    row.Put(Ui.T(entry.Origin,12,Ui.Muted).Space(8,0,12),1);
                    row.Put(Ui.Glyph("\uE73E",14,Ui.Blue),2);
                    var btn=ItemButton(row,()=>{chosen.Text=entry.Id;chosen.CaretIndex=chosen.Text.Length;mark();},label+" · "+entry.Origin).Padded(11,8);
                    btn.Tag=entry.Id;AutomationProperties.SetAutomationId(btn,"ModelOption");
                    visible[entry.Id]=btn;list.Children.Add(btn.Space(0,1,0,1));
                }
                if(matches.Count>limit)list.Children.Add(Ui.Btn("显示更多  ·  剩余 "+(matches.Count-limit),()=>{double y=sc.VerticalOffset;limit+=45;redraw();sc.ScrollToVerticalOffset(y);},"",Ui.Blue));
                if(matches.Count==0){
                    string hint=term.Length>0?"没有匹配项。可以在下方直接填写型号。":
                        current.Cli?"本机未发现可列出的型号。可以直接填写 ID。":"可点击「获取型号」，也可以填写服务商提供的模型 ID。";
                    list.Children.Add(Ui.T(hint,13,Ui.Muted,false,true).Space(12,16,12,8));
                    if(term!=""&&ModelCatalog.SafeId(term,current.Cli))
                        list.Children.Add(Ui.Btn("使用输入的 ID  ·  "+Util.Clip(term,34),()=>chosen.Text=term,Ui.Light,Ui.Blue).Space(12,4,12));
                }
                mark();
            };
            Action<bool> spinner=running=>{
                fetching=running;refresh.IsEnabled=!running;local.IsEnabled=!running;mark();
            };
            Action loadLocal=async()=>{
                stop();int version=generation;var a=current;
                items=ModelCatalog.Local(a,C.Settings.Agents);redraw();
                if(a.Provider!="Codex CLI"){
                    show(a.Cli?"别名由客户端解析，实际可用性取决于账户。":
                        "本机保存的型号和示例可直接选择。服务商的列表以当前密钥权限为准。",false);return;
                }
                show("正在读取本机 Codex 型号目录…",false);
                var ids=await Task.Run(()=>ModelCatalog.CodexIds(ModelCatalog.CodexCachePath()));
                if(version!=generation||a!=current||!dialog.IsVisible)return;
                foreach(var id in ids)if(items.All(x=>x.Id!=id))items.Add(new ModelChoice(id,"本机 Codex 目录"));
                show(ids.Count==0?"未找到可读的本机目录，可选客户端默认或手填 ID。":
                    "本机目录列出了 "+ids.Count+" 个型号。此列表不验证当前账号的使用权限。",false);
                redraw();
            };
            Action switchAgent=()=>{
                var a=current;dialog.Status.Text="";spinner(false);
                fixedTitle.Text=(String.IsNullOrWhiteSpace(a.Name)?"新助手":a.Name)+"   ·   "+a.Provider;
                refresh.Visibility=a.Cli?Visibility.Collapsed:Visibility.Visible;
                local.Visibility=a.Provider=="Codex CLI"?Visibility.Visible:Visibility.Collapsed;
                costs.Visibility=direct&&!a.Cli?Visibility.Visible:Visibility.Collapsed;
                currentTitle.Text=a.Cli?"模型 ID · 留空沿用客户端默认":"模型 ID · 可手动填写";
                if(a.Cli)destination.Text="仅查看本机选项，不启动对话。使用时将占用订阅额度。";
                else{
                    try{
                        var uri=ModelCatalog.ModelsAddress(a);
                        destination.Text="点击获取时，仅向 "+Util.Clip(uri.GetLeftPart(UriPartial.Path),90)+" 发送认证请求，不发送聊天和代码。";
                        destination.ToolTip=uri.AbsoluteUri;
                    }catch(Exception ex){destination.Text=Util.Message(ex);refresh.IsEnabled=false;}
                }
                limit=45;query.Clear();chosen.Text=a.Model;updatePrice();sc.ScrollToTop();loadLocal();
            };
            chosen.TextChanged+=(s,e)=>{dialog.Status.Text="";updatePrice();mark();};
            query.TextChanged+=(s,e)=>{limit=45;redraw();sc.ScrollToTop();};
            query.KeyDown+=(s,e)=>{
                if(e.Key==Key.Down&&visible.Count>0){visible.Values.First().Focus();e.Handled=true;}
                if(e.Key==Key.Enter&&visible.Count==1){chosen.Text=visible.Keys.First();chosen.Focus();e.Handled=true;}
            };
            members.SelectionChanged+=(s,e)=>{if(members.SelectedIndex>=0){current=agents[members.SelectedIndex];switchAgent();}};
            local.Click+=(s,e)=>loadLocal();
            refresh.Click+=async(s,e)=>{
                if(fetching||current.Cli)return;
                stop();int version=generation;var a=current;
                var request=pending=new CancellationTokenSource();spinner(true);
                show("正在获取型号列表…",false);
                try{
                    var copy=a.Copy();
                    if(readKey!=null)copy.SetKey(readKey(),false);
                    var ids=await ModelCatalog.Fetch(copy,request.Token);
                    if(version!=generation||current!=a||!dialog.IsVisible)return;
                    items=ids.Select(id=>new ModelChoice(id,id==a.Model?"当前型号 · 接口返回":"接口返回")).ToList();
                    if(a.Model!=""&&!ids.Contains(a.Model))items.Add(new ModelChoice(a.Model,"当前设置 · 未列出"));
                    show("已获取 "+ids.Count+" 个型号。请按当前接入方式选择可对话的型号。",false);
                    limit=45;redraw();sc.ScrollToTop();
                }catch(Exception ex){
                    if(version==generation&&dialog.IsVisible)show(Util.Message(ex),true);
                }finally{
                    if(version==generation){pending=null;spinner(false);}
                    request.Dispose();
                }
            };
            save.Click+=(s,e)=>{
                if(fetching||!save.IsEnabled)return;
                try{
                    string id=chosen.Text.Trim();
                    if(direct){
                        C.SelectModel(current,id,current.Cli?current.InputPrice:ReadPrice(input.Text),
                            current.Cli?current.OutputPrice:ReadPrice(output.Text),current.Cli?current.Currency:currency.SelectedIndex==1?"USD":"CNY");
                    }else apply(id);
                    dialog.Close();
                    if(direct){
                        RefreshAll(false);
                        Notify(current.Name+" 已切换到 "+(id==""?"客户端默认":id)+"。");
                    }
                }catch(Exception ex){dialog.Fail(Util.Message(ex));}
            };
            dialog.Loaded+=(s,e)=>{switchAgent();query.Focus();};
            dialog.Closed+=(s,e)=>stop();
            dialog.ShowDialog();
        }
    }
}
