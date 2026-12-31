using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace PairDesk {
    // Session-only state lives outside the serialized workspace. An operation binds to one
    // room before its first await. UI navigation never changes its attachments or callbacks.
    internal sealed class RoomRuntime {
        public CancellationTokenSource Running;
        public string ActiveAgent="",Progress="",ProgressNote="",Preview="",TaskDraft="";
        public List<RoundMember> CurrentRound;
        public DateTime StartTime;
        public List<Attachment> Files=new List<Attachment>();
        public bool Unread;
    }

    public partial class Controller {
        readonly Controller owner;
        readonly Room boundRoom;
        readonly Dictionary<string,RoomRuntime> roomStates=new Dictionary<string,RoomRuntime>();
        Controller Owner {get{return owner??this;}}
        internal RoomRuntime RoomState(Room room){
            RoomRuntime state;
            if(!Owner.roomStates.TryGetValue(room.Id,out state)){
                state=new RoomRuntime();
                Owner.roomStates.Add(room.Id,state);
            }
            return state;
        }
        RoomRuntime Runtime {get{return RoomState(Active);}}
        public bool Busy {get{return State!=null&&Running!=null;}}
        public bool AnyBusy {get{return Owner.roomStates.Values.Any(r=>r.Running!=null);}}
        public int ActiveCount {get{return Owner.roomStates.Values.Count(r=>r.Running!=null);}}
        public CancellationTokenSource Running {get{return Runtime.Running;}set{Runtime.Running=value;}}
        public List<Attachment> Files {get{return Runtime.Files;}set{Runtime.Files=value;}}
        public string ActiveAgent {get{return Runtime.ActiveAgent;}set{Runtime.ActiveAgent=value;}}
        public string Progress {get{return Runtime.Progress;}set{Runtime.Progress=value;}}
        public string ProgressNote {get{return Runtime.ProgressNote;}set{Runtime.ProgressNote=value;}}
        public string Preview {get{return Runtime.Preview;}set{Runtime.Preview=value;}}
        public DateTime StartTime {get{return Runtime.StartTime;}set{Runtime.StartTime=value;}}
        public List<RoundMember> CurrentRound {get{return Runtime.CurrentRound;}set{Runtime.CurrentRound=value;}}
        public Action BackgroundChanged=delegate{};
        public void EnsureIdle(){Util.Require(!AnyBusy,"其他群可能仍在运行。请先等所有群完成或停止，再修改项目和全局设置。");}
        public void StopAll(){
            foreach(var c in Owner.roomStates.Values.Select(r=>r.Running).Where(c=>c!=null).ToArray())c.Cancel();
        }
        Controller Bind(){
            EnsureFree();
            Util.Require(ActiveCount<Settings.MaxParallel,"已达到同时运行的群聊上限，可在设置中调整。");
            return new Controller(this,Active);
        }
        Controller(Controller parent,Room room){
            owner=parent;boundRoom=room;Store=parent.Store;Settings=parent.Settings;State=parent.State;Send=parent.Send;
            Updated=()=>{
                if(State.Current==room.Id)parent.Updated();
                else{
                    if(!Busy)Runtime.Unread=true;
                    parent.BackgroundChanged();
                }
            };
            PreviewChanged=()=>{if(State.Current==room.Id)parent.PreviewChanged();};
            ProgressChanged=()=>{if(State.Current==room.Id)parent.ProgressChanged();else parent.BackgroundChanged();};
        }
    }
}
