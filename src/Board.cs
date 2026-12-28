using System;
using System.Collections.Generic;
using System.Linq;

namespace PairDesk {
    // Shared board: structured project artifacts with explicit version history and rollback.
    public sealed class BoardItem {
        public string Id=Util.Id(),Kind="产物",Title="",Content="",Author="",Note="";
        public int Version=1;
        public bool Enabled=true;
        public long Updated=DateTime.UtcNow.Ticks;
        public List<BoardRevision> History=new List<BoardRevision>();
    }
    public sealed class BoardRevision {
        public int Version;
        public string Content="",Note="",Author="";
        public long At=DateTime.UtcNow.Ticks;
    }
    public partial class Controller {
        public static readonly string[] BoardKinds=new[]{"目标","契约","决策","产物","问题"};
        public BoardItem SaveBoardItem(BoardItem existing,string kind,string title,string content,string note,bool enabled){
            EnsureFree();
            kind=(kind??"").Trim();title=(title??"").Trim();content=(content??"").Trim();note=(note??"").Trim();
            if(kind.Length==0)kind="产物";
            Util.Require(kind.Length<=12&&!kind.Any(Char.IsControl),"黑板分类最多 12 个字。");
            Util.Require(title.Length>0&&title.Length<=60&&!title.Any(Char.IsControl),"黑板条目标题限 1–60 字。");
            Util.Require(content.Length>0&&content.Length<=20000,"黑板正文限 1–20,000 字。");
            Util.Require(note.Length<=120,"版本说明最多 120 字。");
            Util.CheckShare(kind+"\n"+title+"\n"+content+"\n"+note);
            if(existing==null){
                Util.Require(State.Board.Count<80,"黑板最多 80 条，请先删除或归档旧条目。");
                var item=new BoardItem{Kind=kind,Title=title,Content=content,Author=Settings.Owner,Note=note,Version=1,Enabled=enabled};
                item.History.Add(new BoardRevision{Version=1,Content=content,Note=note.Length==0?"创建条目":note,Author=Settings.Owner});
                State.Board.Insert(0,item);
                Active.Log("黑板新增","v1 · "+title);
                Save();Updated();return item;
            }
            Util.Require(State.Board.Contains(existing),"这条黑板产物已被删除。");
            existing.Kind=kind;existing.Enabled=enabled;existing.Updated=DateTime.UtcNow.Ticks;
            if(existing.Title!=title||existing.Content!=content){
                int next=existing.History.Count==0?existing.Version+1:existing.History.Max(h=>h.Version)+1;
                existing.Version=next;existing.Title=title;existing.Content=content;existing.Note=note;
                existing.History.Add(new BoardRevision{Version=next,Content=content,Note=note.Length==0?"更新内容":note,Author=Settings.Owner});
                while(existing.History.Count>25)existing.History.RemoveAt(0);
                Active.Log("黑板更新","v"+next+" · "+title);
            }
            Save();Updated();return existing;
        }
        public void DeleteBoardItem(BoardItem item){
            EnsureFree();Util.Require(State.Board.Remove(item),"这条黑板条目已不存在。");
            Active.Log("黑板移除",item.Title);Save();Updated();
        }
        public BoardItem RollbackBoard(BoardItem item,int version,bool confirmed){
            EnsureFree();Util.Require(confirmed,"回滚黑板版本需要确认。");
            Util.Require(item!=null&&State.Board.Contains(item),"这条黑板条目已不存在。");
            var rev=item.History.FirstOrDefault(h=>h.Version==version);
            Util.Require(rev!=null,"找不到要回滚到的历史版本。");
            Util.Require(rev.Content!=item.Content,"目标版本与当前内容相同，无需回滚。");
            return SaveBoardItem(item,item.Kind,item.Title,rev.Content,"回滚到 v"+version,item.Enabled);
        }
        public void ToggleBoardItem(BoardItem item,bool enabled){
            EnsureFree();Util.Require(item!=null&&State.Board.Contains(item),"这条黑板条目已不存在。");
            item.Enabled=enabled;item.Updated=DateTime.UtcNow.Ticks;Save();Updated();
        }
        public Delta BoardItemDiff(BoardItem item,int fromVersion,int toVersion){
            var a=item.History.FirstOrDefault(h=>h.Version==fromVersion);
            var b=item.History.FirstOrDefault(h=>h.Version==toVersion);
            Util.Require(a!=null&&b!=null,"历史版本不存在（过老的版本只保留最近 25 版）。");
            return CompareText.Compare(a.Content,b.Content);
        }
        public object BoardContext(){
            if(State==null||State.Board==null)return null;
            var rows=new List<object>();int budget=0;
            foreach(var item in State.Board.Where(i=>i.Enabled).OrderByDescending(i=>i.Updated)){
                string text=Util.Clip(item.Content,2200);
                if(budget+text.Length>12000&&rows.Count>0)break;
                budget+=text.Length;
                rows.Add(new{kind=item.Kind,title=item.Title,version=item.Version,content=text});
                if(budget>=12000)break;
            }
            return rows.Count==0?null:new{items=rows.ToArray(),note="项目共享黑板，含当前版本号。未采纳的草稿以聊天为准。"};
        }
    }
}
