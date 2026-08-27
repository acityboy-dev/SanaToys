using DesktopPet.Conversation;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace DesktopPet;

public sealed class ChatWindow : Window
{
    private readonly CharacterConversationService conversation;
    private readonly Action<string> characterSpeaks;
    private readonly StackPanel transcript = new() { Spacing = 8 };
    private readonly TextBox input = new() { PlaceholderText = "캐릭터에게 말하기…", AcceptsReturn = false };
    private readonly Button send = new() { Content = "보내기", MinWidth = 82 };
    private readonly ScrollViewer scroller = new();

    public ChatWindow(CharacterConversationService conversation, Action<string> characterSpeaks)
    {
        this.conversation = conversation;
        this.characterSpeaks = characterSpeaks;
        Title = "Desktop Pet 채팅";
        AppWindow.Resize(new Windows.Graphics.SizeInt32(470, 590));
        send.Click += SendClicked;
        input.KeyDown += InputKeyDown;
        Content = BuildContent();
        AddLine("두 번 클릭해서 다시 열 수 있어. 텍스트 대화는 소리 없이 동작해.", false);
    }

    private UIElement BuildContent()
    {
        scroller.Content = transcript;
        scroller.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        var inputRow = new Grid { ColumnSpacing = 8 };
        inputRow.ColumnDefinitions.Add(new ColumnDefinition());
        inputRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        inputRow.Children.Add(input);
        Grid.SetColumn(send, 1);
        inputRow.Children.Add(send);

        var root = new Grid { Padding = new Thickness(18), RowSpacing = 12 };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition());
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.Children.Add(new TextBlock
        {
            Text = $"Ukagaka-style Text Chat · {conversation.BackendName}",
            FontSize = 18,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
        });
        Grid.SetRow(scroller, 1);
        root.Children.Add(scroller);
        Grid.SetRow(inputRow, 2);
        root.Children.Add(inputRow);
        return root;
    }

    private async void SendClicked(object sender, RoutedEventArgs args) => await SendAsync();

    private async void InputKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key != VirtualKey.Enter) return;
        args.Handled = true;
        await SendAsync();
    }

    private async Task SendAsync()
    {
        var text = input.Text.Trim();
        if (text.Length == 0 || !send.IsEnabled) return;
        input.Text = string.Empty;
        AddLine(text, true);
        send.IsEnabled = input.IsEnabled = false;
        try
        {
            var reply = await conversation.SendAsync(text);
            if (reply.Length == 0) return;
            AddLine(reply, false);
            characterSpeaks(reply);
        }
        catch (Exception exception)
        {
            AddLine($"대화 처리 실패: {exception.Message}", false);
        }
        finally
        {
            send.IsEnabled = input.IsEnabled = true;
            input.Focus(FocusState.Programmatic);
        }
    }

    private void AddLine(string text, bool user)
    {
        transcript.Children.Add(new Border
        {
            HorizontalAlignment = user ? HorizontalAlignment.Right : HorizontalAlignment.Left,
            Background = user
                ? new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(255, 26, 109, 147))
                : new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(255, 45, 47, 54)),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(12, 8, 12, 8),
            MaxWidth = 360,
            Child = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap }
        });
        scroller.UpdateLayout();
        scroller.ChangeView(null, scroller.ScrollableHeight, null);
    }
}
