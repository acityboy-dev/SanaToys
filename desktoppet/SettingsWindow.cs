using DesktopPet.Character;
using DesktopPet.Diagnostics;
using DesktopPet.Services.XiaoZhi;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DesktopPet;

public sealed class SettingsWindow : Window
{
    private readonly CharacterProfileStore profileStore;
    private readonly CharacterMemoryDatabase memory;
    private readonly CharacterContextBuilder contextBuilder;
    private readonly XiaoZhiSessionService xiaoZhi;
    private readonly TextBox name = new();
    private readonly TextBox persona = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 180 };
    private readonly TextBox speechStyle = new();
    private readonly TextBox responseStyle = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 72 };
    private readonly ComboBox responseLength = new();
    private readonly TextBlock memoryStatus = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock cloudStatus = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock activationCode = new() { FontSize = 28, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
    private readonly Button save = new() { Content = "저장" };
    private readonly Button connect = new() { Content = "공식 XiaoZhi 클라우드 연결 / 활성화" };

    public SettingsWindow(CharacterProfileStore profileStore, CharacterMemoryDatabase memory,
        CharacterContextBuilder contextBuilder, XiaoZhiSessionService xiaoZhi)
    {
        this.profileStore = profileStore;
        this.memory = memory;
        this.contextBuilder = contextBuilder;
        this.xiaoZhi = xiaoZhi;
        Title = "Desktop Pet 설정";
        AppWindow.Resize(new Windows.Graphics.SizeInt32(620, 820));
        responseLength.ItemsSource = new[] { "1 - 매우 짧게", "2 - 짧게", "3 - 보통", "4 - 자세히", "5 - 매우 자세히" };
        save.Click += SaveClicked;
        connect.Click += ConnectClicked;
        xiaoZhi.BootstrapChanged += OnBootstrapChanged;
        Closed += (_, _) => xiaoZhi.BootstrapChanged -= OnBootstrapChanged;
        Content = BuildContent();
        _ = LoadAsync();
    }

    private UIElement BuildContent()
    {
        var panel = new StackPanel { Spacing = 10, Padding = new Thickness(24) };
        panel.Children.Add(Heading("Character"));
        panel.Children.Add(Label("Name"));
        panel.Children.Add(name);
        panel.Children.Add(Label("Persona"));
        panel.Children.Add(persona);
        panel.Children.Add(Label("Speech Style"));
        panel.Children.Add(speechStyle);
        panel.Children.Add(Label("Response Style"));
        panel.Children.Add(responseStyle);
        panel.Children.Add(Label("Response Length"));
        panel.Children.Add(responseLength);
        panel.Children.Add(save);
        panel.Children.Add(Heading("Local Character Memory"));
        panel.Children.Add(memoryStatus);
        panel.Children.Add(Heading("XiaoZhi official cloud"));
        panel.Children.Add(new TextBlock
        {
            Text = "공식 OTA → 활성화 → 공식 WebSocket만 사용합니다. Persona/Context 동기화는 공식 지원이 없어 전송하지 않습니다. 마이크와 스피커는 별도 opt-in 전에는 사용하지 않습니다.",
            TextWrapping = TextWrapping.Wrap
        });
        panel.Children.Add(connect);
        panel.Children.Add(cloudStatus);
        panel.Children.Add(activationCode);
        return new ScrollViewer { Content = panel };
    }

    private async Task LoadAsync()
    {
        try
        {
            var profile = await profileStore.LoadAsync();
            name.Text = profile.Name;
            persona.Text = profile.Persona;
            speechStyle.Text = profile.SpeechStyle;
            responseStyle.Text = profile.ResponseStyle;
            responseLength.SelectedIndex = profile.ResponseLength - 1;
            try
            {
                var snapshot = await memory.ReadSnapshotAsync();
                memoryStatus.Text = $"관계: {snapshot.RelationshipStage} · 상호작용 {snapshot.InteractionCount}회 · 머리 {snapshot.HeadInteractionCount}회 · 얼굴 {snapshot.FaceInteractionCount}회 · 드래그 {snapshot.DragCount}회";
            }
            catch (Exception exception)
            {
                memoryStatus.Text = $"로컬 기억을 읽을 수 없습니다. 캐릭터 렌더링은 계속 동작합니다. ({exception.Message})";
            }
            if (xiaoZhi.LastBootstrap is { } result) UpdateBootstrap(result);
        }
        catch (Exception exception)
        {
            memoryStatus.Text = $"설정을 불러올 수 없습니다: {exception.Message}";
        }
    }

    private async void SaveClicked(object sender, RoutedEventArgs args)
    {
        save.IsEnabled = false;
        try
        {
            var profile = new CharacterProfile(name.Text, persona.Text, speechStyle.Text, responseStyle.Text,
                Math.Clamp(responseLength.SelectedIndex + 1, 1, 5));
            await profileStore.SaveAsync(profile);
            try
            {
                var snapshot = await memory.ReadSnapshotAsync();
                _ = contextBuilder.Build(profile, snapshot, new CharacterRuntimeState("Idle", "normal"));
            }
            catch (Exception exception)
            {
                AppLog.Error("Character profile saved, but context preview could not read local memory", exception);
            }
            save.Content = "저장됨";
        }
        catch (Exception exception)
        {
            save.Content = $"저장 실패: {exception.Message}";
        }
        finally
        {
            save.IsEnabled = true;
        }
    }

    private async void ConnectClicked(object sender, RoutedEventArgs args)
    {
        connect.IsEnabled = false;
        cloudStatus.Text = "공식 OTA에 연결 중…";
        activationCode.Text = string.Empty;
        try
        {
            await xiaoZhi.ConnectOfficialCloudAsync(CancellationToken.None);
            cloudStatus.Text = xiaoZhi.Connection.IsConfigured
                ? "OTA provisioning 완료. 공식 WebSocket 연결을 시작했습니다."
                : "공식 OTA가 Windows 데스크톱 identity에 WebSocket 설정을 발급하지 않았습니다. 로컬 캐릭터 기능은 계속 동작합니다.";
        }
        catch (Exception exception)
        {
            cloudStatus.Text = $"공식 클라우드 연결 실패: {exception.Message}";
        }
        finally
        {
            connect.IsEnabled = true;
        }
    }

    private void OnBootstrapChanged(XiaoZhiBootstrapResult result)
        => DispatcherQueue.TryEnqueue(() => UpdateBootstrap(result));

    private void UpdateBootstrap(XiaoZhiBootstrapResult result)
    {
        if (result.Activation is { Required: true } activation)
        {
            cloudStatus.Text = activation.Message ?? "xiaozhi.me에서 장치를 등록한 뒤 이 창을 열어 두십시오.";
            activationCode.Text = activation.Code is null ? "활성화 대기 중" : $"활성화 코드: {activation.Code}";
        }
        else if (result.WebSocket is not null)
        {
            cloudStatus.Text = "공식 OTA에서 WebSocket 접속 정보를 받았습니다.";
            activationCode.Text = string.Empty;
        }
    }

    private static TextBlock Heading(string text) => new() { Text = text, FontSize = 21, Margin = new Thickness(0, 14, 0, 2) };
    private static TextBlock Label(string text) => new() { Text = text, Opacity = .75 };
}
