using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using EasyDesk;

internal static partial class Program
{
    static void CheckWindowActions()
    {
        Application.Current.ShutdownMode=ShutdownMode.OnExplicitShutdown;
        var dir=Path.Combine(PathRoot,"shell");
        int prompts=0;
        bool pickFirst=true,remember=false,cancel=false;
        EventManager.RegisterClassHandler(typeof(ChoiceWindow), FrameworkElement.LoadedEvent,
             new RoutedEventHandler((sender,e)=>{
                if(!ReferenceEquals(sender,e.OriginalSource))return;
                var dialog=(ChoiceWindow)sender;
                dialog.Opacity=0;dialog.ShowInTaskbar=false;
                ++prompts;
                dialog.Dispatcher.BeginInvoke(new Action(()=>{
                    if(cancel){dialog.Close();return;}
                    dialog.Remember.IsChecked=remember;
                    Click(pickFirst?dialog.First:dialog.Second);
                }));
             }));
        var choice=new ChoiceWindow(){ShowInTaskbar=false,Opacity=0};
        Check(choice.Remember.Visibility==Visibility.Visible&&choice.Remember.IsChecked==true,
            "startup defaults to remember");
        Check(new ChoiceWindow(true).Remember.IsChecked==false,"close default unchanged");
        Check(choice.ShowDialog()==true&&choice.PickedFirst,"startup chooses public mode");
        pickFirst=false;
        var personal=new ChoiceWindow(){ShowInTaskbar=false,Opacity=0};
        Check(personal.ShowDialog()==true&&!personal.PickedFirst,"startup chooses safe computer");
        var modes=new LaunchOptions(dir);
        bool ProbePrivate(){throw new Exception("should not read private credentials");}
        Check(modes.Read()==LaunchMode.Ask,"new Windows user has no selection");
        int count=prompts;
        remember=true;pickFirst=true;
        Check(modes.Choose(false,()=>false,out bool auto)==LaunchMode.Cafe&&!auto&&prompts==count+1,"remember public selection");
        Check(new LaunchOptions(dir).Choose(false,ProbePrivate,out auto)==LaunchMode.Cafe&&!auto&&prompts==count+1,
            "public relaunch skips both prompt and private login");
        cancel=true;
        Check(modes.Choose(true,ProbePrivate,out auto)==null&&modes.Read()==LaunchMode.Cafe,
            "cancel preserves saved selection");
        cancel=false;pickFirst=false;
        Check(modes.Choose(true,ProbePrivate,out auto)==LaunchMode.Personal&&modes.Read()==LaunchMode.Personal,
            "Shift override stores new selection");
        count=prompts;
        Check(new LaunchOptions(dir).Choose(false,()=>false,out auto)==LaunchMode.Personal&&!auto&&prompts==count,
            "safe relaunch skips prompt");
        Check(modes.Choose(false,()=>true,out auto)==LaunchMode.Personal&&auto&&prompts==count,
            "authorized Windows logon preserved");
        remember=false;pickFirst=true;
        Check(modes.Choose(true,ProbePrivate,out auto)==LaunchMode.Cafe&&modes.Read()==LaunchMode.Ask,
            "unchecking restores asking on manual launch");
        count=prompts;
        Check(modes.Choose(false,()=>false,out auto)==LaunchMode.Cafe&&prompts==count+1,
            "ask again when not remembered");
        File.WriteAllText(Path.Combine(dir,"launch-mode.txt"),"invalid");
        Check(modes.Read()==LaunchMode.Ask,"unknown setting safely re-prompts");
        prompts=0;
        Window MakeWindow()=>new Window{Width=350,Height=310,Left=-3000,Top=-3000,ShowInTaskbar=false,ShowActivated=false,Opacity=0};
        foreach(bool cafe in new[]{true,false})
        {
            pickFirst=true;remember=true;
            var w=MakeWindow();w.Show();
            bool exited=false;
            modes.Save(cafe?LaunchMode.Cafe:LaunchMode.Personal);
            using var icon=new System.Windows.Forms.NotifyIcon();
            using var actions=new WindowActions(w,cafe,icon,optionsFolder:dir);
            w.Closing+=(_,e)=>e.Cancel=!actions.ShouldExit();
            w.Closed+=(_,_)=>exited=true;
            int before=prompts;
            w.Close();PumpUntil(()=>!w.IsVisible);
            Check(!exited&&prompts==before+1,"X prompts once and folds into tray");
            actions.Restore();Check(w.IsVisible,"restore from tray");
            w.Close();PumpUntil(()=>!w.IsVisible);
            Check(!exited&&prompts==before+1,"remember tray without another question");
            actions.Restore();
            var reset=icon.ContextMenuStrip!.Items.Cast<System.Windows.Forms.ToolStripItem>()
                .Single(item=>item.Text=="下次启动重新选择环境");
            reset.PerformClick();
            Check(modes.Read()==LaunchMode.Ask&&new CloseOptions(dir,cafe).Read()==CloseChoice.Tray,
                "tray resets only launch mode");
            var pref=new CloseOptions(dir,cafe);pref.Save(CloseChoice.Ask);
            pickFirst=false;
            w.Close();PumpUntil(()=>exited);
            Check(pref.Read()==CloseChoice.Exit&&prompts==before+2,"reset then remember exit");
            var w2=MakeWindow();w2.Show();
            using var other=new WindowActions(w2,cafe,optionsFolder:dir);
            bool terminated=false;
            w2.Closing+=(_,e)=>e.Cancel=!other.ShouldExit();
            w2.Closed+=(_,_)=>terminated=true;
            w2.Close();
            Check(terminated&&prompts==before+2,"remember exit on relaunch");
        }
    }
}
