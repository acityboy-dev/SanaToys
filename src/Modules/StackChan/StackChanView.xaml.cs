using System.Collections.ObjectModel;
using System.Text.Json;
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
    private readonly DispatcherTimer usbTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly UsbBridge bridge = new();
    private PcAudio? audio;
    private CancellationTokenSource? speakCts;
    private string? lastPort, failedPort;
    private bool busy, scanning, speaking;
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
        InitBridge();
        Log("기기에서 DANCE 앱을 열어 주세요. 휴대폰 연결은 먼저 해제하세요.");
    }

    /* ------------------------------ USB 브리지 ------------------------------ */
    private void InitBridge()
    {
        bridge.State += m => Dispatcher.BeginInvoke(() => { Log(m); UpdateUsbStatus(); Refresh(); });
        bridge.NoResponse += () => Dispatcher.BeginInvoke(() => {
            failedPort=bridge.PortName ?? lastPort; bridge.Disconnect();
            Log("기기가 브리지에 응답하지 않아 포트를 닫았습니다. 브리지 패치 펌웨어가 아니면 이 기기에는 사용하지 마세요. 다시 시도하려면 자동 사용을 끄고 켜세요.");
            UpdateUsbStatus(); Refresh();
        });
        bridge.Json += j => Dispatcher.BeginInvoke(() => OnAgentJson(j));
        try {
            audio=new PcAudio();
            audio.OpusIn += opus => { try { bridge.SendAudio(opus).Wait(500); } catch { } };
            bridge.AudioOut += (rate, ms, opus) => audio.Play(rate, ms, opus);
            foreach (var v in audio.Voices) VoiceList.Items.Add(v);
            VoiceList.SelectedItem=audio.CurrentVoice;
        } catch (Exception e) { Log($"PC 오디오 사용 불가: {e.Message}"); VoiceList.IsEnabled=false; }
        usbTimer.Tick += (_,_) => PollUsb(); usbTimer.Start(); PollUsb();
        // 탭 전환 시 Unloaded가 발생하므로 브리지는 앱 종료 시점에만 정리합니다.
        Dispatcher.ShutdownStarted += (_,_) => { usbTimer.Stop(); speakCts?.Cancel(); audio?.Dispose(); bridge.Dispose(); };
    }

    private void PollUsb()
    {
        var port=UsbBridge.FindPort();
        if (port != lastPort) { lastPort=port; failedPort=null; Log(port is null ? "USB 기기 없음" : $"USB 기기 감지 · {port}"); }
        if (port is null) { if (bridge.Open) bridge.Disconnect(); }
        else if (AutoBridge.IsChecked == true && !bridge.Open && port != failedPort) {
            try { bridge.Connect(port); } catch (Exception e) { Log($"USB 포트 열기 실패: {e.Message}"); }
        }
        else if (AutoBridge.IsChecked != true && bridge.Open) bridge.Disconnect();
        UpdateUsbStatus(); Refresh();
    }

    private void UpdateUsbStatus()
    {
        UsbStatus.Text = lastPort is null ? "USB 기기 없음" : !bridge.Open ? $"USB {lastPort} · 브리지 꺼짐" : bridge.DeviceReady ? $"USB {lastPort} · PC 입출력 사용 중" : $"USB {lastPort} · 기기 응답 대기";
        UsbHint.Text = lastPort is null ? "StackChan을 USB로 연결하면 자동으로 감지합니다." :
            !bridge.Open ? "자동 사용을 켜면 포트를 열어 기기에 하트비트를 보냅니다." :
            !bridge.DeviceReady ? "기기에서 AI.AGENT 앱이 실행 중이어야 하며, 펌웨어에 USB 브리지 패치(firmware-patches)가 필요합니다." :
            "글을 입력해 Enter: PC가 음성으로 읽어 마이크 입력처럼 서버에 보내고, 답변 음성은 PC 스피커로 나옵니다.";
    }

    private void OnAgentJson(string json)
    {
        try {
            using var doc=JsonDocument.Parse(json); var root=doc.RootElement;
            var type=root.GetProperty("type").GetString();
            switch (type) {
                case "state": AgentState.Text=$"Agent · {root.GetProperty("state").GetString()}"; if (root.GetProperty("state").GetString()=="listening") audio?.FlushPlayback(); Refresh(); break;
                case "hello": Log($"기기 브리지 응답 · 펌웨어 {root.GetProperty("fw").GetString()}"); break;
                case "stt": Chat("나", root.TryGetProperty("text", out var t) ? t.GetString() : ""); break;
                case "tts":
                    var state=root.TryGetProperty("state", out var st) ? st.GetString() : "";
                    if (state=="sentence_start" && root.TryGetProperty("text", out var tt)) Chat("StackChan", tt.GetString());
                    break;
                case "llm": if (root.TryGetProperty("emotion", out var em)) AgentState.Text=$"Agent · {em.GetString()}"; break;
            }
        } catch (JsonException) { Log($"기기 → {json}"); }
    }

    private void Chat(string who, string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        ChatLog.AppendText($"{who}: {text}\n"); ChatLog.ScrollToEnd();
    }

    private void AutoBridgeChanged(object sender,RoutedEventArgs e) { failedPort=null; if (IsLoaded) PollUsb(); }
    private void VoiceChanged(object sender,SelectionChangedEventArgs e) { if (VoiceList.SelectedItem is string v) audio?.SelectVoice(v); }
    private async void ChatKeyDown(object sender,System.Windows.Input.KeyEventArgs e) { if (e.Key==System.Windows.Input.Key.Enter) { e.Handled=true; await SendChat(); } }
    private async void ChatSendClick(object sender,RoutedEventArgs e) => await SendChat();

    /// <summary>타이핑 → (텍스트 직접 or PC TTS → Opus) → 기기 → 서버. 수동 듣기 모드로 열고 끝나면 닫습니다.</summary>
    private async Task SendChat()
    {
        var text=ChatInput.Text.Trim(); if (text.Length==0 || !bridge.DeviceReady || audio is null || speaking) return;
        speaking=true; speakCts=new CancellationTokenSource(); Refresh();
        try {
            ChatInput.Clear(); Chat("나 (입력)", text);
            if (TextDirect.IsChecked == true) { await bridge.SendCommand("text", text); return; }
            if (audio.MicOpen) audio.StopMic();
            await bridge.SendCommand("listen");
            await Task.Delay(400, speakCts.Token); // 서버 채널이 열릴 시간
            await audio.SpeakToDevice(text, speakCts.Token);
            await bridge.SendCommand("stop");
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { Log(e.Message); }
        finally { speaking=false; Refresh(); }
    }

    private async void MicClick(object sender,RoutedEventArgs e)
    {
        if (audio is null) return;
        try {
            if (audio.MicOpen) { audio.StopMic(); await bridge.SendCommand("stop"); MicButton.Content="PC 마이크 켜기"; Log("PC 마이크 끔"); }
            else { await bridge.SendCommand("listen"); audio.StartMic(); MicButton.Content="PC 마이크 끄기"; Log("PC 마이크 켬 · 말한 뒤 다시 눌러 끄면 서버가 응답합니다"); }
        } catch (Exception ex) { Log(ex.Message); }
    }

    private async void AbortClick(object sender,RoutedEventArgs e)
    {
        speakCts?.Cancel(); audio?.FlushPlayback();
        try { await bridge.SendCommand("abort"); } catch (Exception ex) { Log(ex.Message); }
    }

    /* --------------------------------- 공통 --------------------------------- */
    private void Refresh()
    {
        ScanButton.IsEnabled=!busy && !ble.Connected;
        ConnectButton.IsEnabled=!busy && Devices.SelectedItem is Robot && !ble.Connected;
        DisconnectButton.IsEnabled=!busy && ble.Connected;
        MoveButton.IsEnabled=CenterButton.IsEnabled=!busy && ble.Has(1);
        FaceApply.IsEnabled=!busy && ble.Has(2);
        RgbApply.IsEnabled=RgbOff.IsEnabled=!busy && ble.Has(4);
        PcModeOffButton.IsEnabled=!busy && ble.Has(3);
        Devices.IsEnabled=!busy && !ble.Connected;
        bool ready=bridge.DeviceReady && audio is not null;
        ChatInput.IsEnabled=ChatSend.IsEnabled=ready && !speaking;
        MicButton.IsEnabled=ready && !speaking; AbortButton.IsEnabled=ready;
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
    private async void PcModeOffClick(object sender,RoutedEventArgs e) => await Run(async()=> { await ble.Send(3,Protocol.PcModeOff()); Log("pc_mode=false 전송 · 기기에서 AI Agent를 다시 열어 확인하세요"); });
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
