using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Media;

namespace PairDesk {
    public static partial class Ui {
        static bool dark;
        static ResourceDictionary styles;
        // Keys describe roles. Two roles can share a shade today without aliasing their
        // brushes, including the inverse text on buttons and the document background.
        static readonly Dictionary<string,string[]> Palette=new Dictionary<string,string[]>{
            {White,new[]{"#FFFFFF","#151515"}},{Ink,new[]{"#171717","#F5F5F5"}},
            {Muted,new[]{"#626262","#B8B8B8"}},{Faint,new[]{"#707070","#A8A8A8"}},
            {Surface,new[]{"#F7F7F7","#1C1C1C"}},{Nav,new[]{"#F7F7F7","#1C1C1C"}},
            {Light,new[]{"#EAEAEA","#343434"}},{Line,new[]{"#E5E5E5","#393939"}},
            {Accent,new[]{"#171717","#F5F5F5"}},{OnAccent,new[]{"#FFFFFF","#171717"}},
            {Blue,new[]{"#242424","#EEEEEE"}},{Green,new[]{"#262626","#E6E6E6"}},
            {Red,new[]{"#252525","#F1F1F1"}},{Warning,new[]{"#404040","#D4D4D4"}},
            {Removed,new[]{"#E8E8E8","#393939"}},{Added,new[]{"#F3F3F3","#292929"}},
            {Focus,new[]{"#202020","#EDEDED"}},{Edge,new[]{"#CDCDCD","#505050"}},
            {"Hover",new[]{"#0F000000","#12FFFFFF"}},{"Pressed",new[]{"#1F000000","#24FFFFFF"}},
            {"Thumb",new[]{"#88909090","#889E9E9E"}},{"Selection",new[]{"#969696","#999999"}}
        };
        static Color PaletteColor(string role){
            if(SystemParameters.HighContrast){
                if(role==Accent||role=="Selection")return SystemColors.HighlightColor;
                if(role==OnAccent)return SystemColors.HighlightTextColor;
                if(role==White||role==Surface||role==Nav||role==Added||role==Removed||role==Light)return SystemColors.WindowColor;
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
