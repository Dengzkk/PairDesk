using System;
using System.Net.Http;
using System.Diagnostics;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Globalization;

namespace PairDesk {
    internal static class Community {
        internal static readonly Version Current=Assembly.GetExecutingAssembly().GetName().Version;
        internal static readonly string VersionText=Current.ToString(3);
        const string Repo="https://github.com/Dengzkk/PairDesk";
        internal static string Link(string action){
            switch(action){
                case "bug":return Repo+"/issues/new?template=bug.yml";
                case "idea":return Repo+"/issues/new?template=feature.yml";
                case "issues":return Repo+"/issues";
                case "release":return Repo+"/releases/latest";
                default:throw new UserError("无法识别链接。");
            }
        }
        internal static void Open(string action){
            Process.Start(new ProcessStartInfo{FileName=Link(action),UseShellExecute=true});
        }
        internal static Version ParseVersion(object data){
            var tag=Util.Str(data,"tag_name");
            Version v;
            if(!tag.StartsWith("v")||!Version.TryParse(tag.Substring(1),out v)||v.Build<0||
                Object.Equals(Util.Get(data,"draft"),true)||Object.Equals(Util.Get(data,"prerelease"),true))
                throw new UserError("没有找到可用的正式版本。");
            return v;
        }
        internal static Version ReleaseRedirect(Uri location){
            const string prefix=Repo+"/releases/tag/";
            Util.Require(location!=null&&location.IsAbsoluteUri&&location.AbsoluteUri.StartsWith(prefix,StringComparison.Ordinal),
                "GitHub 返回了非本仓库的链接。");
            Version version;
            string tag=location.AbsoluteUri.Substring(prefix.Length);
            if(!tag.StartsWith("v",StringComparison.Ordinal)||!Version.TryParse(tag.Substring(1),out version)||version.Build<0)
                throw new UserError("没有找到可用的正式版本。");
            return version;
        }
        internal static async Task<Version> Latest(){
            using(var client=new HttpClient(new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false,UseDefaultCredentials=false})){
                client.Timeout=TimeSpan.FromSeconds(10);client.MaxResponseContentBufferSize=500000;
                client.DefaultRequestHeaders.UserAgent.ParseAdd("PairDesk/"+VersionText);
                // The anonymous REST quota is shared by users on the same network.
                // Read GitHub's release redirect without following arbitrary links.
                using(var request=new HttpRequestMessage(HttpMethod.Head,Link("release"))){
                    try{
                        using(var reply=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead)){
                            if((int)reply.StatusCode>=300&&(int)reply.StatusCode<400&&reply.Headers.Location!=null)
                                return ReleaseRedirect(new Uri(request.RequestUri,reply.Headers.Location));
                        }
                    }catch(HttpRequestException){}
                    catch(TaskCanceledException){}
                }
                string json=await client.GetStringAsync("https://api.github.com/repos/Dengzkk/PairDesk/releases/latest");
                return ParseVersion(Util.Json.DeserializeObject(json));
            }
        }
    }
    public partial class MainWindow {
        static string PriceText(decimal? price){return price.HasValue?price.Value.ToString(CultureInfo.InvariantCulture):"";}
        internal static decimal? ReadPrice(string text){
            if(String.IsNullOrWhiteSpace(text))return null;
            decimal amount;
            Util.Require(Decimal.TryParse(text.Trim(),NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out amount)
                &&amount>=0&&amount<=1000000,"单价须在 0 到 1,000,000 之间，小数点请用英文句点。");
            return amount;
        }
        async Task CheckVersion(bool manual,Sheet dialog=null){
            try{
                var latest=await Community.Latest();
                bool newer=latest>Community.Current;
                string message=newer?"发现新版本 v"+latest.ToString(3)+"，可在设置中打开发布页下载。":"当前已是最新版本。";
                if(dialog!=null){dialog.Status.Foreground=Ui.B(newer?Ui.Blue:Ui.Green);dialog.Fail(message);}
                else if(newer||manual)Notify(message);
            }catch{
                if(manual&&dialog!=null){dialog.Status.Foreground=Ui.B(Ui.Red);dialog.Fail("暂时无法检查版本。可点击「查看最新版本」打开发布页。");}
            }
        }
        internal void FeedbackCenter(){
            var d=new Sheet(this,"反馈信箱",564,510);
            var body=d.Body;
            body.Children.Add(Ui.T("把问题和建议交给维护者",17,Ui.Ink,true).Space(0,0,0,5));
            body.Children.Add(Ui.T("选择类型后会打开 GitHub Issues。登录后填写表单，在网页上确认提交。可回来查看处理进展。",13,Ui.Muted,false,true));
            body.Children.Add(Ui.Box(Ui.T("反馈内容对所有人公开。请勿粘贴密钥、私人对话或未公开的代码。PairDesk 不会自动附上聊天、文件或本机配置。",13,Amber,false,true),Warm,10,Ui.M(13,11,13,11)).Space(0,14,0,17));
            Action<string,string,string> link=(title,info,action)=>{
                var grid=Ui.G("*,a");
                grid.Put(Ui.T(info,13,Ui.Ink,false,true).Space(0,0,10));
                var b=Ui.Btn(title,()=>Community.Open(action),Ui.Light,Ui.Blue);
                b.ToolTip=Community.Link(action);b.MinWidth=102;grid.Put(b,1);
                body.Children.Add(grid.Space(0,0,0,10));
            };
            link("报告问题","描述复现步骤、期望结果和实际表现。","bug");
            link("提出建议","告诉我们想完成什么，哪里还不方便。","idea");
            link("查看反馈","搜索已有讨论，跟踪处理进度。","issues");
            body.Children.Add(Ui.T("Dengzkk / PairDesk    ·    v"+Community.VersionText,12,Ui.Muted).Space(0,10));
            d.AddAction("复制反馈地址",()=>{Ui.ToClipboard(Community.Link("issues"));d.Status.Foreground=Ui.B(Ui.Green);d.Fail("已复制反馈地址。");});
            d.AddAction("关闭",d.Close,true);d.ShowDialog();
        }
    }
}
