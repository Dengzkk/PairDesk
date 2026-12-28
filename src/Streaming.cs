using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Diagnostics;

namespace PairDesk {
    public static partial class Clients {
        sealed class StreamState {
            public readonly Answer Result=new Answer();
            readonly bool anthropic,responses;
            readonly string key;
            readonly Action<string> live;
            readonly StringBuilder output=new StringBuilder();
            readonly Stopwatch timer=Stopwatch.StartNew();
            int shown;
            public bool Complete,StopSeen;
            public StreamState(Agent agent,string secret,Action<string> preview){
                anthropic=agent.Provider=="Anthropic Messages";responses=agent.Provider=="OpenAI Responses";
                Result.Model=agent.Model;key=secret;live=preview;
            }
            void CheckModel(object data){
                string model=Util.Str(data,"model");
                if(key.Length>0&&model.Contains(key))throw new UserError("返回了认证信息，回复已丢弃。");
                if(model.Length>0&&model.Length<=140&&!model.Any(Char.IsControl)&&!Util.Sensitive(model))Result.Model=model;
                ReadUsage(Result,Util.Get(data,"usage"));
            }
            public void Event(string data){
                if(data=="[DONE]"&&!anthropic&&!responses){Complete=true;return;}
                object o;
                try{o=Util.Json.DeserializeObject(data);}catch{throw new UserError("流式数据格式无效，请关闭此助手的流式回复后重试。");}
                string type=Util.Str(o,"type"),part="";
                if(type=="error"||type=="response.failed"||Util.Get(o,"error")!=null)
                    throw new UserError("服务返回流式错误，未保存部分答复。");
                if(anthropic){
                    if(type=="message_start")CheckModel(Util.Get(o,"message"));
                    if(type=="content_block_start"&&Util.Str(Util.Get(o,"content_block"),"type")=="text")part=Util.Str(Util.Get(o,"content_block"),"text");
                    if(type=="content_block_delta"&&Util.Str(Util.Get(o,"delta"),"type")=="text_delta")part=Util.Str(Util.Get(o,"delta"),"text");
                    if(type=="message_delta"){
                        CheckModel(o);
                        if(Util.Str(Util.Get(o,"delta"),"stop_reason")=="max_tokens")throw new UserError("流式回复达到输出上限，请提高档位。");
                    }
                    if(type=="message_stop")Complete=true;
                }else if(responses){
                    if(type=="response.output_text.delta")part=Util.Str(o,"delta");
                    if(type=="response.incomplete")throw new UserError("回复不完整，未保存部分答复。");
                    if(type=="response.completed"){
                        var response=Util.Get(o,"response");CheckModel(response);
                        if(Util.Str(response,"status")=="incomplete"||Util.Get(response,"error")!=null)throw new UserError("服务未给出完整回复。");
                        Complete=true;
                    }
                }else{
                    CheckModel(o);
                    var choice=Util.ArrayOf(Util.Get(o,"choices")).FirstOrDefault();
                    string finish=Util.Str(choice,"finish_reason");
                    if(finish!=""&&finish!="stop")throw new UserError("流式回复未正常完成，请核对输出上限和模型配置。");
                    if(finish=="stop")StopSeen=true;
                    part=Util.Str(Util.Get(choice,"delta"),"content");
                }
                if(part.Length==0)return;
                output.Append(part);
                Util.Require(output.Length<=100000,"回复太长，请拆分问题。");
                if(shown>0&&timer.ElapsedMilliseconds<55)return;
                string full=output.ToString();CheckText(full);
                // Do not display a partial token that could still be part of a credential.
                int safe=full.LastIndexOfAny(new[]{' ','\t','\r','\n','。','，','；','！','？'});
                if(key.Length>0){
                    for(int n=Math.Min(key.Length-1,full.Length);n>0;n--)
                        if(full.EndsWith(key.Substring(0,n),StringComparison.Ordinal)){safe=Math.Min(safe,full.Length-n-1);break;}
                }
                if(safe<shown)return;
                shown=safe+1;timer.Restart();live(full.Substring(0,shown));
            }
            void CheckText(string value){
                Util.Require(key.Length==0||!value.Contains(key),"服务返回了认证信息，已丢弃本次回复。");
                Util.CheckShare(value);
            }
            public Answer End(){
                Util.Require(Complete||StopSeen,"连接提前结束，未保存部分回复。可单独重试该成员。");
                Result.Text=output.ToString();CheckText(Result.Text);return Result;
            }
        }
        static async Task<Answer> ReadEvents(Agent agent,Stream stream,string key,Action<string> live,CancellationToken token){
            var state=new StreamState(agent,key,live);
            var block=new StringBuilder();int consumed=0;
            using(token.Register(()=>stream.Dispose()))
            using(var reader=new StreamReader(stream,Util.Utf,false,2048,true)){
                var chars=new char[2048];var line=new StringBuilder();
                int stopTailEvents=0;bool eof=false;
                try{
                    // Some OpenAI-compatible gateways close right after finish_reason=stop without sending [DONE].
                    // Keep reading briefly after finish_reason so trailing usage chunks and [DONE] are still counted.
                    while(!state.Complete&&stopTailEvents<=8){
                        token.ThrowIfCancellationRequested();
                        int read=await reader.ReadAsync(chars,0,chars.Length).ConfigureAwait(false);
                        if(read==0){eof=true;break;}
                        consumed+=read;Util.Require(consumed<=2097152,"流式数据超过上限。");
                        for(int i=0;i<read&&!state.Complete&&stopTailEvents<=8;i++){
                            char ch=chars[i];
                            if(ch=='\r')continue;
                            if(ch!='\n'){line.Append(ch);continue;}
                            string s=line.ToString();line.Clear();
                            if(s.StartsWith("data:",StringComparison.Ordinal)){
                                if(block.Length>0)block.Append('\n');
                                block.Append(s.Substring(5).TrimStart());
                            }else if(s.Length==0&&block.Length>0){
                                state.Event(block.ToString());block.Clear();
                                if(state.StopSeen)stopTailEvents++;
                            }
                        }
                    }
                    token.ThrowIfCancellationRequested();
                    if(!state.Complete&&eof){
                        if(line.ToString().StartsWith("data:",StringComparison.Ordinal))block.Append(line.ToString().Substring(5).TrimStart());
                        if(block.Length>0)state.Event(block.ToString());
                    }
                    return state.End();
                }catch{token.ThrowIfCancellationRequested();throw;}
            }
        }
    }
}
