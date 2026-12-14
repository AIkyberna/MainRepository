using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Capri.Server.Routing;

public class RouterException(string message) : Exception(message);

public record UiTree(string Json, bool IsEmpty);

public class GroqClient(HttpClient http, string apiKey, string model)
{
    public async Task<string> CompleteAsync(string system, string user, CancellationToken ct = default)
    {
        var body = new
        {
            model,
            messages = new[]
            {
                new { role = "system", content = system },
                new { role = "user", content = user }
            }
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.groq.com/openai/v1/chat/completions")
        {
            Content = JsonContent.Create(body)
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

        using var response = await Send(http, request, "Groq", ct);
        var raw = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
            throw new RouterException($"Ошибка Groq: {raw}");

        using var doc = JsonDocument.Parse(raw);
        return doc.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString() ?? "";
    }

    internal static async Task<HttpResponseMessage> Send(HttpClient http, HttpRequestMessage request, string who, CancellationToken ct)
    {
        try
        {
            return await http.SendAsync(request, ct);
        }
        catch (HttpRequestException ex)
        {
            throw new RouterException($"{who} недоступен: {ex.Message}");
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new RouterException($"{who}: превышено время ожидания");
        }
    }
}

public class OllamaClient(HttpClient http, string baseUrl, string model)
{
    public async Task<string> VisionAsync(string system, string user, string imageBase64, CancellationToken ct = default)
    {
        var body = new
        {
            model,
            stream = false,
            format = "json",
            messages = new object[]
            {
                new { role = "system", content = system },
                new { role = "user", content = user, images = new[] { imageBase64 } }
            }
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl.TrimEnd('/')}/api/chat")
        {
            Content = JsonContent.Create(body)
        };

        using var response = await GroqClient.Send(http, request, "Ollama", ct);
        var raw = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
            throw new RouterException($"Ошибка Ollama: {raw}");

        using var doc = JsonDocument.Parse(raw);
        return doc.RootElement.GetProperty("message").GetProperty("content").GetString() ?? "";
    }
}

public class DimaClient(HttpClient http, string baseUrl, string treePath, string screenshotPath, string clickPath)
{
    private string Url(string path) => $"{baseUrl.TrimEnd('/')}/{path.TrimStart('/')}";

    public async Task<UiTree> GetUiTreeAsync(CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, Url(treePath));
        using var response = await GroqClient.Send(http, request, "Сервер Димы", ct);
        var raw = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
            throw new RouterException($"Сервер Димы вернул {(int)response.StatusCode} на UI-дерево");

        return new UiTree(raw, IsEmptyTree(raw));
    }

    public async Task<string> GetScreenshotBase64Async(CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, Url(screenshotPath));
        using var response = await GroqClient.Send(http, request, "Сервер Димы", ct);
        if (!response.IsSuccessStatusCode)
            throw new RouterException($"Сервер Димы вернул {(int)response.StatusCode} на скриншот");

        var mediaType = response.Content.Headers.ContentType?.MediaType ?? "";
        if (mediaType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
            return Convert.ToBase64String(await response.Content.ReadAsByteArrayAsync(ct));

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        foreach (var name in new[] { "image", "base64", "data", "screenshot" })
        {
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty(name, out var value)
                && value.ValueKind == JsonValueKind.String)
                return value.GetString()!;
        }

        throw new RouterException("Сервер Димы вернул скриншот в неизвестном формате");
    }

    public async Task ClickAsync(int x, int y, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Url(clickPath))
        {
            Content = new StringContent(JsonSerializer.Serialize(new { x, y }), Encoding.UTF8, "application/json")
        };
        using var response = await GroqClient.Send(http, request, "Сервер Димы", ct);
        if (!response.IsSuccessStatusCode)
            throw new RouterException($"Сервер Димы вернул {(int)response.StatusCode} на клик");
    }

    private static bool IsEmptyTree(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return true;

        try
        {
            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;
            switch (root.ValueKind)
            {
                case JsonValueKind.Null:
                    return true;
                case JsonValueKind.Array:
                    return root.GetArrayLength() == 0;
                case JsonValueKind.Object:
                    foreach (var name in new[] { "elements", "items", "children", "tree" })
                    {
                        if (root.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array)
                            return list.GetArrayLength() == 0;
                    }
                    return !root.EnumerateObject().Any();
                default:
                    return false;
            }
        }
        catch (JsonException)
        {
            return true;
        }
    }
}
