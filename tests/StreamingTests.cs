using System;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;

namespace PairDesk {
    partial class Tests {
        static async Task StreamingTests(){
            var c=await DiscussionRoom();c.Active.Mode=0;
            var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();
            var agent=c.Members().First();
            agent.Endpoint="http://127.0.0.1:"+((IPEndPoint)listener.LocalEndpoint).Port+"/v1";
            string stream="data: {\"choices\":[{\"delta\":{\"content\":\"第一段\"}}]}\n\ndata: {\"choices\":[{\"delta\":{\"content\":\"第二段\"},\"finish_reason\":\"stop\"}]}\n\ndata: [DONE]\n\n";
            try{
                var server=Task.Run(()=>ServeOne(listener,200,stream,true));
                await c.Ask("@主笔 请回答。");
                var request=await server;
                Pass(request.Contains("\"stream\":true")&&c.Active.Messages.Last().Text=="第一段第二段","Chat consumes actual SSE chunks in order");
                var early=new TaskCompletionSource<bool>();string seen="";
                c.PreviewChanged=()=>{if(c.Preview!=""){seen=c.Preview;early.TrySetResult(true);}};
                string first="先核对每个城市的初始库存，再检查交易成功和失败两种情况。";
                string text=": keepalive\r\n\r\ndata: {\"choices\":[{\"delta\":{\"reasoning_content\":\"HIDDEN\"}}]}\n\n"+
                    "data: {\"choices\":[{\"delta\":{\"content\":\""+first+"\"}}]}\r\n\r\n: halfway\n\n"+
                    "data: {\"choices\":[{\"delta\":{\"content\":\"完成。\"},\"finish_reason\":\"stop\"}]}\n\n"+
                    "data: {\"usage\":{\"prompt_tokens\":14,\"completion_tokens\":23,\"total_tokens\":37},\"choices\":[]}\n\ndata: [DONE]\n\n";
                bool displayed=false;
                server=Task.Run(()=>ServeOne(listener,200,text,true,async ()=>{displayed=await Task.WhenAny(early.Task,Task.Delay(2500))==early.Task;}));
                await c.Ask("@主笔 需要一个过程。");await server;
                Pass(displayed&&!seen.Contains("HIDDEN")&&c.Preview==""&&c.Active.Messages.Last().Text==first+"完成。"&&c.State.Usage.Last().Tokens==37,"Text arrives before the terminal event, reasoning stays hidden and trailing usage is counted");
                string noDone="data: {\"choices\":[{\"delta\":{\"content\":\"无结束标记收尾\"},\"finish_reason\":\"stop\"}]}\n\ndata: {\"usage\":{\"prompt_tokens\":3,\"completion_tokens\":2,\"total_tokens\":5},\"choices\":[]}\n\n";
                server=Task.Run(()=>ServeOne(listener,200,noDone,true));await c.Ask("@主笔 网关直接断流。");await server;
                Pass(c.Active.Messages.Last().Text=="无结束标记收尾"&&c.State.Usage.Last().Tokens==5,"Gateway closing after finish_reason without [DONE] keeps the reply and trailing usage");
                agent.Provider="Anthropic Messages";
                text="event: message_start\ndata: {\"type\":\"message_start\",\"message\":{\"model\":\"a\",\"usage\":{\"input_tokens\":22,\"output_tokens\":1}}}\n\n"+
                    "data: {\"type\":\"content_block_delta\",\"delta\":{\"type\":\"thinking_delta\",\"thinking\":\"HIDDEN\"}}\n\n"+
                    "data: {\"type\":\"content_block_delta\",\"delta\":{\"type\":\"text_delta\",\"text\":\"可行\"}}\n\n"+
                    "data: {\"type\":\"message_delta\",\"delta\":{\"stop_reason\":\"end_turn\"},\"usage\":{\"output_tokens\":8}}\n\ndata: {\"type\":\"message_stop\"}\n\n";
                server=Task.Run(()=>ServeOne(listener,200,text,true));
                await c.Ask("@主笔 消息。");request=await server;
                Pass(request.Contains("\"stream\":true")&&c.Active.Messages.Last().Text=="可行"&&c.State.Usage.Last().Tokens==30,"Anthropic streaming uses final cumulative output and suppresses thinking events");
                agent.Provider="OpenAI Responses";
                text="data: {\"type\":\"response.output_text.delta\",\"delta\":\"收到。\"}\n\ndata: {\"type\":\"response.completed\",\"response\":{\"model\":\"r\",\"usage\":{\"input_tokens\":123,\"output_tokens\":12}}}\n\n";
                server=Task.Run(()=>ServeOne(listener,200,text,true));await c.Ask("@主笔 回复。");await server;
                Pass(c.Active.Messages.Last().Text=="收到。"&&c.State.Usage.Last().Tokens==135,"Responses SSE terminates on response.completed");
                agent.Provider="OpenAI 兼容";
                foreach(var bad in new[]{"data: {\"choices\":[{\"delta\":{\"content\":\"不完整\"}}]}\n\n",
                    "data: {\"choices\":[{\"delta\":{\"content\":\"截断\"},\"finish_reason\":\"length\"}]}\n\ndata: [DONE]\n\n",
                    "data: {\"error\":{\"message\":\"DiagnosticMarker\"}}\n\n",
                    "data: {\"choices\":[{\"delta\":{\"content\":\"sk-\"}}]}\n\ndata: {\"choices\":[{\"delta\":{\"content\":\""+new string('q',32)+"\"}}]}\n\ndata: [DONE]\n\n"}){
                    seen="";server=Task.Run(()=>ServeOne(listener,200,bad,true));await c.Ask("@主笔 错误测试");await server;
                    Pass(c.Active.Messages.Last().Kind=="error"&&c.Preview==""&&!seen.Contains("sk-")&&!c.Active.Messages.Last().Text.Contains("DiagnosticMarker"),"Incomplete, failed or sensitive streams never become chat history");
                }
                c.Settings.Streaming=false;
                server=Task.Run(()=>ServeOne(listener,200,"{\"choices\":[{\"message\":{\"content\":\"常规\"}}]}"));
                await c.Ask("@主笔 关闭。");request=await server;
                Pass(!request.Contains("\"stream\":true")&&c.Active.Messages.Last().Text=="常规","Disabling streaming uses the normal protocol");
                c.Settings.Streaming=true;
                server=Task.Run(()=>ServeOne(listener,200,"{\"choices\":[{\"message\":{\"content\":\"普通回包\"}}]}"));
                await c.Ask("@主笔 普通回包。");await server;
                Pass(c.Active.Messages.Last().Text=="普通回包","A provider ignoring streaming works without a second paid request");
            }finally{listener.Stop();}
        }
    }
}
