using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace DaSiTesting;

/// <summary>
/// A tiny web server on 127.0.0.1 for the tests: serves whatever is stored
/// under a path (otherwise 404). This way the update check, the download and
/// installing winget really run over HTTP - without internet and without
/// third-party servers.
/// </summary>
internal sealed class MiniHttp : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _cts = new();
    private readonly ConcurrentDictionary<string, (int Status, byte[] Content)> _pages = new(StringComparer.Ordinal);

    /// <summary>How often each path was requested.</summary>
    public ConcurrentDictionary<string, int> Requests { get; } = new(StringComparer.Ordinal);

    public string BaseUrl { get; }

    public MiniHttp()
    {
        _listener.Start();
        BaseUrl = $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/";
        _ = Task.Run(Accept);
    }

    public void Set(string path, byte[] content, int status = 200) => _pages[path.TrimStart('/')] = (status, content);
    public void Set(string path, string text, int status = 200) => Set(path, Encoding.UTF8.GetBytes(text), status);

    private async Task Accept()
    {
        while (!_cts.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(_cts.Token); }
            catch { return; }
            _ = Task.Run(() => Serve(client));
        }
    }

    private async Task Serve(TcpClient client)
    {
        using (client)
        {
            try
            {
                var stream = client.GetStream();
                var streamReader = new StreamReader(stream, Encoding.ASCII, false, 1024, leaveOpen: true);
                var request = await streamReader.ReadLineAsync() ?? "";
                string? line;
                while (!string.IsNullOrEmpty(line = await streamReader.ReadLineAsync())) { /* skip the header lines */ }
                var parts = request.Split(' ');
                var path = parts.Length > 1 ? Uri.UnescapeDataString(parts[1].TrimStart('/')) : "";
                Requests.AddOrUpdate(path, 1, (_, n) => n + 1);
                var (status, content) = _pages.TryGetValue(path, out var s) ? s : (404, Encoding.UTF8.GetBytes("nicht da"));
                var header = $"HTTP/1.1 {status} {(status == 200 ? "OK" : "Fehler")}\r\nContent-Length: {content.Length}\r\n"
                           + "Content-Type: application/octet-stream\r\nConnection: close\r\n\r\n";
                var k = Encoding.ASCII.GetBytes(header);
                await stream.WriteAsync(k);
                await stream.WriteAsync(content);
                await stream.FlushAsync();
            }
            catch { /* connection dropped - does not matter */ }
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _listener.Stop(); } catch { }
    }
}
