using System.Net.Http.Headers;
using System.Text.Json;

var builder = WebApplication.CreateBuilder(args);

builder.WebHost.UseUrls("http://localhost:5000");
builder.Services.AddCors(o => o.AddDefaultPolicy(p => p.AllowAnyOrigin().AllowAnyMethod().AllowAnyHeader()));
builder.Services.AddHttpClient();

var app = builder.Build();
app.UseCors();

var apiKey = builder.Configuration["Groq:ApiKey"] ?? "";

app.MapGet("/api/v1/health", () => Results.Ok(new { status = "ok", port = 5000 }));

app.MapPost("/api/v1/chat/messages", async (ChatRequest req, IHttpClientFactory httpFactory) =>
{
    var id = Guid.NewGuid().ToString();

    if (string.IsNullOrWhiteSpace(req.Message))
        return Results.BadRequest(new ChatResponse(id, "Пустой вопрос", "Failed"));

    if (string.IsNullOrWhiteSpace(apiKey))
        return Results.Json(new ChatResponse(id, "Groq:ApiKey не задан в appsettings.Development.json", "Failed"), statusCode: 500);

    var groqBody = new
    {
        model = "openai/gpt-oss-20b",
        messages = new[]
        {
            new { role = "system", content = "Ты Capri — десктопный ассистент. Отвечай кратко и по делу." },
            new { role = "user", content = req.Message }
        }
    };

    try
    {
        var client = httpFactory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.groq.com/openai/v1/chat/completions")
        {
            Content = JsonContent.Create(groqBody)
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

        using var response = await client.SendAsync(request);
        var rawJson = await response.Content.ReadAsStringAsync();

        if (!response.IsSuccessStatusCode)
            return Results.Json(new ChatResponse(id, $"Ошибка Groq: {rawJson}", "Failed"), statusCode: 502);

        using var doc = JsonDocument.Parse(rawJson);
        var reply = doc.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString();

        return Results.Ok(new ChatResponse(id, reply ?? "Пустой ответ", "Completed"));
    }
    catch (Exception ex)
    {
        return Results.Json(new ChatResponse(id, $"Ошибка сервера: {ex.Message}", "Failed"), statusCode: 502);
    }
});

app.Run();

record ChatRequest(string? Message, string? ConversationId);
record ChatResponse(string MessageId, string Content, string Status);
