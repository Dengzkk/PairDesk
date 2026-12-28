using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shell;
using System.Threading;
using System.Reflection;
using System.Threading.Tasks;

[assembly: AssemblyTitle("PairDesk")]
[assembly: AssemblyDescription("Windows desktop team conversations and reviewed changes")]
[assembly: AssemblyVersion("0.3.0.0")]
[assembly: AssemblyCompany("PairDesk")]
namespace PairDesk {
    public static class Program {
        [STAThread]
        public static void Main(string[] args) {
            using(var single=new Mutex(false,@"Local\PairDesk-"+Util.Digest(AppDomain.CurrentDomain.BaseDirectory.ToLowerInvariant()).Substring(0,24))) {
                bool acquired=false;
                try{acquired=single.WaitOne(0);}catch(AbandonedMutexException){acquired=true;}
                if(!acquired) {Ui.Warn("PairDesk 已经打开。请在任务栏中切换到当前窗口。");return;}
                try{
                    System.Net.ServicePointManager.SecurityProtocol=System.Net.SecurityProtocolType.Tls12;
                    var app=new Application{ShutdownMode=ShutdownMode.OnMainWindowClose};
                    Ui.Resources();
                    app.DispatcherUnhandledException+=(s,e)=>{e.Handled=true;Ui.Warn(Util.Message(e.Exception));};
                    string data=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"LocalData");
                    var ctl=new Controller(data);
                    var main=new MainWindow(ctl);
                    app.MainWindow=main;
                    string preferred=args.Length>0?args[0]:ctl.Settings.Workspace;
                    if(!Directory.Exists(preferred)) {
                        preferred=Path.Combine(data,"ChatOnly");
                        Directory.CreateDirectory(preferred);
                    }
                    main.Loaded+=async (s,e)=>await main.Start(preferred);
                    app.Run(main);
                }catch(Exception ex){ Ui.Warn(Util.Message(ex)); }
                finally{single.ReleaseMutex();}
            }
        }
    }
}
