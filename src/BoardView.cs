using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace PairDesk {
    public partial class MainWindow {
        internal void DrawBoardItems() {
            if (!LoadedProject || FileItems == null) return;
            var top = Ui.G("*,a");
            top.Put(Ui.T("共享黑板", 13.5, Ui.Ink, true).Space(5, 4, 0, 4));
            top.Put(Ui.Btn("＋ 新建产物", () => BoardEditor(null, "产物", "", ""), Ui.Surface, Ui.Blue, Ui.Line).Padded(10, 4), 1);
            FileItems.Children.Add(top.Space(0, 4, 0, 8));
            FileItems.Children.Add(Ui.T("把目标、接口契约、已拍板的决策和关键产物写在黑板上，所有成员共享同一份事实，不用翻聊天记录。", 11.5, Ui.Muted, false, true).Space(5, 0, 5, 12));
            var items = C.State.Board;
            if (items.Count == 0) {
                TrayEmpty("\uE8A5", "黑板还是空的", "点上方「新建产物」，或在群聊消息上右键「放到共享黑板」。");
                return;
            }
            foreach (var item in items) {
                var it = item;
                var card = Ui.Col();
                card.Children.Add(Ui.Row(
                    Ui.Box(Ui.T(it.Kind, 10.5, Ui.Blue, true), Ui.Light, 5, Ui.M(6, 3)),
                    Ui.T("v" + it.Version + (it.Enabled ? " · 已共享" : " · 未共享"), 11, Ui.Muted).Space(8, 0, 0, 0)
                ).Space(0, 0, 0, 6));
                card.Children.Add(Ui.T(it.Title, 13.5, it.Enabled ? Ui.Ink : Ui.Muted, true, true).Space(0, 0, 0, 5));
                card.Children.Add(Ui.T(Util.Clip(it.Content.Replace("\r", " "), 220), 11.5, Ui.Muted, false, true).Space(0, 0, 0, 8));
                var actions = Ui.G("a,a,a,*");
                actions.Put(Ui.Btn("编辑", () => BoardEditor(it, it.Kind, it.Title, it.Content), "", Ui.Blue), 0);
                actions.Put(Ui.Btn("历史与回滚", () => BoardHistoryDialog(it), "", Ui.Blue), 1);
                actions.Put(Ui.Btn("删除", () => {
                    if (MessageBox.Show(this, "从黑板删除「" + it.Title + "」？\n只删除黑板条目，不影响项目文件。", "删除黑板产物", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
                    try { C.DeleteBoardItem(it); DrawTray(); } catch (Exception ex) { Ui.Warn(Util.Message(ex)); }
                }, "", Ui.Muted), 2);
                card.Children.Add(actions);
                var enable = new CheckBox { Content = "共享给模型（发送前自动脱敏检查）", IsChecked = it.Enabled, FontSize = 11.5, Foreground = Ui.B(Ui.Muted), Margin = Ui.M(0, 6, 0, 0) };
                enable.Click += (s, e) => {
                    try { C.ToggleBoardItem(it, enable.IsChecked == true); } catch (Exception ex) { Ui.Warn(Util.Message(ex)); enable.IsChecked = it.Enabled; }
                };
                card.Children.Add(enable);
                FileItems.Children.Add(Ui.Box(card, Ui.White, 10, Ui.M(12, 10, 12, 10), Ui.Line).Space(2, 0, 2, 10));
            }
        }
        internal void BoardEditor(BoardItem item, string presetKind, string presetTitle, string presetBody) {
            bool isNew = item == null;
            var d = new Sheet(this, isNew ? "新建黑板产物" : "编辑黑板 · " + item.Title, 680, 740);
            if (!isNew) d.Body.Children.Add(Ui.T("当前版本 v" + item.Version + " · 修改标题、分类或正文会生成新版本。共享开关独立保存。", 11.5, Ui.Muted, false, true).Space(0, 0, 0, 12));
            string currentKind = item != null ? item.Kind : presetKind;
            var kinds = Controller.BoardKinds.Contains(currentKind) ? Controller.BoardKinds : Controller.BoardKinds.Concat(new[] { currentKind }).ToArray();
            var kindBox = Ui.Options(kinds, Math.Max(0, Array.IndexOf(kinds, currentKind))); kindBox.Name = "BoardKindBox";
            d.Field("类别（目标 / 契约 / 决策 / 产物 / 问题）", kindBox);
            var title = Ui.Field(item != null ? item.Title : presetTitle); title.Name = "BoardTitleBox";
            d.Field("标题（会出现在模型上下文里）", title);
            var content = Ui.Field(item != null ? item.Content : presetBody, true);
            content.Height = 230; content.FontFamily = Ui.MainFont; content.FontSize = 13; content.Padding = Ui.M(10, 8); content.Name = "BoardContentBox";
            d.Field("正文（写清事实、约定、接口或结论）", content, "启用共享后随模型消息发送；保存时会做敏感信息检查。");
            var note = Ui.Field(""); note.Name = "BoardNoteBox";
            d.Field("本次变更说明（可选）", note);
            var enabled = new CheckBox { Content = "共享给模型", IsChecked = item == null || item.Enabled, Margin = Ui.M(0, 0, 0, 4), FontSize = 12.5, Name = "BoardEnabledBox" };
            d.Body.Children.Add(enabled);
            if (!isNew) {
                d.Body.Children.Add(Ui.Row(
                    Ui.Btn("对比最近两版差异", () => {
                        try {
                            var hist = item.History.OrderBy(h => h.Version).ToList();
                            if (hist.Count < 2) { Ui.Warn("当前只有 v1，还没有上一版可对比。"); return; }
                            var a = hist[hist.Count - 2]; var b = hist[hist.Count - 1];
                            DiffDialog("黑板 · " + item.Title, C.BoardItemDiff(item, a.Version, b.Version), "v" + a.Version + " → v" + b.Version, null);
                        } catch (Exception ex) { d.Fail(Util.Message(ex)); }
                    }, Ui.Surface, Ui.Blue, Ui.Line).Padded(12, 5),
                    Ui.Btn("删除此条目", () => {
                        if (MessageBox.Show(d, "删除「" + item.Title + "」及其本地版本记录？", "删除黑板产物", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
                        try { C.DeleteBoardItem(item); d.Close(); DrawTray(); } catch (Exception ex) { d.Fail(Util.Message(ex)); }
                    }, "", Ui.Red).Padded(12, 5).Space(10)
                ).Space(0, 12));
            }
            d.AddAction("取消", d.Close);
            d.AddAction(isNew ? "保存到黑板" : "保存新版本", () => {
                try {
                    string kind = kinds[Math.Max(0, kindBox.SelectedIndex)];
                    C.SaveBoardItem(item, kind, title.Text, content.Text, note.Text, enabled.IsChecked == true);
                    d.Close(); DrawTray();
                } catch (Exception ex) { d.Fail(Util.Message(ex)); }
            }, true);
            d.ShowDialog();
        }
        internal void BoardHistoryDialog(BoardItem item) {
            var d = new Sheet(this, "黑板版本历史 · " + item.Title, 680, 680);
            d.Body.Children.Add(Ui.T("每次内容更新都有独立版本号；回滚不删历史，而是基于旧版本内容生成一个新版本（最多保留最近 25 版）。", 11.5, Ui.Muted, false, true).Space(0, 0, 0, 12));
            var hist = item.History.OrderByDescending(h => h.Version).ToList();
            if(hist.Count>1){
                var pick=Ui.G("*,12,*,a");
                var from=Ui.Options(hist.Select(h=>"v"+h.Version),1);
                var to=Ui.Options(hist.Select(h=>"v"+h.Version),0);
                pick.Put(from);pick.Put(to,2);
                pick.Put(Ui.Btn("对比两版",()=>{
                    if(from.SelectedIndex==to.SelectedIndex){d.Fail("请选择两个不同的版本。");return;}
                    int x=hist[from.SelectedIndex].Version,y=hist[to.SelectedIndex].Version;
                    DiffDialog("黑板 · "+item.Title,C.BoardItemDiff(item,x,y),"v"+x+" → v"+y,null);
                },Ui.Light,Ui.Blue).Space(10),3);
                d.Body.Children.Add(pick.Space(0,0,0,12));
            }
            foreach (var rev in hist) {
                var r = rev;
                var col = Ui.Col();
                var head = Ui.G("*,a");
                head.Put(Ui.T("v" + r.Version + (r.Version == item.Version ? "（当前版本）" : "") + " · " + Storage.LocalTime(r.At) + " · " + r.Author, 12, Ui.Ink, true), 0);
                if (r.Version > 1) {
                    head.Put(Ui.Btn("与上一版对比", () => {
                        try {
                            var prevList = item.History.Where(h => h.Version < r.Version).ToList();
                            if (prevList.Count == 0) return; int pv = prevList.Max(h => h.Version);
                            DiffDialog("黑板 · " + item.Title, C.BoardItemDiff(item, pv, r.Version), "v" + pv + " → v" + r.Version, null);
                        } catch (Exception ex) { d.Fail(Util.Message(ex)); }
                    }, "", Ui.Blue).Padded(6, 2), 1);
                }
                col.Children.Add(head.Space(0, 0, 0, 6));
                col.Children.Add(Ui.T(String.IsNullOrEmpty(r.Title)?"旧版仅保留正文":r.Kind+"  ·  "+r.Title,12.5,Ui.Ink,true,true).Space(0,0,0,4));
                col.Children.Add(Ui.T("说明：" + r.Note, 11.5, Ui.Muted, false, true).Space(0, 0, 0, 5));
                col.Children.Add(Ui.T(Util.Clip(r.Content.Replace("\r", " "), 140), 11, Ui.Muted, false, true));
                if (r.Version != item.Version) {
                    col.Children.Add(Ui.Btn("回滚到 v" + r.Version + "（生成新版本）", () => {
                        if (MessageBox.Show(d, "以 v" + r.Version + " 的内容生成新版本？历史版本仍会保留，可继续回退。", "确认黑板回滚", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
                        try { C.RollbackBoard(item, r.Version, true); d.Close(); BoardHistoryDialog(item); } catch (Exception ex) { d.Fail(Util.Message(ex)); }
                    }, Ui.Surface, Ui.Blue, Ui.Line).Padded(10, 4).Space(0, 8, 0, 0));
                }
                d.Body.Children.Add(Ui.Box(col, Ui.Surface, 9, Ui.M(12, 10, 12, 10), Ui.Line).Space(0, 0, 0, 9));
            }
            d.AddAction("完成", () => { DrawTray(); d.Close(); }, true);
            d.ShowDialog();
        }
    }
}
