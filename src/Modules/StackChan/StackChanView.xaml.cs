using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace SanaToys.StackChan;

public partial class StackChanView : UserControl
{
    private readonly BleClient ble = new();
    private readonly ObservableCollection<Robot> robots = [];
    private readonly DispatcherTimer scanTimer = new() { Interval = TimeSpan.FromSeconds(12) };
    private bool busy, scanning;
    private int face;
    public StackChanView()
    {
        InitializeComponent(); Devices.ItemsSource=robots;
        ble.Discovered += robot => Dispatcher.BeginInvoke(() => {
            if (!scanning) return;
            var existing=robots.FirstOrDefault(r=>r.Address==robot.Address);
            if (existing == null) { robots.Add(robot); if (Devices.SelectedItem == null) Devices.SelectedIndex=0; }
            ScanHint.Text=$"{robots.Count}대 발견 · 기기를 선택하세요";
        });
        ble.State += message => Dispatcher.BeginInvoke(() => { Status.Text=message; Log(message); Refresh(); });
        scanTimer.Tick += (_,_) => EndScan();
        for (int i=0;i<Protocol.Faces.Length;i++) {
            var index=i;
            var button=new Button { Content=Protocol.Faces[i], Margin=new Thickness(0,0,8,8), Padding=new Thickness(12,8,12,8) };
            button.Click += (_,_) => { face=index; Preview(); }; FaceButtons.Children.Add(button);
        }
        Preview();
        Log("기기에서 DANCE 앱을 열어 주세요. 휴대폰 연결은 먼저 해제하세요.");
    }

    private void Refresh()
    {
        ScanButton.IsEnabled=!busy && !ble.Connected;
        ConnectButton.IsEnabled=!busy && Devices.SelectedItem is Robot && !ble.Connected;
        DisconnectButton.IsEnabled=!busy && ble.Connected;
        MoveButton.IsEnabled=CenterButton.IsEnabled=!busy && ble.Has(1);
        FaceApply.IsEnabled=!busy && ble.Has(2);
        RgbApply.IsEnabled=RgbOff.IsEnabled=!busy && ble.Has(4);
        Devices.IsEnabled=!busy && !ble.Connected;
    }
    private void Log(string message)
    {
        LogBox.AppendText($"{DateTime.Now:HH:mm:ss}  {message}\n");
        if (LogBox.Text.Length>16000) LogBox.Text=LogBox.Text[^12000..];
        LogBox.ScrollToEnd();
    }
    private async Task Run(Func<Task> action)
    {
        if (busy) return; busy=true; Refresh();
        try { await action(); }
        catch (Exception e) { Log(e.Message); if (!ble.Connected) Status.Text="연결 안 됨"; }
        finally { busy=false; Refresh(); }
    }
    private async void ScanClick(object sender,RoutedEventArgs e)
    {
        if (scanning) { EndScan(); return; }
        await Run(async () => { robots.Clear(); scanning=true; await ble.StartScan(); ScanButton.Content="검색 중지"; ScanHint.Text="주변 StackChan 검색 중… (12초)"; scanTimer.Start(); Log("Bluetooth 검색 시작"); });
        if (scanTimer.IsEnabled==false) scanning=false;
    }
    private void EndScan()
    {
        scanTimer.Stop(); scanning=false; ble.StopScan(); ScanButton.Content="Bluetooth 기기 검색";
        ScanHint.Text=robots.Count==0 ? "기기가 없습니다. DANCE 모드와 Bluetooth를 확인해 주세요." : $"{robots.Count}대 발견 · 기기를 선택하세요";
        Refresh();
    }
    private void DeviceSelected(object sender,SelectionChangedEventArgs e) { if (ConnectButton != null) Refresh(); }
    private async void ConnectClick(object sender,RoutedEventArgs e)
    {
        if (Devices.SelectedItem is not Robot robot) return;
        EndScan(); await Run(async()=> { Status.Text="연결 중…"; Log($"{robot.Name} 연결 시도"); await ble.Connect(robot); Log("준비 완료 · 제어 버튼을 사용할 수 있습니다."); });
    }
    private async void DisconnectClick(object sender,RoutedEventArgs e) => await Run(ble.Disconnect);
    private async Task Send(int channel,string json,string label) { await ble.Send(channel,json); Log($"{label} · 전송 완료 (기기 동작은 직접 확인)"); }
    private async void MoveClick(object sender,RoutedEventArgs e) => await Run(()=>Send(1,Protocol.Motion((int)Yaw.Value,(int)Pitch.Value,(int)Speed.Value),$"머리 각도 {Yaw.Value:0}° / {Pitch.Value:0}°"));
    private async void CenterClick(object sender,RoutedEventArgs e) => await Run(async()=> { Yaw.Value=0; Pitch.Value=45; await Send(1,Protocol.Motion(0,45,(int)Speed.Value),"중앙 위치"); });
    private async void FaceClick(object sender,RoutedEventArgs e) => await Run(()=>Send(2,Protocol.Face(face),$"표정: {Protocol.Faces[face]}"));
    private async void RgbClick(object sender,RoutedEventArgs e) => await Run(()=>Send(4,Protocol.Rgb(LeftColor.Text.Trim(),RightColor.Text.Trim()),"RGB 조명"));
    private async void RgbOffClick(object sender,RoutedEventArgs e) => await Run(()=>Send(4,Protocol.Rgb("#000000","#000000"),"조명 끄기"));
    private void Preview()
    {
        PreviewCaption.Text=$"표정 미리보기 · {Protocol.Faces[face]}";
        EyeL.Height=face==4?8:face==0 || face==5?24:15; EyeR.Height=face==5?3:EyeL.Height;
        EyeL.RenderTransform=new RotateTransform(face==2?25:face==3?-25:0,10,10);
        EyeR.RenderTransform=new RotateTransform(face==2?-25:face==3?25:0,10,10);
        Mouth.Height=face==1?20:7;
        for(int i=0;i<FaceButtons.Children.Count;i++) { var b=(Button)FaceButtons.Children[i]; b.Background=(Brush)new BrushConverter().ConvertFrom(i==face?"#48786E":"#2B3B40")!; }
    }
}
