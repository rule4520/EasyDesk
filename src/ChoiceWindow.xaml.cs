using System.Windows;
using System.Windows.Automation;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace EasyDesk;

internal enum CloseChoice { Ask, Tray, Exit }

public partial class ChoiceWindow : Window
{
    internal bool PickedFirst {get;private set;}
    internal ChoiceWindow(bool closing=false,bool cafe=false)
    {
        InitializeComponent();
        using var data=typeof(ChoiceWindow).Assembly.GetManifestResourceStream("EasyDesk.app.ico")!;
        using var icon=new System.Drawing.Icon(data,64,64);
        Icon=Brand.Source=Imaging.CreateBitmapSourceFromHIcon(icon.Handle,Int32Rect.Empty,BitmapSizeOptions.FromWidthAndHeight(64,64));
        if(!closing)return;
        Title="轻连远程 · 关闭窗口";
        ShowInTaskbar=false;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        Heading.Text="如何关闭轻连？";
        Hint.Text=cafe?"收起后授权仍有效。离开网吧前，请退出程序或用手机撤销授权。":
            "选择收起后轻连会继续运行，双击系统托盘图标可重新打开。";
        FirstTitle.Text="收起到托盘";
        FirstBody.Text=cafe?"隐藏窗口，保留本次网吧授权。":"隐藏主窗口和远程桌面，保持在线。";
        FirstIcon.Text="\uE74A";
        SecondTitle.Text="关闭程序";
        SecondBody.Text=cafe?"结束本次网吧授权，关闭所有远程桌面并退出。":"断开当前连接并退出，已保存的登录和开机设置不变。";
        SecondIcon.Text="\uE7E8";
        SecondIcon.Foreground=Brushes.Firebrick;
        SecondBadge.Background=new SolidColorBrush(Color.FromRgb(255,235,237));
        AutomationProperties.SetName(First,FirstTitle.Text);
        AutomationProperties.SetName(Second,SecondTitle.Text);
        Remember.Content="记住我的选择";
        Remember.IsChecked=false;
        Foot.Text="仅记住当前模式的关闭方式。右键托盘图标可恢复每次询问。";
    }
    private void PickFirst(object sender,RoutedEventArgs e){PickedFirst=true;DialogResult=true;}
    private void PickSecond(object sender,RoutedEventArgs e){PickedFirst=false;DialogResult=true;}
}
