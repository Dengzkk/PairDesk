using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Controls.Primitives;
using System.Windows.Automation;
using System.Windows.Documents;
using System.Windows.Threading;
using System.Windows.Interop;
using System.Windows.Markup;
using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Runtime.InteropServices;

namespace PairDesk {
    public static partial class Ui {
        public const string Ink="Ink",Muted="Muted",Faint="Faint",Accent="Accent",OnAccent="OnAccent",Blue="ActionText",
            Light="Selected",Line="Divider",Surface="Surface",White="Canvas",Nav="Navigation",Green="Success",Red="Problem",
            Warning="Warning",Removed="Removed",Added="Added",Focus="Focus",Edge="Edge";
        public static readonly FontFamily MainFont=new FontFamily("Microsoft YaHei UI, Segoe UI"), Mono=new FontFamily("Consolas, Microsoft YaHei UI");
        static Dictionary<string,Brush> cache=new Dictionary<string,Brush>();
        public static void Resources() {
            LoadStyles();
        }
        public static Brush B(string hex) {
            if(String.IsNullOrEmpty(hex))return Brushes.Transparent;
            if(!cache.ContainsKey(hex))cache.Add(hex,new SolidColorBrush(PaletteColor(hex)));
            return cache[hex];
        }
        public static Thickness M(double l=0,double t=0,double r=0,double b=0){return new Thickness(l,t,r,b);}
        public static TextBlock T(string value,double size=14,string color=Ink,bool strong=false,bool wrap=false){
            return new TextBlock{Text=value??"",FontSize=size,Foreground=TextBrush(color),FontFamily=MainFont,FontWeight=strong?FontWeights.SemiBold:FontWeights.Normal,
                VerticalAlignment=VerticalAlignment.Center,TextWrapping=wrap?TextWrapping.Wrap:TextWrapping.NoWrap,TextTrimming=wrap?TextTrimming.None:TextTrimming.CharacterEllipsis,
                LineHeight=wrap?Math.Ceiling(size*1.62):Double.NaN};
        }
        public static TextBlock Glyph(string value,double size=16,string color=Muted){
            if(value=="\uE8B7")value="\uE8DA";
            return new TextBlock{Text=value,FontFamily=new FontFamily("Segoe MDL2 Assets"),FontSize=size,Foreground=TextBrush(color),VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Center};
        }
        public static Border Box(UIElement child,string color="",double radius=0,Thickness? pad=null,string border="") {
            return new Border{Child=child,CornerRadius=new CornerRadius(radius),Background=B(color),Padding=pad??new Thickness(0),
                BorderBrush=B(border),BorderThickness=new Thickness(String.IsNullOrEmpty(border)?0:1)};
        }
        public static Border HRule(){return new Border{Height=1,Background=B(Line)};}
        public static StackPanel Stack(bool horizontal=false,params UIElement[] items) {
            var sp=new StackPanel{Orientation=horizontal?Orientation.Horizontal:Orientation.Vertical};
            foreach(var item in items)if(item!=null)sp.Children.Add(item);
            return sp;
        }
        public static StackPanel Row(params UIElement[] items){return Stack(true,items);}
        public static StackPanel Col(params UIElement[] items){return Stack(false,items);}
        public static T Space<T>(this T el,double l=0,double t=0,double r=0,double b=0) where T:FrameworkElement { el.Margin=M(l,t,r,b);return el; }
        public static Grid G(string columns="*",string rows="*") {
            var g=new Grid();
            foreach(string s in columns.Split(','))g.ColumnDefinitions.Add(new ColumnDefinition{Width=Len(s)});
            foreach(string s in rows.Split(','))g.RowDefinitions.Add(new RowDefinition{Height=Len(s)});
            return g;
        }
        static GridLength Len(string s) {
            if(s=="a")return GridLength.Auto;
            if(s.EndsWith("*"))return new GridLength(s=="*"?1:Double.Parse(s.TrimEnd('*'),System.Globalization.CultureInfo.InvariantCulture),GridUnitType.Star);
            return new GridLength(Double.Parse(s,System.Globalization.CultureInfo.InvariantCulture));
        }
        public static T Put<T>(this Grid g,T el,int c=0,int r=0,int cs=1,int rs=1) where T:UIElement {
            Grid.SetColumn(el,c);Grid.SetRow(el,r);Grid.SetColumnSpan(el,cs);Grid.SetRowSpan(el,rs);g.Children.Add(el);return el;
        }
        public static Button Btn(object content,Action action=null,string bg="",string fg=Muted,string border="",string hint="") {
            var b=new Button{Content=content,Foreground=TextBrush(fg),Background=B(bg),BorderBrush=B(border),MinHeight=31};
            if(content is string&&!String.IsNullOrWhiteSpace((string)content))AutomationProperties.SetName(b,(string)content);
            if(!String.IsNullOrEmpty(hint)) {b.ToolTip=hint;AutomationProperties.SetName(b,hint);}
            if(action!=null)b.Click+=(s,e)=>{try{action();}catch(Exception ex){Warn(Util.Message(ex));}};
            return b;
        }
        public static Button Icon(string glyph,string hint,Action fn,string color=Muted,double size=16) {
            var btn=Btn(Glyph(glyph,size,color),fn,"",color,"",hint);btn.Width=32;btn.Height=32;btn.Padding=new Thickness(0);return btn;
        }
        public static Button LabelBtn(string glyph,string title,Action fn,string bg="",string color=Muted,string edge="",double size=13) {
            var button=Btn(Row(Glyph(glyph,15,color).Space(0,0,7),T(title,size,color,true)),fn,bg,color,edge,title);
            button.VerticalAlignment=VerticalAlignment.Center;return button;
        }
        public static Button Primary(string caption,Action fn){return Btn(caption,fn,Accent,White).Padded(17,8);}
        public static Button Padded(this Button btn,double x,double y){btn.Padding=new Thickness(x,y,x,y);return btn;}
        public static void Warn(string message){MessageBox.Show(message,"PairDesk",MessageBoxButton.OK,MessageBoxImage.Information);}
        public static ScrollViewer Scroll(UIElement el) {
            return new ScrollViewer{Content=el,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,
                CanContentScroll=false,PanningMode=PanningMode.VerticalOnly};
        }
        public static TextBox Field(string text="",bool multi=false) {
            return new TextBox{Text=text??"",MinHeight=36,AcceptsReturn=multi,TextWrapping=multi?TextWrapping.Wrap:TextWrapping.NoWrap,
                VerticalContentAlignment=multi?VerticalAlignment.Top:VerticalAlignment.Center,VerticalScrollBarVisibility=multi?ScrollBarVisibility.Auto:ScrollBarVisibility.Hidden};
        }
        public static ComboBox Options(IEnumerable<string> titles,int selected=0) {
            var box=new ComboBox{MinHeight=34,ItemsSource=titles.ToArray(),SelectedIndex=selected,MaxDropDownHeight=310};
            return box;
        }
        public static Grid Placeholder(TextBox field,string hint,double pad=12){
            var grid=G();grid.Put(field);
            var placeholder=grid.Put(T(hint,field.FontSize,Faint,false,true).Space(pad,0,pad));
            placeholder.IsHitTestVisible=false;
            if(field.AcceptsReturn){placeholder.VerticalAlignment=VerticalAlignment.Top;placeholder.Margin=M(pad,8,pad);}
            Action update=()=>placeholder.Visibility=field.Text.Length==0?Visibility.Visible:Visibility.Hidden;
            field.TextChanged+=(s,e)=>update();update();return grid;
        }
        public static FrameworkElement Dot(string color,double size=7) {
            return new Ellipse{Width=size,Height=size,Fill=B(color),VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Center};
        }
        public static FrameworkElement Avatar(string name,string color,double size=40) {
            string initial=String.IsNullOrWhiteSpace(name)?"A":System.Globalization.StringInfo.GetNextTextElement(name).ToUpperInvariant();
            var text=T(initial,Math.Max(11,size*.42),Ink,true);
            text.HorizontalAlignment=HorizontalAlignment.Center;
            var mark=Box(text,Light,Math.Round(size*.28));mark.Width=mark.Height=size;
            mark.VerticalAlignment=VerticalAlignment.Center;return mark;
        }
        public static FrameworkElement Spark(){
            var art=new Canvas{Width=36,Height=36,VerticalAlignment=VerticalAlignment.Center};
            art.Children.Add(new System.Windows.Shapes.Path{Data=Geometry.Parse("M14,4 C16,15 18,18 28,20 C18,22 16,24 14,35 C12,24 10,22 0,20 C10,18 12,15 14,4 Z"),Fill=B(Accent)});
            art.Children.Add(new System.Windows.Shapes.Path{Data=Geometry.Parse("M27,0 C28,6 29,7 35,8 C29,9 28,10 27,16 C26,10 25,9 19,8 C25,7 26,6 27,0 Z"),Fill=B(Ocean)});
            return art;
        }
        public static string OutcomeColor(string outcome) {
            if(outcome=="修复"||outcome=="持续通过")return Green;
            if(outcome=="引入回归"||outcome=="原有失败")return Red;
            return Warning;
        }
        public static string StatusColor(string status) {
            if(status=="已采用"||status=="已有答复"||status=="等你验收")return Green;
            if(status=="有异议"||status=="待检查"||status=="复核未完成"||status=="等你决定"||status=="已中断")return Warning;
            if(status=="需要处理"||status=="需核对文件")return Red;
            if(status=="已放弃"||status=="已停止"||status=="已撤销"||status=="已暂停")return Muted;
            return Blue;
        }
        public static FrameworkElement Mark(double size=34) {
            var art=new Canvas{Width=32,Height=32};
            var first=new System.Windows.Shapes.Path{Data=Geometry.Parse("M 4,21 L4,6 Q4,3 7,3 L19,3 Q22,3 22,6 L22,16 Q22,19 19,19 L10,19 L4,24 Z"),Fill=B(Ocean)};
            var other=new System.Windows.Shapes.Path{Data=Geometry.Parse("M 10,13 Q10,10 13,10 L26,10 Q29,10 29,13 L29,28 L24,24 L13,24 Q10,24 10,21 Z"),Stroke=B(White),StrokeThickness=2,Fill=B(Accent),StrokeLineJoin=PenLineJoin.Round};
            var check=new System.Windows.Shapes.Path{Data=Geometry.Parse("M 15,17 L18,20 L24,14"),Stroke=B(OnAccent),StrokeThickness=1.9,StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round,StrokeLineJoin=PenLineJoin.Round};
            art.Children.Add(first);art.Children.Add(other);art.Children.Add(check);
            return new Viewbox{Child=art,Width=size,Height=size,Stretch=Stretch.Uniform,VerticalAlignment=VerticalAlignment.Center};
        }
        public static void EnabledHover(Button b,Brush hover,Brush normal) {
            b.MouseEnter+=(s,e)=>b.Background=hover;
            b.MouseLeave+=(s,e)=>b.Background=normal;
        }
        public static FrameworkElement Times(string text){return T(text,11.5,Faint);}
        public static void ToClipboard(string value) {
            try{Clipboard.SetText(value);}catch{Warn("剪贴板正在被占用，请再试一次。");}
        }
        public static TextBox Selectable(string text,double size,bool mono=false) {
            var b=Field(text,true);
            b.IsReadOnly=true;b.IsReadOnlyCaretVisible=false;b.Background=Brushes.Transparent;
            b.BorderThickness=new Thickness(0);b.Padding=new Thickness(0);b.FontSize=size;b.MinHeight=0;
            b.VerticalScrollBarVisibility=ScrollBarVisibility.Disabled;b.HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled;
            if(mono)b.FontFamily=Mono;
            b.IsTabStop=false;b.Cursor=Cursors.IBeam;
            return b;
        }
        public static TextBlock Rich(string content,int size) {
            var t=T("",size,Ink,false,true);
            t.LineHeight=Math.Round(1.78*size);
            string text=content.Replace("\r\n","\n").Trim();
            bool code=false;
            int n=0;
            foreach(string str in text.Split('\n')){
                if(str.Trim().StartsWith(new string((char)96,3))||str.Trim().StartsWith("~~~")){code=!code;continue;}
                if(n++!=0)t.Inlines.Add(new LineBreak());
                string line=str;
                bool header=!code&&Regex.IsMatch(line,@"^#{1,5}\s");
                if(header)line=Regex.Replace(line,@"^#{1,5}\s+","");
                if(!code)line=Regex.Replace(line,@"^\s*[-*]\s+","•  ");
                if(code) {t.Inlines.Add(new Run(line){FontFamily=Mono,Foreground=B(Ui.Ink),FontSize=size-1,Background=B(Ui.Surface)});continue;}
                foreach(string seg in Regex.Split(line,@"(\*\*[^*]+\*\*|\x60[^\x60]+\x60|@[\p{L}\p{N}_-]+)")){
                    if(seg.Length==0)continue;
                    var run=new Run(seg);
                    if(seg.StartsWith("**")&&seg.EndsWith("**")&&seg.Length>4){run.Text=seg.Substring(2,seg.Length-4);run.FontWeight=FontWeights.SemiBold;}
                    if(seg.StartsWith("@")){run.Foreground=B(Blue);run.FontWeight=FontWeights.SemiBold;}
                    if(seg.StartsWith("\x60")&&seg.EndsWith("\x60")&&seg.Length>=2){run.Text=" "+seg.Substring(1,seg.Length-2)+" ";run.FontFamily=Mono;run.Background=B(Ui.Light);run.Foreground=B(Ui.Ink);}
                    if(header)run.FontWeight=FontWeights.SemiBold;
                    t.Inlines.Add(run);
                }
            }
            return t;
        }
    }
    public class Sheet:Window {
        public readonly StackPanel Body,Actions;
        public readonly Grid Layout;
        public readonly TextBlock Status;
        public Sheet(Window owner,string title,double width=520,double height=550) {
            Title=title+" · PairDesk";Owner=owner;WindowStartupLocation=WindowStartupLocation.CenterOwner;
            WindowStyle=WindowStyle.None;ResizeMode=ResizeMode.NoResize;ShowInTaskbar=false;
            Width=Math.Min(width,SystemParameters.WorkArea.Width-28);Height=Math.Min(height,SystemParameters.WorkArea.Height-32);
            FontFamily=Ui.MainFont;Background=Ui.B(Ui.White);
            Layout=Ui.G("*","60,*,a,a");Content=Ui.Box(Layout,Ui.White,0,null,Ui.Edge);
            var band=Ui.G("*,a");
            band.Put(Ui.T(title,17,Ui.Ink,true).Space(22));band.Put(Ui.Icon("\uE711","关闭",Close).Space(0,0,14),1);
            band.MouseLeftButtonDown+=(s,e)=>{if(e.ButtonState==MouseButtonState.Pressed)DragMove();};
            Layout.Put(band);Layout.Put(new Border{VerticalAlignment=VerticalAlignment.Bottom,Background=Ui.B(Ui.Line),Height=1});
            Body=Ui.Col();Layout.Put(Ui.Scroll(Body.Space(23,18,22,14)),0,1);
            Status=Layout.Put(Ui.T("",12,Ui.Red,false,true).Space(23,0,23),0,2);
            Actions=Ui.Row();Actions.HorizontalAlignment=HorizontalAlignment.Right;
            Layout.Put(new Border{Child=Actions,Padding=Ui.M(14,13,20,14),BorderBrush=Ui.B(Ui.Line),BorderThickness=Ui.M(0,1)},0,3);
            PreviewKeyDown+=(s,e)=>{if(e.Key==Key.Escape)Close();};
        }
        public Button AddAction(string name,Action fn,bool main=false) {
            var b=main?Ui.Primary(name,fn):Ui.Btn(name,fn,"",Ui.Muted,Ui.Line).Padded(15,8);b.MinHeight=36;
            Actions.Children.Add(b.Space(8));return b;
        }
        public void Fail(string value){Status.Text=value;Status.Margin=Ui.M(23,5,23,10);}
        public void Field(string label,FrameworkElement element,string help=""){
            Body.Children.Add(Ui.T(label,13,Ui.Ink,true).Space(0,0,0,6));
            Body.Children.Add(element.Space(0,0,0,help.Length>0?4:14));
            if(help.Length>0)Body.Children.Add(Ui.T(help,12,Ui.Muted,false,true).Space(0,0,0,14));
        }
    }
}
