using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Text;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Reflection;

namespace PairDesk {
    partial class Tests {
        static int passes;
        static string output,dir;
        static MainWindow main;
        static Application app;
        static int code=1;
        static void Pass(bool yes,string test) {
            if(!yes)throw new Exception("FAIL "+test);
            Console.WriteLine("PASS "+test);passes++;
        }
        static void Reject(Action action,string name) {
            try{action();}catch(UserError){Pass(true,name);return;}
            throw new Exception("Expected rejection: "+name);
        }
        static async Task RejectTask(Func<Task> action,string name) {
            try{await action();}catch(UserError){Pass(true,name);return;}
            throw new Exception("Expected rejection: "+name);
        }
        static void Capture(Window w,string name){
            w.UpdateLayout();
            var pixel=new RenderTargetBitmap((int)Math.Ceiling(w.ActualWidth),(int)Math.Ceiling(w.ActualHeight),96,96,PixelFormats.Pbgra32);
            pixel.Render(w);
            var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(pixel));
            using(var fs=File.Create(Path.Combine(output,name+".png")))encoder.Save(fs);
        }
        static IEnumerable<T> Find<T>(DependencyObject parent) where T:DependencyObject {
            if(parent==null)yield break;
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++){
                var child=VisualTreeHelper.GetChild(parent,i);
                if(child is T)yield return (T)child;
                foreach(var c in Find<T>(child))yield return c;
            }
        }
        static async Task WaitUi(){
            await Task.Delay(120);
            await Application.Current.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
        }
        static void Click(Button btn){if(!btn.IsEnabled)throw new Exception("Button disabled");btn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));}
        static Button FindBtn(DependencyObject el,string name){
            return Find<Button>(el).First(b=> (b.Content as string)==name||Find<TextBlock>(b).Any(t=>t.Text==name));
        }
        static Task TestSheet(Action open,Action<Sheet> act){
            return TestSheetAsync(open,s=>{act(s);return Task.FromResult(true);});
        }
        static async Task TestSheetAsync(Action open,Func<Sheet,Task> act){
            Exception error=null;
            bool visited=false;
            // A menu closes as it opens a child dialog. Its ShowDialog can return
            // before the nested test resumes, even though the child was exercised.
            var finished=new TaskCompletionSource<bool>();
            var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(360)};
            int polls=0;
            timer.Tick+=async(s,e)=>{
                var sheet=app.Windows.OfType<Sheet>().LastOrDefault(w=>w.IsVisible);
                if(sheet==null && polls++<8)return;
                timer.Stop();
                try{if(sheet==null)throw new Exception("Sheet did not open");await act(sheet);visited=true;}catch(Exception ex){error=ex;}
                finally{if(sheet!=null&&sheet.IsVisible)sheet.Close();finished.TrySetResult(true);}
            };
            timer.Start();open();
            await WaitUi();
            if(!timer.IsEnabled&&!finished.Task.IsCompleted)
                await Task.WhenAny(finished.Task,Task.Delay(40000));
            timer.Stop();if(error!=null)throw error;if(!visited)throw new Exception("Dialog check not executed");
        }
        static async Task<string> ServeOne(TcpListener socket,int status,string response,bool events=false,Func<Task> between=null){
                var incoming=socket.AcceptTcpClientAsync();
                if(await Task.WhenAny(incoming,Task.Delay(15000))!=incoming)
                    throw new TimeoutException("Loopback fixture received no request within 15 seconds. Check local network permissions or the preceding client error.");
                using(var conn=await incoming){
                    conn.ReceiveTimeout=5000;conn.SendTimeout=5000;
                    var stream=conn.GetStream();var bytes=new List<byte>();int n;
                    while((n=stream.ReadByte())!=-1&&bytes.Count<150000){
                        bytes.Add((byte)n);int k=bytes.Count;
                        if(k>=4&&bytes[k-4]==13&&bytes[k-3]==10&&bytes[k-2]==13&&bytes[k-1]==10)break;
                    }
                    string headers=Encoding.ASCII.GetString(bytes.ToArray());
                    var line=headers.Split('\n').FirstOrDefault(x=>x.StartsWith("Content-Length:",StringComparison.OrdinalIgnoreCase));
                    int size=line==null&&headers.StartsWith("GET ")?0:Int32.Parse(line.Split(':')[1].Trim());
                    if(headers.IndexOf("Expect: 100-continue",StringComparison.OrdinalIgnoreCase)>=0){
                        var go=Encoding.ASCII.GetBytes("HTTP/1.1 100 Continue\r\n\r\n");stream.Write(go,0,go.Length);
                    }
                    byte[] body=new byte[size];int pos=0;while(pos<size){int got=stream.Read(body,pos,size-pos);if(got<=0)break;pos+=got;}
                    byte[] data=Encoding.UTF8.GetBytes(response);
                    string head="HTTP/1.1 "+status+" Test\r\nContent-Type: "+(events?"text/event-stream":"application/json")+"; charset=utf-8\r\nConnection: close\r\n"+(status==302?"Location: http://127.0.0.1:1/private\r\n":"")+"Content-Length: "+data.Length+"\r\n\r\n";
                    var prefix=Encoding.ASCII.GetBytes(head);stream.Write(prefix,0,prefix.Length);
                    int split=between==null?0:Encoding.UTF8.GetByteCount(response.Substring(0,response.IndexOf(": halfway",StringComparison.Ordinal)));
                    if(split>0){stream.Write(data,0,split);stream.Flush();await between();}
                    stream.Write(data,split,data.Length-split);
                    return headers+"\n"+Encoding.UTF8.GetString(body);
                }
        }
        static async Task ApiFixture(string type,int status,string response,Action<string> validate){
            var socket=new TcpListener(IPAddress.Loopback,0);socket.Start();
            int port=((IPEndPoint)socket.LocalEndpoint).Port;
            string address="http://127.0.0.1:"+port+"/v1";
            var test=new Agent{Provider=type,Model="model-fixture",Name="测试员",Endpoint=address};
            test.SetKey("fixture-no-real-credential",false);
            var server=Task.Run(()=>ServeOne(socket,status,response));
            try{
                var result=await Clients.Send(test,"只读","两个字",0,12,CancellationToken.None);
                Pass(status==200&&result.Text=="测试成功"&&result.Model=="served-fixture","HTTP response and model "+type);
            }catch(UserError ex){
                Pass(status!=200&&ex.Message.Contains(status.ToString())&&!ex.Message.Contains("DiagnosticMarker"),"Sanitized provider error "+status);
            }finally{socket.Stop();}
            validate(await server);
        }
        static async Task Run(string[] args){
            if(args.Contains("--project-ui")){await ProjectFirstUse();await ProjectResumeUi();await ProjectJourney();Console.WriteLine("TOTAL PASS "+passes);return;}
            if(args.Contains("--project-access")){await ProjectFirstUse();Console.WriteLine("TOTAL PASS "+passes);return;}
            if(args.Contains("--project-core")){await ProjectTests();await ProjectAccess();Console.WriteLine("TOTAL PASS "+passes);return;}
            if(args.Contains("--runner-repeat")){
                string parent=dir;
                for(int i=0;i<4;i++){dir=Path.Combine(parent,"trial-"+i);await CandidateRunnerTests();}
                Console.WriteLine("TOTAL PASS "+passes);return;
            }
            if(args.Contains("--model-core")){await ModelCatalogTests();Console.WriteLine("TOTAL PASS "+passes);return;}
            if(args.Contains("--model-ui")){await ModelPickerUi();Console.WriteLine("TOTAL PASS "+passes);return;}
            if(args.Contains("--local-model-picker")){await LocalModelPicker();Console.WriteLine("TOTAL PASS "+passes);return;}
            if(args.Contains("--candidate-ui")){await CandidateUi();await CandidateJourney();Console.WriteLine("TOTAL PASS "+passes);return;}
            if(args.Contains("--candidate-core")){await CandidateRunnerTests();await CandidateTests();Console.WriteLine("TOTAL PASS "+passes);return;}
            if(args.Contains("--review-samples")){
                int seed=Guid.NewGuid().GetHashCode(),arg=Array.IndexOf(args,"--seed");
                if(arg>=0&&(arg+1==args.Length||!Int32.TryParse(args[arg+1],out seed)))throw new ArgumentException("--seed requires a 32-bit integer.");
                await ReviewCorpus(true,seed);Console.WriteLine("TOTAL PASS "+passes);return;
            }
            if(args.Contains("--review-ui")){await V070Ui();await ReviewFlowUi();Console.WriteLine("TOTAL PASS "+passes);return;}
            if(args.Contains("--review-core")){await V070Tests();Console.WriteLine("TOTAL PASS "+passes);return;}
            if(args.Contains("--p3")){await V060Tests();Console.WriteLine("TOTAL PASS "+passes);return;}
            if(args.Contains("--live-dual")){await LiveDualRun(output,args);return;}
            if(args.Contains("--demo-gif")){await DemoGifRun(output,args);return;}
            if(args.Contains("--check-release")){
                ServicePointManager.SecurityProtocol=SecurityProtocolType.Tls12;
                var latest=await Community.Latest();
                Pass(latest.Build>=0&&latest>=new Version("0.3.0"),"Application can discover the public stable release without credentials");
                Console.WriteLine("Published version "+latest.ToString(3));return;
            }
            await DiscussionTests();
            await TeamFeatures();
            await GitReviewTests();
            await ReviewEngineTests();
            await RevisionTests();
            await V070Tests();
            await ReviewCorpus(false,707);
            await CandidateRunnerTests();
            await CandidateTests();
            await ModelCatalogTests();
            await ProjectTests();
            await ProjectAccess();
            if(args.Contains("--core")){
                Console.WriteLine("TOTAL PASS "+passes);return;
            }
            await DiscussionWireTest();
            await StreamingTests();
            if(args.Contains("--discussion")){
                Console.WriteLine("TOTAL PASS "+passes);return;
            }
            string folder=Path.Combine(dir,"示例 & Team");
            Directory.CreateDirectory(Path.Combine(folder,"Assets","Scripts"));
            Directory.CreateDirectory(Path.Combine(folder,"Assets","Editor"));
            Directory.CreateDirectory(Path.Combine(folder,"ProjectSettings"));
            Directory.CreateDirectory(Path.Combine(folder,"Library"));
            string rel="Assets/Scripts/TradeTip.cs";string full=Path.Combine(folder,rel);
            string original="\uFEFF// 群聊验证样例\r\npublic static class TradeTip\r\n{\r\n    public const string Text = \"委托提交\";\r\n}\r\n";
            File.WriteAllBytes(full,Util.Utf.GetBytes(original));
            File.WriteAllText(Path.Combine(folder,"Assets","Scripts","Portfolio.cs"),"class Portfolio {}");
            File.WriteAllText(Path.Combine(folder,"Assets","Scripts","MarketChart.cs"),"class MarketChart {}");
            File.WriteAllText(Path.Combine(folder,"Assets","Scripts","PriceHistory.cs"),"class PriceHistory {}");
            File.WriteAllText(Path.Combine(folder,"Assets","Editor","RailCheck.cs"),"class RailCheck {}");
            File.WriteAllText(Path.Combine(folder,"Assets","Scripts","credentials.json"),"sensitive-file-name");
            File.WriteAllText(Path.Combine(folder,"Assets","Scripts","unsafe.cs"),"string k = \"sk-"+new string('q',32)+"\";");
            File.WriteAllText(Path.Combine(folder,"Library","cached.cs"),"cache");
            File.WriteAllText(Path.Combine(folder,"README.md"),"# 示例项目\n这份文件只在本机预览。");
            var ctl=new Controller(Path.Combine(dir,"data"));
            foreach(var fixture in ctl.Settings.Agents.Take(2)){
                fixture.Provider="OpenAI 兼容";fixture.Endpoint="http://127.0.0.1:1/v1";fixture.Model="fixture";
            }
            await ctl.Open(folder);
            Pass(ctl.Project.Index.Count==6&&!ctl.Project.Index.ContainsKey("Library/cached.cs"),"Sensitive names, contents and generated files excluded");
            Reject(()=>ctl.Project.Read("../hidden"),"Traversal not allowed");
            Reject(()=>ctl.Project.Read("Assets/Editor/RailCheck.cs",true),"Protected checks stay read-only");
            var vault=new Agent{Name="本机测试",Endpoint="https://api.deepseek.com",Model="deepseek-flash"};
            string sampleKey="fiction-"+Util.Id();
            vault.SetKey(sampleKey,true);
            Pass(vault.Secret()==sampleKey && !Util.Json.Serialize(vault).Contains(sampleKey),"DPAPI current-user key round trip");
            var mismatch=vault.Copy();mismatch.Endpoint="https://different.invalid/v1";bool refused=false;
            try{mismatch.Secret();}catch(CryptographicException){refused=true;}
            Pass(refused,"Saved key tied to service endpoint");
            vault.SetKey(sampleKey,false);
            Pass(!Util.Json.Serialize(vault).Contains(sampleKey)&&vault.Vault=="","Session-only key is never serialized");
            Reject(()=>Clients.Address(new Agent{Provider="OpenAI 兼容",Endpoint="http://external.invalid"}),"Reject non-TLS external URLs");
            Reject(()=>Clients.Address(new Agent{Provider="DeepSeek",Endpoint="https://different.invalid"}),"Provider preset bound to official host");
            Reject(()=>Clients.Address(new Agent{Provider="OpenAI 兼容",Endpoint="https://host.invalid/v1?api_key=fake"}),"URL parameters refused");
            Reject(()=>Clients.Address(new Agent{Provider="OpenAI 兼容",Endpoint="https://user:password@host.invalid/v1"}),"Userinfo refused");
            var cli=Agent.DefaultUrl("DeepSeek");
            Pass(Clients.Address(new Agent{Provider="DeepSeek",Endpoint=cli}).AbsoluteUri=="https://api.deepseek.com/chat/completions","Official DeepSeek path");
            Pass(Clients.Address(new Agent{Provider="OpenAI Responses",Endpoint="https://api.openai.com/v1/responses"}).AbsolutePath=="/v1/responses","No duplicate path suffix");
            var d=CompareText.Compare("first\nsecond\n"+String.Join("\n",Enumerable.Range(0,70))+"\nold","first\nnew\n"+String.Join("\n",Enumerable.Range(0,70))+"\nnew");
            Pass(d.Added==2&&d.Removed==2&&!d.Clipped&&d.Rows.Count<20,"Disjoint changes collapse unchanged context");
            var response=Clients.ParseApi(Util.Json.DeserializeObject("{\"model\":\"deepseek-flash\",\"choices\":[{\"message\":{\"content\":\"看到了\",\"reasoning_content\":\"HIDDEN\"}}]}"),vault);
            Pass(response.Text=="看到了"&&!response.Text.Contains("HIDDEN"),"Reasoning metadata never surfaced");
            await ApiFixture("OpenAI 兼容",200,"{\"model\":\"served-fixture\",\"choices\":[{\"message\":{\"content\":\"测试成功\"}}]}",request=>{
                Pass(request.Contains("POST /v1/chat/completions ")&&request.Contains("Authorization: Bearer fixture-no-real-credential")&&request.Contains("\"max_tokens\":1536"),"OpenAI-compatible request payload");
            });
            await ApiFixture("OpenAI Responses",200,"{\"model\":\"served-fixture\",\"output\":[{\"type\":\"message\",\"content\":[{\"type\":\"output_text\",\"text\":\"测试成功\"}]}]}",request=>{
                Pass(request.Contains("POST /v1/responses ")&&request.Contains("\"store\":false")&&request.Contains("\"max_output_tokens\":1536"),"Responses request payload");
            });
            await ApiFixture("Anthropic Messages",200,"{\"model\":\"served-fixture\",\"content\":[{\"type\":\"text\",\"text\":\"测试成功\"}]}",request=>{
                Pass(request.Contains("POST /v1/messages ")&&request.ToLowerInvariant().Contains("x-api-key: fixture-no-real-credential")&&request.Contains("anthropic-version: 2023-06-01"),"Messages headers and request path");
            });
            await ApiFixture("OpenAI 兼容",302,"DiagnosticMarker",request=>{});
            await ApiFixture("OpenAI 兼容",401,"DiagnosticMarker",request=>{});

            main=new MainWindow(ctl);app.MainWindow=main;
            main.ShowInTaskbar=false;main.ShowActivated=false;main.WindowStartupLocation=WindowStartupLocation.Manual;main.Left=40;main.Top=25;
            main.Width=1400;main.Height=880;main.Show();
            await main.Start(folder);main.Timer.Stop();await WaitUi();
            main.SwitchRoom(ctl.Active.Id);await WaitUi();
            Capture(main,"welcome");
            Pass(main.LoadedProject&&main.Feed.Children.Count>0,"Rendered native welcome and file list");
            await TestSheet(()=>main.EditAgent(null),s=>{
                Capture(s,"agent-editor");
                var name=Find<TextBox>(s).First(x=>x.Name=="AgentName");name.Text="产品评审";
                var kind=Find<ComboBox>(s).First();kind.SelectedIndex=1;
                var url=Find<TextBox>(s).First(x=>x.Name=="ServiceUri");url.Text="http://127.0.0.1:1/v1";
                var model=Find<TextBox>(s).First(x=>x.Name=="ModelId");model.Text="fixture";
                Click(FindBtn(s,"创建助手"));
            });
            Pass(ctl.Members().Count==3&&ctl.Members()[2].Name=="产品评审","Native agent settings create and join third member");
            var newAgent=ctl.Members().Last();newAgent.SetKey(sampleKey,false);ctl.SaveSettings();
            await TestSheet(()=>main.EditAgent(null,newAgent),s=>{
                Find<TextBox>(s).First(x=>x.Name=="AgentName").Text="临时复核";
                Click(FindBtn(s,"创建助手"));
            });
            var copyAgent=ctl.Members().Last();
            Pass(copyAgent.Id!=newAgent.Id&&copyAgent.Name=="临时复核"&&copyAgent.Secret()==sampleKey&&copyAgent.Vault=="","Same endpoint can reuse a connection without creating an on-disk key");
            Pass(!File.ReadAllText(Path.Combine(ctl.Store.Folder,"settings.json")).Contains(sampleKey),"Neither source nor copy stores a session key");
            ctl.Settings.Agents.Remove(copyAgent);ctl.Active.Members.Remove(copyAgent.Id);
            ctl.SaveSettings();ctl.Save();main.RefreshAll(false);
            await TestSheet(()=>main.EditAgent(newAgent),s=>{
                var pw=Find<PasswordBox>(s).Single();pw.Password="not-a-secret-test";
                Find<TextBox>(s).First(x=>x.Name=="ServiceUri").Text="https://different.invalid/v1";
                Pass(pw.Password.Length==0,"Changing API address clears typed credentials");
                Click(FindBtn(s,"保存助手"));
                Pass(s.IsVisible&&s.Status.Text.Contains("密钥"),"Previously entered key cannot follow a different service");
            });
            await TestSheet(()=>main.WorkspaceChooser(),s=>{Capture(s,"workspaces");Click(FindBtn(s,"取消"));});
            main.RefreshAll(false);
            await TestSheet(()=>main.GroupDialog(ctl.Active),s=>{Capture(s,"group-settings");Click(FindBtn(s,"保存群设置"));});
            await TestSheet(()=>main.OpenSettings(),s=>{Capture(s,"preferences");Click(FindBtn(s,"保存设置"));});
            await TestSheet(()=>main.FileDialog(rel),s=>{Capture(s,"file");Click(FindBtn(s,"附到消息"));});
            Pass(ctl.Files.Count==1&&ctl.Files.First().Path==rel,"Attach from native viewer");
            var log=new List<string>();var prompts=new List<string>();
            string edit="{\"summary\":\"补全委托成功时的提示语，保持接口和交易逻辑不变。\",\"edits\":[{\"before\":\"委托提交\",\"after\":\"委托已提交\"}]}";
            ctl.Send=async(a,sys,input,level,timeout,token)=>{
                log.Add(a.Name);prompts.Add(input);
                await Task.Delay(30,token);
                string message=sys.Contains("唯一的改动提议者")?edit:sys.Contains("独立复核者")?
                    (a.Name=="Claude"?"只更改了第 4 行的提示文字，保留了原有字段和换行符。建议在实际界面确认按钮宽度。":"表达更清楚了。请核对提交成功和失败两条分支，确认失败时不会出现已提交的提示。"):
                    (a.Name=="Codex"?"建议把“委托提交”改为“委托已提交”，给玩家明确的完成反馈。":a.Name=="Claude"?"我同意这个改法。需要保留原来的执行条件，只动成功提示。":"建议加一条回归用例，避免失败时误报成功。");
                return new Answer{Text=message,Model="本机模拟",Tokens=108,Milliseconds=35};
            };
            main.Input.Text="请一起看看这段委托提示，给我两点具体的建议。";
            await TestSheet(()=>main.DeliveryPreview(),s=>{Capture(s,"delivery");Click(FindBtn(s,"返回编辑"));});
            Pass(log.Count==0,"Recipient preview makes no model requests");
            Click(main.SendButton);while(ctl.Busy)await Task.Delay(50);
            Pass(main.Input.Text.Length==0&&ctl.Files.Count==0,"Send control submits once and clears accepted draft");
            Pass(log.SequenceEqual(new[]{"Codex","Claude","产品评审"})&&prompts[1].Contains("明确的完成反馈")&&prompts[2].Contains("执行条件"),"Three agents see preceding replies in order");
            var firstRound=ctl.Active.Messages.Last(x=>x.Round!=null);
            Pass(firstRound.Round.Select(x=>x.Name).SequenceEqual(log)&&firstRound.Round.All(x=>x.Status=="已回复"&&ctl.Active.Messages.Any(y=>y.Id==x.ReplyId&&y.Request==firstRound.Id)),"Round links preserve order and match replies");
            Click(FindBtn(main,"Claude · 已回复 ›"));await WaitUi();
            Pass(main.ExpandedMessages.Contains(firstRound.Round[1].ReplyId),"Click opens the correct reply");
            main.ToastBox.Visibility=Visibility.Collapsed;
            main.Expanded.Add("Assets/Scripts");main.DrawTray();await WaitUi();main.FeedScroll.ScrollToHome();await WaitUi();Capture(main,"group-chat");
            log.Clear();await ctl.Ask("@产品评审 请给出一个用例。");
            Pass(log.Count==1&&log[0]=="产品评审","Single @ recipient");
            await RejectTask(()=>ctl.Ask("@不存在 只问你"),"Unknown mention stops instead of broadcasting");
            Pass(ctl.Recipients("@Claude 请评审\n~~~diff\n+ 9 // @Codex\n~~~").Single().Name=="Claude","Quoted code cannot change recipients");
            Pass(ctl.Recipients("请让@Codex 帮忙").Single().Name=="Codex","Inline Chinese mention selects one member");
            Pass(ctl.Recipients("@所有人 一起看").Count==3,"Group mention includes all selected members");
            Pass(main.Transcript().Contains("产品评审")&&!main.Transcript().Contains(sampleKey),"Local Markdown export contains speakers but no keys");
            log.Clear();ctl.Active.Mode=1;ctl.Active.Level=2;await ctl.Ask("@Claude 请列出风险。");
            Pass(log.SequenceEqual(new[]{"Claude"})&&ctl.Active.Messages.Last().Name=="Claude","Independent review mode routes to selected member");
            ctl.Active.Level=1;
            ctl.Active.Mode=2;ctl.Attach(rel,1,5);await ctl.Ask("@Codex 只改委托成功的提示文字，其他人复核。");
            var m=ctl.Active.Messages.First(x=>x.Proposal!=null);
            Pass(ctl.Active.Messages.Last(x=>x.Round!=null).Round.Select(x=>x.Status).SequenceEqual(new[]{"已提议","已复核","已复核"}),"Proposal and review roles");
            Pass(m.Proposal.Reviewed==2&&m.Proposal.Need==2&&m.Proposal.Diff.Added==1&&m.Proposal.Diff.Removed==1,"Proposal routed to both reviewers");
            Pass(File.ReadAllBytes(full).SequenceEqual(Util.Utf.GetBytes(original)),"No write before consent");
            Reject(()=>ctl.Decide(m,true,false),"Server rejects unconfirmed application");
            main.Tab=1;main.DrawTray();main.ToastBox.Visibility=Visibility.Collapsed;main.FeedScroll.ScrollToEnd();await WaitUi();Capture(main,"proposal-chat");
            await TestSheetAsync(()=>main.Review(m),async s=>{
                Capture(s,"review");var apply=FindBtn(s,"确认写入");
                Pass(!apply.IsEnabled,"Native confirmation starts disabled");
                var box=Find<CheckBox>(s).First();
                await UntilReview(()=>box.IsEnabled,"initial write preflight");
                box.IsChecked=true;box.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Pass(!apply.IsEnabled,"Native confirmation stays disabled during the second source validation");
                await UntilReview(()=>apply.IsEnabled,"confirmed write preflight");Click(apply);
            });
            Pass(File.ReadAllBytes(full).SequenceEqual(Util.Utf.GetBytes(original.Replace("委托提交","委托已提交"))),"Confirmed change preserves UTF-8 BOM and CRLF");
            Reject(()=>ctl.Decide(m,true,true),"No replay of applied proposal");
            Reject(()=>ctl.Undo(m,false),"Undo requires explicit user confirmation");
            File.AppendAllText(full,"// do not lose this");
            Reject(()=>ctl.Undo(m,true),"Undo refuses external changes");
            Pass(File.ReadAllText(full).EndsWith("do not lose this"),"Rejected undo preserves external edit");
            File.WriteAllBytes(full,Util.Utf.GetBytes(original.Replace("委托提交","委托已提交")));
            ctl.Undo(m,true);
            Pass(m.Proposal.Status=="reverted"&&File.ReadAllBytes(full).SequenceEqual(Util.Utf.GetBytes(original)),"Undo restores exact original bytes");
            Reject(()=>ctl.Undo(m,true),"Undo cannot be replayed");
            await ctl.Refresh(true);
            ctl.Attach(rel,1,5);await ctl.Ask("测试并发保存，请重复提议。");
            var stale=ctl.Active.Messages.Last(x=>x.Proposal!=null);
            File.AppendAllText(full,"// external");
            Reject(()=>ctl.Decide(stale,true,true),"Refuse stale file after concurrent external save");
            Pass(File.ReadAllText(full).EndsWith("// external"),"External text preserved");
            await ctl.Refresh(true);main.Tab=2;main.DrawTray();await WaitUi();Capture(main,"run-output");
            var mix=ctl.Project.Read(rel);
            var target=new Attachment{Path=rel,Hash=mix.Hash,First=1,Last=mix.LineCount,Text=mix.Range(1,mix.LineCount)};
            var both=CompareText.Parse(mix,target,"{\"summary\":\"多处替换\",\"edits\":[{\"before\":\"// external\",\"after\":\"\"},{\"before\":\"TradeTip\",\"after\":\"DetailedTradeTip\"}]}","测试",1);
            both.Reviewed=1;ctl.Project.Write(both,true);ctl.Project.Revert(both,true);
            Pass(ctl.Project.Read(rel).Hash==mix.Hash,"Multi-hunk replacement and deletion undo exactly");
            Reject(()=>CompareText.Parse(mix,target,"{\"summary\":\"重复\",\"edits\":[{\"before\":\" \",\"after\":\"x\"}]}","测试",1),"Ambiguous edit refused");
            var shortPart=new Attachment{Path=rel,Text="public static class TradeTip"};
            Reject(()=>CompareText.Parse(mix,shortPart,edit,"测试",1),"Edit outside selected lines refused");
            ctl.Active.Mode=0;ctl.Send=async(a,s,p,l,t,c)=>{await Task.Delay(15000,c);return new Answer{Text="late"};};
            var task=ctl.Ask("取消测试");
            Pass(ctl.CurrentRound[0].Status=="回复中"&&ctl.CurrentRound[1].Status=="排队中"&&ctl.Progress.Contains("下一位"),"Live queue and next member");
            ctl.Stop();await task;
            Pass(ctl.CurrentRound==null&&ctl.Active.Messages.Last(x=>x.Round!=null).Round.Select(x=>x.Status).SequenceEqual(new[]{"已停止","已跳过","已跳过"}),"Cancellation distinguishes stopped and skipped");
            Pass(!ctl.Busy&&ctl.Active.Messages.Last().Kind=="notice"&&!ctl.Active.Messages.Any(x=>x.Text=="late"),"Cancellation suppresses late reply");
            ctl.Send=(a,s,p,l,t,c)=>{if(a.Name=="Claude")throw new UserError("模拟错误");return Task.FromResult(new Answer{Text="收到"});};
            await ctl.Ask("单个成员失败测试");
            Pass(ctl.Active.Messages.Last(x=>x.Round!=null).Round.Select(x=>x.Status).SequenceEqual(new[]{"已回复","失败","已回复"}),"One failure does not hide later replies");
            ctl.Save();ctl.SaveSettings();
            var reload=new Controller(ctl.Store.Folder);await reload.Open(folder);
            Pass(reload.Active.Messages.First(x=>x.Round!=null).Round[1].ReplyId==firstRound.Round[1].ReplyId,"Reply links survive reload");
            Pass(reload.Active.Messages.Count==ctl.Active.Messages.Count&&reload.Members().Count==3,"Conversation and membership survive reload");
            main.ToastBox.Visibility=Visibility.Collapsed;
            main.Width=940;main.Height=660;main.Tab=0;main.DrawTray();await WaitUi();Capture(main,"compact");
            Pass(main.Input.ActualWidth>250&&main.SendButton.ActualWidth>30,"Compact composer remains usable");
            main.Width=1120;main.Height=710;await WaitUi();
            await TestSheet(()=>main.GroupDialog(null),s=>{var field=Find<TextBox>(s).First();field.Text="独立讨论";Click(FindBtn(s,"创建群聊"));});
            Pass(ctl.Active.Title=="独立讨论"&&ctl.Active.Messages.Count==0,"New native group has independent history");
            main.Width=1360;main.Height=860;await WaitUi();
            var savedRoom=ctl.Active.Id;
            string otherFolder=Path.Combine(dir,"另一个项目");Directory.CreateDirectory(otherFolder);
            await main.SwitchProject(otherFolder);
            Pass(ctl.Active.Id!=savedRoom&&ctl.Active.Messages.Count==0,"Workspace switch isolates histories");
            await main.SwitchProject(folder);
            Pass(ctl.Active.Id==savedRoom&&ctl.Settings.Recent.Count==2,"Workspace history and last group restored");
            await DiscussionUi(ctl,rel,full,edit);
            await TeamUi(ctl,rel);
            await V060Ui(ctl);
            await RevisionUi();
            await V070Ui();
            await ReviewFlowUi();
            await CandidateUi();
            await CandidateJourney();
            await ModelPickerUi();
            await ProjectFirstUse();
            await ProjectResumeUi();
            await ProjectJourney();
            if(args.Length>1){
                await main.SwitchProject(args[1]);
                Pass(ctl.Project.Index.Count>100,"Real workspace scanned without writing source");
                Pass(ctl.State.Rooms.Any(r=>r.Id=="web-main")&&ctl.State.Rooms.First(r=>r.Id=="web-main").Messages.Count>0,"Prior chat imported locally, separate room");
                int already=ctl.ImportHistory(false);Pass(already==0,"Repeated import adds no duplicates");
                var payload=Clients.ContextPayload(ctl.State.Rooms.First(r=>r.Id=="web-main"),"本机测试",new List<Attachment>(),"",new List<string>(),null,1);
                Pass(payload.Contains("\"recent\":[]"),"Imported history excluded from outbound context");
            }
            Console.WriteLine("TOTAL PASS "+passes);
        }
        [STAThread]
        public static int Main(string[] args) {
            try{
                output=Path.GetFullPath(args[0]);Directory.CreateDirectory(output);
                dir=Path.Combine(output,"case-"+Util.Id());Directory.CreateDirectory(dir);
                app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};Ui.Resources();
                app.DispatcherUnhandledException+=(s,e)=>{Console.Error.WriteLine(e.Exception);code=1;e.Handled=true;app.Shutdown(1);};
                app.Startup+=async(s,e)=>{
                    try{await Run(args);code=0;}catch(Exception ex){Console.Error.WriteLine(ex.ToString());}
                    finally{if(main!=null)main.Timer.Stop();app.Shutdown(code);}
                };
                app.Run();return code;
            }catch(Exception ex){Console.Error.WriteLine(ex.ToString());return 1;}
        }
    }
}
