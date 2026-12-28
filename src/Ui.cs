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
    public static class Ui {
        public const string Ink="#1C2A42", Muted="#6B7A93",Faint="#8B99AE", Accent="#4268DE", Blue="#315BCF",Light="#EBF1FF", Line="#E3E8F1",Surface="#F6F8FC",White="#FFFFFF",Nav="#18243D",Green="#14836D",Red="#BA4052";
        public static readonly FontFamily MainFont=new FontFamily("Microsoft YaHei UI, Segoe UI"), Mono=new FontFamily("Consolas, Microsoft YaHei UI");
        static Dictionary<string,Brush> cache=new Dictionary<string,Brush>();
        static Dictionary<string,string[]> colors=new Dictionary<string,string[]> {
          {"blue",new[]{"#DDE9FF","#3867DA"}},{"clay",new[]{"#FCE7D9","#D27047"}},{"teal",new[]{"#CDF2EB","#168678"}},
          {"purple",new[]{"#EDE4FF","#7957C6"}},{"rose",new[]{"#FDE2EC","#C24F82"}},{"gold",new[]{"#FFEDCA","#B07820"}},
          {"sky",new[]{"#D7EFFF","#2878B3"}},{"leaf",new[]{"#DBF0D6","#457C41"}},{"user",new[]{"#D7F2E7","#2D856D"}}
        };
        public static void Resources() {
            using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("PairDesk.Theme")){
                Application.Current.Resources.MergedDictionaries.Add((ResourceDictionary)XamlReader.Load(stream));
            }
        }
        public static Brush B(string hex) {
            if(String.IsNullOrEmpty(hex))return Brushes.Transparent;
            if(!cache.ContainsKey(hex)) {var b=(SolidColorBrush)new BrushConverter().ConvertFromString(hex);b.Freeze();cache.Add(hex,b);}
            return cache[hex];
        }
        public static string Tone(string name,bool dark=false) {
            string[] pair;return colors.TryGetValue(name??"",out pair)?pair[dark?1:0]:colors["blue"][dark?1:0];
        }
        public static Thickness M(double l=0,double t=0,double r=0,double b=0){return new Thickness(l,t,r,b);}
        public static TextBlock T(string value,double size=14,string color=Ink,bool strong=false,bool wrap=false){
            return new TextBlock{Text=value??"",FontSize=size,Foreground=B(color),FontFamily=MainFont,FontWeight=strong?FontWeights.SemiBold:FontWeights.Normal,
                VerticalAlignment=VerticalAlignment.Center,TextWrapping=wrap?TextWrapping.Wrap:TextWrapping.NoWrap,TextTrimming=wrap?TextTrimming.None:TextTrimming.CharacterEllipsis,
                LineHeight=wrap?Math.Ceiling(size*1.62):Double.NaN};
        }
        public static TextBlock Glyph(string value,double size=16,string color=Muted){
            if(value=="\uE8B7")value="\uE8DA";
            return new TextBlock{Text=value,FontFamily=new FontFamily("Segoe MDL2 Assets"),FontSize=size,Foreground=B(color),VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Center};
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
            var b=new Button{Content=content,Foreground=B(fg),Background=B(bg),BorderBrush=B(border),MinHeight=31};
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
            string dark=Tone(color,true),light=Tone(color);
            var c=new Canvas{Width=48,Height=48};
            Action<FrameworkElement,double,double> add=(el,x,y)=>{Canvas.SetLeft(el,x);Canvas.SetTop(el,y);c.Children.Add(el);};
            Func<double,double,double,string,Border> rect=(w,h,r,fill)=>new Border{Width=w,Height=h,Background=B(fill),CornerRadius=new CornerRadius(r)};
            add(rect(48,48,15,light),0,0);
            if(name=="Codex") {
                add(rect(3,9,2,dark),22.5,8);add(rect(6,6,3,dark),21,5.5);
                add(rect(38,11,4,"#6992EC"),5,20);add(rect(32,25,10,dark),8,13);
                add(rect(24,15,6,White),12,17);add(rect(3.7,7,2,dark),17,21);add(rect(3.7,7,2,dark),27.5,21);
                add(rect(6,1.8,1,"#B0D2FF"),21,34);
            }else if(name=="Claude"){
                add(rect(26,20,2,dark),11,13);add(rect(39,7,1,dark),4.5,20);
                for(int i=0;i<4;i++)add(rect(4,7,1,dark),12+i*6.8,30);
                add(rect(3,6,1,"#4D2E24"),16,19);add(rect(3,6,1,"#4D2E24"),29,19);
            }else if(name=="DeepSeek"){
                var p=new System.Windows.Shapes.Path{Data=Geometry.Parse("M6,18 C14,13 24,15 30,24 C32,20 33,17 33,13 C37,14 39,17 39,20 L44,19 C42,26 39,28 35,28 C29,41 12,36 8,25 L4,25 L9,22 Z"),Fill=B(dark)};
                add(p,0,0);add(rect(3.5,3.5,2,White),14,20);
                add(rect(3,5,2,dark),19,8);add(rect(3,6,2,dark),24,6);
            }else if(color=="user"){
                add(rect(31,13,6,"#418F7B"),8.5,34);add(rect(10,10,4,"#E0A178"),19,28);
                add(rect(27,25,11,"#FFD6AF"),10.5,9);add(new System.Windows.Shapes.Path{Data=Geometry.Parse("M10,22 C6,12 12,7 16,7 C26,0 41,8 37,22 L33,15 C26,17 20,14 18,12 C16,18 10,17 10,22"),Fill=B("#284C50")},0,0);
                add(rect(3,4,2,"#28434C"),16,20);add(rect(3,4,2,"#28434C"),29,20);
                add(new System.Windows.Shapes.Path{Data=Geometry.Parse("M21,27 Q24,30 27,27"),Stroke=B("#B05D44"),StrokeThickness=1.6},0,0);
            }else{
                string init=String.IsNullOrWhiteSpace(name)?"AI":System.Globalization.StringInfo.GetNextTextElement(name).ToUpperInvariant();
                var t=T(init,22,dark,true);t.TextAlignment=TextAlignment.Center;t.Width=48;add(t,0,8);
            }
            return new Viewbox{Child=c,Width=size,Height=size,Stretch=Stretch.Uniform,VerticalAlignment=VerticalAlignment.Center};
        }
        public static FrameworkElement Mark(double size=34) {
            var image=new Image{Width=size,Height=size,Stretch=Stretch.Uniform};
            try{var icon=System.Drawing.Icon.ExtractAssociatedIcon(Assembly.GetExecutingAssembly().Location);
                using(icon){image.Source=Imaging.CreateBitmapSourceFromHIcon(icon.Handle,Int32Rect.Empty,BitmapSizeOptions.FromEmptyOptions());}
                RenderOptions.SetBitmapScalingMode(image,BitmapScalingMode.HighQuality);
            }catch{return Avatar("P","blue",size);}
            return image;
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
                if(code) {t.Inlines.Add(new Run(line){FontFamily=Mono,Foreground=B("#335789"),FontSize=size-1,Background=B("#F0F4F9")});continue;}
                foreach(string seg in Regex.Split(line,@"(\*\*[^*]+\*\*|\x60[^\x60]+\x60|@[\p{L}\p{N}_-]+)")){
                    if(seg.Length==0)continue;
                    var run=new Run(seg);
                    if(seg.StartsWith("**")&&seg.EndsWith("**")&&seg.Length>4){run.Text=seg.Substring(2,seg.Length-4);run.FontWeight=FontWeights.SemiBold;}
                    if(seg.StartsWith("@")){run.Foreground=B(Blue);run.FontWeight=FontWeights.SemiBold;}
                    if(seg.StartsWith("\x60")&&seg.EndsWith("\x60")&&seg.Length>=2){run.Text=" "+seg.Substring(1,seg.Length-2)+" ";run.FontFamily=Mono;run.Background=B("#EEF3FB");run.Foreground=B("#355681");}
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
            Layout=Ui.G("*","60,*,a,a");Content=Ui.Box(Layout,Ui.White,0,null,"#C9D4E6");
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
            var b=main?Ui.Primary(name,fn):Ui.Btn(name,fn,"",Ui.Muted,Ui.Line).Padded(15,8);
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
