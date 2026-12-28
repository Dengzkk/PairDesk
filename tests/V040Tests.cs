using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;

namespace PairDesk {
    partial class Tests {
        static async Task V040Tests(){
            // 1. Non-destructive LocalData migration and one-way backup.
            string baseDir=Path.Combine(dir,"migrate-"+Util.Id());
            string legacy=Path.Combine(baseDir,"LocalData"), target=Path.Combine(baseDir,"appdata","PairDesk");
            Directory.CreateDirectory(Path.Combine(legacy,"ChatOnly"));
            File.WriteAllText(Path.Combine(legacy,"settings.json"),"{\"Size\":17}");
            File.WriteAllText(Path.Combine(legacy,"project-a.json"),"{\"Title\":\"keep\"}");
            File.WriteAllText(Path.Combine(legacy,"ChatOnly","hello.txt"),"chat-only-data");
            DataHome.Migrate(legacy,target);
            Pass(File.ReadAllText(Path.Combine(target,"settings.json"))=="{\"Size\":17}"&&
                File.ReadAllText(Path.Combine(target,"project-a.json"))=="{\"Title\":\"keep\"}"&&
                File.ReadAllText(Path.Combine(target,"ChatOnly","hello.txt"))=="chat-only-data"&&
                !Directory.Exists(legacy)&&Directory.Exists(legacy+".migrated-backup"),
                "Legacy LocalData migrates to per-user folder and renames source to backup");

            Directory.CreateDirectory(legacy);
            File.WriteAllText(Path.Combine(legacy,"settings.json"),"{\"Size\":11}");
            DataHome.Migrate(legacy,target);
            Pass(File.ReadAllText(Path.Combine(target,"settings.json"))=="{\"Size\":17}"&&Directory.Exists(legacy),
                "Already initialized user data is never overwritten by a second legacy folder");

            var ctlData=new Controller(Path.Combine(baseDir,"user-profile"));
            Reject(()=>new Workspace(ctlData.Store.Folder),"Registered user data directory cannot be opened as project");
            string chatOnly=Path.Combine(ctlData.Store.Folder,"ChatOnly");Directory.CreateDirectory(chatOnly);
            Pass(new Workspace(chatOnly).Personal,"ChatOnly inside per-user data folder stays a Personal workspace");
            string dataSub=Path.Combine(ctlData.Store.Folder,"subdir");Directory.CreateDirectory(dataSub);
            Reject(()=>new Workspace(dataSub),"Subfolders of private data directory cannot be projects either");

            // 2. Domestic model presets share OpenAI-compatible protocol but allow Coding Plan URLs.
            Pass(Agent.Kinds[1]=="OpenAI 兼容"&&Agent.Kinds.Contains("通义千问")&&Agent.Kinds.Contains("智谱 GLM")&&Agent.Kinds.Contains("Kimi")&&Agent.Kinds.Contains("火山方舟"),
                "Domestic presets are appended without reordering existing provider indices");
            foreach(var kind in new[]{"通义千问","智谱 GLM","Kimi","火山方舟"}){
                var a=new Agent{Provider=kind,Endpoint=Agent.DefaultUrl(kind),Model="model-from-console"};
                Pass(Clients.Address(a).AbsolutePath.EndsWith("/chat/completions")&&Clients.Address(a).Scheme=="https","Preset URL "+kind+" resolves to OpenAI chat completions");
            }
            Pass(Clients.Address(new Agent{Provider="智谱 GLM",Endpoint="https://open.bigmodel.cn/api/coding/paas/v4"}).AbsolutePath=="/api/coding/paas/v4/chat/completions",
                "Domestic preset allows custom Coding Plan base URL without locking");

            // 3. Streaming propose preview + real local SSE transport.
            var sc=await DiscussionRoom();sc.Active.Mode=2;
            string sroot=sc.Project.Root;string sfile=Path.Combine(sroot,"Calc.cs");
            File.WriteAllText(sfile,"class Calc { public int Add(int a,int b){ return a-b; } }");
            await sc.Refresh(true);sc.Attach("Calc.cs",1,1);
            sc.Active.Members=new List<string>{sc.Settings.Agents[0].Id,sc.Settings.Agents[1].Id};
            var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();
            string port="http://127.0.0.1:"+((IPEndPoint)listener.LocalEndpoint).Port+"/v1";
            foreach(var a in sc.Settings.Agents.Take(2)){a.Provider="OpenAI 兼容";a.Endpoint=port;a.Model="stream-fixture";a.SetKey("",false);}
            string pj=Util.Json.Serialize(new{summary="修复 加法 被写成了减法",edits=new[]{new{before="return a-b;",after="return a+b;"}}});
            string p1=pj.Substring(0,pj.Length/2),p2=pj.Substring(pj.Length/2);
            string sse1=DeltaSse(p1)+"\n: halfway\n\n"+DeltaSse(p2)+"\n"+DeltaSse("","stop")+"\n\ndata: [DONE]\n\n";
            string sse2=DeltaSse("结论：通过\n加法逻辑已修正。","stop")+"\n\ndata: [DONE]\n\n";
            string seenPropose="";bool earlyPreview=false;
            var previewGate=new TaskCompletionSource<bool>();
            sc.PreviewChanged=()=>{if(sc.Preview.Contains("修复")){seenPropose=sc.Preview;previewGate.TrySetResult(true);}};
            try{
                var server=Task.Run(async()=>{
                    var r1=await ServeOne(listener,200,sse1,true,async()=>{earlyPreview=await Task.WhenAny(previewGate.Task,Task.Delay(2500))==previewGate.Task;});
                    var r2=await ServeOne(listener,200,sse2,true);
                    return new[]{r1,r2};
                });
                await sc.Ask("@主笔 修复加法错误。");var reqs=await server;
                sc.PreviewChanged=delegate{};
                var planMsg=sc.Active.Messages.First(x=>x.Proposal!=null);
                Pass(reqs[0].Contains("\"stream\":true")&&reqs[1].Contains("\"stream\":true")&&earlyPreview&&seenPropose.Length>0,
                    "Code proposal streams live preview chunks just like review and chat");
                Pass(planMsg.Proposal.Edits[0].After=="return a+b;"&&planMsg.Proposal.Status=="pending"&&planMsg.Proposal.Approved==1,
                    "Streamed JSON proposal is assembled into a reviewable diff");
            }finally{listener.Stop();sc.PreviewChanged=delegate{};}

            // 4. Auto-test after write + failure feedback + one repair round, never auto-writing repair.
            var c=await DiscussionRoom();c.Active.Mode=2;
            c.Active.Members=new List<string>{c.Settings.Agents[0].Id,c.Settings.Agents[1].Id};
            string rel="code.txt", full=Path.Combine(c.Project.Root,rel);
            File.WriteAllText(full,"state = broken");
            await c.Refresh(true);c.Attach(rel,1,1);
            c.State.TestCommand="findstr /C:\"state = fixed\" code.txt >nul || (echo TEST_ASSERT_FAILED & exit 2)";
            c.State.TestTimeout=30;c.State.AutoTest=true;c.State.AutoRepair=true;
            Controller.ValidateTestCommand("");
            Controller.ValidateTestCommand(c.State.TestCommand);
            Reject(()=>Controller.ValidateTestCommand("echo a\nexit 1"),"Multi-line test command rejected");

            string badPlan=Util.Json.Serialize(new{summary="改成 wrong 试试",edits=new[]{new{before="state = broken",after="state = wrong"}}});
            string goodPlan=Util.Json.Serialize(new{summary="按测试报错改成 fixed",edits=new[]{new{before="state = wrong",after="state = fixed"}}});
            var firstCalls=Script(c,badPlan,"结论：通过\n先按提议写入");
            await c.Ask("把状态修好。");
            var m1=c.Active.Messages.Last(x=>x.Proposal!=null);
            Pass(firstCalls.Count==2&&m1.Proposal.Status=="pending","First proposal completes normal review before write");
            c.Decide(m1,true,true);
            Pass(File.ReadAllText(full).Contains("state = wrong"),"User confirmed write is applied before tests run");

            var repairCalls=Script(c,goodPlan,"结论：通过\n这次修改符合报错修复要求");
            var rep=await c.VerifyWrite(m1,true);
            var tmsg=c.Active.Messages.Last(x=>x.Kind=="test");
            var rmsg=c.Active.Messages.LastOrDefault(x=>x.Proposal!=null&&x.Proposal!=m1.Proposal);
            Pass(rep.Status=="failed"&&rep.ExitCode==2&&tmsg.Test!=null&&tmsg.Test.Status=="failed","Failed post-write test is captured with exit code and output");
            Pass(repairCalls.Count==2&&repairCalls[0].Contains("TEST_ASSERT_FAILED")&&repairCalls[0].Contains("state = wrong"),
                "Failing test output and exit code are fed back to the original proposer");
            Pass(rmsg!=null&&rmsg.Proposal.RepairDepth==1&&rmsg.Proposal.Status=="pending"&&rmsg.Proposal.Reviewed==1,
                "Repair round generates a reviewed proposal rather than raw text");
            Pass(File.ReadAllText(full).Contains("state = wrong"),"Repair proposal is NEVER auto-written to project files");

            // Manual path with AutoRepair disabled: no model calls on test, explicit repair button method calls models.
            string badAgain=Util.Json.Serialize(new{summary="再次尝试但写错",edits=new[]{new{before="state = wrong",after="state = wrong2"}}});
            c.Active.Mode=2;await c.Refresh(true);c.Attach(rel,1,1);
            Script(c,badAgain,"结论：通过\nok");await c.Ask("再改一次。");
            var m2=c.Active.Messages.Last(x=>x.Proposal!=null);
            c.Decide(m2,true,true);
            c.State.AutoRepair=false;
            int beforeCount=c.Active.Messages.Count(x=>x.Proposal!=null);
            var manualPrompts=Script(c);await c.VerifyWrite(m2,false);
            Pass(c.Active.Messages.Count(x=>x.Proposal!=null)==beforeCount,"VerifyWrite without AutoRepair runs tests without invoking any model");
            string manualFix=Util.Json.Serialize(new{summary="手动触发的修复提议",edits=new[]{new{before="state = wrong2",after="state = fixed"}}});
            var manualCalls=Script(c,manualFix,"结论：通过\n可以");
            var manualRepair=await c.RepairTestFailure(tmsg2(c));
            Pass(manualCalls.Count==2&&manualRepair!=null&&manualRepair.Proposal.RepairDepth==1,"Manual repair button works when AutoRepair is off");
            c.State.AutoRepair=true;
            var noLoopCalls=Script(c);
            // Write the manual repair (still passes tests), then check RepairDepth>=1 anti-loop notice on forced failure.
            c.Decide(manualRepair,true,true);
            string failAlways="cmd /c \"exit 5\"";c.State.TestCommand=failAlways;
            int propsBefore=c.Active.Messages.Count(x=>x.Proposal!=null);
            await c.VerifyWrite(manualRepair,true);
            Pass(noLoopCalls.Count==0&&c.Active.Messages.Count(x=>x.Proposal!=null)==propsBefore&&
                c.Active.Messages.Any(x=>x.Kind=="test"&&x.Test.ExitCode==5)&&c.Active.Messages.Last().Text.Contains("不再自动循环"),
                "Quoted command runs with exact exit code and RepairDepth 1 blocks automatic repair loops");
            c.State.TestCommand="findstr /C:\"state = fixed\" code.txt >nul";
            var passRep=await c.VerifyWrite(manualRepair,false);
            Pass(passRep.Status=="passed"&&passRep.ExitCode==0,"Passing command produces a green passed test record");
            await Task.Delay(1);
        }
        static string DeltaSse(string content,string finish=""){
            var delta=new Dictionary<string,object>{{"content",content}};
            var choice=new Dictionary<string,object>{{"delta",delta}};
            if(finish.Length>0)choice["finish_reason"]=finish;
            return "data: "+Util.Json.Serialize(new Dictionary<string,object>{{"choices",new object[]{choice}}})+"\n\n";
        }
        static Message tmsg2(Controller c){return c.Active.Messages.Last(x=>x.Kind=="test"&&x.Test.Status=="failed");}
    }
}
