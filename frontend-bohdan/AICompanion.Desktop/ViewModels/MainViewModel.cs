using System;
using System.Collections.ObjectModel;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using AICompanion.Desktop.Models;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AICompanion.Desktop.ViewModels;

public partial class MainViewModel : ViewModelBase
{
    private const string ConversationId = "1";

    private static readonly HttpClient Http = new()
    {
        BaseAddress = new Uri("http://localhost:5000"),
        Timeout = TimeSpan.FromSeconds(60)
    };

    // Стан AI-компаньйона
    [ObservableProperty]
    private string status = "Sleep";

    [ObservableProperty]
    private bool isBusy;

    // Колекція повідомлень чату
    public ObservableCollection<Message> Messages { get; } = new();

    // Текст, введений користувачем
    [ObservableProperty]
    private string messageInput = string.Empty;

    // Активація асистента
    [RelayCommand]
    private void ActivateAssistant()
    {
        Status = "Active";
    }

    // Переведення асистента у режим сну
    [RelayCommand]
    private void PutAssistantToSleep()
    {
        Status = "Sleep";
    }

    // Відправлення повідомлення на сервер
    [RelayCommand]
    private async Task SendMessageAsync()
    {
        var text = MessageInput?.Trim();
        if (string.IsNullOrWhiteSpace(text) || IsBusy)
            return;

        Messages.Add(new Message
        {
            Text = text,
            Sender = "User",
            Time = DateTime.Now
        });
        MessageInput = string.Empty;

        IsBusy = true;
        Status = "Thinking";
        try
        {
            var request = new ChatRequest(text, ConversationId);
            using var response = await Http.PostAsJsonAsync("/api/v1/chat/messages", request);

            ChatResponse? reply = null;
            try
            {
                reply = await response.Content.ReadFromJsonAsync<ChatResponse>();
            }
            catch (System.Text.Json.JsonException)
            {
            }

            if (reply is null && !response.IsSuccessStatusCode)
            {
                reply = new ChatResponse(null, $"Сервер повернув помилку {(int)response.StatusCode}", "Failed");
            }

            var failed = !response.IsSuccessStatusCode
                || string.Equals(reply?.Status, "Failed", StringComparison.OrdinalIgnoreCase);
            Messages.Add(new Message
            {
                Text = string.IsNullOrWhiteSpace(reply?.Content)
                    ? "(сервер повернув порожню відповідь)"
                    : reply!.Content,
                Sender = failed ? "System" : "AI",
                Time = DateTime.Now
            });
        }
        catch (HttpRequestException ex)
        {
            Messages.Add(new Message
            {
                Text = $"Сервер недоступний: {ex.Message}",
                Sender = "System",
                Time = DateTime.Now
            });
        }
        catch (TaskCanceledException)
        {
            Messages.Add(new Message
            {
                Text = "Перевищено час очікування відповіді сервера (60 с).",
                Sender = "System",
                Time = DateTime.Now
            });
        }
        finally
        {
            IsBusy = false;
            Status = "Active";
        }
    }

    private sealed record ChatRequest(
        [property: JsonPropertyName("message")] string Message,
        [property: JsonPropertyName("conversationId")] string ConversationId);

    private sealed record ChatResponse(
        [property: JsonPropertyName("messageId")] string? MessageId,
        [property: JsonPropertyName("content")] string? Content,
        [property: JsonPropertyName("status")] string? Status);
}
