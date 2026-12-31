using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace PairDesk {
    partial class Tests {
        static Agent ModelApi(TcpListener server,string provider="OpenAI 兼容"){
            return new Agent{Name="测试助手",Model="local-chat",Provider=provider,
                Endpoint="http://127.0.0.1:"+((IPEndPoint)server.LocalEndpoint).Port+"/gateway/v1"};
        }
        static string CatalogBody(params string[] names){
            return Util.Json.Serialize(new{data=names.Select(id=>new{id}).ToArray()});
        }
        static Task<string> CatalogExchange(TcpListener server,int status,string response){
            return Task.Run(()=>ServeOne(server,status,response));
        }
        static async Task ModelCatalogTests(){
            var cache=Path.Combine(dir,"model-cache-"+Util.Id()+".json");
            var missing=ModelCatalog.CodexIds(cache);
            Pass(missing.Count==0,"No Codex configuration is required to open the local model picker");
            File.WriteAllText(cache,Util.Json.Serialize(new{models=new object[]{
                new {slug="local-fast",visibility="list",description="unrelated data"},
                new {slug="local-pro",visibility="list"},
                new {slug="local-hidden",visibility="hide"},new{slug="hidden",hidden=true},
                new {slug="local-fast",visibility="list"},new {slug="--model"},new {slug="sk-"+new string('x',26)},
                new {slug="line\r\nbreak"},new {slug="local-pro extra"}}}),Util.Utf);
            Pass(ModelCatalog.CodexIds(cache).SequenceEqual(new[]{"local-fast","local-pro"}),
                "Only visible distinct and safe model IDs are imported from the optional Codex cache");
            File.WriteAllText(cache,"{broken",Util.Utf);
            Pass(ModelCatalog.CodexIds(cache).Count==0,"Malformed Codex cache falls back without disabling custom IDs");
            var cli=new Agent{Name="本机",Provider="Claude Code"};
            var aliases=ModelCatalog.Local(cli,new Agent[0]).Select(m=>m.Id).ToList();
            Pass(aliases.First()==""&&aliases.Contains("sonnet")&&aliases.Contains("opus")&&aliases.Contains("haiku"),
                "Claude picker supports client defaults and offline aliases without starting the CLI");
            var codex=Clients.CodexExecOptions(@"C:\PairDesk",new HashSet<string>(),new string[0],"test-choice",true);
            Pass(codex.IndexOf("--model")>0&&codex[codex.IndexOf("--model")+1]=="test-choice"&&
                !Clients.CodexExecOptions(@"C:\PairDesk",new HashSet<string>(),new string[0],"",true).Contains("--model"),
                "The chosen Codex ID is a separate CLI argument and the client default omits it entirely");
            foreach(var provider in Agent.Kinds){
                var baseUrl=Agent.DefaultUrl(provider);
                var a=new Agent{Name="协议",Provider=provider,Endpoint=baseUrl,Model="selected"};
                if(a.Cli){Reject(()=>ModelCatalog.ModelsAddress(a),"No API discovery for subscription "+provider);continue;}
                var endpoint=ModelCatalog.ModelsAddress(a);
                string original=Clients.Address(a).AbsoluteUri;
                a.Endpoint=original;
                Pass(endpoint.AbsoluteUri==baseUrl+"/models"&&ModelCatalog.ModelsAddress(a)==endpoint,
                    "Catalog requests retain the exact provider prefix even with a full completion URL: "+provider);
            }
            Reject(()=>ModelCatalog.ModelsAddress(new Agent{Provider="OpenAI 兼容",Endpoint="http://example.invalid/v1"}),"Catalog rejects non-loopback HTTP");
            Reject(()=>ModelCatalog.ModelsAddress(new Agent{Provider="OpenAI 兼容",Endpoint="https://example.invalid/v1?token=hidden"}),"Catalog rejects credentials in queries");
            Reject(()=>ModelCatalog.ModelsAddress(new Agent{Provider="DeepSeek",Endpoint="https://example.invalid"}),"Catalog honors the pinned DeepSeek host");
            var server=new TcpListener(IPAddress.Loopback,0);server.Start();
            try{
                var agent=ModelApi(server);string key="private-fixture-"+Util.Id();
                agent.SetKey(key,false);
                var initial=CatalogExchange(server,200,CatalogBody("first","next","first",key,"sk-"+new string('y',22),"m\r\nn",""));
                var choices=await ModelCatalog.Fetch(agent,CancellationToken.None);
                string headers=await initial;
                Pass(choices.SequenceEqual(new[]{"first","next"})&&headers.StartsWith("GET /gateway/v1/models HTTP/")&&
                    headers.Contains("Authorization: Bearer "+key)&&!headers.Contains("local-chat")&&!headers.Contains("unrelated data")&&
                    !headers.Contains("messages")&&!headers.Contains("prompt")&&!headers.Contains("Cookie:"),
                    "Discovery sends only an authenticated GET, filters echoed secrets and never sends model prompts or project context");
                var anthropic=ModelApi(server,"Anthropic Messages");anthropic.SetKey(key,false);
                var pages=Task.Run(async()=>{
                    string r1=await ServeOne(server,200,Util.Json.Serialize(new{data=new[]{new{id="a"}},has_more=true,last_id="next-page"}));
                    string r2=await ServeOne(server,200,CatalogBody("b","a"));
                    return new[]{r1,r2};
                });
                var two=await ModelCatalog.Fetch(anthropic,CancellationToken.None);var sent=await pages;
                Pass(two.SequenceEqual(new[]{"a","b"})&&sent.All(r=>r.Contains("x-api-key: "+key)&&r.Contains("anthropic-version: 2023-06-01")&&!r.Contains("Authorization: Bearer"))&&
                    sent[1].StartsWith("GET /gateway/v1/models?after_id=next-page "),"Anthropic catalog uses its own headers, bounded pagination and stable deduplication");
                foreach(int code in new[]{302,401,403,404,429,500}){
                    var result=CatalogExchange(server,code,"DiagnosticMarker "+key);
                    string reason="";
                    try{await ModelCatalog.Fetch(agent,CancellationToken.None);}catch(UserError ex){reason=ex.Message;}
                    await result;
                    Pass(reason!=""&&!reason.Contains(key)&&!reason.Contains("DiagnosticMarker")&&agent.Model=="local-chat"&&
                        (code!=302||reason.Contains("跳转")),"Catalog HTTP "+code+" cannot leak details, redirect or silently replace the model");
                }
                foreach(var body in new[]{"not json","{\"data\":[]}","{\"models\":[\"foo\"]}","{\"data\":[],\"has_more\":true}"}){
                    var fixture=CatalogExchange(server,200,body);
                    await RejectTask(()=>ModelCatalog.Fetch(agent,CancellationToken.None),"Empty, malformed or incomplete catalog falls back to manual entry");
                    await fixture;
                }
                var cts=new CancellationTokenSource();cts.Cancel();bool cancelled=false;
                try{await ModelCatalog.Fetch(agent,cts.Token);}catch(OperationCanceledException){cancelled=true;}
                Pass(cancelled&&!server.Pending(),"A cancelled lookup does not send a catalog request");
                var profile=new Controller(Path.Combine(dir,"models-storage-"+Util.Id()));
                string project=Path.Combine(dir,"模型选择-"+Util.Id());Directory.CreateDirectory(project);
                agent.InputPrice=4.5m;agent.OutputPrice=7m;agent.Currency="USD";
                profile.Settings.Agents=new List<Agent>{agent};profile.Settings.Streaming=false;await profile.Open(project);
                profile.Active.Mode=1;profile.Active.Level=2;profile.Active.Draft="未发送的测试草稿";profile.Save();
                profile.SelectModel(agent,"new-model",null,null,"CNY");
                var current=profile.Members().Single();var previous=ModelCatalog.Prices(current,"local-chat");
                Pass(current.Model=="new-model"&&!current.InputPrice.HasValue&&previous!=null&&previous.InputPrice==4.5m&&previous.Currency=="USD"&&
                    current.Secret()==key&&profile.State.Usage.Count==0&&profile.Active.Level==2&&profile.Active.Mode==1&&profile.Active.Draft.Contains("草稿"),
                    "Saving a model preserves credentials and room mode while isolating prices and charging nothing");
                Reject(()=>profile.SelectModel(agent,"stale-model",null,null,"CNY"),"Obsolete settings forms cannot overwrite a newer model");
                Reject(()=>profile.SelectModel(current,"",null,null,"CNY"),"An API without a model cannot replace the working configuration");
                var request=CatalogExchange(server,200,Util.Json.Serialize(new{model="served-model",choices=new[]{new{message=new{content="收到。"},finish_reason="stop"}}}));
                await profile.Ask("检查实际型号。");var wire=await request;
                Pass(wire.StartsWith("POST /gateway/v1/chat/completions")&&wire.Contains("\"model\":\"new-model\"")&&!wire.Contains("local-chat")&&
                    profile.Active.Messages.Last().Model=="served-model"&&profile.Members()[0].Model=="new-model"&&profile.State.Usage.Count==1,
                    "Actual HTTP uses the newly selected ID while retaining the provider-reported model on the reply");
                var old=profile.Members()[0];var next=old.Copy();next.Endpoint+="/another";
                Pass(!ModelCatalog.SameTarget(old,next)&&ModelCatalog.Remember(old,next).Count==0&&ModelCatalog.Prices(next,"local-chat")==null&&
                    !ModelCatalog.Local(next,new[]{old}).Any(o=>o.Id=="local-chat"),
                    "An endpoint change drops saved model history and never imports unrelated connection IDs");
                for(int n=0;n<17;n++)profile.SelectModel(profile.Members()[0],"saved-"+n,null,null,"USD");
                var reopened=new Controller(profile.Store.Folder);await reopened.Open(project);
                Pass(reopened.Members().Single().Model=="saved-16"&&reopened.Members()[0].ModelHistory.Count==ModelCatalog.HistoryLimit&&
                    !File.ReadAllText(Path.Combine(profile.Store.Folder,"settings.json")).Contains(key),
                    "Bounded per-assistant model history survives restart without persisting a session credential");
                var loaded=reopened.Members().Single();
                reopened.Running=new CancellationTokenSource();
                Reject(()=>reopened.SelectModel(loaded,"blocked",null,null,"CNY"),"Running operations block assistant configuration changes");
                reopened.Running.Dispose();reopened.Running=null;
            }finally{server.Stop();}
        }
    }
}
