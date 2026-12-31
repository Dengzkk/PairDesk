using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace PairDesk {
    // A diff range is indexed by rows in the fixed preview. Old and new line numbers
    // deliberately remain separate, including for removals and disjoint hunks.
    internal sealed class DiffPosition {
        public int Page;
        public double X,Y;
        public void Reset(){Page=0;X=Y=0;}
    }
    public partial class MainWindow {
        const int DiffWindow=96;
        internal ScrollViewer ReviewCode;
        DiffPosition currentDiffPosition;
        void RememberDiff(){
            if(currentDiffPosition==null||ReviewCode==null||!ReviewCode.IsLoaded)return;
            currentDiffPosition.X=ReviewCode.HorizontalOffset;
            currentDiffPosition.Y=ReviewCode.VerticalOffset;
        }
        static bool SendsRow(ReviewSelection item,int index){
            return item!=null&&(item.FirstRow==0||(index+1>=item.FirstRow&&index+1<=item.LastRow));
        }
        static string DiffDescription(ReviewSelection item){
            return item==null?"未选择":item.FirstRow==0?"全部差异":"差异行 "+item.FirstRow+"–"+item.LastRow;
        }
        static FrameworkElement EmptyReviewPane(string title,string text,Action action=null,string label=""){
            var content=Ui.Col(Ui.T(title,16,Ui.Ink,true,true),Ui.T(text,13,Ui.Muted,false,true).Space(0,8));
            if(action!=null){
                var next=Ui.Btn(label,action,Ui.Light,Ui.Blue);next.HorizontalAlignment=HorizontalAlignment.Left;
                content.Children.Add(next.Space(0,16));
            }
            content.MaxWidth=460;content.VerticalAlignment=VerticalAlignment.Center;
            content.HorizontalAlignment=HorizontalAlignment.Center;
            return content.Space(24,24,24,24);
        }
        static FrameworkElement DiffHeaderText(string text,int column,Grid row,string color=Ui.Muted,bool strong=false){
            var label=Ui.T(text,12,color,strong);
            label.FontFamily=Ui.Mono;
            label.HorizontalAlignment=HorizontalAlignment.Right;
            row.Put(label.Space(0,0,6),column);
            return label;
        }
        FrameworkElement CodePane(GitReviewFile file,ReviewSelection selection,DiffPosition position,ReviewIssue issue,Action repaint,bool readOnly){
            if(file==null)return EmptyReviewPane("请选择文件","点击文件名查看逐行差异。");
            if(!String.IsNullOrEmpty(file.Skip))return EmptyReviewPane("此项未覆盖",file.Path+"\n"+file.Skip);
            var rows=file.Diff.Rows;int pages=Math.Max(1,(rows.Count+DiffWindow-1)/DiffWindow);
            position.Page=Math.Max(0,Math.Min(pages-1,position.Page));
            int hit=issue!=null&&String.IsNullOrEmpty(issue.LocationError)&&issue.Path==file.Path
                ?rows.FindIndex(r=>(issue.Side=="old"?r.Old:r.New)==issue.Line&&issue.Line>0):-1;
            if(!SendsRow(selection,hit)||hit<0)hit=-1;
            var view=Ui.G("*","a,a,a,*,a");
            var intro=Ui.G("*,a");
            var path=Ui.T(file.Path,14,Ui.Ink,true);path.ToolTip=file.Path;intro.Put(path);
            intro.Put(Stats(file.Diff),1);
            var top=Ui.Col(intro);
            if(!String.IsNullOrEmpty(file.OldPath))top.Children.Add(Ui.T("原路径  "+file.OldPath,12,Ui.Muted,false,true).Space(0,4));
            if(readOnly&&issue!=null&&issue.LocationError!="")top.Children.Add(Ui.T(issue.LocationError,12,Ui.Warning,false,true).Space(0,5));
            if(file.Scope=="staged"&&!file.MatchesWorktree&&file.Status!="删除")
                top.Children.Add(Ui.T("所示为暂存版，与当前文件不同或当前文件不可读。",12,Ui.Warning,false,true).Space(0,5));
            view.Put(top.Space(16,14,16,8));
            var actions=Ui.G("*,a,a");
            var rangeText=Ui.T((readOnly?"本轮范围  ":selection==null?"":"将发送  ")+DiffDescription(selection),12,selection==null?Ui.Muted:Ui.Blue,true);
            rangeText.ToolTip=rangeText.Text;actions.Put(rangeText);
            if(!readOnly){
                string editLabel=reviewDraft.RangeOpen?"取消编辑":"选择片段";
                var slice=Named(Ui.Btn(editLabel,()=>{
                    reviewDraft.RangeOpen=!reviewDraft.RangeOpen;reviewDraft.RangeClick=-1;
                    reviewDraft.RangeStart=(selection==null||selection.FirstRow==0?1:selection.FirstRow).ToString();
                    reviewDraft.RangeEnd=(selection==null||selection.LastRow==0?rows.Count:selection.LastRow).ToString();
                    RememberDiff();repaint();UpdateDeliveryState();
                },reviewDraft.RangeOpen?Ui.Light:"",Ui.Blue).Padded(8,4),"NarrowReview",editLabel);
                slice.IsEnabled=rows.Any(row=>row.Op=="+"||row.Op=="-");
                actions.Put(slice,1);
                if(!reviewDraft.RangeOpen&&selection!=null&&selection.FirstRow>0)
                    actions.Put(Ui.Btn("全部差异",()=>SetReviewFile(file,true,0,0),"",Ui.Blue).Padded(7,4),2);
            }else if(issue!=null&&hit>=0){
                actions.Put(Ui.Btn("定位 "+(issue.Side=="old"?"旧":"新")+"行 "+issue.Line,()=>{
                    position.Page=hit/DiffWindow;position.Y=Math.Max(0,(hit%DiffWindow-4)*26);position.X=0;repaint();
                },Ui.Light,Ui.Blue).Padded(8,4),1);
            }
            var detail=Ui.Col(actions);
            Action<int> selectRow=null;
            if(!readOnly&&reviewDraft.RangeOpen){
                var range=Ui.G("a,*,a,*,a");
                var draft=reviewDraft;
                var begin=Named(Ui.Field(draft.RangeStart),"ReviewFrom","差异起始行");
                var end=Named(Ui.Field(draft.RangeEnd),"ReviewTo","差异结束行");
                begin.TextChanged+=(s,e)=>draft.RangeStart=begin.Text;
                end.TextChanged+=(s,e)=>draft.RangeEnd=end.Text;
                begin.MinHeight=end.MinHeight=30;begin.Padding=end.Padding=Ui.M(7,4,7,4);
                range.Put(Ui.T("差异行",12,Ui.Muted).Space(0,0,8));range.Put(begin,1);
                range.Put(Ui.T("到",12,Ui.Muted).Space(7,0,7),2);range.Put(end,3);
                Action apply=()=>{
                    int a,b;
                    if(!Int32.TryParse(begin.Text,out a)||!Int32.TryParse(end.Text,out b)||a<1||b<a||b>rows.Count||
                        !rows.Skip(a-1).Take(b-a+1).Any(row=>row.Op=="+"||row.Op=="-")){
                        Notify("请输入 1–"+rows.Count+" 之间的差异序号，至少包含一行新增或删除。");return;
                    }
                    reviewDraft.RangeOpen=false;SetReviewFile(file,true,a,b);
                };
                var applyRange=Named(Ui.Btn("只发选区",apply,Ui.Light,Ui.Blue).Padded(9,5),"ApplyReviewRange","只发选区");
                range.Put(applyRange.Space(8),4);
                foreach(var field in new[]{begin,end})field.KeyDown+=(s,e)=>{if(e.Key==Key.Enter){e.Handled=true;apply();}};
                detail.Children.Add(range.Space(0,4,0,5));
                detail.Children.Add(Ui.T("按最左列序号选择，包含首尾。也可点击差异行设置起点和终点。",12,Ui.Muted,false,true));
                selectRow=n=>{
                    if(draft.RangeClick==-1){draft.RangeClick=n;begin.Text=end.Text=n.ToString();}
                    else{begin.Text=Math.Min(n,draft.RangeClick).ToString();end.Text=Math.Max(n,draft.RangeClick).ToString();draft.RangeClick=-1;}
                };
            }
            view.Put(detail.Space(16,0,12,9),0,1);
            const string columns="43,43,43,21,*";
            var heading=Ui.G(columns);heading.Height=29;heading.Background=Ui.B(Ui.Surface);
            DiffHeaderText("序号",0,heading);DiffHeaderText("旧行",1,heading);DiffHeaderText("新行",2,heading);
            heading.Put(Ui.T(readOnly?"审查快照":"差异内容",12,Ui.Muted),4);
            view.Put(heading,0,2);
            var list=Ui.Col();int start=position.Page*DiffWindow,stop=Math.Min(rows.Count,start+DiffWindow);
            for(int i=start;i<stop;i++){
                int index=i;var r=rows[i];bool add=r.Op=="+",remove=r.Op=="-",active=SendsRow(selection,i);
                string tone=Ui.Ink;
                string bg=add?Ui.Added:remove?Ui.Removed:Ui.White;
                var row=Ui.G(columns);row.Height=26;row.Background=Ui.B(i==hit?Ui.Light:bg);
                DiffHeaderText((i+1).ToString(),0,row,active?Ui.Blue:Ui.Faint,i==hit);
                DiffHeaderText(r.Old==0?"":r.Old.ToString(),1,row);
                DiffHeaderText(r.New==0?"":r.New.ToString(),2,row);
                row.Put(Ui.T(r.Op,14,tone,true),3);
                var text=Ui.T((r.Text??"").Replace("\t","    "),13,tone,i==hit);
                text.TextTrimming=TextTrimming.None;text.FontFamily=Ui.Mono;
                row.Put(text.Space(0,0,20),4);
                if(i==hit){row.Name="LocatedReviewLine";AutomationProperties.SetName(row,"定位行 "+issue.Line+" "+r.Text);}
                if(active)row.Put(new Border{Width=i==hit?4:2,Background=Ui.B(i==hit?Ui.Muted:Ui.Blue),HorizontalAlignment=HorizontalAlignment.Left});
                if(selection!=null&&!active)row.Opacity=0.62;
                if(selectRow!=null){
                    row.Cursor=Cursors.Hand;row.MouseLeftButtonUp+=(s,e)=>selectRow(index+1);
                }
                list.Children.Add(row);
            }
            var sc=Named(Ui.Scroll(list),"ReviewDiff","逐行差异，含新旧行号");
            sc.HorizontalScrollBarVisibility=ScrollBarVisibility.Auto;sc.Focusable=true;
            currentDiffPosition=position;ReviewCode=sc;
            view.Put(sc,0,3);
            sc.ScrollToHorizontalOffset(position.X);sc.ScrollToVerticalOffset(position.Y);
            var bottom=Ui.G("*,a,a");
            bottom.Put(Ui.T(rows.Count==0?"没有文本差异":(start+1)+"–"+stop+"  /  "+rows.Count+" 行",12,Ui.Muted));
            if(pages>1){
                var left=Ui.Btn("上一段",()=>{position.Page--;position.Y=0;repaint();},"",Ui.Blue).Padded(6,4);
                var right=Ui.Btn("下一段",()=>{position.Page++;position.Y=0;repaint();},"",Ui.Blue).Padded(6,4);
                left.IsEnabled=position.Page>0;right.IsEnabled=position.Page<pages-1;
                bottom.Put(left,1);bottom.Put(right,2);
            }else{
                var hint=Ui.T("",12,Ui.Muted);
                sc.ScrollChanged+=(s,e)=>hint.Text=sc.ScrollableWidth>0?"横向滚动查看长行":"";
                bottom.Put(hint,2);
            }
            view.Put(new Border{Child=bottom,Padding=Ui.M(14,8,12,8),BorderBrush=Ui.B(Ui.Line),BorderThickness=Ui.M(0,1)},0,4);
            return view;
        }
    }
}
