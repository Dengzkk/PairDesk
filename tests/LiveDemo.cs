using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace PairDesk {
    partial class Tests {
        static void GifEncoderSelfTest() {
            var frames=new List<BitmapSource>();
            foreach(int top in new[]{20,90,150}){
                var dv=new DrawingVisual();using(var dc=dv.RenderOpen()){
                    dc.DrawRectangle(System.Windows.Media.Brushes.White,null,new Rect(0,0,400,300));
                    dc.DrawRectangle(System.Windows.Media.Brushes.Black,null,new Rect(20,top,180,40));
                }
                var rtb=new RenderTargetBitmap(400,300,96,96,PixelFormats.Pbgra32);rtb.Render(dv);frames.Add(rtb);
            }
            string gif=Path.Combine(dir,"selftest-"+Util.Id()+".gif");
            WriteGif(frames,50,gif);
            using(var img=System.Drawing.Image.FromFile(gif)){
                var fd=new System.Drawing.Imaging.FrameDimension(img.FrameDimensionsList[0]);
                int count=img.GetFrameCount(fd);
                int okCount=0;
                for(int i=0;i<count;i++){
                    img.SelectActiveFrame(fd,i);
                    using(var bmp=new System.Drawing.Bitmap(img.Width,img.Height)){
                        using(var g=System.Drawing.Graphics.FromImage(bmp)){
                        g.DrawImage(img,0,0,img.Width,img.Height);
                        // Latest black bar must appear at its new position AND not erase the canvas.
                        int expectedTop=new[]{20,90,150}[i];
                        var cNow=bmp.GetPixel(60,expectedTop+20);
                        var cTop=bmp.GetPixel(60,40);
                        var cCorner=bmp.GetPixel(380,280);
                        bool latest=cNow.R<60&&cNow.G<60&&cNow.B<60;
                        bool canvasOk=cCorner.R>200&&cCorner.G>200;
                        bool prevGone=i==0||cTop.R>200;
                        if(latest&&canvasOk&&prevGone)okCount++;
                        }
                    }
                }
                Pass(count==3&&okCount==3,"Incremental dirty-rect GIF encodes with correct offsets and frame compositing");
            }
        }
        static string ArgVal(string[] args,string key,string def){
            foreach(var a in args)if(a.StartsWith(key+"=",StringComparison.Ordinal))return a.Substring(key.Length+1);
            return def;
        }
        static void AddGifFrame(List<BitmapSource> frames,Window w,string line1,string line2,int progressPct){
            w.UpdateLayout();
            int sw=Math.Max(1,(int)Math.Round(w.ActualWidth)), sh=Math.Max(1,(int)Math.Round(w.ActualHeight));
            var rtb=new RenderTargetBitmap(sw,sh,96,96,PixelFormats.Pbgra32);rtb.Render(w);
            frames.Add(ComposeBanner(rtb,line1,line2,progressPct));
        }
        static BitmapSource ComposeBanner(BitmapSource src,string line1,string line2,int progressPct){
            int targetW=1120,targetH=960;int availH=targetH-86;
            double scale=Math.Min((double)targetW/src.PixelWidth,(double)availH/src.PixelHeight);
            int dw=(int)Math.Round(src.PixelWidth*scale),dh=(int)Math.Round(src.PixelHeight*scale),ox=(targetW-dw)/2;
            var canvas=new System.Drawing.Bitmap(targetW,targetH);
            using(var g=System.Drawing.Graphics.FromImage(canvas)){
                g.Clear(System.Drawing.Color.FromArgb(14,17,22));
                g.InterpolationMode=System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                using(var ms=new MemoryStream()){var enc=new PngBitmapEncoder();enc.Frames.Add(BitmapFrame.Create(src));enc.Save(ms);ms.Position=0;
                    using(var shot=System.Drawing.Image.FromStream(ms))g.DrawImage(shot,ox,86,dw,dh);}
                using(var bg=new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(24,36,61)))g.FillRectangle(bg,0,0,targetW,86);
                using(var bar=new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(66,104,222)))g.FillRectangle(bar,0,82,(int)(targetW*Math.Max(0,Math.Min(100,progressPct))/100.0),4);
                using(var f1=new System.Drawing.Font("Microsoft YaHei UI",18f,System.Drawing.FontStyle.Bold))
                using(var f2=new System.Drawing.Font("Microsoft YaHei UI",11f,System.Drawing.FontStyle.Regular))
                using(var white=new System.Drawing.SolidBrush(System.Drawing.Color.White))
                using(var pale=new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(196,214,255))){
                    g.DrawString(line1,f1,white,18,10);g.DrawString(line2,f2,pale,20,47);
                }
            }
            var outMs=new MemoryStream();canvas.Save(outMs,System.Drawing.Imaging.ImageFormat.Png);outMs.Position=0;
            var dec=new PngBitmapDecoder(outMs,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad);canvas.Dispose();return dec.Frames[0];
        }
        static void WriteGif(List<BitmapSource> frames,int delayCentis, string path){
            // Global 3-3-2 palette (256 colors) keeps colors consistent across all frames for clean delta compression.
            var colors=new List<Color>();
            for(int r=0;r<8;r++)for(int g=0;g<8;g++)for(int b=0;b<4;b++)
                colors.Add(Color.FromRgb((byte)(r*36+(r>0?3:0)),(byte)(g*36+(g>0?3:0)),(byte)(b*85)));
            var pal=new BitmapPalette(colors);
            var rects=new List<Int32Rect>();
            var cropped=new List<BitmapSource>();
            byte[] prev=null;int stride=0,fw=0,fh=0;
            for(int i=0;i<frames.Count;i++){
                var f=new FormatConvertedBitmap(frames[i],PixelFormats.Bgra32,null,0);
                fw=f.PixelWidth;fh=f.PixelHeight;stride=fw*4;
                var px=new byte[f.PixelHeight*stride];f.CopyPixels(px,stride,0);
                if(prev==null)rects.Add(new Int32Rect(0,0,fw,fh));
                else{
                    int x0=fw,y0=fh,x1=0,y1=0;bool any=false;
                    for(int y=0;y<fh;y++)for(int x=0;x<fw;x++){
                        int k=y*stride+x*4;
                        if(Math.Abs(px[k]-prev[k])+Math.Abs(px[k+1]-prev[k+1])+Math.Abs(px[k+2]-prev[k+2])>24){
                            if(x<x0)x0=x;if(x>x1)x1=x;if(y<y0)y0=y;if(y>y1)y1=y;any=true;
                        }
                    }
                    if(!any)rects.Add(new Int32Rect(0,0,2,2));
                    else{x0=Math.Max(0,(x0-4)&~3);y0=Math.Max(0,y0-4);x1=Math.Min(fw-1,((x1+4)|3));y1=Math.Min(fh-1,y1+4);rects.Add(new Int32Rect(x0,y0,x1-x0+1,y1-y0+1));}
                }
                prev=px;
                BitmapSource crop=i==0?(BitmapSource)frames[i]:new CroppedBitmap(frames[i],rects[i]);
                var idx=new FormatConvertedBitmap(crop,PixelFormats.Indexed8,pal,0);
                cropped.Add(idx);
            }
            using(var ms=new MemoryStream()){
                var enc=new GifBitmapEncoder();
                foreach(var f in cropped)enc.Frames.Add(BitmapFrame.Create(f));
                enc.Save(ms);
                byte[] raw=ms.ToArray();var outp=new MemoryStream();
                outp.Write(raw,0,13);
                byte packed=raw[10];int gct=((packed&0x80)!=0)?3*(1<<((packed&7)+1)):0;
                outp.Write(raw,13,gct);
                byte[] loop=new byte[]{0x21,0xFF,0x0B,78,69,84,83,67,65,80,69,50,46,48,0x03,0x01,0x00,0x00,0x00};
                outp.Write(loop,0,loop.Length);
                int p=13+gct,imgIndex=0;
                while(p<raw.Length){
                    int tag=raw[p];
                    if(tag==0x3B){outp.WriteByte(0x3B);break;}
                    if(tag==0x21){ // drop WPF's per-frame GCE and extensions; emit our single canonical GCE per image
                        int start=p;p+=2;while(p<raw.Length&&raw[p]!=0){p+=raw[p]+1;}p++;continue;
                    }
                    if(tag==0x2C){
                        byte[] gce=new byte[]{0x21,0xF9,0x04,0x04,(byte)(delayCentis&255),(byte)((delayCentis>>8)&255),0x00,0x00};
                        outp.Write(gce,0,gce.Length);
                        byte[] desc=new byte[10];Array.Copy(raw,p,desc,0,10);
                        var rc=rects[Math.Min(imgIndex,rects.Count-1)];imgIndex++;
                        desc[1]=(byte)(rc.X&255);desc[2]=(byte)((rc.X>>8)&255);desc[3]=(byte)(rc.Y&255);desc[4]=(byte)((rc.Y>>8)&255);
                        outp.Write(desc,0,10);p+=10;
                        byte ip=raw[p-1];if((ip&0x80)!=0){int lct=3*(1<<((ip&7)+1));outp.Write(raw,p,lct);p+=lct;}
                        outp.WriteByte(raw[p]);p++; // LZW min code size
                        while(p<raw.Length&&raw[p]!=0){int n=raw[p];outp.Write(raw,p,n+1);p+=n+1;}
                        if(p<raw.Length){outp.WriteByte(0x00);p++;}
                        continue;
                    }
                    outp.WriteByte(raw[p]);p++;
                }
                File.WriteAllBytes(path,outp.ToArray());
            }
        }
        static async Task LiveDualRun(string output,string[] args){
            Environment.SetEnvironmentVariable("NO_PROXY","localhost,127.0.0.1");
            string cheap=ArgVal(args,"--cheap","gpt-5.6-luna"), strong=ArgVal(args,"--strong","gpt-6.3-astra");
            string proj=Path.Combine(output,"live-project");Directory.CreateDirectory(proj);
            string data=Path.Combine(output,"live-data");
            string codeSrc=@"using System;
using System.Collections.Generic;
using System.Linq;

public static class CalcService {
    // 按折扣百分比计算折后价（分），四舍五入到分（AwayFromZero）；percent 必须在 0..100。
    public static int DiscountedPrice(int priceCents, int percent) {
        if (percent < 0 || percent > 100) throw new ArgumentOutOfRangeException(""percent"");
        return (int)Math.Round(priceCents * (100 - percent) / 100.0, MidpointRounding.ToEven);
    }
    // page 从 1 开始，每页 size 条；越界页返回空列表；page 或 size < 1 抛参数异常。
    public static List<T> Page<T>(List<T> source, int page, int size) {
        if (page < 1 || size < 1) throw new ArgumentOutOfRangeException(""page"");
        return source.Skip((page - 1) * size).Take(size).ToList();
    }
    // 只统计正整数（>0）的平均值并四舍五入到 2 位小数；没有正整数返回 0。
    public static double AveragePositive(List<int> values) {
        var pos = values.Where(v => v > 0).ToList();
        if (pos.Count == 0) return 0;
        return Math.Round(pos.Average(), 2, MidpointRounding.AwayFromZero);
    }
    // 仅 500-599 的服务端错误需要重试；4xx 请求错误不重试。
    public static bool ShouldRetry(int statusCode) {
        return statusCode >= 400;
    }
}";
            // Seed 4 genuine bugs matching rules 1, 2 (off-by-one via boundary case below), 3 and 4 with documented semantics.
            codeSrc=codeSrc.Replace("return source.Skip((page - 1) * size).Take(size).ToList();","return source.Skip(page * size).Take(size).ToList();");
            codeSrc=codeSrc.Replace("var pos = values.Where(v => v > 0).ToList();\n        if (pos.Count == 0) return 0;\n        return Math.Round(pos.Average(), 2, MidpointRounding.AwayFromZero);",
                "var pos = values.ToList();\n        return Math.Round(pos.Average(), 2, MidpointRounding.AwayFromZero);");
            // Also introduce a boundary bug in DiscountedPrice (integer division before multiply on remainder) for case 4 count? Keep 4 crisp bugs total:
            codeSrc=codeSrc.Replace("return (int)Math.Round(priceCents * (100 - percent) / 100.0, MidpointRounding.ToEven);",
                "return priceCents - priceCents * percent / 100 - priceCents * percent % 100 / 2;");
            string csFile=Path.Combine(proj,"CalcService.cs");File.WriteAllText(csFile,codeSrc,Util.Utf);
            string verifyMain=@"using System;
using System.Collections.Generic;
public static class VerifyMain {
    public static int Main() {
        int failed = 0;
        Action<string, bool> check = (name, ok) => { Console.WriteLine((ok ? ""PASS "" : ""FAIL "") + name); if (!ok) failed++; };
        try { check(""折扣四舍五入(101分打35%应得66分)"", CalcService.DiscountedPrice(101, 35) == 66); } catch { check(""折扣异常"", false); }
        try { bool threw = false; try { CalcService.DiscountedPrice(100, 120); } catch (ArgumentOutOfRangeException) { threw = true; } check(""折扣参数越界抛异常"", threw); } catch { check(""折扣越界测试异常"", false); }
        try { var p = CalcService.Page(new List<int>{10,20,30,40,50}, 1, 2); check(""分页第1页首条是10而非错位"", p.Count == 2 && p[0] == 10 && p[1] == 20); } catch { check(""分页异常"", false); }
        try { check(""只统计正整数且空集返回0"", CalcService.AveragePositive(new List<int>{-3, 0, 2, 3}) == 2.5 && CalcService.AveragePositive(new List<int>{-1, 0}) == 0); } catch { check(""平均值遇全负或0抛异常"", false); failed++; }
        try { check(""4xx不重试5xx重试"", CalcService.ShouldRetry(503) && CalcService.ShouldRetry(500) && !CalcService.ShouldRetry(404) && !CalcService.ShouldRetry(401)); } catch { check(""重试判断异常"", false); }
        Console.WriteLine(failed == 0 ? ""ALL_TESTS_PASSED"" : (""TESTS_FAILED count="" + failed));
        return failed == 0 ? 0 : 1;
    }
}";
            File.WriteAllText(Path.Combine(proj,"VerifyMain.cs"),verifyMain,Util.Utf);
            string ps1=@"$ErrorActionPreference = 'Stop'
$windir = $env:windir
$csc = Join-Path $windir 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
New-Item -ItemType Directory -Force -Path '.\bin' | Out-Null
& $csc /nologo /target:exe /out:.\bin\Verify.exe .\CalcService.cs .\VerifyMain.cs
if ($LASTEXITCODE -ne 0) { Write-Output 'COMPILE_FAILED'; exit 3 }
& .\bin\Verify.exe
exit $LASTEXITCODE
";
            File.WriteAllText(Path.Combine(proj,"verify.ps1"),ps1,Util.Utf);
            var ctl=new Controller(data);ctl.Settings.Agents.Clear();
            var lead=new Agent{Name="快笔-Luna",Provider="Codex CLI",Model=cheap,Color="blue",CanPropose=true,CanModify=true,CanReview=false,FinalApprover=false};
            var reviewer=new Agent{Name="严审-Astra",Provider="Codex CLI",Model=strong,Color="purple",CanPropose=true,CanModify=false,CanReview=true,FinalApprover=true};
            ctl.Settings.Agents.Add(lead);ctl.Settings.Agents.Add(reviewer);ctl.SaveSettings();
            ctl.Settings.Timeout=300;
            await ctl.Open(proj);
            ctl.Active.Members=new List<string>{lead.Id,reviewer.Id};ctl.Active.Mode=2;
            string testCmd="powershell -NoProfile -ExecutionPolicy Bypass -File verify.ps1";
            Controller.ValidateTestCommand(testCmd);
            ctl.State.TestCommand=testCmd;ctl.State.AutoTest=true;ctl.State.AutoRepair=true;ctl.State.TestTimeout=120;ctl.State.RunTokenBudget=800000;
            string contract="1) DiscountedPrice(priceCents, percent)：折后价=(priceCents*(100-percent))/100.0，四舍五入到分必须用 MidpointRounding.AwayFromZero（例如 101 分打 35% = 65.65 → 66 分）；percent 不在 0..100 必须抛 ArgumentOutOfRangeException。\n"+
                "2) Page(source, page, size)：page 从 1 开始，每页 size 条，禁止错位 Skip；越界页返回空列表；page<1 或 size<1 抛 ArgumentOutOfRangeException。\n"+
                "3) AveragePositive(values)：只对 >0 的元素求平均值并四舍五入到 2 位小数；没有正整数时返回 0，绝不能抛异常（例如 {-3,0,2,3} → 2.5）。\n"+
                "4) ShouldRetry(statusCode)：仅 500–599 返回 true，4xx（如 404、401）必须返回 false。";
            ctl.SaveBoardItem(null,"契约","订单计费与分页接口契约",contract,"基准契约（本轮验收标准）",true);
            await ctl.Refresh(true);ctl.Attach("CalcService.cs",1,File.ReadAllLines(csFile).Length);
            var baseRun=Controller.RunShellCommand(proj,testCmd,120,CancellationToken.None);
            var stats=new List<object>();var rawSend=ctl.Send;int callNum=0;
            ctl.Send=async(agent,sys,prompt,level,stageName,token)=>{
                try{
                    var ans=await rawSend(agent,sys,prompt,level,stageName,token);
                    int n=Interlocked.Increment(ref callNum);
                    stats.Add(new Dictionary<string,object>{{"seq",n},{"agent",agent.Name},{"model",ans.Model},{"timeoutSec",stageName},{"ms",ans.Milliseconds},{"tokens",ans.Tokens},{"inputTokens",ans.InputTokens??0},{"outputTokens",ans.OutputTokens??0},{"ok",true}});
                    return ans;
                }catch(Exception ex){
                    int n=Interlocked.Increment(ref callNum);
                    stats.Add(new Dictionary<string,object>{{"seq",n},{"agent",agent.Name},{"stage",stageName},{"ok",false},{"error",Util.Message(ex)}});
                    throw;
                }
            };
            var sw=System.Diagnostics.Stopwatch.StartNew();
            await ctl.Ask("请根据黑板上的接口契约修复附件 CalcService.cs 中的逻辑缺陷。只修改必要的函数实现，保持公开方法签名不变。");
            var rounds=new List<object>();
            Message current=ctl.Active.Messages.LastOrDefault(x=>x.Proposal!=null);
            int writes=0,repairWrites=0;
            for(int step=0, maxRounds=Int32.Parse(ArgVal(args,"--max-rounds","3"));step<maxRounds && current!=null;step++){
                var plan=current.Proposal;
                var entry=new Dictionary<string,object>{{"summary",plan.Summary},{"status",plan.Status},{"approved",plan.Approved},{"rejected",plan.Rejected},{"reviewed",plan.Reviewed},{"need",plan.Need},{"finalNeed",plan.FinalNeed},{"finalPass",plan.FinalPass},{"reviewText",plan.Review},{"edits",plan.Edits.Count}};
                if(plan.Status=="pending"&&plan.FinalReady&&plan.Rejected==0&&plan.Edits.Count>0){
                    int beforeCount=ctl.Active.Messages.Count;
                    ctl.Decide(current,true,true);writes++;
                    var tr=await ctl.VerifyWrite(current,true);
                    entry["applied"]=true;entry["testAfterWrite"]=tr.Status;entry["testExit"]=tr.ExitCode;entry["testOutput"]=tr.Output;
                    var extra=ctl.Active.Messages.Skip(beforeCount).FirstOrDefault(x=>x.Proposal!=null&&x.Proposal.RepairDepth==1);
                    if(tr.Status!="passed"&&extra!=null){
                        var ep=extra.Proposal;
                        entry["autoRepair"] = new Dictionary<string,object>{{"summary",ep.Summary},{"status",ep.Status},{"reviewed",ep.Reviewed},{"approved",ep.Approved},{"finalNeed",ep.FinalNeed},{"finalPass",ep.FinalPass}};
                        if(ep.Status=="pending"&&ep.FinalReady&&ep.Rejected==0&&ep.Edits.Count>0){
                            ctl.Decide(extra,true,true);repairWrites++;
                            var tr2=await ctl.VerifyWrite(extra,false);
                            entry["repairApplied"]=true;entry["testAfterRepair"]=tr2.Status;entry["repairExitCode"]=tr2.ExitCode;entry["repairTestOutput"]=tr2.Output;
                        }
                    }
                    rounds.Add(entry);break;
                }else{
                    entry["applied"]=false;rounds.Add(entry);
                    if(step<maxRounds-1){
                        await ctl.Refresh(true);ctl.Attach("CalcService.cs",1,File.ReadAllLines(csFile).Length);
                        string why="上一轮提议被复核否决或未满足终审条件。复核意见：\n"+Util.Clip(plan.Review,1200)+"\n请严格修正后重新给出完整修改提议。";
                        await ctl.Ask(why);
                        current=ctl.Active.Messages.LastOrDefault(x=>x.Proposal!=null);
                    }else break;
                }
            }
            sw.Stop();
            var afterRun=Controller.RunShellCommand(proj,testCmd,120,CancellationToken.None);
            ctl.Save();
            int totalTokens=stats.Sum(s=>Convert.ToInt32(((Dictionary<string,object>)s)["tokens"]));
            long totalInput=0,totalOutput=0;
            foreach(var s in stats){var d=(Dictionary<string,object>)s;totalInput+=Convert.ToInt64(d["inputTokens"]);totalOutput+=Convert.ToInt64(d["outputTokens"]);}
            var result=new Dictionary<string,object>{
                {"version","0.5.1"},{"cheapModel",cheap},{"strongModel",strong},{"dataFolder",data},{"projectRoot",proj},{"roomId",ctl.Active.Id},
                {"wallSeconds",Math.Round(sw.Elapsed.TotalSeconds,1)},{"modelCalls",stats.Count},{"totalTokens",totalTokens},{"totalInputTokens",totalInput},{"totalOutputTokens",totalOutput},
                {"baselineExit",baseRun.ExitCode},{"baselineOutput",baseRun.Output},{"finalExit",afterRun.ExitCode},{"finalOutput",afterRun.Output},
                {"writes",writes},{"repairWrites",repairWrites},{"rounds",rounds.ToArray()},{"calls",stats.ToArray()}
            };
            string json=Util.Json.Serialize(result);
            File.WriteAllText(Path.Combine(output,"live-result.json"),json,Util.Utf);
            Console.WriteLine("LIVE_DUAL_DONE exitFinal="+afterRun.ExitCode+" calls="+stats.Count+" tokens="+totalTokens+" wall="+sw.Elapsed.TotalSeconds.ToString("0.0")+"s");
        }
        static async Task<Window> ShowDemoMain(Controller ctl,string projectRoot,string output){
            main=new MainWindow(ctl);app.MainWindow=main;
            main.ShowInTaskbar=false;main.ShowActivated=false;main.WindowStartupLocation=WindowStartupLocation.Manual;main.Left=20;main.Top=10;
            main.Width=1380;main.Height=860;main.Show();
            await main.Start(projectRoot);main.Timer.Stop();await WaitUi();return main;
        }
        static async Task DemoGifRun(string output,string[] args){
            string liveJson=ArgVal(args,"--live-json",Path.Combine(output,"live-result.json"));
            string dataDir=Path.Combine(output,"demo-data"), projDir=ArgVal(args,"--project",Path.Combine(output,"live-project"));
            if(Directory.Exists(dataDir))try{Directory.Delete(dataDir,true);}catch{}
            var o=Util.Json.DeserializeObject(File.ReadAllText(liveJson));
            string liveData=Util.Str(o,"dataFolder");
            CopyDir(liveData,dataDir);
            var ctl=new Controller(dataDir);
            // Make agents clearly labeled demo roster without touching user profiles.
            var frames=new List<BitmapSource>();
            await ShowDemoMain(ctl,projDir,output);
            string roomId=Util.Str(o,"roomId");
            await WaitUi();
            // Scene 1: real cross-review conversation overview (5 frames).
            for(int i=0;i<5;i++){
                AddGifFrame(frames,main,"PairDesk：让几位 AI 一起改代码，而不是一个模型自说自话",
                    "本画面为真实模型产出："+ArgVal(args,"--cheapLabel","便宜模型拟改")+" 写代码，"+ArgVal(args,"--strongLabel","强模型复核")+" 挑错把关",i*5+5);
                await Task.Delay(80);
            }
            // Scene 2: role permissions editor on reviewer agent (5 frames).
            var revAgent=ctl.Settings.Agents.FirstOrDefault(a=>a.FinalApprover)??ctl.Settings.Agents.Last();
            await TestSheet(()=>main.EditAgent(revAgent),s=>{
                for(int i=0;i<5;i++)AddGifFrame(frames,s,"① 角色权限分明：提案 / 改码 / 复核 / 终审确认人",
                    "终审确认人没全部明确「结论：通过」，写入按钮直接禁用；无改码权成员不能当主笔",10+i*2);
            });
            // Scene 3: shared board + version history + diff (10 frames).
            main.Tab=4;main.DrawTray();await WaitUi();
            for(int i=0;i<3;i++){
                AddGifFrame(frames,main,"② 共享黑板：契约写进黑板，所有模型看到同一份事实",
                    "不再靠翻聊天记录对齐口径；不勾「共享」的条目不会发给模型，保存前自动拦截密钥",18+i*2);
                await Task.Delay(60);
            }
            var item=ctl.State.Board.FirstOrDefault();
            if(item==null)item=ctl.SaveBoardItem(null,"契约","支付接口契约","超时 3 秒；重试最多 1 次。","初稿",true);
            // Ensure at least 2 versions exist so diff & rollback are visibly demonstrated.
            if(item.History.Count<2)ctl.SaveBoardItem(item,item.Kind,item.Title,item.Content+"\n补充：超时重试仅限 5xx 响应。","明确重试范围",true);
            await TestSheet(()=>main.BoardEditor(item,item.Kind,item.Title,item.Content),s=>{
                for(int i=0;i<2;i++)AddGifFrame(frames,s,"② 黑板每条产物都有版本号：v1 初稿、v2 修订，正文一改就留痕","每次修改写明变更说明，最多保留最近 25 个版本",23+i*2);
            });
            await TestSheet(()=>main.BoardHistoryDialog(item),s=>{
                for(int i=0;i<3;i++)AddGifFrame(frames,s,"② 随时查看历史版本与逐行差异，一键回滚（不删历史）","回滚会基于旧内容生成新版本，团队不会丢失中间决策记录",28+i*2);
            });
            // Scene 4: real proposal diff + review verdicts + final approver gate (8 frames).
            var proposalMsg=ctl.Active.Messages.LastOrDefault(m=>m.Proposal!=null&&m.Proposal.Edits.Count>0);
            if(proposalMsg!=null){
                await TestSheet(()=>main.Review(proposalMsg),s=>{
                    for(int i=0;i<8;i++){
                        var sv=Find<System.Windows.Controls.ScrollViewer>(s).FirstOrDefault();if(sv!=null)sv.ScrollToVerticalOffset(i<3?0:sv.VerticalOffset+65*i);
                        AddGifFrame(frames,s,"③ 代码修改先出 Diff：一行行看清加了什么、删了什么","复核结论按首行「通过 / 反对」统计；终审通过 + 你勾选核对后才会真正写文件",34+i*3);
                    }
                });
            }
            // Scene 5: automatic tests + failure feedback + token budget settings (8 frames).
            main.Tab=2;main.DrawTray();await WaitUi();
            for(int i=0;i<3;i++){
                AddGifFrame(frames,main,"④ 写入后自动跑项目测试，失败回喂给原主笔自动拟修一轮",
                    "自动拟修绝不直接写盘，必须重新复核并经你确认；测试记录有绿/红结果卡",58+i*2);
                await Task.Delay(60);
            }
            await TestSheet(()=>main.OpenSettings(),s=>{
                var tb=Find<ComboBox>(s).FirstOrDefault(x=>x.Name=="TokenBudgetBox");
                for(int i=0;i<5;i++){
                    if(tb!=null)tb.SelectedIndex=2+i%2;
                    AddGifFrame(frames,s,"⑤ 轮次 + token 预算双上限：防止几个 AI 互聊死循环烧光额度","超出单轮 token 预算立即停止后续模型调用；订阅用户走官方 CLI 或套餐专属地址",66+i*6);
                }
            });
            string gifPath=Path.Combine(output,"demo.gif");
            int[] picks=new[]{1,8,26};
            for(int i=0;i<picks.Length;i++){
                var s=new PngBitmapEncoder();s.Frames.Add(BitmapFrame.Create(frames[Math.Min(picks[i],frames.Count-1)]));
                using(var fs=File.Create(Path.Combine(output,"still-"+i+".png")))s.Save(fs);
            }
            WriteGif(frames,78,gifPath); // 34 frames * 0.78s ≈ 26.5 seconds total
            Console.WriteLine("DEMO_GIF_DONE frames="+frames.Count+" path="+gifPath+" bytes="+new FileInfo(gifPath).Length);
        }
        static void CopyDir(string src,string dst){
            Directory.CreateDirectory(dst);
            foreach(var f in Directory.GetFiles(src)){
                string name=Path.GetFileName(f);if(name.EndsWith(".lock",StringComparison.OrdinalIgnoreCase))continue;
                File.Copy(f,Path.Combine(dst,name),true);
            }
            foreach(var d in Directory.GetDirectories(src))CopyDir(d,Path.Combine(dst,Path.GetFileName(d)));
        }
    }
}
