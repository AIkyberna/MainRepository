using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Automation;
using System.Windows.Forms;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

// 1) DPI awareness FIRST. Without this, on 125-200 % scaling UI Automation
//    and SetCursorPos use different coordinate systems and clicks miss.
Native.SetProcessDpiAwarenessContext(Native.DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls("http://localhost:5001"); // 5000 is taken by the main server

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

var app = builder.Build();

// Swagger always on (not only in Development), so /swagger works with plain `dotnet run`
app.UseSwagger();
app.UseSwaggerUI();

// GET /api/v1/ui-tree
// delayMs is optional, only for manual testing: gives you time to switch
// to the target window (otherwise the "active window" is the browser with Swagger).
app.MapGet("/api/v1/ui-tree", async (int? delayMs) =>
{
    if (delayMs is > 0)
        await Task.Delay(Math.Min(delayMs.Value, 10_000));

    return Results.Json(UiTree.ReadActiveWindow());
})
.WithName("GetUiTree");

// GET /api/v1/screenshot -> image/png of the primary screen.
// Primary screen starts at (0,0), so pixel (x,y) in the PNG == screen coords for /click.
app.MapGet("/api/v1/screenshot", () =>
{
    Rectangle b = Screen.PrimaryScreen!.Bounds;
    using var bmp = new Bitmap(b.Width, b.Height, PixelFormat.Format32bppArgb);
    using (var g = Graphics.FromImage(bmp))
        g.CopyFromScreen(b.Left, b.Top, 0, 0, b.Size);

    using var ms = new MemoryStream();
    bmp.Save(ms, ImageFormat.Png);
    return Results.File(ms.ToArray(), "image/png");
})
.WithName("GetScreenshot");

// POST /api/v1/click  body: {"x":640,"y":480}
app.MapPost("/api/v1/click", (ClickRequest req) =>
{
    if (!SystemInformation.VirtualScreen.Contains(req.X, req.Y))
        return Results.BadRequest(new { error = $"({req.X},{req.Y}) is outside the screen" });

    Native.SetCursorPos(req.X, req.Y);
    Native.mouse_event(Native.MOUSEEVENTF_LEFTDOWN, 0, 0, 0, UIntPtr.Zero);
    Native.mouse_event(Native.MOUSEEVENTF_LEFTUP, 0, 0, 0, UIntPtr.Zero);

    return Results.Ok(new { ok = true, x = req.X, y = req.Y });
})
.WithName("Click");

app.Run();

// ---------------------------------------------------------------------------

record ClickRequest(int X, int Y);

record UiElement(string name, string type, int x, int y);

static class UiTree
{
    const int MaxElements = 1000;

    public static object ReadActiveWindow()
    {
        IntPtr hwnd = Native.GetForegroundWindow();
        if (hwnd == IntPtr.Zero)
            return Empty();

        try
        {
            AutomationElement root = AutomationElement.FromHandle(hwnd);
            AutomationElementCollection all =
                root.FindAll(TreeScope.Descendants, Automation.ControlViewCondition);

            var elements = new List<UiElement>();
            foreach (AutomationElement el in all)
            {
                if (elements.Count >= MaxElements) break;
                try
                {
                    var c = el.Current;
                    if (c.IsOffscreen) continue;

                    var r = c.BoundingRectangle;          // left/top/width/height
                    if (r.IsEmpty || r.Width <= 0 || r.Height <= 0) continue;

                    elements.Add(new UiElement(
                        name: c.Name ?? "",
                        type: c.ControlType.ProgrammaticName.Replace("ControlType.", ""),
                        x: (int)Math.Round(r.Left + r.Width / 2),   // CENTER, not corner
                        y: (int)Math.Round(r.Top + r.Height / 2)));
                }
                catch (ElementNotAvailableException) { /* element vanished meanwhile */ }
            }

            if (elements.Count == 0)
                return Empty();

            return new { window = root.Current.Name ?? "", elements };
        }
        catch
        {
            return Empty(); // no tree -> router falls back to screenshot
        }
    }

    static object Empty() => new { elements = Array.Empty<UiElement>() };
}

static class Native
{
    public static readonly IntPtr DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = new(-4);
    public const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
    public const uint MOUSEEVENTF_LEFTUP = 0x0004;

    [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr value);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern void mouse_event(uint flags, int dx, int dy, uint data, UIntPtr extra);
}
