using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Security.Cryptography;
using System.Web.Script.Serialization;
using System.Collections;
using System.Threading;
using System.Threading.Tasks;

namespace PairDesk {
    public sealed class UserError : Exception {
        public UserError(string message) : base(message) {}
    }
    internal static class Util {
        internal static readonly UTF8Encoding Utf = new UTF8Encoding(false,true);
        internal static JavaScriptSerializer Json { get { return new JavaScriptSerializer { MaxJsonLength=32000000, RecursionLimit=64 }; } }
        internal static string Id() { return Guid.NewGuid().ToString("N"); }
        internal static void Require(bool ok,string message) { if(!ok) throw new UserError(message); }
        internal static string Clip(string text,int limit) {
            text = text ?? "";
            if(text.Length<=limit)return text;
            if(limit>0 && Char.IsHighSurrogate(text[limit-1]))limit--;
            return text.Substring(0,limit)+"…";
        }
        internal static string Compact(string text,int limit) { return Clip(Regex.Replace(text??"",@"\s+"," ").Trim(),limit); }
        internal static string Digest(byte[] data) {
            using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(data)).Replace("-","").ToLowerInvariant();
        }
        internal static string Digest(string text) { return Digest(Utf.GetBytes(text)); }
        internal static bool Linked(string file) { return (File.GetAttributes(file)&FileAttributes.ReparsePoint)!=0; }
        internal static bool Sensitive(string text) {
            if(String.IsNullOrEmpty(text)) return false;
            return Regex.IsMatch(text,@"(?i)\b(?:sk-[\w-]{16,}|gh[pousr]_[a-z0-9_]{20,}|github_pat_[a-z0-9_]{24,}|AKIA[A-Z0-9]{16})|-----BEGIN (?:[A-Z0-9 ]+ )?PRIVATE KEY-----|(?:^|[\s""';,{])(?:[\w.-]*[_-])?(?:api[_-]?key|auth[_-]?token|access[_-]?token|password|authorization|client[_-]?secret)[""']?\s*[:=]\s*[""']?[^\s""',;}]{6,}|\b(?:Bearer|Basic)\s+[a-z0-9+/_=.-]{16,}|https?://[^/\s:@]+:[^/\s@]+@",RegexOptions.Multiline,TimeSpan.FromSeconds(1));
        }
        internal static void CheckShare(string text) {
            Require(!Sensitive(text),"发现可能的密钥或密码，已阻止发送。请先脱敏，密钥只填在助手设置里。");
        }
        internal static string SafeResponse(string text) {
            if (String.IsNullOrWhiteSpace(text)) throw new UserError("没有收到有效正文，请检查模型和输出上限。");
            if (Sensitive(text))throw new UserError("回复可能包含敏感凭据，未显示、保存或转发。");
            return text.Trim();
        }
        // Returns "approve", "reject" or "" when the reviewer omitted the required verdict line.
        internal static string ReviewVerdict(string text) {
            if(String.IsNullOrWhiteSpace(text))return "";
            string first="";
            foreach(var line in Regex.Split(text.Trim(),@"\r?\n")){if(line.Trim().Length>0){first=line;break;}}
            first=Regex.Replace(first,@"[\s*#`]+","");
            if(Regex.IsMatch(first,@"^结论[:：](通过|同意)$"))return "approve";
            if(Regex.IsMatch(first,@"^结论[:：](反对|不同意)$"))return "reject";
            return "";
        }
        internal static Dictionary<string,object> Obj(object x) {return x as Dictionary<string,object> ?? new Dictionary<string,object>();}
        internal static object Get(object x,string field) { object value;return Obj(x).TryGetValue(field,out value)?value:null; }
        internal static string Str(object x,string field){return Get(x,field) as string ?? "";}
        internal static IEnumerable<object> ArrayOf(object obj) {
            var list=obj as IEnumerable;
            if(list==null||obj is string)yield break;
            foreach(object x in list)yield return x;
        }
        internal static string Message(Exception ex) {
            var ue=ex as UserError;
            if(ue!=null)return ue.Message;
            if(ex is OperationCanceledException)return "请求已停止或等待超时。";
            if(ex is UnauthorizedAccessException)return "当前账户没有所需的文件权限。";
            if(ex is PathTooLongException)return "文件路径过长，请选择更短的工作区路径。";
            if(ex is IOException)return "文件正在使用或暂时无法读写，未继续操作。";
            if(ex is CryptographicException)return "本机密钥无法解密，请在当前 Windows 账户下重新输入。";
            if(ex is TimeoutException)return "等待超时，未继续操作。";
            if(ex is System.Net.Http.HttpRequestException || ex is System.Net.WebException)return "无法连接模型服务，请核对地址、网络与证书。";
            return "操作未完成，请检查设置和文件格式。错误类型 "+ex.GetType().Name;
        }
    }
    public class Agent {
        public string Id=Util.Id(), Name="", Provider="DeepSeek", Model="", Endpoint="", Role="", Color="blue", Vault="";
        public bool Enabled=true;
        public decimal? InputPrice,OutputPrice;
        public List<ModelProfile> ModelHistory=new List<ModelProfile>();
        public string Currency="CNY";
        public bool AllowStreaming=true;
        public bool CanPropose=true,CanModify=true,CanReview=true,FinalApprover=false;
        public string PermSummary(){
            var parts=new List<string>();
            if(CanPropose)parts.Add("提案");if(CanModify)parts.Add("改码");if(CanReview)parts.Add("复核");if(FinalApprover)parts.Add("终审");
            return String.Join("·",parts);
        }
        [ScriptIgnore] public string SessionKey {get;set;}
        // Only present in a resolved, in-memory role. The saved project stores a
        // connection ID, never an extra credential or a copy of its encrypted vault.
        internal string RoleSource;
        [ScriptIgnore] public bool Cli {get{return Provider=="Codex CLI"||Provider=="Claude Code";}}
        [ScriptIgnore] public bool HasKey {get{return !String.IsNullOrWhiteSpace(SessionKey)||!String.IsNullOrEmpty(Vault);}}
        public Agent Copy(){
            var a=(Agent)MemberwiseClone();
            a.ModelHistory=(ModelHistory??new List<ModelProfile>()).Where(p=>p!=null).Take(ModelCatalog.HistoryLimit)
                .Select(p=>new ModelProfile{Model=p.Model,Currency=p.Currency,InputPrice=p.InputPrice,OutputPrice=p.OutputPrice,Target=p.Target}).ToList();
            return a;
        }
        public bool Configured(){
            try{Copy().Validate(true);return true;}catch(UserError){return false;}
        }
        public string Secret() {
            if(!String.IsNullOrWhiteSpace(SessionKey))return SessionKey;
            if(String.IsNullOrEmpty(Vault))return "";
            var raw=ProtectedData.Unprotect(Convert.FromBase64String(Vault),Entropy(),DataProtectionScope.CurrentUser);
            try{return Util.Utf.GetString(raw);}finally{Array.Clear(raw,0,raw.Length);}
        }
        byte[] Entropy(){return Util.Utf.GetBytes("PairDesk.agent.v1|"+(RoleSource??Id)+"|"+Provider+"|"+Endpoint);}
        public void SetKey(string value,bool remember) {
            string s=(value??"").Trim();
            Util.Require(s.Length<4096 && s.IndexOfAny(new[]{'\r','\n','\0'})<0,"密钥格式不正确。");
            SessionKey=""; Vault="";
            if(Cli || s.Length==0)return;
            if(!remember){SessionKey=s;return;}
            var raw=Util.Utf.GetBytes(s);
            try{Vault=Convert.ToBase64String(ProtectedData.Protect(raw,Entropy(),DataProtectionScope.CurrentUser));}
            finally{Array.Clear(raw,0,raw.Length);}
        }
        public static readonly string[] Kinds={"DeepSeek","OpenAI 兼容","OpenAI Responses","Anthropic Messages","Codex CLI","Claude Code",
            "通义千问","智谱 GLM","Kimi","火山方舟"};
        public static readonly string[] Colors={"blue","clay","teal","purple","rose","gold","sky","leaf"};
        public static string DefaultUrl(string kind){
            if(kind=="DeepSeek")return "https://api.deepseek.com";
            if(kind=="Anthropic Messages")return "https://api.anthropic.com/v1";
            if(kind=="通义千问")return "https://dashscope.aliyuncs.com/compatible-mode/v1";
            if(kind=="智谱 GLM")return "https://open.bigmodel.cn/api/paas/v4";
            if(kind=="Kimi")return "https://api.moonshot.cn/v1";
            if(kind=="火山方舟")return "https://ark.cn-beijing.volces.com/api/v3";
            if(kind.StartsWith("OpenAI"))return "https://api.openai.com/v1";
            return "";
        }
        public void Validate(bool ready) {
            Util.Require(!FinalApprover||CanReview,"终审确认人必须有复核权限。");
            Util.Require(Kinds.Contains(Provider),"请选择支持的接口类型。");
            Util.Require((Currency=="CNY"||Currency=="USD")&&(!InputPrice.HasValue||InputPrice>=0&&InputPrice<=1000000)
                &&(!OutputPrice.HasValue||OutputPrice>=0&&OutputPrice<=1000000),"请检查单价与币种。");
            Name=Name.Trim();Model=Model.Trim();Endpoint=Endpoint.Trim().TrimEnd('/');Role=Role.Trim();
            Util.Require(Regex.IsMatch(Name,@"^[\p{L}\p{N}_-]{1,22}$") && !new[]{"所有人","全体","我","系统"}.Contains(Name),"助手名用 1–22 个汉字、字母、数字、下划线或短横线，不能使用保留名。");
            Util.Require(Role.Length<=1800,"角色指令最多 1,800 字。");
            Util.CheckShare(Name+"\n"+Role+"\n"+Model+"\n"+Endpoint);
            Util.Require(Model==""||ModelCatalog.SafeId(Model,Cli),"模型 ID 格式无效，请勿包含凭据、控制符或额外参数。");
            if(Cli) {
                Util.Require(Model=="" || Regex.IsMatch(Model,@"^[\w][\w\-./:@+\[\]]{0,119}$"),"请填写有效的 CLI 模型名。");
                if(ready)Util.Require(Clients.Locate(Provider)!=null,"未检测到 "+Provider+"，请检查安装或改用 API 助手。");
                return;
            }
            Util.Require(!String.IsNullOrWhiteSpace(Model)&&Model.Length<=160&&!Model.Any(Char.IsControl),"请填写服务商提供的模型 ID。");
            var url=Clients.Address(this);
            if(ready&&!url.IsLoopback)Util.Require(HasKey,"请先在「管理助手」中为 "+Name+" 填写 API 密钥。");
        }
    }
    public sealed class AppSettings {
        public string Workspace="",LastRoom="",Owner="我";
        public int Size=15, Timeout=180;
        public bool ShowPanel=true, EnterSend=true;
        public bool Streaming=true,CheckUpdates=false,ShowUsage=true,DarkMode=false;
        public int TaskLimit=6,MaxParallel=3;
        public decimal? DailyCny,DailyUsd;
        public List<RoleTemplate> Templates=new List<RoleTemplate>();
        public List<Agent> Agents=new List<Agent>();
        public List<string> Recent=new List<string>();
        public List<string> LinkedClients=new List<string>();
        public static AppSettings Defaults() {
            var s = new AppSettings();
            s.Agents.Add(new Agent{Id="codex",Name="Codex",Provider="Codex CLI",Role="负责实现思路、定位代码和提出最小修改。",Color="blue"});
            s.Agents.Add(new Agent{Id="claude",Name="Claude",Provider="Claude Code",Role="独立复核，重点关注边界条件、风险和验证。",Color="clay"});
            s.Agents.Add(new Agent{Id="deepseek",Name="DeepSeek",Provider="DeepSeek",Endpoint=Agent.DefaultUrl("DeepSeek"),Model="deepseek-flash",Role="核对证据，给出简明的独立判断和测试用例。",Color="teal",Enabled=false});
            return s;
        }
    }
    public class Room {
        public string Id=Util.Id(),Title="开发群",Draft="",QuoteId="";
        public int Mode=0,Level=1;
        public int DiscussionRounds=3,DiscussionBudget=8;
        public List<string> Members=new List<string>();
        public List<Message> Messages=new List<Message>();
        public List<RunEntry> Output=new List<RunEntry>();
        public List<SavedRevision> RevisionDrafts=new List<SavedRevision>();
        public void Log(string title,string detail,string kind="info"){
            Output.Insert(0,new RunEntry{Title=title,Detail=detail,Kind=kind});
            if(Output.Count>300)Output.RemoveRange(300,Output.Count-300);
        }
    }
    public class RunEntry {
        public long At=DateTime.UtcNow.Ticks;
        public string Title="",Detail="",Kind="info";
    }
    public class RoundMember {
        public string AgentId,Name,ReplyId,Status="排队中";
    }
    public class Message {
        public List<RoundMember> Round;
        public Discussion Discussion;
        public RetryInfo Retry;
        public ChangeScope ChangeScope;
        public int Tokens;
        public string Id=Util.Id(),Sender="",Name="",Color="",Text="",Kind="chat",Mode="",Quote="",Source="",Request="",File="",Model="";
        public long At=DateTime.UtcNow.Ticks;
        public Proposal Proposal;
        public TestReport Test;
    }
    public class Proposal {
        public List<Proposal> More=new List<Proposal>();
        public IEnumerable<Proposal> Parts(){yield return this;foreach(var p in More)yield return p;}
        public string Label(){return More.Count==0?File:(More.Count+1)+" 个文件";}
        public Delta Totals(){return new Delta{Added=Parts().Sum(p=>p.Diff.Added),Removed=Parts().Sum(p=>p.Diff.Removed)};}
        public string File="",BeforeHash="",AfterHash="",Status="pending",Summary="",Author="",Review="",ChangeId="";
        public string SourceRequestId="",PreviousId="",ReviewId="";
        public CandidateBaseline Baseline;
        public CandidateReport Candidate;
        public string CandidateSpec="";
        public bool CandidatePrevious;
        public int Version=1;
        public bool AutoRepairStarted;
        public int Need,Reviewed,Approved,Rejected,RepairDepth,SelectionFirst,SelectionLast;
        public int FinalNeed,FinalPass;
        public List<string> FinalDone=new List<string>();
        public List<string> FinalIds=new List<string>();
        public void RequireFinal(IEnumerable<Agent> reviewers){
            FinalIds=reviewers.Where(a=>a.FinalApprover).Select(a=>a.Id).Distinct().ToList();
            FinalNeed=FinalIds.Count;
        }
        [ScriptIgnore] public bool FinalReady {get{return FinalIds!=null&&FinalDone!=null&&FinalNeed>=0&&
            FinalNeed==FinalIds.Distinct().Count()&&FinalNeed==FinalDone.Distinct().Count()&&FinalPass==FinalNeed&&
            FinalIds.All(id=>!String.IsNullOrEmpty(id)&&FinalDone.Contains(id));}}
        public List<Edit> Edits=new List<Edit>();
        public void AddReview(string author,string text,bool isFinal=false,string agentId=""){
            string verdict=Util.ReviewVerdict(text);
            string tag="[未标明结论] ";
            if(verdict=="approve"){Approved++;tag="[通过] ";}
            else if(verdict=="reject"){Rejected++;tag="[反对] ";}
            Reviewed++;Review=(Review.Length==0?"":Review+"\n\n")+tag+author+"  "+(text??"").Trim();
            string key=String.IsNullOrEmpty(agentId)?author:agentId;
            if(isFinal&&!FinalDone.Contains(key)){FinalDone.Add(key);if(verdict=="approve")FinalPass++;}
        }
        public List<int> ReverseOffsets=new List<int>();
        public Delta Diff;
    }
    public class Edit { public string Before="", After=""; }
    public class Change {
        public string Id=Util.Id(),Path="",Actor="",Summary="",Kind="";
        public int Version;
        public long At=DateTime.UtcNow.Ticks;
        public Delta Diff;
    }
    public class Delta {
        public int Added,Removed;
        public bool Clipped;
        public List<DeltaRow> Rows=new List<DeltaRow>();
    }
    public class DeltaRow {public int Old,New;public string Op,Text;}
    public class WorkspaceState {
        public string Path="",Current="";
        public int ProjectSchema;
        public string CurrentTask="",ProjectDraft="";
        public string IndependentReview="";
        public List<Attachment> ProjectSelection;
        public bool DiscussOnly;
        public List<ProjectTask> ProjectTasks=new List<ProjectTask>();
        public List<ProjectRule> Rules=new List<ProjectRule>();
        public List<ProjectDecision> Decisions=new List<ProjectDecision>();
        public List<WorkStep> Work=new List<WorkStep>();
        public string WorkDraft="";
        public bool PlanningWork;
        // Older workspaces have no page preference and reopen their last conversation.
        public string Page="chat",ReportId="",ReviewScope="unstaged";
        public List<ReviewReport> Reviews=new List<ReviewReport>();
        public List<Room> Rooms=new List<Room>();
        public List<Change> Changes=new List<Change>();
        public bool OfferedImport=false;
        public List<TeamJob> Jobs=new List<TeamJob>();
        public List<MemoryNote> Memory=new List<MemoryNote>();
        public bool UseMemory;
        public List<UsageEntry> Usage=new List<UsageEntry>();
        public string TestCommand="";
        public bool AutoTest=false,AutoRepair=false;
        public bool CandidateStrict;
        public int TestTimeout=180,RunTokenBudget=200000,VersionSeq;
        public List<BoardItem> Board=new List<BoardItem>();
        public bool GitCheckpoints;
        public List<GitPoint> Checkpoints=new List<GitPoint>();
    }
    public sealed class TestReport {
        public bool Redacted;
        public string Command="",Status="unverified",Output="",Summary="";
        public string ResultLabel(){
            return Status=="passed"?"通过":Status=="failed"?"失败":Status=="stopped"?"已停止":"未验证";
        }
        public int ExitCode;
        public long Milliseconds;
    }
    public class Storage {
        public readonly string Folder;
        public Storage(string dir) {
            Folder=Path.GetFullPath(dir);
            Directory.CreateDirectory(Folder);
            Util.Require(!Util.Linked(Folder),"本地数据目录不能使用链接。");
        }
        public string WorkFile(string path) {return "project-"+Util.Digest(Path.GetFullPath(path).TrimEnd('\\').ToUpperInvariant()).Substring(0,24)+".json";}
        public T Load<T>(string name) where T:class {
            string p=Path.Combine(Folder,name);
            if(!File.Exists(p))return null;
            Util.Require(!Util.Linked(p),"记录文件不能是链接。");
            try{return Util.Json.Deserialize<T>(File.ReadAllText(p,Util.Utf));}
            catch{throw new UserError("记录损坏或无法读取，已保留原文件。请检查本地数据目录中的 "+name+"。");}
        }
        public void Save(string name,object data) {
            string dest=Path.Combine(Folder,name);
            byte[] bytes=Util.Utf.GetBytes(Util.Json.Serialize(data));
            Atomic(dest,bytes,null);
        }
        public static void Atomic(string dest,byte[] bytes,string expected) {
            string dir=Path.GetDirectoryName(dest);
            string staging=Path.Combine(dir,".pairdesk-"+Util.Id()+".tmp");
            bool created=false;
            try {
                using(var fs=new FileStream(staging,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
                    created=true;fs.Write(bytes,0,bytes.Length);fs.Flush(true);
                }
                if(File.Exists(dest)){
                    Util.Require(!Util.Linked(dest),"不允许覆盖链接文件。");
                    if(expected!=null)Util.Require(Util.Digest(File.ReadAllBytes(dest))==expected,"原文件已变化，未覆盖。请重新提议。");
                    File.Replace(staging,dest,null,true);
                } else {
                    Util.Require(expected==null,"原文件已移走，未创建替代文件。");
                    File.Move(staging,dest);
                }
                created=false;
            }finally{if(created&&File.Exists(staging))File.Delete(staging);}
        }
        public static string LocalTime(long ticks) {try{return new DateTime(ticks,DateTimeKind.Utc).ToLocalTime().ToString("HH:mm");}catch{return "";}}
    }
}
