using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace PairDesk {
    internal static class ClientLogin {
        internal static string Interpret(string provider,Capture result){
            if(result==null||result.Truncated)return "状态未知";
            string status=(result.Output??"")+"\n"+(result.Error??"");
            if(provider=="Codex CLI"){
                if(status.IndexOf("Not logged in",StringComparison.OrdinalIgnoreCase)>=0)return "待登录";
                if(result.ExitCode==0&&status.IndexOf("Logged in",StringComparison.OrdinalIgnoreCase)>=0)return "已连接";
            }else if(provider=="Claude Code"){
                try{
                    object json=Util.Json.DeserializeObject(result.Output);
                    object active=Util.Get(json,"loggedIn");
                    if(active is bool){
                        if(!(bool)active)return "待登录";
                        if(result.ExitCode==0)return "已连接";
                    }
                }catch{}
            }
            return "状态未知";
        }
        // Inspect only the login status. Never persist or display the CLI output, which
        // can include account metadata. Never use the project as the working directory.
        internal static async Task<string> Check(string provider,CancellationToken cancel){
            Util.Require(provider=="Codex CLI"||provider=="Claude Code","没有受支持的本机登录方式。");
            return await Task.Run(()=>{
                string exe=Clients.Locate(provider);
                if(exe==null)return "未安装";
                string folder=Path.Combine(Path.GetTempPath(),"PairDesk-status-"+Util.Id());
                try{
                    Directory.CreateDirectory(folder);
                    string[] args=provider=="Codex CLI"?new[]{"login","status"}:new[]{"auth","status"};
                    var result=ProcessTree.Run(exe,args,folder,"",12000,cancel);
                    cancel.ThrowIfCancellationRequested();
                    return Interpret(provider,result);
                }catch(OperationCanceledException){throw;}
                catch{return "状态未知";}
                finally{try{Directory.Delete(folder,false);}catch{}}
            },cancel);
        }
    }

    public partial class Controller {
        internal Agent ClientProfile(string provider){
            var profiles=Settings.Agents.Where(a=>a.Provider==provider&&a.Cli).ToList();
            return profiles.FirstOrDefault(a=>a.Enabled&&Settings.LinkedClients.Contains(a.Id))??
                profiles.FirstOrDefault(a=>a.Enabled&&a.Model=="")??profiles.FirstOrDefault(a=>a.Model=="")??
                (profiles.Count==1?profiles[0]:null);
        }
        internal Agent LinkClient(string provider,string status){
            EnsureIdle();
            Util.Require(status=="已连接"&&(provider=="Codex CLI"||provider=="Claude Code")&&Clients.Locate(provider)!=null,
                "无法确认登录，请先在对应客户端中登录。");
            var agent=ClientProfile(provider);
            bool create=agent==null;
            if(create){
                string name=provider=="Codex CLI"?"Codex":"Claude";string unique=name;int next=1;
                while(Settings.Agents.Any(a=>String.Equals(a.Name,unique,StringComparison.OrdinalIgnoreCase)))unique=name+(++next);
                agent=new Agent{Provider=provider,Name=unique,Role="根据本次分工独立处理任务。"};
            }
            bool enabled=agent.Enabled,linked=Settings.LinkedClients.Contains(agent.Id);
            agent.Validate(true);agent.Enabled=true;
            if(create)Settings.Agents.Add(agent);
            if(!linked)Settings.LinkedClients.Add(agent.Id);
            try{SaveSettings();}
            catch{agent.Enabled=enabled;if(create)Settings.Agents.Remove(agent);if(!linked)Settings.LinkedClients.Remove(agent.Id);throw;}
            Updated();return agent;
        }
        internal void UnlinkClient(Agent agent){
            EnsureIdle();Util.Require(Settings.Agents.Contains(agent),"连接已变化。");
            bool linked=Settings.LinkedClients.Remove(agent.Id);
            bool was=agent.Enabled;agent.Enabled=false;
            try{SaveSettings();}catch{agent.Enabled=was;if(linked)Settings.LinkedClients.Add(agent.Id);throw;}
            Updated();
        }
        internal Agent SaveQuickConnection(Agent source,string secret,bool remember){
            EnsureIdle();Util.Require(source!=null&&!source.Cli,"请选择 API 接口。");
            var agent=source.Copy();
            string name=agent.Provider.Replace(" ","").Replace("兼容","");int n=1;
            if(name=="")name="API";
            agent.Name=name;agent.Validate(false);
            var saved=Settings.Agents.FirstOrDefault(a=>ModelCatalog.SameTarget(a,agent)&&a.Model==agent.Model);
            if(saved!=null){
                // Reactivation is explicit. Never silently replace a different credential at the same address.
                Util.Require(!saved.HasKey||saved.Secret()==secret.Trim(),"此地址和型号已有不同凭据，请在高级设置中选择要修改的连接。");
                agent=saved.Copy();
            }else{
                while(Settings.Agents.Any(a=>String.Equals(a.Name,agent.Name,StringComparison.OrdinalIgnoreCase)))agent.Name=name+(++n);
            }
            agent.Enabled=true;agent.SetKey(secret,remember);agent.Validate(true);
            int index=saved==null?-1:Settings.Agents.IndexOf(saved);
            if(index<0)Settings.Agents.Add(agent);else Settings.Agents[index]=agent;
            try{SaveSettings();}catch{if(index<0)Settings.Agents.Remove(agent);else Settings.Agents[index]=saved;throw;}
            Updated();return agent;
        }
    }
}
