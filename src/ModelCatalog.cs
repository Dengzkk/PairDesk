using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace PairDesk {
    // Only explicitly saved IDs and their local price settings persist. Never copy a
    // catalog response, a credential or a CLI's instructions into a profile.
    public sealed class ModelProfile {
        public string Model="",Currency="CNY",Target="";
        public decimal? InputPrice,OutputPrice;
        internal static ModelProfile Read(Agent a){
            return new ModelProfile{Model=a.Model,Currency=a.Currency,InputPrice=a.InputPrice,OutputPrice=a.OutputPrice,Target=ModelCatalog.Target(a)};
        }
    }
    internal sealed class ModelChoice {
        internal string Id,Origin;
        internal ModelChoice(string id,string origin){Id=id;Origin=origin;}
    }
    internal static class ModelCatalog {
        internal const int HistoryLimit=12;
        const int PayloadLimit=4*1024*1024;
        internal static bool SameTarget(Agent a,Agent b){
            return a!=null&&b!=null&&a.Provider==b.Provider&&
                String.Equals((a.Endpoint??"").Trim().TrimEnd('/'),(b.Endpoint??"").Trim().TrimEnd('/'),StringComparison.Ordinal);
        }
        internal static string Target(Agent a){
            return Util.Digest(a.Provider+"\n"+(a.Endpoint??"").Trim().TrimEnd('/'));
        }
        internal static bool SafeId(string id,bool cli=false){
            if(String.IsNullOrEmpty(id)||id.Length>(cli?120:160)||Util.Sensitive(id)||id.Trim()!=id)return false;
            if(id.Any(c=>char.IsControl(c)||char.GetUnicodeCategory(c)==System.Globalization.UnicodeCategory.Format))return false;
            if(cli&&!Regex.IsMatch(id,@"\A[\w][\w\-./:@+\[\]]{0,119}\z"))return false;
            try{Util.Utf.GetByteCount(id);}catch(EncoderFallbackException){return false;}
            return true;
        }
        internal static List<ModelProfile> Remember(Agent before,Agent after){
            if(!SameTarget(before,after))return new List<ModelProfile>();
            string target=Target(after);
            return new[]{ModelProfile.Read(before)}.Concat(before.ModelHistory??new List<ModelProfile>())
                .Where(p=>p!=null&&p.Target==target&&p.Model!=after.Model&&SafeId(p.Model,after.Cli))
                .GroupBy(p=>p.Model,StringComparer.Ordinal).Take(HistoryLimit).Select(g=>g.First()).ToList();
        }
        internal static ModelProfile Prices(Agent owner,string id){
            if(owner==null)return null;
            if(owner.Model==id)return ModelProfile.Read(owner);
            string target=Target(owner);
            return (owner.ModelHistory??new List<ModelProfile>()).FirstOrDefault(p=>p!=null&&p.Target==target&&p.Model==id);
        }
        internal static List<ModelChoice> Local(Agent agent,IEnumerable<Agent> agents){
            var options=new List<ModelChoice>();
            Action<string,string> add=(id,origin)=>{
                if((id==""&&agent.Cli||SafeId(id,agent.Cli))&&!options.Any(o=>o.Id==id))
                    options.Add(new ModelChoice(id,origin));
            };
            if(agent.Cli)add("","不指定型号，由客户端决定");
            add(agent.Model,"当前设置");
            string target=Target(agent);
            foreach(var p in agent.ModelHistory??new List<ModelProfile>())if(p!=null&&p.Target==target)add(p.Model,"最近使用");
            foreach(var other in agents.Where(a=>SameTarget(agent,a)&&a.Id!=agent.Id))add(other.Model,"同一连接已配置");
            if(agent.Provider=="Claude Code"){
                foreach(var alias in new[]{"sonnet","opus","haiku"})add(alias,"Claude Code 别名");
            }
            if(!agent.Cli&&(agent.Endpoint??"").TrimEnd('/')==Agent.DefaultUrl(agent.Provider)){
                string[] presets={};
                switch(agent.Provider){
                    case "DeepSeek":presets=new[]{"deepseek-flash","deepseek-v4-pro"};break;
                    case "OpenAI 兼容":case "OpenAI Responses":presets=new[]{"gpt-5","gpt-5-mini","gpt-4.1"};break;
                    case "Anthropic Messages":presets=new[]{"claude-sonnet-4-6","claude-opus-4-6","claude-haiku-4-5"};break;
                    case "通义千问":presets=new[]{"qwen-plus","qwen-flash","qwen-max"};break;
                    case "智谱 GLM":presets=new[]{"glm-5","glm-4.7","glm-4.5-air"};break;
                    case "Kimi":presets=new[]{"kimi-k3.1-pro","kimi-k2.5","moonshot-v1-8k"};break;
                }
                foreach(var id in presets)add(id,"型号示例 · 需核对可用性");
            }
            return options;
        }
        internal static string CodexCachePath(){
            string folder=Environment.GetEnvironmentVariable("CODEX_HOME");
            if(String.IsNullOrWhiteSpace(folder))folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".codex");
            if(!Regex.IsMatch(folder,@"\A[A-Za-z]:[\\/]"))return "";
            return Path.Combine(folder,"models_cache.json");
        }
        // Use only the visible IDs in the optional, version-dependent Codex cache.
        // No CLI process, login check, session file, machine-wide config or remote call.
        internal static List<string> CodexIds(string path){
            var output=new List<string>();
            try{
                if(String.IsNullOrEmpty(path)||!File.Exists(path)||Util.Linked(path)||Util.Linked(Path.GetDirectoryName(path)))return output;
                string raw;
                using(var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete)){
                    if(stream.Length<2||stream.Length>PayloadLimit)return output;
                    var bytes=new byte[(int)stream.Length];
                    int pos=0;while(pos<bytes.Length){
                        int got=stream.Read(bytes,pos,bytes.Length-pos);
                        if(got<=0)return output;pos+=got;
                    }
                    raw=Util.Utf.GetString(bytes).TrimStart('\uFEFF');
                }
                var obj=Util.Json.DeserializeObject(raw);
                foreach(var item in Util.ArrayOf(Util.Get(obj,"models"))){
                    string id=Util.Str(item,"slug");
                    string visibility=Util.Str(item,"visibility");
                    if((visibility=="list"||visibility=="")&&!Object.Equals(Util.Get(item,"hidden"),true)&&
                        !Object.Equals(Util.Get(item,"disabled"),true)&&SafeId(id,true)&&!output.Contains(id))output.Add(id);
                    if(output.Count>=256)break;
                }
            }catch{return new List<string>();}
            return output;
        }
        internal static Uri ModelsAddress(Agent a){
            Util.Require(a!=null&&!a.Cli&&Agent.Kinds.Contains(a.Provider),"请选择支持 API 的接入方式。");
            Util.CheckShare(a.Endpoint);
            var completion=Clients.Address(a);
            string leaf=a.Provider=="OpenAI Responses"?"/responses":a.Provider=="Anthropic Messages"?"/messages":"/chat/completions";
            string url=completion.AbsoluteUri.TrimEnd('/');
            Util.Require(url.EndsWith(leaf,StringComparison.OrdinalIgnoreCase),"无法确定模型列表地址。可直接填写模型 ID。");
            var result=new Uri(url.Substring(0,url.Length-leaf.Length)+"/models");
            Util.Require(result.Authority==completion.Authority&&result.Scheme==completion.Scheme&&result.UserInfo=="","无法在原地址读取型号。");
            return result;
        }
        static string CatalogError(int code){
            if(code==401||code==403)return "密钥无效或无权列出模型。请核对账户权限，也可手动输入型号。";
            if(code>=300&&code<400)return "该地址要求跳转。为保护密钥，已停止请求。";
            if(code==404||code==405)return "此地址未提供标准模型列表，请从服务商控制台复制型号或接入点 ID。";
            if(code==429)return "服务商限制了请求频率，请稍后再试或手动输入。";
            return "未能读取模型列表（HTTP "+code+"）。原有型号未变。";
        }
        internal static async Task<List<string>> Fetch(Agent agent,CancellationToken cancel){
            var a=agent.Copy();var endpoint=ModelsAddress(a);
            cancel.ThrowIfCancellationRequested();
            string key=a.Secret();
            Util.Require(endpoint.IsLoopback||!String.IsNullOrWhiteSpace(key),"请先输入这个地址的 API 密钥，或使用手动填写。");
            bool anthropic=a.Provider=="Anthropic Messages";
            var found=new List<string>();var unique=new HashSet<string>(StringComparer.Ordinal);
            var cursors=new HashSet<string>(StringComparer.Ordinal);
            using(var handler=new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false,UseDefaultCredentials=false})
            using(var client=new HttpClient(handler){Timeout=Timeout.InfiniteTimeSpan,MaxResponseContentBufferSize=PayloadLimit})
            using(var linked=CancellationTokenSource.CreateLinkedTokenSource(cancel)){
                linked.CancelAfter(TimeSpan.FromSeconds(15));
                try{
                    Uri page=endpoint;
                    for(int i=0;i<12;i++){
                        linked.Token.ThrowIfCancellationRequested();
                        using(var request=new HttpRequestMessage(HttpMethod.Get,page)){
                            if(anthropic){
                                request.Headers.Add("anthropic-version","2023-06-01");
                                if(key.Length>0)request.Headers.Add("x-api-key",key);
                            }else if(key.Length>0)request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",key);
                            using(var response=await client.SendAsync(request,HttpCompletionOption.ResponseContentRead,linked.Token).ConfigureAwait(false)){
                                Util.Require(response.IsSuccessStatusCode,CatalogError((int)response.StatusCode));
                                string raw=await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                                object doc;
                                try{doc=Util.Json.DeserializeObject(raw);}catch{throw new UserError("该接口没有返回可识别的模型列表，可手动填写 ID。");}
                                var items=Util.Get(doc,"data") as object[];
                                Util.Require(items!=null,"该地址不支持标准模型列表。可手动输入服务商提供的 ID。");
                                foreach(var item in items){
                                    var id=Util.Str(item,"id");
                                    if(!SafeId(id)||(key.Length>0&&id.Contains(key))||Util.Str(item,"lifecycle")=="retired")continue;
                                    if(unique.Add(id))found.Add(id);
                                }
                                Util.Require(found.Count<=10000,"型号列表过大，请手动填写模型 ID。");
                                if(!Object.Equals(Util.Get(doc,"has_more"),true)){
                                    cancel.ThrowIfCancellationRequested();
                                    Util.Require(found.Count>0,"该账户没有返回可选择的型号，请核对权限或手动填写。");
                                    return found;
                                }
                                // Never follow provider-supplied URLs or send authentication to another target.
                                string cursor=Util.Str(doc,"last_id");
                                Util.Require(SafeId(cursor)&&(key.Length==0||!cursor.Contains(key))&&cursors.Add(cursor),"列表分页不完整。请手动输入型号。");
                                page=new Uri(endpoint.AbsoluteUri+(anthropic?"?after_id=":"?after=")+Uri.EscapeDataString(cursor));
                            }
                        }
                    }
                    throw new UserError("模型列表分页过多，未显示不完整结果。请手动输入型号。");
                }catch(OperationCanceledException){
                    cancel.ThrowIfCancellationRequested();throw new UserError("获取型号超时。原有设置未变，可手动填写。");
                }catch(HttpRequestException){throw new UserError("型号列表无法连接或响应过大，请核对地址。也可以手动填写。");}
            }
        }
    }
    public partial class Controller {
        internal void SelectModel(Agent existing,string id,decimal? input,decimal? output,string currency){
            EnsureIdle();
            var index=Settings.Agents.IndexOf(existing);
            Util.Require(index>=0,"助手配置已更新，请重新选择。");
            var next=existing.Copy();
            next.Model=(id??"").Trim();next.InputPrice=input;next.OutputPrice=output;next.Currency=currency;
            Util.Require(next.Cli&&next.Model==""||ModelCatalog.SafeId(next.Model,next.Cli),"请填写有效的模型 ID，不能包含凭据或控制字符。");
            next.Validate(false);
            next.ModelHistory=ModelCatalog.Remember(existing,next);
            Settings.Agents[index]=next;
            try{SaveSettings();}catch{Settings.Agents[index]=existing;throw;}
        }
    }
}
