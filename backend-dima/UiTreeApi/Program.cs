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
        IntPtr hwnd = PickTargetWindow();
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

    // Our own apps must never be the target: when the user presses Send in the
    // chat client, the client becomes the foreground window. We walk the z-order
    // from the foreground window downwards and take the first real window of
    // another application.
    static readonly string[] IgnoredProcesses =
    {
        "AICompanion.Desktop", "UiTreeApi", "Capri.Server", "devenv", "rider64"
    };

    static readonly string[] IgnoredClasses =
    {
        "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd"
    };

    static IntPtr PickTargetWindow()
    {
        IntPtr hwnd = Native.GetForegroundWindow();
        for (int i = 0; i < 100 && hwnd != IntPtr.Zero; i++, hwnd = Native.GetWindow(hwnd, Native.GW_HWNDNEXT))
        {
            if (IsCandidate(hwnd))
                return hwnd;
        }
        return IntPtr.Zero;
    }

    static bool IsCandidate(IntPtr hwnd)
    {
        if (!Native.IsWindowVisible(hwnd) || Native.IsIconic(hwnd))
            return false;
        if (Native.GetWindowTextLength(hwnd) == 0)
            return false;

        int cloaked;
        if (Native.DwmGetWindowAttribute(hwnd, Native.DWMWA_CLOAKED, out cloaked, sizeof(int)) == 0 && cloaked != 0)
            return false;

        if ((Native.GetWindowLong(hwnd, Native.GWL_EXSTYLE) & Native.WS_EX_TOOLWINDOW) != 0)
            return false;

        var cls = new System.Text.StringBuilder(256);
        Native.GetClassName(hwnd, cls, cls.Capacity);
        if (Array.IndexOf(IgnoredClasses, cls.ToString()) >= 0)
            return false;

        Native.GetWindowThreadProcessId(hwnd, out uint pid);
        try
        {
            string name = System.Diagnostics.Process.GetProcessById((int)pid).ProcessName;
            if (Array.IndexOf(IgnoredProcesses, name) >= 0)
                return false;
        }
        catch
        {
            return false;
        }

        return true;
    }
}

static class Native
{
    public static readonly IntPtr DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = new(-4);
    public const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
    public const uint MOUSEEVENTF_LEFTUP = 0x0004;

    [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr value);
    public const uint GW_HWNDNEXT = 2;
    public const int GWL_EXSTYLE = -20;
    public const int WS_EX_TOOLWINDOW = 0x00000080;
    public const int DWMWA_CLOAKED = 14;

    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern IntPtr GetWindow(IntPtr hWnd, uint cmd);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern int GetWindowTextLength(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr hWnd, int nIndex);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr hWnd, System.Text.StringBuilder text, int count);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);
    [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int value, int size);
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern void mouse_event(uint flags, int dx, int dy, uint data, UIntPtr extra);
}
