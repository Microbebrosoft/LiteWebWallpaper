using System.Collections.Concurrent;
using System.Drawing;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

namespace LiteWebWallpaper;

internal sealed record RenderOptions(string Path, Rectangle Bounds, bool Mute, bool Paused, int Fps, bool SoftwareGpu, string SessionDir);
internal sealed record Wire(string Type, RenderOptions Options = null, bool Paused = false, int Fps = 60,
    bool Mute = true, long Hwnd = 0, long Progman = 0, long Worker = 0, long DefView = 0, long ListView = 0, string Error = null);

// One writer and one reader per endpoint; the WinForms thread never waits for pipe I/O.
internal sealed class PipeLink : IDisposable
{
    private const int MaxMessageBytes = 65536;
    private const int MaxQueuedMessages = 256;
    private readonly PipeStream _stream;
    private readonly CancellationTokenSource _stop = new();
    private readonly Channel<Wire> _out = Channel.CreateUnbounded<Wire>(new UnboundedChannelOptions { SingleReader = true });
    public ConcurrentQueue<Wire> Incoming { get; } = new();
    private volatile bool _closed;
    public bool Closed => _closed;

    public PipeLink(PipeStream stream)
    {
        _stream = stream;
        _ = Task.Run(ReadLoop);
        _ = Task.Run(WriteLoop);
    }
    public void Send(Wire message) { if (!_closed) _out.Writer.TryWrite(message); }

    private async Task ReadLoop()
    {
        try
        {
            // Bound both the line and the queue before allocating or accepting another message.
            var utf8 = new UTF8Encoding(false, true);
            var buffer = new byte[8192];
            using var pending = new MemoryStream();
            void Dispatch()
            {
                if (pending.Length == 0) return;
                var line = utf8.GetString(pending.GetBuffer(), 0, (int)pending.Length);
                pending.SetLength(0);
                var message = JsonSerializer.Deserialize<Wire>(line);
                if (message == null) return;
                if (Incoming.Count >= MaxQueuedMessages) throw new IOException("Too many IPC messages.");
                Incoming.Enqueue(message);
            }
            while (!_stop.IsCancellationRequested)
            {
                int read = await _stream.ReadAsync(buffer.AsMemory(), _stop.Token);
                if (read == 0) break;
                for (int i = 0; i < read; i++)
                {
                    byte b = buffer[i];
                    if (b == (byte)'\r' || b == (byte)'\n') { Dispatch(); continue; }
                    if (pending.Length >= MaxMessageBytes) throw new IOException("Oversized IPC message.");
                    pending.WriteByte(b);
                }
            }
            Dispatch();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (!_stop.IsCancellationRequested) Log.Write("IPC read: " + ex.Message); }
        finally { _closed = true; _out.Writer.TryComplete(); }
    }
    private async Task WriteLoop()
    {
        try
        {
            using var writer = new StreamWriter(_stream, new UTF8Encoding(false), 4096, true) { AutoFlush = true };
            await foreach (var message in _out.Reader.ReadAllAsync(_stop.Token))
                await writer.WriteLineAsync(JsonSerializer.Serialize(message).AsMemory(), _stop.Token);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (!_stop.IsCancellationRequested) Log.Write("IPC write: " + ex.Message); }
        finally { _closed = true; }
    }
    public void Dispose()
    {
        _closed = true;
        _stop.Cancel();
        _out.Writer.TryComplete();
        _stream.Dispose();
    }
}

internal static class Log
{
    private static readonly object Gate = new();
    public static string FilePath => System.IO.Path.Combine(AppContext.BaseDirectory, "data", "litewallpaper.log");
    public static void Write(string text)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(FilePath)!);
                if (File.Exists(FilePath) && new FileInfo(FilePath).Length > 2_000_000)
                    File.Move(FilePath, FilePath + ".old", true);
                File.AppendAllText(FilePath, $"[{DateTimeOffset.Now:O}] [{Environment.ProcessId}] {text}\n");
            }
        }
        catch { /* Logging must never stop the application. */ }
    }
}

internal static class Formats
{
    public static readonly string[] StaticImages = [".png", ".jpg", ".jpeg", ".bmp", ".tif", ".tiff"];
    public static readonly string[] Web = [".html", ".htm", ".gif", ".svg", ".webp", ".avif"];
    public static readonly string[] Video = [".mp4", ".webm", ".mkv", ".avi", ".mov", ".m4v", ".wmv", ".ogv", ".mpeg", ".mpg", ".ts", ".flv"];
    public static bool IsStatic(string path) => StaticImages.Contains(System.IO.Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);
    public static bool IsVideo(string path) => Video.Contains(System.IO.Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);
    public static bool IsWeb(string path) => Web.Contains(System.IO.Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);
    public static bool IsSupported(string path) => IsStatic(path) || IsVideo(path) || IsWeb(path);
    public static string Filter => "Все обои|" + string.Join(";", StaticImages.Concat(Web).Concat(Video).Select(e => "*" + e))
        + "|Веб-обои и анимация|" + string.Join(";", Web.Select(e => "*" + e))
        + "|Видео|" + string.Join(";", Video.Select(e => "*" + e))
        + "|Фото|" + string.Join(";", StaticImages.Select(e => "*" + e));
}
