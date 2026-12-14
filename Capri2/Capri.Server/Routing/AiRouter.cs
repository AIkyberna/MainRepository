using System.Text.Json;

namespace Capri.Server.Routing;

public record RouterResult(string Content, bool Ok);

public record ClickCommand(string Action, int X, int Y);

public class AiRouter(GroqClient groq, OllamaClient ollama, DimaClient dima, ILogger<AiRouter> log)
{
    private const int MaxTreeChars = 12000;

    private static readonly string PromptsDir = Path.Combine(AppContext.BaseDirectory, "Prompts");

    private static string Prompt(string name) => File.ReadAllText(Path.Combine(PromptsDir, name + ".txt"));

    public async Task<RouterResult> ProcessAsync(string userText, CancellationToken ct = default)
    {
        try
        {
            var intent = await ClassifyAsync(userText, ct);
            log.LogInformation("Intent: {Intent}", intent);

            return intent == "PC_ACTION"
                ? await RunPcActionAsync(userText, ct)
                : new RouterResult(await groq.CompleteAsync(Prompt("chat"), userText, ct), true);
        }
        catch (RouterException ex)
        {
            log.LogWarning("Router error: {Message}", ex.Message);
            return new RouterResult(ex.Message, false);
        }
    }

    private async Task<string> ClassifyAsync(string userText, CancellationToken ct)
    {
        var answer = await groq.CompleteAsync(Prompt("classifier"), userText, ct);
        return answer.Contains("PC_ACTION", StringComparison.OrdinalIgnoreCase) ? "PC_ACTION" : "CHAT";
    }

    private async Task<RouterResult> RunPcActionAsync(string userText, CancellationToken ct)
    {
        var tree = await dima.GetUiTreeAsync(ct);
        string modelAnswer;
        string source;

        if (!tree.IsEmpty)
        {
            source = "UI-дерево (Groq)";
            var json = tree.Json.Length > MaxTreeChars ? tree.Json[..MaxTreeChars] : tree.Json;
            modelAnswer = await groq.CompleteAsync(Prompt("pc_action"), $"Команда: {userText}\n\nUI-дерево:\n{json}", ct);
        }
        else
        {
            source = "скриншот (Ollama)";
            var image = await dima.GetScreenshotBase64Async(ct);
            modelAnswer = await ollama.VisionAsync(Prompt("vision"), $"Команда: {userText}", image, ct);
        }

        var command = ParseCommand(modelAnswer);
        log.LogInformation("PC_ACTION via {Source}: {Action} {X},{Y}", source, command.Action, command.X, command.Y);

        if (command.Action != "click")
            return new RouterResult("Не нашёл подходящий элемент на экране.", false);

        await dima.ClickAsync(command.X, command.Y, ct);
        return new RouterResult($"Готово, нажал ({command.X}, {command.Y}) через {source}.", true);
    }

    public static ClickCommand ParseCommand(string modelAnswer)
    {
        var start = modelAnswer.IndexOf('{');
        var end = modelAnswer.LastIndexOf('}');
        if (start < 0 || end <= start)
            throw new RouterException($"Модель вернула не JSON: {Shorten(modelAnswer)}");

        try
        {
            using var doc = JsonDocument.Parse(modelAnswer[start..(end + 1)]);
            var root = doc.RootElement;
            var action = root.GetProperty("action").GetString()?.ToLowerInvariant() ?? "none";
            var x = (int)Math.Round(root.GetProperty("x").GetDouble());
            var y = (int)Math.Round(root.GetProperty("y").GetDouble());
            return new ClickCommand(action, x, y);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            throw new RouterException($"Не удалось разобрать ответ модели: {Shorten(modelAnswer)}");
        }
    }

    private static string Shorten(string s) => s.Length <= 200 ? s : s[..200] + "...";
}
