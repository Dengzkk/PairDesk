using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Text.RegularExpressions;

namespace PairDesk {
    public partial class Controller {
        public Storage Store;
        public AppSettings Settings;
        Workspace project;
        public Workspace Project { get{return Owner.project;} set{Owner.project=value;} }
        public WorkspaceState State;
        public Room Active {get{return boundRoom??State.Rooms.First(x=>x.Id==State.Current);}}
        bool scanning;
        public bool Scanning {get{return Owner.scanning;}set{Owner.scanning=value;}}
        public Action Updated=delegate{};
        public Action ProgressChanged=delegate{};
        public Func<Agent,string,string,int,int,CancellationToken,Task<Answer>> Send=Clients.Send;
        public Controller(string data) {
            Store=new Storage(data);
            Workspace.RegisterDataDirectory(Store.Folder);
            Settings=Store.Load<AppSettings>("settings.json")??AppSettings.Defaults();
            if(Settings.LinkedClients==null)Settings.LinkedClients=new List<string>();
            Settings.Size=Math.Max(13,Math.Min(19,Settings.Size));Settings.Timeout=Math.Max(15,Math.Min(900,Settings.Timeout));
            Settings.TaskLimit=Math.Max(1,Math.Min(12,Settings.TaskLimit));
            Settings.MaxParallel=Math.Max(1,Math.Min(6,Settings.MaxParallel));
        }
        public void SaveSettings(){Store.Save("settings.json",Settings);}
        public void Save(){
            if(State==null)return;
            Store.Save(Store.WorkFile(State.Path),State);
        }
        public List<Agent> Enabled(){return Settings.Agents.Where(a=>a.Enabled).ToList();}
        public List<Agent> Members(Room r=null) {
            r=r??Active;
            return r.Members.Select(id=>Settings.Agents.FirstOrDefault(a=>a.Enabled&&a.Id==id)??ProjectRole(id))
                .Where(a=>a!=null).ToList();
        }
        public Room NewRoom(string title,List<string> ids) {
            Util.Require(boundRoom==null,"只能在主窗口选群。");
            title=title.Trim();
            Util.Require(title.Length>0&&title.Length<=38&&!title.Any(Char.IsControl),"群名需要 1–38 个字。");
            Util.CheckShare(title);
            Util.Require(ids.Count>0&&ids.Count<=8&&ids.Distinct().Count()==ids.Count,"请选择 1 到 8 位不同的助手。");
            var room=new Room{Title=title,Members=new List<string>(ids)};
            State.Rooms.Insert(0,room);State.Current=room.Id;Save();return room;
        }
        public void EnsureFree() {Util.Require(!Busy,"这轮还在进行。请等回复结束，或先点停止。");}
        public void Choose(string room) {
            Util.Require(boundRoom==null,"不能从后台任务切换当前群。");
            if(State.Rooms.Any(r=>r.Id==room)){State.Current=room;Runtime.Unread=false;Save();}
        }
        public async Task Open(string root) {
            EnsureIdle();
            Util.Require(!Scanning,"请稍候，正在刷新工作区。");
            Scanning=true;
            try{
                Workspace next=await Task.Run(()=>new Workspace(root).Rescan(true));
                var saved=Store.Load<WorkspaceState>(Store.WorkFile(next.Root));
                if(saved==null) {
                    var group=new Room{Members=Enabled().Where(a=>a.Configured()).Take(8).Select(a=>a.Id).ToList()};
                    saved=new WorkspaceState{Path=next.Root,Current=group.Id,Page=next.Personal?"chat":"home",ProjectSchema=2};
                    saved.Rooms.Add(group);
                }
                Util.Require(saved.Path.Equals(next.Root,StringComparison.OrdinalIgnoreCase)&&saved.Rooms.Count>0,"工作区记录与当前目录不一致。");
                RestoreProjectTasks(saved,next);
                if(!saved.Rooms.Any(x=>x.Id==saved.Current))saved.Current=saved.Rooms[0].Id;
                State=saved;Project=next;roomStates.Clear();
                if(saved.Reviews==null)saved.Reviews=new List<ReviewReport>();
                RestoreReviews();
                if(next.Personal||!new[]{"home","task","overview","review","report","chat","work"}.Contains(saved.Page))saved.Page="chat";
                if(saved.Page=="report"&&!saved.Reviews.Any(x=>x.Id==saved.ReportId))saved.Page="overview";
                if(saved.ReviewScope!="staged")saved.ReviewScope="unstaged";
                foreach(var item in State.Jobs.SelectMany(j=>j.Items).Where(i=>i.Status=="running"))item.Status="stopped";
                foreach(var m in saved.Rooms.SelectMany(r=>r.Messages).Where(m=>m.Discussion!=null&&m.Discussion.Outcome=="running")){
                    m.Discussion.Finish("interrupted");
                    m.Text=m.Discussion.Summary();
                }
                foreach(var m in saved.Rooms.SelectMany(r=>r.Messages).Where(m=>m.Round!=null))
                    foreach(var member in m.Round)
                        if(member.Status=="排队中"||member.Status=="回复中"||member.Status=="拟改中"||member.Status=="复核中")
                            member.Status="已中断";
                Settings.Workspace=next.Root;
                if(!next.Personal) {
                    Settings.Recent.RemoveAll(p=>String.Equals(p,next.Root,StringComparison.OrdinalIgnoreCase));
                    Settings.Recent.Insert(0,next.Root);
                    if(Settings.Recent.Count>10)Settings.Recent.RemoveRange(10,Settings.Recent.Count-10);
                }
                if(!saved.OfferedImport){
                    saved.OfferedImport=true;
                    if(File.Exists(Path.Combine(next.Root,"tools","pair-chat","server.mjs"))) {
                        try{ImportHistory(false);}catch{Active.Log("旧群聊没有自动导入","可从设置里手动重试。","error");}
                    }
                }
                saved.TestTimeout=Math.Max(10,Math.Min(900,saved.TestTimeout));
                if(saved.RunTokenBudget<0||saved.RunTokenBudget>2000000)saved.RunTokenBudget=200000;
                if(saved.Board==null)saved.Board=new List<BoardItem>();
                foreach(var r in State.Rooms)foreach(var m in r.Messages.Where(m=>m.Proposal!=null)){
                    if(m.Proposal.Status=="pending"&&m.Proposal.Reviewed<m.Proposal.Need)m.Proposal.Status="incomplete";
                    var evidence=m.Proposal.Candidate;
                    if(evidence!=null&&evidence.Status=="running"){
                        evidence.Status="cancelled";evidence.Passed=false;
                        evidence.Summary="上次验证已中断，必测用例未验证。";
                        evidence.Evidence=CandidateEvidence(evidence);
                    }
                }
                SaveSettings();Save();
            }finally{Scanning=false;}
        }
        public int ImportHistory(bool includeTopics) {
            EnsureIdle();
            if(Project.Personal)return 0;
            string collab=Path.Combine(Project.Root,"collab"), folder=Path.Combine(collab,".pair-chat");
            if(!Directory.Exists(collab)||Util.Linked(collab))return 0;
            var known=new HashSet<string>(State.Rooms.SelectMany(r=>r.Messages).Select(m=>m.Id));
            int n=0;
            var allowed=new HashSet<string>{"user","claude","codex"};
            if(Directory.Exists(folder)&&!Util.Linked(folder)){
                foreach(string file in Directory.GetFiles(folder,"*.json").OrderByDescending(x=>x).Take(500).Reverse()){
                    if(!Regex.IsMatch(Path.GetFileName(file),@"^\d{10}-[a-f0-9-]{36}\.json$")||Util.Linked(file)||new FileInfo(file).Length>250000)continue;
                    object ev;try{ev=Util.Json.DeserializeObject(File.ReadAllText(file,Util.Utf));}catch{continue;}
                    object m=Util.Get(ev,"message");
                    string role=Util.Str(m,"role"), body=Util.Str(m,"text"), id=Util.Str(m,"id"), kind=Util.Str(m,"kind");
                    if(!allowed.Contains(role)||String.IsNullOrWhiteSpace(id)||known.Contains(id)||String.IsNullOrWhiteSpace(body)||!new[]{"chat","reply","request","review"}.Contains(kind)||Util.Sensitive(body))continue;
                    string topic=Util.Str(ev,"room"), title=Util.Str(ev,"title");
                    Room r=State.Rooms.FirstOrDefault(a=>a.Id=="web-"+topic);
                    if(r==null) {
                        r=new Room{Id="web-"+topic,Title=Util.Clip(topic=="main"?"早期开发群":(String.IsNullOrWhiteSpace(title)?"旧话题":title),36),Members=Enabled().Take(8).Select(a=>a.Id).ToList()};
                        if(Util.Sensitive(r.Title))r.Title="旧话题";
                        State.Rooms.Add(r);
                    }
                    long stamp;long.TryParse(Convert.ToString(Util.Get(m,"time")),out stamp);
                    var at=new DateTime(1970,1,1,0,0,0,DateTimeKind.Utc);
                    if(stamp<1||stamp>3200000000000)at=File.GetLastWriteTimeUtc(file);else at=at.AddMilliseconds(stamp);
                    r.Messages.Add(new Message{Id=id,Sender=role,Name=role=="user"?"我":role=="codex"?"Codex":"Claude",Color=role=="user"?"user":role=="codex"?"blue":"clay",
                        Text=Util.Clip(body,10000),Source="import",At=at.Ticks});
                    known.Add(id);n++;
                }
            }
            if(includeTopics)foreach(string dir in Directory.GetDirectories(collab).Take(60)){
                string topic=Path.GetFileName(dir);
                if(Util.Linked(dir)||!Regex.IsMatch(topic,@"^[\p{L}\p{N}_-]{1,80}$")||Util.Sensitive(topic))continue;
                foreach(string file in Directory.GetFiles(dir,"*.md").OrderBy(x=>x)) {
                    var match=Regex.Match(Path.GetFileName(file),@"^0[1-6]-(claude|codex)\.md$");
                    string id="old-"+Util.Digest(file).Substring(0,24);
                    if(!match.Success||known.Contains(id)||Util.Linked(file)||new FileInfo(file).Length>140000)continue;
                    string text=File.ReadAllText(file,Util.Utf);
                    if(Util.Sensitive(text)||String.IsNullOrWhiteSpace(text))continue;
                    string which=match.Groups[1].Value;
                    var r=State.Rooms.FirstOrDefault(g=>g.Id=="md-"+topic);
                    if(r==null){r=new Room{Id="md-"+topic,Title=topic,Members=Enabled().Take(8).Select(a=>a.Id).ToList()};State.Rooms.Add(r);}
                    r.Messages.Add(new Message{Id=id,Name=which=="claude"?"Claude":"Codex",Color=which=="claude"?"clay":"blue",Sender=which,Text=text,At=File.GetLastWriteTimeUtc(file).Ticks,Source="import"});
                    n++;known.Add(id);
                }
            }
            if(n>0)Save();return n;
        }
        public async Task<int> Refresh(bool all) {
            if(Scanning||Project==null)return 0;
            Scanning=true;
            try {
                var old=Project;
                var fresh=await Task.Run(()=>old.Rescan(all));
                if(Project!=old)return 0;
                var changes=await Task.Run(()=>fresh.ChangesSince(old));
                Project=fresh;
                foreach(var c in changes)RecordChange(c);
                if(changes.Count>0)Save();
                return changes.Count;
            }finally{Scanning=false;}
        }
        void RecordChange(Change c) {
            c.Version=++State.VersionSeq;
            State.Changes.Insert(0,c);
            while(State.Changes.Count>40)State.Changes.RemoveAt(State.Changes.Count-1);
        }
        public void Undo(Message m,bool confirmed){
            EnsureIdle();Util.Require(!Scanning,"工作区正在更新，请稍后重试。");
            Util.Require(Active.Messages.Contains(m)&&m.Proposal!=null,"只能从当前群撤销改动。");
            var linked=TaskForRoom(Active);
            if(linked!=null&&!TaskVersions(linked).Contains(m))linked=null;
            if(linked!=null)Util.Require(linked.Checkpoint.Stage!="conflict","上次文件操作状态不一致，请先核对历史。");
            foreach(var c in Project.Batch(m.Proposal,true,confirmed,null,()=>Mark(linked,"undoing","正在撤销已确认的修改。",m)))RecordChange(c);
            Mark(linked,"reverted","已逐字节还原本批文件。",m,false);
            foreach(var point in State.Checkpoints.Where(p=>p.MessageId==m.Id&&p.RoomId==Active.Id))point.Restored=true;
            Active.Log("撤销完成",m.Proposal.Label(),"success");
            Active.Messages.Add(new Message{Sender="system",Kind="notice",Text="已撤销本次写入，逐字节核对通过。  "+m.Proposal.Label()});Save();Updated();
        }
        public void Decide(Message m,bool apply,bool confirmed) {
            EnsureIdle();Util.Require(!Scanning,"工作区正在更新，请稍后确认。");
            Util.Require(Active.Messages.Contains(m)&&m.Proposal!=null,"提议并不属于当前群。");
            var p=m.Proposal;Util.Require(p.Status=="pending"||(!apply&&p.Status=="incomplete"),"这份提议已经处理。");
            var tracked=TaskForRoom(Active);
            if(tracked!=null&&!TaskVersions(tracked).Contains(m))tracked=null;
            if(tracked!=null)Util.Require(tracked.Checkpoint.Stage!="conflict","上次文件操作状态不一致，请先核对历史。");
            if(apply) {
                string block=ProposalBlock(p,Active,true);
                Util.Require(block.Length==0,block);
                GitPoint point=null;
                Action<List<SourceFile>> savePoint=files=>{
                    point=GitHistory.Capture(this,m,files);
                    State.Checkpoints.Insert(0,point);
                    try{Save();}catch{State.Checkpoints.Remove(point);throw;}
                };
                List<Change> batch;
                try{batch=Project.Batch(p,false,confirmed,State.GitCheckpoints?savePoint:null,
                    ()=>Mark(tracked,"writing","已确认本批修改，正在写入。",m));}
                catch{
                    if(point!=null&&State.Checkpoints.Contains(point)&&point.Files.All(f=>Project.Read(f.Path).Hash==f.Hash)){
                        State.Checkpoints.Remove(point);Save();
                    }
                    throw;
                }
                foreach(var c in batch){RecordChange(c);Active.Log("用户确认写入",c.Path+"  +"+c.Diff.Added+" −"+c.Diff.Removed,"success");}
            }else{
                foreach(var part in p.Parts())part.Status="discarded";Active.Log("已放弃提议",p.Label());
            }
            if(tracked!=null){
                tracked.Checkpoint.Paused=tracked.Checkpoint.Stopped=false;
                Mark(tracked,apply?"applied":"discarded",apply?"已采用第 "+p.Version+" 版。":"已放弃本次修改，原件保持不变。",m,false);
            }
            Active.Messages.Add(new Message{Sender="system",Kind="notice",Text=apply?"已写入 "+p.Label()+"，尚未运行项目测试。":"已放弃提议，文件未更改。"});
            Save();Updated();
        }
        public void Attach(string rel,int start,int end,string expectedHash=null) {
            EnsureFree();var f=Project.Read(rel,Active.Mode==2);
            Util.Require(expectedHash==null||expectedHash==f.Hash,"文件已变化，请重新选择。");
            string text=f.Range(start,end);
            Util.Require(!String.IsNullOrWhiteSpace(text),"选区没有文本。");
            Util.CheckShare(text);
            var keep=Files.Where(a=>!String.Equals(a.Path,rel,StringComparison.OrdinalIgnoreCase)).ToList();
            Util.Require(keep.Count<4,"一次最多选择 4 个文件。");
            Util.Require(keep.Sum(a=>a.Text.Length)+text.Length<=Clients.Context[Active.Level],"超过当前档位的附件上限，请缩小选区或提高档位。");
            keep.Add(new Attachment{Path=rel,First=start,Last=end,Text=text,Hash=f.Hash});
            Files=keep;
        }
        public List<Agent> Recipients(string value,int? selectedMode=null) {
            var members=Members();
            var chosen=new List<Agent>();
            string plain=Regex.Replace(value??"",@"(?s)(?:\x60{3}.*?\x60{3}|~~~.*?~~~|\x60[^\x60\n]+\x60)","");
            bool everyone=false;
            foreach(Match m in Regex.Matches(plain,@"(?<![A-Za-z0-9_.-])@([\p{L}\p{N}_-]+)")){
                string key=m.Groups[1].Value;
                if(key=="所有人"||key=="全体"){everyone=true;continue;}
                var a=members.FirstOrDefault(x=>String.Equals(x.Name,key,StringComparison.OrdinalIgnoreCase));
                if(a==null)throw new UserError("群里没有可用的 @"+key+"。请从成员列表选择，在名字后加空格。");
                if(!chosen.Contains(a))chosen.Add(a);
            }
            if(everyone)return members;
            if((selectedMode??Active.Mode)==2&&chosen.Count==1)return chosen.Concat(members.Where(a=>a.Id!=chosen[0].Id)).ToList();
            return chosen.Count>0?chosen:members;
        }
        public bool FinalGate(Proposal proposal,Room room=null){
            return ProposalBlock(proposal,room).Length==0;
        }
        public List<Agent> Route(string question,out string permNote,int? selectedMode=null){
            int mode=selectedMode??Active.Mode;var agents=Recipients(question,mode);permNote="";
            if(mode==2){
                var proposer=agents.FirstOrDefault(a=>a.CanModify&&!a.FinalApprover);
                Util.Require(proposer!=null,"需要一位有「改代码」权限且不担任终审的助手拟改。");
                var reviewers=agents.Where(a=>a.Id!=proposer.Id&&a.CanReview).ToList();
                var absent=RequiredFinals(Active).Where(a=>!reviewers.Contains(a)).Select(a=>a.Name).ToList();
                Util.Require(absent.Count==0,"本群终审员未参与，请明确加入 "+String.Join("、",absent)+" 后重发。");
                Util.Require(reviewers.Count>=1,"协作修改需要至少一位有「复核」权限的其他成员。");
                var ordered=new List<Agent>{proposer};ordered.AddRange(reviewers);
                var skipped=agents.Where(x=>ordered.All(y=>y.Id!=x.Id)).Select(x=>x.Name).ToList();
                if(skipped.Count>0)permNote="已按权限跳过无复核权的成员："+String.Join("、",skipped);
                if(ordered[0].Id!=agents[0].Id)permNote+=(permNote.Length>0?"；":"")+"按权限改由 "+proposer.Name+" 拟改";
                agents=ordered;
            }else if(mode==Discussion.Mode){
                var lead=agents.FirstOrDefault(a=>a.CanPropose);
                var revs=lead==null?new List<Agent>():agents.Where(a=>a.CanReview&&a.Id!=lead.Id).ToList();
                Util.Require(lead!=null&&revs.Count>=1,"自主讨论需要一位有「提案」权的成员和至少一位有「复核」权的成员。");
                var ordered=new List<Agent>{lead};ordered.AddRange(revs);agents=ordered;
            }else if(mode==1){
                agents=agents.Where(a=>a.CanReview).ToList();
                Util.Require(agents.Count>0,"请至少选择一位有复核权限的成员。");
            }
            return agents;
        }
        public void Stop(){if(Running!=null)Running.Cancel();}
        public async Task Ask(string value) {
            if(boundRoom==null){await Bind().Ask(value);return;}
            EnsureFree();
            Room room=Active;
            string question=(value??"").Trim();Util.CheckShare(question);
            Util.Require(question.Length<=8000&&Regex.Replace(question,@"@[\p{L}\p{N}_-]+","").Trim().Length>0,"请输入问题或具体工作要求，最多 8,000 字。");
            string permNote;
            var agents=Route(question,out permNote);
            int mode=room.Mode,level=room.Level;
            Util.Require(agents.Count>0&&agents.Count<=8,"请在群设置中选择 1 到 8 位可用助手。");
            if(mode==Discussion.Mode)Discussion.Validate(room,agents);
            Util.Require(mode!=2||agents.Count>=2,"协作修改需要至少两位助手，一位提议，其他成员复核。");
            Util.Require(mode!=2||Files.Count>=1&&Files.Count<=4,"协作修改需要附上 1–4 个可修改的文件。");
            Util.Require(Files.Sum(f=>f.Text.Length)<=Clients.Context[level],"附件超过当前档位上限。");
            foreach(var agent in agents)agent.Validate(true);
            var attachments=Files.ToList();
            foreach(var file in attachments){
                var original=Project.Read(file.Path,mode==2);
                Util.Require(original.Hash==file.Hash&&original.Range(file.First,file.Last)==file.Text,"附件已变化。请重新选择后再发。");
            }
            var cited=room.Messages.FirstOrDefault(m=>m.Id==room.QuoteId);
            if(mode==2&&cited!=null&&cited.Discussion!=null)
                Util.Require(cited.Discussion.Adopted,"引用的方案尚未采纳或已撤回。请重新采纳，或移除引用后编辑草稿。");
            string quote=Quotation(room,cited);
            var request=new Message{Sender="user",Color="user",Name=Settings.Owner,Text=question,Quote=quote,Mode=Clients.Modes[mode]+" · "+Clients.Levels[level],File=String.Join("\n",attachments.Select(a=>a.Path+"  "+a.First+"–"+a.Last+" 行"))};
            var history=new Room{Messages=room.Messages.ToList()};
            if(mode==Discussion.Mode){
                await Discuss(room,request,history,agents,attachments,cited);
                return;
            }
            if(mode==2)request.ChangeScope=CaptureScope(agents,attachments,level);
            await Exchange(request,history,agents,attachments,mode,level,permNote,null);
        }
        // Revisions and repairs have already reserved this room. They use their own
        // explicit material without consuming or overwriting the chat composer's draft.
        async Task<Message> Exchange(Message request,Room history,List<Agent> agents,List<Attachment> attachments,
            int mode,int level,string permNote,CancellationTokenSource session){
            var room=Active;
            var calls=new List<string>();
            var prior=new List<string>();
            Proposal plan=null;
            var cts=Running=session??new CancellationTokenSource();
            CurrentRound=request.Round=agents.Select(a=>new RoundMember{AgentId=a.Id,Name=a.Name}).ToList();
            var tracked=TaskForRoom(room);
            if(!IsTaskRequest(tracked,request))tracked=null;
            if(tracked!=null){
                var cp=tracked.Checkpoint;cp.Request=request.Id;
                if(allowance==null){cp.Operation=Util.Id();cp.Paused=false;cp.Stopped=false;}
                Mark(tracked,"preparing","正在核对本次选区和版本。",null,false);
            }
            room.Messages.Add(request);
            if(session==null){room.Draft="";room.QuoteId="";Files.Clear();}
            room.Log("已接收指令",request.Mode+" · "+String.Join(" → ",agents.Select(a=>a.Name))+" · "+attachments.Count+" 个附件");
            if(permNote.Length>0)room.Log("权限路由",permNote);
            try {
                Save(); Updated();
                if(mode==2&&request.ChangeScope!=null){
                    var workspace=Project;
                    StartTime=DateTime.UtcNow;Progress="正在核对本地 C# 基线";ProgressChanged();
                    request.ChangeScope.Baseline=await Task.Run(()=>CandidateTree.Capture(workspace,attachments,cts.Token),cts.Token);
                    cts.Token.ThrowIfCancellationRequested();
                    // Persist before dispatch, including the stamp needed by an author retry.
                    Save();
                }
                for(int idx=0;idx<agents.Count;idx++){
                    cts.Token.ThrowIfCancellationRequested();
                    var a=agents[idx];
                    var member=request.Round[idx];
                    member.Status=mode==2&&idx==0?"拟改中":mode!=0?"复核中":"回复中";
                    string stage=mode==2?(idx==0?"propose":"review"):mode==1?"reviewChat":"chat";
                    string caption=stage=="propose"?"正在拟改":stage=="review"||mode==1?"正在评审":"正在回复";
                    StartTime=DateTime.UtcNow;ActiveAgent=a.Id;Progress=a.Name+" "+caption+"    "+(idx+1)+" / "+agents.Count;
                    if(idx+1<agents.Count)Progress+="   ·   下一位 "+agents[idx+1].Name;
                    room.Log(caption+" · "+a.Name,a.Provider+" · "+(a.Model==""?"默认模型":a.Model));
                    ProgressChanged();
                    string payload=null;
                    try{
                        payload=TurnPayload(request,history,attachments,calls,plan,level,stage);
                        if(allowance!=null){
                            CheckAllowance(request,agents,attachments);
                            var workspace=Project;
                            await Task.Run(()=>{
                                ProjectScope.CheckReuse(workspace,tracked,attachments,cts.Token);
                                foreach(var f in attachments){
                                    var src=workspace.Read(f.Path,mode==2);
                                    Util.Require(src.Hash==f.Hash&&src.Range(f.First,f.Last)==f.Text,"运行期间选区已变化，请重新确认。");
                                }
                            },cts.Token);
                            cts.Token.ThrowIfCancellationRequested();
                            CheckAllowance(request,agents,attachments);
                            allowance.Remaining--;
                        }
                        if(tracked!=null){
                            var cp=tracked.Checkpoint;cp.AgentId=a.Id;
                            Mark(tracked,"calling",a.Name+" · "+caption+"。等待本次回复。");
                        }
                        var answer=await InvokeMember(a,Clients.SystemPrompt(a,mode,level,stage,attachments.Count),payload,level,stage,cts.Token);
                        cts.Token.ThrowIfCancellationRequested();
                        var msg=new Message{Sender=a.Id,Name=a.Name,Color=a.Color,Text=answer.Text,Model=answer.Model,Request=request.Id,Tokens=answer.Tokens};
                        if(stage=="propose"){
                            plan=ParseProposal(attachments,answer.Text,a.Name,agents.Count-1);
                            RegisterProposal(request,msg,plan,agents.Skip(1).ToList());
                        }else if(stage=="review"){
                            msg.Kind="review";plan.AddReview(a.Name,answer.Text,a.FinalApprover,a.Id);
                            if(plan.Reviewed==plan.Need)plan.Status="pending";
                        }
                        room.Messages.Add(msg);
                        if(tracked!=null){
                            tracked.Checkpoint.Unknown=false;
                            Mark(tracked,"returned",a.Name+" 已回复。",msg.Proposal==null?null:msg,false);
                            ReadDecision(tracked,request,answer.Text,a.Name,stage=="propose",plan);
                        }
                        prior.Add(msg.Id);
                        member.ReplyId=msg.Id;
                        member.Status=stage=="review"?"已复核":stage=="propose"?(plan.Edits.Count==0?"无改动":"已提议"):"已回复";
                        calls.Add(a.Name+"  "+msg.Text);
                        room.Log("已回复 · "+a.Name,(answer.Milliseconds/1000.0).ToString("0.0")+" 秒 · "+answer.Model+(answer.Tokens>0?" · "+answer.Tokens+" tokens":""),"success");
                        Save();Updated();
                        if(tracked!=null&&PendingDecision(tracked)!=null)break;
                        if(stage=="propose"&&plan.Edits.Count==0)break;
                    }catch(OperationCanceledException){throw;}
                    catch(Exception ex) {
                        string err=Util.Message(ex);
                        room.Log("未完成 · "+a.Name,err,"error");
                        room.Messages.Add(new Message{Sender="system",Name=a.Name,Text=a.Name+" · "+err,Kind="error",Request=request.Id,
                            Retry=Ticket(a,stage,mode,level,history,attachments,prior,payload)});
                        member.Status="失败";member.ReplyId=room.Messages.Last().Id;
                        Save();Updated();
                        if(stage=="propose"||allowance!=null&&stage=="review"&&err.Contains("变化"))break;
                    }
                }
            } catch(OperationCanceledException){
                if(tracked!=null&&tracked.Checkpoint.Stage=="calling")tracked.Checkpoint.Unknown=true;
                if(mode==2&&plan!=null&&plan.Diff!=null&&State.ProjectTasks.Any(t=>t.RoomId==room.Id))
                    KeepStoppedReviews(request,plan,agents,attachments,history,level);
                room.Messages.Add(new Message{Sender="system",Kind="notice",Request=request.Id,Text="本次已停止，没有写入项目文件。"});room.Log("已停止本轮","保留已收到的回复。");
            }finally{
                if(plan!=null&&plan.Diff!=null&&plan.Reviewed!=plan.Need)plan.Status="incomplete";
                foreach(var member in request.Round.Where(x=>x.ReplyId==null))
                    member.Status=member.Status=="排队中"?"已跳过":"已停止";
                CurrentRound=null;Progress=ProgressNote="";ActiveAgent="";
                if(tracked!=null&&allowance==null&&tracked.Checkpoint.Stage!="decision"&&
                    !tracked.Checkpoint.Paused&&!tracked.Checkpoint.Stopped){
                    Mark(tracked,cts.IsCancellationRequested?"stopped":"ready",cts.IsCancellationRequested?
                        "已停止，保留已有成果。":"本次处理结束，请核对结果。",null,false);
                }
                if(session==null){Running=null;cts.Dispose();}
                Save();Updated();
            }
            return room.Messages.FirstOrDefault(m=>m.Request==request.Id&&m.Proposal!=null);
        }
    }
}
