using System.ComponentModel;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using QRCoder;

namespace CodeDock;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        var app=new Application();
        var window=new MainWindow();
        if(args.Length>0) window.Loaded+=async (_,_)=>await window.AddFiles(args);
        app.Run(window);
    }
}

public partial class MainWindow : Window
{
    internal Catalog Current = new([]);
    internal Server? Sharing;
    internal string InboxPath=Path.Combine(AppContext.BaseDirectory,"码头接收");
    bool Receiving => ReceiveBox.IsChecked==true;
    bool scanning, changing, closing, allowClose;
    readonly CancellationTokenSource life = new();
    DateTime noticeUntil;
    int ticks;
    readonly DispatcherTimer timer = new() { Interval=TimeSpan.FromSeconds(1) };
    static SolidColorBrush ColorOf(string hex) => new((Color)ColorConverter.ConvertFromString(hex));

    public MainWindow()
    {
        InitializeComponent();
        Height=Math.Min(Height,SystemParameters.WorkArea.Height);
        Width=Math.Min(Width,SystemParameters.WorkArea.Width);
        Reload();
        // Leave existing shares alone if another window is already using 8787.
        try
        {
            var ports=IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners();
            int port=8787;
            while(port<8887 && ports.Any(ep=>ep.Port==port)) port++;
            PortBox.Text=port.ToString();
        }
        catch(NetworkInformationException) { }
        ShowList(Current.Root.Children!);
        timer.Tick+=Tick;
        timer.Start();
    }
    void Reload()
    {
        var previous=(Networks.SelectedItem as Link)?.IP;
        Link[] choices;
        try { choices=Link.All(); }
        catch(NetworkInformationException) { choices=[]; }
        Networks.ItemsSource=choices;
        Networks.SelectedItem=choices.FirstOrDefault(n=>n.IP.Equals(previous))??choices.FirstOrDefault();
        UpdateControls();
    }
    void RefreshNetworks(object? sender,EventArgs e) => Reload();
    void SelectedNetwork(object s,SelectionChangedEventArgs e) => UpdateControls();
    void UpdateControls()
    {
        bool ready=!changing && !closing;
        AddBar.IsEnabled=ItemsBox.IsEnabled=ready && !scanning;
        ClearButton.IsEnabled=ready && !scanning && Current.Root.Children!.Length>0;
        Setup.IsEnabled=ready;
        ReceiveBox.IsEnabled=ready;
        PickInbox.IsEnabled=ready && !(Sharing!=null && Receiving);
        PickInbox.ToolTip=PickInbox.IsEnabled?null:"请先取消勾选「接收手机文件」";
        Toggle.IsEnabled=ready && (Sharing!=null || (!scanning && (Current.Root.Files>0 || Receiving) && Networks.SelectedItem!=null));
        SavePath.Text="保存到  "+InboxPath;
        SavePath.ToolTip=InboxPath;
        ReceiveCard.Background=ColorOf(Receiving?"#EDFAF5":"#F8FAFD");
        ReceiveCard.BorderBrush=ColorOf(Receiving?"#BFE7D9":"#DFE6F1");
        ReceiveState.Foreground=ColorOf(Receiving?"#117858":"#65748E");
        ReceiveState.Text=Sharing?.Receiver?.Status ?? (Receiving?"开始共享后，手机即可发文件到电脑":"勾选后可只接收文件，无需添加电脑文件");
        DropHint.Text=Receiving?"仅接收时，这里可以留空":"也可以用下方按钮选择";
        if(Sharing==null)
        {
            Hint.Text=Networks.SelectedItem==null?"请先连接 Wi-Fi 或有线局域网":"开始共享后，这里会显示二维码";
            Toggle.ToolTip=Current.Root.Files==0 && !Receiving?"请添加文件或勾选「接收手机文件」":null;
        }
    }
    void ReceiveChanged(object sender,RoutedEventArgs e)
    {
        try
        {
            if(Sharing is { } server)
            {
                if(!Receiving && server.Receiver?.Busy==true &&
                    MessageBox.Show(this,"当前文件尚未传完。要停止接收并丢弃未完成的部分吗？","关闭接收",
                     MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)
                { ReceiveBox.IsChecked=true; return; }
                server.SetReceiver(Receiving?new Inbox(InboxPath):null);
                Notice(Receiving?"接收已开启。请在手机上刷新首页，选择文件发送。":"已停止接收。之前收到的文件仍在电脑上。");
            }
        }
        catch(Exception ex)
        {
            ReceiveBox.IsChecked=false;
            MessageBox.Show(this,"无法使用此目录，请更改接收目录。\n"+ex.Message,"码头");
        }
        finally { UpdateControls(); }
    }
    void ChooseInbox(object sender,RoutedEventArgs e)
    {
        var d=new OpenFolderDialog{Title="选择专用于接收手机文件的本地文件夹"};
        if(Directory.Exists(InboxPath))d.InitialDirectory=InboxPath;
        if(d.ShowDialog(this)!=true) return;
        try
        {
            Inbox.CheckPath(d.FolderName);
            if(string.Equals(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory),Path.TrimEndingDirectorySeparator(d.FolderName),StringComparison.OrdinalIgnoreCase))
                throw new IOException("请选择单独的接收文件夹，避免把文件写入程序目录。");
            InboxPath=d.FolderName;
            UpdateControls();
        }
        catch(Exception ex){MessageBox.Show(this,ex.Message,"接收目录不可用");}
    }
    void OpenInbox(object sender,RoutedEventArgs e)
    {
        try
        {
            Inbox.CheckPath(InboxPath);
            Directory.CreateDirectory(InboxPath);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(InboxPath){UseShellExecute=true});
        }
        catch(Exception ex){MessageBox.Show(this,ex.Message,"无法打开接收目录");}
    }
    void Notice(string message,int seconds=6)
    {
        Foot.Text=message;
        noticeUntil=DateTime.UtcNow.AddSeconds(seconds);
    }
    async void Tick(object? s,EventArgs e)
    {
        if(closing || changing) return;
        var server=Sharing;
        if(DateTime.UtcNow>noticeUntil)
            Foot.Text=server==null?"手机和电脑需连接同一局域网。仅在可信网络使用，关闭窗口即停止共享。":
                "共享中添加的文件会立即开放下载。请将二维码和访问码仅提供给可信的人。";
        if(server?.Receiver is { } inbox)
        {
            ReceiveState.Text=inbox.Status;
            ReceiveState.ToolTip=inbox.Status;
        }
        Stats.Text=server==null?"":$"下载中 {server.Transfers}     "+(server.Receiver is { } r?$"已接收 {r.Received} 个":$"访问 {server.Visits} 次");
        if(++ticks%4!=0) return;
        if(server==null)
        {
            if(Networks.SelectedItem==null && !Networks.IsDropDownOpen) Reload();
            return;
        }
        bool available;
        try { available=Link.All().Any(server.Matches); }
        catch(NetworkInformationException) { return; }
        if(!available)
        {
            await Stop();
            Notice("网络地址已变更，已停止共享。请确认网络后重新开始。",12);
        }
    }
    internal void ShowList(Entry[] items)
    {
        Current=new Catalog(items);
        if(Sharing!=null) Sharing.List=Current;
        ItemsBox.ItemsSource=items;
        Empty.Visibility=items.Length==0?Visibility.Visible:Visibility.Collapsed;
        ItemsBox.Visibility=items.Length>0?Visibility.Visible:Visibility.Collapsed;
        CountLabel.Text=items.Length.ToString();
        Summary.Text=items.Length==0?"只共享你添加的内容，原文件保留在电脑上":
            Current.Root.Files==0?"文件夹中没有可共享的文件":Current.Root.Details+"     ·     可继续拖入文件";
        UpdateControls();
    }
    async void PickFiles(object s,RoutedEventArgs e)
    {
        var d=new OpenFileDialog { Title="选择要共享的文件", Multiselect=true,CheckFileExists=true,DereferenceLinks=false };
        if(d.ShowDialog(this)==true) await AddFiles(d.FileNames);
    }
    async void PickFolder(object s,RoutedEventArgs e)
    {
        var d=new OpenFolderDialog { Title="选择文件夹（包含子文件夹）",Multiselect=true };
        if(d.ShowDialog(this)==true) await AddFiles(d.FolderNames);
    }
    void OnDrag(object s,DragEventArgs e)
    {
        e.Handled=true;
        if(!scanning && !changing && !closing && e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects=DragDropEffects.Copy;
            OverlayText.Text="松开即可添加";
            Overlay.Visibility=Visibility.Visible;
        }
        else e.Effects=DragDropEffects.None;
    }
    void OnLeave(object s,DragEventArgs e) { if(!scanning) Overlay.Visibility=Visibility.Collapsed; }
    async void OnDropFiles(object s,DragEventArgs e)
    {
        e.Handled=true;
        if(scanning || changing || closing) return;
        Overlay.Visibility=Visibility.Collapsed;
        if(e.Data.GetData(DataFormats.FileDrop) is string[] files) await AddFiles(files);
    }
    internal async Task AddFiles(string[] paths)
    {
        if(scanning || closing) return;
        scanning=true; UpdateControls();
        Overlay.Visibility=Visibility.Visible;
        OverlayText.Text="正在整理文件…";
        try
        {
            var initial=Current.Root.Children!;
            var result=await Task.Run(()=>Catalog.Scan(paths,initial,life.Token));
            if(closing) return;
            ShowList([..initial,..result.Entries]);
            if(result.Skipped>0) Notice($"已跳过 {result.Skipped} 项隐藏、链接、非本地或不可读取的内容。",12);
            else if(result.Entries.Length==0) Notice("这些文件已经在共享清单中。");
            else if(Sharing!=null) Notice("已更新清单，请在手机上点「刷新」。");
        }
        catch(OperationCanceledException) { }
        catch(Exception ex) { Notice("添加失败，"+ex.Message,14); }
        finally { scanning=false; Overlay.Visibility=Visibility.Collapsed; UpdateControls(); }
    }
    void Remove(object sender,RoutedEventArgs e)
    {
        if((sender as Button)?.DataContext is Entry entry)
        {
            ShowList(Current.Root.Children!.Where(x=>x.Id!=entry.Id).ToArray());
            Notice("已从共享清单移除，原文件未删除。");
        }
    }
    void Clear(object sender,RoutedEventArgs e)
    {
        ShowList([]);
        Notice("已清空清单，原文件未删除。");
    }

    internal static byte[] Png(string text)
    {
        using var data=QRCodeGenerator.GenerateQrCode(text,QRCodeGenerator.ECCLevel.M);
        using var code=new PngByteQRCode(data);
        return code.GetGraphic(12);
    }
    internal void ShowServer(Server? server)
    {
        bool on=server!=null;
        if(server!=null)
        {
            var image=new BitmapImage();
            using var stream=new MemoryStream(Png(server.Direct));
            image.BeginInit(); image.CacheOption=BitmapCacheOption.OnLoad; image.StreamSource=stream; image.EndInit();
            image.Freeze();
            QR.Source=image;
            Url.Text=server.Address;
            Pin.Text=server.Code[..3]+" "+server.Code[3..];
            Hint.Text="扫码直达，或在浏览器输入下方网址和访问码";
            Hint.FontSize=12;
            PortBox.Text=server.Port.ToString();
        }
        else
        {
            QR.Source=null;
            Url.Text=Pin.Text=Stats.Text="";
            Hint.FontSize=13;
        }
        Sharing=server;
        Setup.Visibility=Placeholder.Visibility=on?Visibility.Collapsed:Visibility.Visible;
        Active.Visibility=on?Visibility.Visible:Visibility.Collapsed;
        StatusBg.Background=ColorOf(on?"#DFF6EC":"#EFF2F7");
        StatusDot.Fill=ColorOf(on?"#159B72":"#8694A9");
        Status.Foreground=ColorOf(on?"#117858":"#65748E");
        Status.Text=on?"共享中":"未开启";
        Toggle.Content=on?"停止共享":"开始共享";
        Toggle.Background=ColorOf(on?"#FEECED":"#245BE6");
        Toggle.Foreground=ColorOf(on?"#BC3545":"#FFFFFF");
        UpdateControls();
    }
    async void ToggleShare(object s,RoutedEventArgs e)
    {
        if(changing || closing) return;
        if(Sharing!=null)
        {
            if((Sharing.Transfers>0 || Sharing.Receiver?.Busy==true) && MessageBox.Show(this,"还有文件正在传输。现在停止会中断传输，确定停止吗？","停止共享",
                MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes) return;
            await Stop();
            Notice("共享已停止，原二维码、链接和访问码均已失效。");
            return;
        }
        if(Networks.SelectedItem is not Link link) { Reload(); return; }
        if(!int.TryParse(PortBox.Text,out int port)||port<1024||port>65535)
        { Notice("请填写 1024 到 65535 之间的端口号。"); PortBox.Focus(); PortBox.SelectAll(); return; }
        changing=true; UpdateControls();
        Server? server=null;
        try
        {
            server=new Server(link,port,Current);
            if(Receiving) server.SetReceiver(new Inbox(InboxPath));
            await server.Start();
            ShowServer(server);
            Notice("已开始共享。保持窗口开启，可最小化到任务栏。");
        }
        catch(Exception ex)
        {
            if(server!=null) await server.DisposeAsync();
            ShowServer(null);
            Reload();
            string why=ex.GetBaseException() is SocketException ? "端口被占用或网络已断开，请检查网络或更换端口。":(Receiving?"请检查接收目录或更换目录。\n":"")+ex.GetBaseException().Message;
            MessageBox.Show(this,why,"启动失败",MessageBoxButton.OK,MessageBoxImage.Warning);
        }
        finally { changing=false; UpdateControls(); if(closing) Close(); }
    }
    internal async Task Stop()
    {
        if(Sharing is not { } server) return;
        changing=true;
        ReceiveBox.IsChecked=false;
        ShowServer(null);
        try { await server.DisposeAsync(); }
        finally { changing=false; Reload(); if(closing) Close(); }
    }
    void CopyLink(object s,RoutedEventArgs e)
    {
        if(Sharing==null) return;
        try { Clipboard.SetText(Sharing.Direct); Notice("已复制直达链接。持有链接的人可使用已开启的传输功能。"); }
        catch { Notice("剪贴板正忙，请重试。"); }
    }
    void OnClose(object? s,CancelEventArgs e)
    {
        if(allowClose) return;
        closing=true;
        timer.Stop();
        life.Cancel();
        if(changing) { e.Cancel=true; return; }
        if(Sharing==null) { allowClose=true; return; }
        e.Cancel=true;
        Dispatcher.BeginInvoke(new Action(async ()=>await Stop()));
    }
    void ShowHelp(object s,RoutedEventArgs e)
    {
        var panel=new StackPanel { Margin=new Thickness(24,19,24,22) };
        void Part(string title,string details)
        {
            panel.Children.Add(new TextBlock{Text=title,FontSize=16,FontWeight=FontWeights.Bold, Margin=new Thickness(0,6,0,5)});
            panel.Children.Add(new TextBlock{Text=details,TextWrapping=TextWrapping.Wrap, LineHeight=23,Foreground=ColorOf("#516382"),Margin=new Thickness(0,0,0,12)});
        }
        Part("怎么连接手机？","添加文件或勾选「接收手机文件」，点「开始共享」。手机连到同一 Wi-Fi，用相机扫码，或在浏览器输入完整的 http:// 网址，再填 6 位访问码。建议使用系统浏览器。");
        Part("怎么发到电脑？","勾选「接收手机文件」后，手机刷新首页，点「选择文件」，再点「发送」。传输时请保持页面打开。同名文件自动编号。点「打开文件夹」查看。更换目录前请先关闭接收。");
        Part("手机打不开网址？","选择实际联网的 WLAN 或以太网地址。请确认手机和电脑在同一网段，避开隔离设备的访客网络，并检查代理或 VPN 是否影响本地连接。");
        Part("Windows 防火墙","仅在可信网络上允许「码头」接收入站连接。可在“高级安全 Windows Defender 防火墙”中检查本程序的入站规则，限于所选 TCP 端口、当前网络配置和本地子网。无需关闭防火墙。");
        Part("共享范围","仅在可信局域网使用，HTTP 未加密。持有链接的人可使用已开启的传输功能。请勿打开来源不明的文件。收到的文件不会自动加入共享清单。停止共享后接收开关会关闭。");
        var actions=new DockPanel { Margin=new Thickness(0,6,0,0), LastChildFill=false };
        var style=(Style)FindResource(typeof(Button));
        var firewall=new Button{Content="打开防火墙设置",Style=style};
        firewall.Click+=(_,_)=>{
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                Path.Combine(Environment.SystemDirectory,"control.exe"),"/name Microsoft.WindowsFirewall"){UseShellExecute=true}); }
            catch { MessageBox.Show("请在控制面板中打开 Windows Defender 防火墙。","码头"); }
        };
        var credits=new Button{Content="开源许可",Style=(Style)FindResource("Plain"),Margin=new Thickness(6,0,0,0)};
        credits.Click+=(_,_)=>MessageBox.Show(Mobile.Resource("QRCoder.LICENSE.txt"),"码头  ·  QRCoder 1.10.0");
        var close=new Button{Content="知道了",Style=style,IsCancel=true,Width=88};
        DockPanel.SetDock(close,Dock.Right);
        actions.Children.Add(firewall); actions.Children.Add(credits); actions.Children.Add(close);
        panel.Children.Add(actions);
        var dlg=new Window{Owner=this,Title="码头  ·  连接帮助",WindowStartupLocation=WindowStartupLocation.CenterOwner,
            Width=496,SizeToContent=SizeToContent.Height,MaxHeight=SystemParameters.WorkArea.Height-24,ResizeMode=ResizeMode.NoResize,
            FontFamily=FontFamily,FontSize=14,Foreground=Foreground,Content=new ScrollViewer{Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto}};
        dlg.ShowDialog();
    }
}
