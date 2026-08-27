using Microsoft.UI.Xaml;
using DesktopPet.Windowing;
using DesktopPet.Diagnostics;
using DesktopPet.Character;
using DesktopPet.Conversation;

namespace DesktopPet;

public partial class App : Application
{
    private NativePetWindow? petWindow;
    private SettingsWindow? settingsWindow;
    private ChatWindow? chatWindow;
    private readonly CharacterProfileStore profileStore = new();
    private readonly CharacterMemoryDatabase memory = new();
    private readonly CharacterContextBuilder contextBuilder = new();
    private CharacterConversationService? conversation;

    public App()
    {
        InitializeComponent();
        UnhandledException += (_, eventArgs) =>
        {
            AppLog.Error("Unhandled WinUI exception", eventArgs.Exception);
            eventArgs.Handled = true;
            petWindow?.RequestClose();
        };
    }

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        try
        {
            AppLog.Info("Application launch started.");
            await profileStore.LoadAsync();
            try { await memory.InitializeAsync(); }
            catch (Exception exception) { AppLog.Error("Character memory is unavailable; the visual pet will continue", exception); }
            petWindow = new NativePetWindow(memory);
            conversation = new CharacterConversationService(profileStore, memory, contextBuilder,
                new LocalCharacterConversationBackend());
            petWindow.Show();
            AppLog.Info("Native GPU pet window is visible.");
        }
        catch (Exception exception)
        {
            AppLog.Error("Native pet startup failed", exception);
            Exit();
        }
    }

    public void ShowSettings()
    {
        if (petWindow is null) return;
        if (settingsWindow is null)
        {
            settingsWindow = new SettingsWindow(profileStore, memory, contextBuilder, petWindow.XiaoZhiSession);
            settingsWindow.Closed += (_, _) => settingsWindow = null;
        }
        settingsWindow.Activate();
    }

    public void ShowChat()
    {
        if (petWindow is null || conversation is null) return;
        if (chatWindow is null)
        {
            chatWindow = new ChatWindow(conversation, petWindow.Say);
            chatWindow.Closed += (_, _) => chatWindow = null;
        }
        chatWindow.Activate();
    }
}
