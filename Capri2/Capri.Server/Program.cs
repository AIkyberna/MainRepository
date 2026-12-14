using Capri.Server.Routing;

var builder = WebApplication.CreateBuilder(args);

const string KeyPlaceholder = "PASTE_YOUR_GROQ_KEY_HERE";

var configDirs = new[] { builder.Environment.ContentRootPath, AppContext.BaseDirectory }
    .Select(d => Path.GetFullPath(d).TrimEnd(Path.DirectorySeparatorChar))
    .Distinct(StringComparer.OrdinalIgnoreCase)
    .ToArray();

foreach (var dir in configDirs)
    builder.Configuration.AddJsonFile(Path.Combine(dir, "appsettings.Development.json"), optional: true, reloadOnChange: false);

var rawKey = builder.Configuration["Groq:ApiKey"];
if (string.IsNullOrWhiteSpace(rawKey))
    rawKey = Environment.GetEnvironmentVariable("GROQ_API_KEY");

var apiKey = (rawKey ?? "").Trim().Trim('"', '\'', ' ');
if (apiKey == KeyPlaceholder)
    apiKey = "";

string KeyProblem()
{
    var sb = new System.Text.StringBuilder("Groq:ApiKey не задан. ");
    sb.Append($"Среда: {builder.Environment.EnvironmentName}. Проверенные папки: ");
    sb.Append(string.Join("; ", configDirs.Select(d =>
    {
        var real = File.Exists(Path.Combine(d, "appsettings.Development.json"));
        return $"{d} (appsettings.Development.json: {(real ? "есть" : "НЕТ")})";
    })));
    sb.Append(". ");
    if (rawKey?.Trim() == KeyPlaceholder)
        sb.Append("В файле остался шаблон PASTE_YOUR_GROQ_KEY_HERE — замени его на реальный ключ. ");
    if (configDirs.Any(d => File.Exists(Path.Combine(d, "appsettings.Development.example.json"))))
        sb.Append("Ключ нужно писать в КОПИИ appsettings.Development.json, а не в .example.json. ");
    sb.Append("Формат файла: {\"Groq\":{\"ApiKey\":\"gsk_...\"}}. Либо задай переменную окружения GROQ_API_KEY.");
    return sb.ToString();
}

Console.WriteLine($"[Capri.Server] env={builder.Environment.EnvironmentName}; groqKeyLoaded={(apiKey.Length > 0 ? "yes (len " + apiKey.Length + ")" : "NO")}");

string Cfg(string key, string fallback) => builder.Configuration[key] is { Length: > 0 } v ? v : fallback;

builder.WebHost.UseUrls("http://localhost:5000");
builder.Services.AddCors(o => o.AddDefaultPolicy(p => p.AllowAnyOrigin().AllowAnyMethod().AllowAnyHeader()));
builder.Services.AddHttpClient();

builder.Services.AddSingleton(sp => new GroqClient(
    sp.GetRequiredService<IHttpClientFactory>().CreateClient(),
    apiKey,
    Cfg("Groq:Model", "openai/gpt-oss-20b")));

builder.Services.AddSingleton(sp =>
{
    var http = sp.GetRequiredService<IHttpClientFactory>().CreateClient();
    http.Timeout = TimeSpan.FromSeconds(120);
    return new OllamaClient(http, Cfg("Ollama:BaseUrl", "http://localhost:11434"), Cfg("Ollama:Model", "qwen3.8:27b"));
});

builder.Services.AddSingleton(sp =>
{
    var http = sp.GetRequiredService<IHttpClientFactory>().CreateClient();
    http.Timeout = TimeSpan.FromSeconds(15);
    return new DimaClient(
        http,
        Cfg("Dima:BaseUrl", "http://localhost:5001"),
        Cfg("Dima:TreePath", "/api/v1/ui-tree"),
        Cfg("Dima:ScreenshotPath", "/api/v1/screenshot"),
        Cfg("Dima:ClickPath", "/api/v1/click"));
});

builder.Services.AddSingleton<AiRouter>();

var app = builder.Build();
app.UseCors();

app.MapGet("/api/v1/health", () => Results.Ok(new { status = "ok", port = 5000 }));

app.MapPost("/api/v1/chat/messages", async (ChatRequest req, AiRouter router, CancellationToken ct) =>
{
    var id = Guid.NewGuid().ToString();

    if (string.IsNullOrWhiteSpace(req.Message))
        return Results.BadRequest(new ChatResponse(id, "Пустой вопрос", "Failed"));

    if (string.IsNullOrWhiteSpace(apiKey))
        return Results.Json(new ChatResponse(id, KeyProblem(), "Failed"), statusCode: 500);

    var result = await router.ProcessAsync(req.Message, ct);
    return result.Ok
        ? Results.Ok(new ChatResponse(id, result.Content, "Completed"))
        : Results.Json(new ChatResponse(id, result.Content, "Failed"), statusCode: 502);
});

app.Run();

record ChatRequest(string? Message, string? ConversationId);
record ChatResponse(string MessageId, string Content, string Status);
