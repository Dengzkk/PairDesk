using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Media;

namespace PairDesk {
    public static partial class Ui {
        public const string Paper="Paper",Warm="Warm",Violet="Violet",Shade="Shade",Ocean="Ocean";
        static bool dark;
        static ResourceDictionary styles;
        // Keys describe roles. Two roles can share a shade today without aliasing their
        // brushes, including the inverse text on buttons and the document background.
        static readonly Dictionary<string,string[]> Palette=new Dictionary<string,string[]>{
            {White,new[]{"#F9FAFE","#111A2E"}},
            {Ink,new[]{"#162748","#EAF0FF"}},
            {Muted,new[]{"#4D607D","#B3C3E1"}},
            {Faint,new[]{"#52637A","#AFC1DF"}},
            {Surface,new[]{"#EEF2FC","#1B2A43"}},
            {Nav,new[]{"#E8EEFC","#0C1426"}},
            {Light,new[]{"#D5E1FF","#263C68"}},
            {Line,new[]{"#D9E1F1","#2E405E"}},
            {Accent,new[]{"#4054D6","#99B1FF"}},
            {OnAccent,new[]{"#FFFFFF","#0D204F"}},
            {Blue,new[]{"#304FB7","#AAC3FF"}},
            {Green,new[]{"#067254","#56DCB3"}},
            {Red,new[]{"#B33446","#FF869C"}},
            {Warning,new[]{"#955000","#FFC066"}},
            {Removed,new[]{"#FCE8EC","#422635"}},
            {Added,new[]{"#E0F7ED","#133E39"}},
            {Focus,new[]{"#526FE4","#9BB6FF"}},
            {Edge,new[]{"#BAC9E4","#546C93"}},
            {Paper,new[]{"#FFFFFF","#192640"}},
            {Warm,new[]{"#FFF2D8","#432F1E"}},
            {Violet,new[]{"#6743B4","#C8A7FF"}},
            {Shade,new[]{"#E4EBFF","#253B68"}},
            {Ocean,new[]{"#008675","#54E3C4"}},
            {"Hover",new[]{"#124459C8","#2079A8FF"}},
            {"Pressed",new[]{"#264459C8","#336995F1"}},
            {"Thumb",new[]{"#887D8EAF","#8898ACD4"}},
            {"Selection",new[]{"#8AAFFF","#5272B2"}},
        };
        static Color PaletteColor(string role){
            if(SystemParameters.HighContrast){
                if(role==Accent||role=="Selection")return SystemColors.HighlightColor;
                if(role==OnAccent)return SystemColors.HighlightTextColor;
                if(role==White||role==Warm||role==Paper||role==Shade||role==Surface||role==Nav||role==Added||role==Removed||role==Light)return SystemColors.WindowColor;
                if(role=="Hover"||role=="Pressed")return Colors.Transparent;
                return SystemColors.WindowTextColor;
            }
            string[] pair;
            if(!Palette.TryGetValue(role,out pair))throw new InvalidOperationException("未知的界面颜色 "+role);
            return (Color)ColorConverter.ConvertFromString(pair[dark?1:0]);
        }
        static Brush TextBrush(string role){return B(role==White?OnAccent:role);}
        static void LoadStyles(){
            PublishResources();
            using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("PairDesk.Theme"))
                styles=(ResourceDictionary)XamlReader.Load(stream);
            Application.Current.Resources.MergedDictionaries.Add(styles);
            SystemParameters.StaticPropertyChanged+=(s,e)=>{
                if(e.PropertyName=="HighContrast")Repaint();
            };
        }
        static void PublishResources(){
            // WPF freezes shared resources when sealing a template. XAML receives
            // immutable snapshots. Code-created controls keep separate live brushes.
            foreach(var key in Palette.Keys){
                var brush=new SolidColorBrush(PaletteColor(key));brush.Freeze();
                Application.Current.Resources["PairDesk."+key]=brush;
            }
        }
        static void Repaint(){
            foreach(var pair in cache)((SolidColorBrush)pair.Value).Color=PaletteColor(pair.Key);
            PublishResources();
        }
        public static void SetAppearance(bool night){
            if(night==dark)return;
            dark=night;Repaint();
        }
    }
}
