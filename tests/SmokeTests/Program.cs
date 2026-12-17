using LiteWebWallpaper;
using System.Drawing;
using System.IO.Pipes;
using System.Text.Json;

static void Assert(bool condition, string name)
{
    if (!condition) throw new Exception("FAIL: " + name);
    Console.WriteLine("PASS: " + name);
}

Assert(Formats.IsWeb("scene.HTML") && Formats.IsWeb("animation.GIF") && Formats.IsVideo("movie.MKV") &&
    Formats.IsStatic("photo.PNG") && !Formats.IsSupported("malware.exe"), "format matching");
var opts = new RenderOptions(@"C:\обои\scene.html", new Rectangle(-1920, 0, 1920, 1080), true, false, 30, true, @"C:\temp\test");
var wire = new Wire("start", Options: opts);
var copy = JsonSerializer.Deserialize<Wire>(JsonSerializer.Serialize(wire));
Assert(copy.Options == opts, "IPC round trip (Unicode path, negative monitor coordinates)");
if (args.Contains("--logic-only"))
{
    Console.WriteLine("SKIP: OS pipe test (logic-only mode).");
    return;
}
string pipeName = "Lww.Test." + Guid.NewGuid().ToString("N");
using var server = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
var waiting = server.WaitForConnectionAsync();
await client.ConnectAsync(5000);
await waiting;
using var a = new PipeLink(server);
using var b = new PipeLink(client);
a.Send(wire);
b.Send(new Wire("heartbeat"));
static async Task<Wire> Receive(PipeLink link)
{
    using var timeout = new CancellationTokenSource(5000);
    while (!timeout.IsCancellationRequested)
    {
        if (link.Incoming.TryDequeue(out var result)) return result;
        await Task.Delay(10, timeout.Token);
    }
    throw new Exception("Timeout");
}
Assert((await Receive(b)).Options == opts, "IPC parent to renderer");
Assert((await Receive(a)).Type == "heartbeat", "IPC renderer to parent");
Console.WriteLine("All portable logic smoke tests passed.");
