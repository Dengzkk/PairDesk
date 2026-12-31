using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace PairDesk {
    partial class Tests {
        // Explicit local smoke test only. Never read a real account directory in CI.
        static async Task LocalModelPicker(){
            var ids=await Task.Run(()=>ModelCatalog.CodexIds(ModelCatalog.CodexCachePath()));
            if(ids.Count==0)throw new Exception("No visible local Codex metadata found");
            var folder=Path.Combine(dir,"临时对话");Directory.CreateDirectory(folder);
            var c=new Controller(Path.Combine(dir,"test-settings"));
            var codex=new Agent{Name="Codex",Provider="Codex CLI",Model=""};
            c.Settings.Agents=new List<Agent>{codex};c.Settings.CheckUpdates=false;
            int sent=0;
            c.Send=(a,s,b,l,d,t)=>{sent++;throw new Exception("Real conversations forbidden in model picker");};
            var w=new MainWindow(c){Width=1200,Height=820,ShowActivated=false,ShowInTaskbar=false};
            try{
                w.Show();await w.Start(folder);w.Timer.Stop();w.SwitchRoom(c.Active.Id);await WaitUi();
                await TestSheetAsync(()=>w.PickAgentModel(codex),async s=>{
                    await UntilReview(()=>ModelRows(s).Count==Math.Min(45,ids.Count+1),"local model picker");
                    Pass(ModelRows(s).Where(b=>b.Tag as string!="").Select(b=>b.Tag as string).SequenceEqual(ids.Take(44)),
                        "Visible native choices correspond to local Codex cache, count "+ids.Count);
                    Click(ListedModel(s,ids[0]));await WaitUi();
                    Pass(ReviewControl<TextBox>(s,"ChosenModelId").Text==ids[0],"Selecting a cached ID changes the input before saving");
                    Capture(s,"v080-local-codex");
                    Click(FindBtn(s,"取消"));
                });
                Pass(sent==0&&c.State.Usage.Count==0&&codex.Model=="","Local catalog lookup launches no conversation and cancellation leaves the profile unchanged");
            }finally{w.Timer.Stop();w.Close();}
        }
        static List<Button> ModelRows(DependencyObject root){
            return Find<Button>(root).Where(b=>AutomationProperties.GetAutomationId(b)=="ModelOption"&&b.IsVisible).ToList();
        }
        static Button ListedModel(DependencyObject root,string id){
            var entry=ModelRows(root).FirstOrDefault(b=>b.Tag as string==id);
            if(entry==null)throw new Exception("Missing supported picker choice "+id);
            return entry;
        }
        static async Task ModelPickerUi(){
            var server=new TcpListener(IPAddress.Loopback,0);server.Start();
            var c=new Controller(Path.Combine(dir,"picker-storage"));
            var folder=Path.Combine(dir,"订单对账");Directory.CreateDirectory(folder);
            var first=ModelApi(server);first.Name="逻辑复核";first.InputPrice=2.25m;first.OutputPrice=7m;first.Currency="USD";
            first.FinalApprover=true;first.CanModify=false;first.Role="请独立检查舍入规则。";
            var second=ModelApi(server);second.Model="local-design";second.Name="方案设计";
            var cli=new Agent{Name="Codex",Model="",Provider="Codex CLI",Endpoint=""};
            var claude=new Agent{Name="Claude",Model="",Provider="Claude Code",Endpoint="",Color="clay"};
            var previous=Environment.GetEnvironmentVariable("CODEX_HOME");
            var catalog=Path.Combine(dir,"local-codex-directory");Directory.CreateDirectory(catalog);
            const string key="ui-key-test-only";
            string[] visibleIds={"demo-astra","demo-sol","demo-luna"};
            var localNames=visibleIds.Select(x=>new{slug=x,visibility="list"}).Concat(new[]{new{slug="hidden-model",visibility="hide"}});
            File.WriteAllText(Path.Combine(catalog,"models_cache.json"),Util.Json.Serialize(new{models=localNames.ToList()}),Util.Utf);
            first.SetKey(key,false);
            c.Settings.Agents=new List<Agent>{first,second,cli,claude};c.Settings.Streaming=false;c.Settings.CheckUpdates=false;
            bool priorDark=main!=null&&main.C.Settings.DarkMode;
            if(GitHistory.FindGit()!=null)GitUiFixture(folder,"init","--template=","-q","-b","main");
            File.WriteAllText(Path.Combine(folder,"Order.cs"),"class Order { public int Price; }\n",Util.Utf);
            if(GitHistory.FindGit()!=null)GitUiFixture(folder,"add","--","Order.cs");
            var w=new MainWindow(c){Width=1440,Height=900,Left=10,Top=10,WindowStartupLocation=WindowStartupLocation.Manual,ShowInTaskbar=false,ShowActivated=false};
            int generated=0;
            c.Send=(a,system,prompt,level,seconds,ct)=>{generated++;return Task.FromResult(new Answer{Text="已收到。",Model=a.Model});};
            try{
                Environment.SetEnvironmentVariable("CODEX_HOME",catalog);
                w.Show();await w.Start(folder);w.Timer.Stop();await w.LastGitRead;await WaitUi();
                w.SwitchRoom(c.Active.Id);c.Active.Members=new List<string>{first.Id,second.Id};c.Active.Title="订单金额复核";c.Active.Level=2;
                var quote=new Message{Name="我",Sender="user",Text="这条引用不得进入型号请求。"};c.Active.Messages.Add(quote);
                c.Active.QuoteId=quote.Id;c.Attach("Order.cs",1,1);w.RefreshAll(false);
                w.Input.Text="@逻辑复核 请检查金额计算。";await WaitUi();
                int levelBefore=c.Active.Level;
                Pass(ReviewText(w.ModelsButton,"local-chat")&&OnWindow(w,w.ModelsButton)&&ReviewText(w.Roster,"local-chat")&&
                    AutomationProperties.GetName(w.ModelsButton).Contains("选择模型"),"The chat toolbar shows the selected assistant's model separately from its response level");
                w.ToastBox.Visibility=Visibility.Collapsed;Capture(w,"v080-model-chat");
                await TestSheetAsync(()=>Click(w.ModelsButton),async sheet=>{
                    var select=ReviewControl<ComboBox>(sheet,"ModelAssistant");
                    var chosen=ReviewControl<TextBox>(sheet,"ChosenModelId");
                    var search=ReviewControl<TextBox>(sheet,"ModelSearch");
                    Pass(select.SelectedIndex==0&&chosen.Text=="local-chat"&&!server.Pending()&&c.State.Usage.Count==0,
                        "Opening the model list uses the mentioned member and makes no HTTP request");
                    select.SelectedIndex=1;await WaitUi();
                    Pass(chosen.Text=="local-design"&&ModelRows(sheet).Any(b=>b.Tag as string=="local-chat"),"Changing the target assistant restores its own model without saving another member");
                    select.SelectedIndex=0;await WaitUi();
                    var served=CatalogExchange(server,200,CatalogBody("local-chat","local-design","review-pro","review-fast","instruct-long","code-specialist"));
                    Click(ReviewControl<Button>(sheet,"FetchModels"));
                    await UntilReview(()=>ModelRows(sheet).Count==6,"API model list");
                    string wire=await served;
                    Pass(wire.Contains("Authorization: Bearer "+key)&&!wire.Contains("Order.cs")&&!wire.Contains("messages")&&!wire.Contains("prompt")&&
                        generated==0&&c.State.Usage.Count==0,"Fetching the configured list sends no chat, code or generation request");
                    Capture(sheet,"v080-model-picker");
                    search.Text="REVIEW";await WaitUi();
                    Pass(ModelRows(sheet).Count==2,"Search filters API model IDs without sensitivity to case");
                    Click(ListedModel(sheet,"review-pro"));await WaitUi();
                    Pass(chosen.Text=="review-pro"&&ReviewControl<TextBox>(sheet,"ModelPriceIn").Text==""&&ReviewControl<TextBox>(sheet,"ModelPriceOut").Text=="",
                        "A newly selected ID clears stale model-specific rates");
                    ReviewControl<TextBox>(sheet,"ModelPriceIn").Text="1.25";ReviewControl<TextBox>(sheet,"ModelPriceOut").Text="4.75";
                    Click(ReviewControl<Button>(sheet,"ApplyModel"));
                });
                var configured=c.Members()[0];
                Pass(configured.Model=="review-pro"&&configured.InputPrice==1.25m&&configured.OutputPrice==4.75m&&configured.Currency=="USD"&&
                    configured.FinalApprover&&!configured.CanModify&&configured.Secret()==key&&c.Members()[1].Model=="local-design"&&
                    w.Input.Text.Contains("请检查")&&c.Active.Level==levelBefore&&c.Files.Count==1&&c.Active.QuoteId==quote.Id,
                    "Saving from chat changes only the requested model and pricing, preserving roles, key, level, draft, quote and attachments");
                await TestSheetAsync(()=>Click(w.ModelsButton),async sheet=>{
                    Click(ListedModel(sheet,"local-chat"));await WaitUi();
                    Pass(ReviewControl<TextBox>(sheet,"ModelPriceIn").Text=="2.25"&&ReviewControl<TextBox>(sheet,"ModelPriceOut").Text=="7",
                        "Switching back to a known model restores its own prices");
                    Click(FindBtn(sheet,"取消"));
                });
                Pass(c.Members()[0].Model=="review-pro"&&c.State.Usage.Count==0,"Canceling a model change leaves the saved profile and usage intact");
                await TestSheetAsync(()=>w.EditAgent(configured),async s=>{
                    var type=ReviewControl<ComboBox>(s,"Provider");
                    var id=ReviewControl<TextBox>(s,"ModelId");
                    var url=ReviewControl<TextBox>(s,"ServiceUri");
                    string prev=url.Text;
                    id.Text="custom:team/small";type.SelectedItem="Claude Code";
                    await TestSheetAsync(()=>Click(ReviewControl<Button>(s,"PickAgentModel")),async picker=>{
                        await WaitUi();Click(ListedModel(picker,"sonnet"));Click(ReviewControl<Button>(picker,"ApplyModel"));
                    });
                    Pass(id.Text=="sonnet"&&!url.IsVisible,"The assistant form can choose a Claude alias without an API key or request");
                    type.SelectedItem="OpenAI 兼容";
                    Pass(id.Text=="custom:team/small"&&url.Text==prev,"Switching providers and returning preserves unsaved custom endpoint and model fields");
                    type.SelectedItem="Claude Code";Pass(id.Text=="sonnet","Provider-specific in-progress selections are independent");
                    type.SelectedItem="DeepSeek";
                    await TestSheet(()=>Click(ReviewControl<Button>(s,"PickAgentModel")),picker=>{
                        Pass(ModelRows(picker).Count>=2&&ReviewText(picker,"示例"),"Offline presets are explicitly labeled as examples, not account-entitled results");
                        Click(ListedModel(picker,"deepseek-v4-pro"));Click(ReviewControl<Button>(picker,"ApplyModel"));
                    });
                    Pass(id.Text=="deepseek-v4-pro"&&configured.Model=="review-pro","Assistant picker stages a value only until the form itself is saved");
                    Click(FindBtn(s,"取消"));
                });
                await TestSheetAsync(()=>w.EditAgent(configured),async s=>{
                    var type=ReviewControl<ComboBox>(s,"Provider");var url=ReviewControl<TextBox>(s,"ServiceUri");
                    var pw=ReviewControl<PasswordBox>(s,"Credential");
                    type.SelectedItem="OpenAI Responses";
                    url.Text="http://127.0.0.1:"+((IPEndPoint)server.LocalEndpoint).Port+"/different/v1";
                    pw.Password="temporary-wont-travel";url.Text+="/changed";
                    var check=CatalogExchange(server,200,CatalogBody("gateway-model"));
                    await TestSheetAsync(()=>Click(ReviewControl<Button>(s,"PickAgentModel")),async picker=>{
                        Click(ReviewControl<Button>(picker,"FetchModels"));
                        await UntilReview(()=>ModelRows(picker).Any(b=>b.Tag as string=="gateway-model"),"replacement endpoint catalog");
                        var wire=await check;
                        Pass(!wire.Contains(key)&&!wire.Contains("temporary-wont-travel")&&!wire.Contains("Authorization:")&&wire.Contains("/different/v1/changed/models"),
                            "Fetching after a provider or URL change cannot reuse typed or saved credentials from the former endpoint");
                        Click(FindBtn(picker,"取消"));
                    });
                    Click(FindBtn(s,"取消"));
                });
                Click(ReviewControl<Button>(w,"ToggleTheme"));w.ToastBox.Visibility=Visibility.Collapsed;await WaitUi();
                await TestSheetAsync(()=>w.PickAgentModel(cli),async s=>{
                    await UntilReview(()=>ModelRows(s).Any(b=>b.Tag as string=="demo-astra"),"Codex model directory");
                    Pass(ModelRows(s).Count==4&&!ModelRows(s).Any(b=>b.Tag as string=="hidden-model")&&!Find<Button>(s).Any(b=>b.Name=="FetchModels"&&b.IsVisible),
                        "Codex model choices include client default and visible cached IDs only, with no remote button");
                    Click(ListedModel(s,"demo-sol"));await WaitUi();
                    Capture(s,"v080-model-codex-dark");CaptureAt(s,"v080-model-codex-125",1.25);
                    Click(ReviewControl<Button>(s,"ApplyModel"));
                });
                var codex=c.Settings.Agents.Single(a=>a.Id==cli.Id);
                Pass(codex.Model=="demo-sol"&&generated==0&&!server.Pending(),"Selecting a local Codex model never runs a live CLI prompt");
                await TestSheet(()=>w.PickAgentModel(codex),s=>{Click(ListedModel(s,""));Click(ReviewControl<Button>(s,"ApplyModel"));});
                Pass(c.Settings.Agents.Single(a=>a.Id==cli.Id).Model=="","Client default is an explicit reversible choice");
                w.Width=850;w.Height=600;await WaitUi();w.ToastBox.Visibility=Visibility.Collapsed;
                Pass(OnWindow(w,w.ModelsButton)&&OnWindow(w,w.SendButton)&&OnWindow(w,w.LevelButton),
                    "Compact chat keeps response level, model button and send action reachable");
                await TestSheetAsync(()=>Click(w.ModelsButton),async s=>{
                    var bad=CatalogExchange(server,404,"error-body-must-stay-hidden");
                    Click(ReviewControl<Button>(s,"FetchModels"));
                    await UntilReview(()=>ReviewText(s,"未提供标准模型列表"),"provider without a list endpoint");await bad;
                    var id=ReviewControl<TextBox>(s,"ChosenModelId");id.Text="custom/reviewer:dev";
                    Pass(OnWindow(s,id)&&OnWindow(s,ReviewControl<Button>(s,"ApplyModel"))&&
                        !ReviewText(s,"error-body-must-stay-hidden")&&ReviewControl<Button>(s,"ApplyModel").IsEnabled,
                        "Unsupported catalog displays an actionable error and leaves compact manual entry usable");
                    Capture(s,"v080-model-manual-compact");
                    Click(ReviewControl<Button>(s,"ApplyModel"));
                });
                var reloaded=new Controller(c.Store.Folder);await reloaded.Open(folder);
                Pass(reloaded.Members().First().Model=="custom/reviewer:dev"&&reloaded.Active.Level==levelBefore&&
                    !File.ReadAllText(Path.Combine(c.Store.Folder,"settings.json"),Util.Utf).Contains(key),
                    "A manually chosen gateway ID survives restart without persisting the session key");
                await TestSheet(()=>w.OpenSettings(),s=>{
                    var strict=ReviewControl<CheckBox>(s,"CandidateStrict");strict.IsChecked=true;Click(FindBtn(s,"保存设置"));
                });
                Pass(c.State.CandidateStrict&&c.State.Usage.Count==0,"Saving per-project strict validation in settings never launches a process or assistant");
                if(GitHistory.FindGit()!=null){
                    w.Width=1440;w.Height=900;w.OpenGitReview();await w.LastGitRead;await WaitUi();
                    var selected=w.reviewDraft.Options.Files.Select(x=>x.Fingerprint).ToArray();
                    var originalPreview=w.outbound;var picker=Find<Button>(w.rightPane).Single(b=>b.Name=="ReviewModel"&&b.Tag as string==first.Id);
                    await TestSheet(()=>Click(picker),s=>{Click(ListedModel(s,"review-pro"));Click(ReviewControl<Button>(s,"ApplyModel"));});
                    await WaitUi();
                    Pass(w.outbound.Recipients.Any(a=>a.AgentId==first.Id&&a.Model=="review-pro")&&w.outbound.Recipients.Count==2&&
                        w.reviewDraft.Options.Files.Select(x=>x.Fingerprint).SequenceEqual(selected)&&w.outbound.Id!=originalPreview.Id&&generated==0&&c.State.Usage.Count==0,
                        "A review model change rebuilds its recipient and budget preview while keeping the exact selected files");
                    await RejectTask(()=>c.RunReview(originalPreview,true),"An old preview cannot contact the former model after a change");
                    await WaitUi();
                    Pass(generated==0&&c.State.Reviews.Count==0&&c.State.Usage.Count==0,"Rejecting a stale model preview leaves no charge or partial report");
                    w.ToastBox.Visibility=Visibility.Collapsed;Capture(w,"v080-model-in-review");
                }
                Pass(server.Pending()==false&&generated==0,"All desktop picker flows remain free of real model requests");
            }finally{
                server.Stop();
                Environment.SetEnvironmentVariable("CODEX_HOME",previous);
                w.Timer.Stop();if(c.AnyBusy){w.CloseAfterStop=true;c.StopAll();}else w.Close();
                Ui.SetAppearance(priorDark);
            }
        }
    }
}
