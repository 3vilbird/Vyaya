using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using Vyaya.Models;

namespace Vyaya.Services;

public class LocalWebServerService : ILocalWebServerService
{
    private const int MaxHeaderBytes = 16 * 1024;
    private const int MaxJsonBodyBytes = 128 * 1024;
    private const int MaxCsvUploadBytes = 10 * 1024 * 1024;
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(15);

    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);
    private readonly LocalWebSessionAuth _auth = new();
    private readonly LocalWebApiHandler _apiHandler;
    private readonly Func<string?> _localIpProvider;

    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptLoopTask;

    public event EventHandler<LocalWebServerStatus>? StatusChanged;
    public event EventHandler? DataChanged;

    public LocalWebServerStatus CurrentStatus { get; private set; } = new();

    public bool IsRunning => CurrentStatus.IsRunning;

    public LocalWebServerService(
        IExpenseService expenseService,
        ICategoryService categoryService,
        IExpenseReportService reportService,
        ICsvImportService csvImportService,
        IExportService exportService,
        ISmsReaderService smsReaderService,
        Func<string, Task<string?>>? assetLoader = null,
        Func<string?>? localIpProvider = null)
    {
        _localIpProvider = localIpProvider ?? GetLocalLanIpv4;
        _apiHandler = new LocalWebApiHandler(
            expenseService,
            categoryService,
            reportService,
            csvImportService,
            exportService,
            smsReaderService,
            _auth,
            NotifyDataChanged,
            assetLoader ?? LoadBundledWebAssetAsync);
    }

    public void NotifyDataChanged()
    {
        DataChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task<LocalWebServerStatus> StartAsync(int port = 8080)
    {
        await _lifecycleLock.WaitAsync();
        try
        {
            if (IsRunning)
                return CurrentStatus;

            UpdateStatus(new LocalWebServerStatus
            {
                State = LocalWebServerState.Starting,
                Port = port,
                Message = "Starting local web server..."
            });

            var cts = new CancellationTokenSource();
            var listener = new TcpListener(IPAddress.Any, port);
            listener.Start();

            int actualPort = ((IPEndPoint)listener.LocalEndpoint).Port;
            string? ip = _localIpProvider();
            string url = $"http://{ip ?? "127.0.0.1"}:{actualPort}";
            string pin = _auth.Reset();

            _cts = cts;
            _listener = listener;
            _acceptLoopTask = Task.Run(() => AcceptLoopAsync(listener, cts.Token));

            UpdateStatus(new LocalWebServerStatus
            {
                State = LocalWebServerState.Running,
                IpAddress = ip,
                Port = actualPort,
                Url = url,
                PinCode = pin,
                Message = ip != null
                    ? $"Running at {url}"
                    : $"Running on port {actualPort} — connect to Wi-Fi to access from your computer."
            });

            return CurrentStatus;
        }
        catch (Exception ex)
        {
            await StopInternalAsync();
            UpdateStatus(new LocalWebServerStatus
            {
                State = LocalWebServerState.Error,
                Port = port,
                Message = $"Failed to start server: {ex.Message}"
            });
            return CurrentStatus;
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    public async Task StopAsync()
    {
        await _lifecycleLock.WaitAsync();
        try
        {
            await StopInternalAsync();
            _auth.Clear();
            UpdateStatus(new LocalWebServerStatus
            {
                State = LocalWebServerState.Stopped,
                Message = "Web server is stopped."
            });
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    private async Task StopInternalAsync()
    {
        try { _cts?.Cancel(); } catch { }
        try { _listener?.Stop(); } catch { }

        if (_acceptLoopTask != null)
        {
            try { await _acceptLoopTask; } catch { }
            _acceptLoopTask = null;
        }

        _cts?.Dispose();
        _cts = null;
        _listener = null;
    }

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (SocketException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch
            {
                continue;
            }

            _ = Task.Run(() => HandleClientAsync(client, ct), ct);
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken serverCt)
    {
        using (client)
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(serverCt);
            timeoutCts.CancelAfter(RequestTimeout);
            var ct = timeoutCts.Token;

            try
            {
                await using var stream = client.GetStream();
                var remoteIp = (client.Client.RemoteEndPoint as IPEndPoint)?.Address;
                if (!LocalWebSessionAuth.IsAllowedClientIp(remoteIp))
                {
                    await WriteResponseAsync(
                        stream,
                        LocalWebHttpResponse.Json(403, "Forbidden", "{\"error\":\"Local network access only.\"}"),
                        ct);
                    return;
                }

                string clientIp = remoteIp?.IsIPv4MappedToIPv6 == true
                    ? remoteIp.MapToIPv4().ToString()
                    : (remoteIp?.ToString() ?? "unknown");

                var request = await ReadRequestAsync(stream, clientIp, ct);
                if (request == null)
                    return;

                var response = await _apiHandler.HandleAsync(request);
                await WriteResponseAsync(stream, response, ct);
            }
            catch (PayloadTooLargeException)
            {
                try
                {
                    await using var stream = client.GetStream();
                    await WriteResponseAsync(
                        stream,
                        LocalWebHttpResponse.Json(413, "Payload Too Large", "{\"error\":\"Request body exceeds allowed limit.\"}"),
                        CancellationToken.None);
                }
                catch { }
            }
            catch
            {
                // Keep server alive on malformed or dropped client connections.
            }
        }
    }

    private static async Task<LocalWebHttpRequest?> ReadRequestAsync(
        NetworkStream stream,
        string clientIp,
        CancellationToken ct)
    {
        var buffer = new byte[4096];
        using var headerStream = new MemoryStream();
        int headerEndIndex = -1;

        while (headerStream.Length < MaxHeaderBytes)
        {
            int read = await stream.ReadAsync(buffer, ct);
            if (read <= 0)
                return null;

            headerStream.Write(buffer, 0, read);
            headerEndIndex = FindHeaderTerminator(headerStream.GetBuffer(), (int)headerStream.Length);
            if (headerEndIndex >= 0)
                break;
        }

        if (headerEndIndex < 0)
            return null;

        var rawBytes = headerStream.ToArray();
        var headerText = Encoding.ASCII.GetString(rawBytes, 0, headerEndIndex);
        var lines = headerText.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length == 0)
            return null;

        var requestParts = lines[0].Split(' ', 3);
        if (requestParts.Length < 2)
            return null;

        var method = requestParts[0].ToUpperInvariant();
        var rawTarget = requestParts[1];
        var targetParts = rawTarget.Split('?', 2);
        var path = targetParts[0];
        var query = ParseQueryString(targetParts.Length == 2 ? targetParts[1] : string.Empty);

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 1; i < lines.Length; i++)
        {
            int colon = lines[i].IndexOf(':');
            if (colon <= 0)
                continue;

            var name = lines[i][..colon].Trim();
            var value = lines[i][(colon + 1)..].Trim();
            headers[name] = value;
        }

        var cookies = ParseCookies(headers.TryGetValue("Cookie", out var cookieHeader) ? cookieHeader : string.Empty);

        int contentLength = 0;
        if (headers.TryGetValue("Content-Length", out var lenStr) && int.TryParse(lenStr, out int parsedLen) && parsedLen > 0)
        {
            contentLength = parsedLen;
        }

        int maxBody = path == "/api/csv/analyze" ? MaxCsvUploadBytes : MaxJsonBodyBytes;
        if (contentLength > maxBody)
            throw new PayloadTooLargeException();

        var body = Array.Empty<byte>();
        if (contentLength > 0)
        {
            body = new byte[contentLength];
            int bodyStart = headerEndIndex + 4;
            int alreadyRead = Math.Min(contentLength, rawBytes.Length - bodyStart);
            if (alreadyRead > 0)
            {
                Buffer.BlockCopy(rawBytes, bodyStart, body, 0, alreadyRead);
            }

            int offset = alreadyRead;
            while (offset < contentLength)
            {
                int read = await stream.ReadAsync(body.AsMemory(offset, contentLength - offset), ct);
                if (read <= 0)
                    break;
                offset += read;
            }
        }

        return new LocalWebHttpRequest
        {
            Method = method,
            Path = path,
            Query = query,
            Headers = headers,
            Cookies = cookies,
            Body = body,
            ClientIp = clientIp
        };
    }

    private static int FindHeaderTerminator(byte[] buf, int length)
    {
        for (int i = 0; i <= length - 4; i++)
        {
            if (buf[i] == '\r' && buf[i + 1] == '\n' && buf[i + 2] == '\r' && buf[i + 3] == '\n')
                return i;
        }
        return -1;
    }

    private static Dictionary<string, string> ParseQueryString(string queryString)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrEmpty(queryString))
            return result;

        foreach (var pair in queryString.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = pair.Split('=', 2);
            var key = Uri.UnescapeDataString(kv[0].Replace('+', ' '));
            var value = kv.Length == 2 ? Uri.UnescapeDataString(kv[1].Replace('+', ' ')) : string.Empty;
            result[key] = value;
        }
        return result;
    }

    private static Dictionary<string, string> ParseCookies(string cookieHeader)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(cookieHeader))
            return result;

        foreach (var item in cookieHeader.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = item.IndexOf('=');
            if (eq <= 0)
                continue;

            var name = item[..eq].Trim();
            var value = item[(eq + 1)..].Trim();
            result[name] = value;
        }
        return result;
    }

    private static async Task WriteResponseAsync(NetworkStream stream, LocalWebHttpResponse response, CancellationToken ct)
    {
        var sb = new StringBuilder();
        sb.Append($"HTTP/1.1 {response.StatusCode} {response.ReasonPhrase}\r\n");
        sb.Append($"Content-Type: {response.ContentType}\r\n");
        sb.Append($"Content-Length: {response.Body.Length}\r\n");
        sb.Append("X-Content-Type-Options: nosniff\r\n");
        sb.Append("X-Frame-Options: DENY\r\n");
        sb.Append("Referrer-Policy: no-referrer\r\n");
        sb.Append("Cache-Control: no-store\r\n");
        foreach (var (key, value) in response.ExtraHeaders)
        {
            sb.Append($"{key}: {value}\r\n");
        }
        sb.Append("Connection: close\r\n\r\n");

        var headerBytes = Encoding.ASCII.GetBytes(sb.ToString());
        await stream.WriteAsync(headerBytes, ct);
        if (response.Body.Length > 0)
        {
            await stream.WriteAsync(response.Body, ct);
        }
        await stream.FlushAsync(ct);
    }

    public static string? GetLocalLanIpv4()
    {
        try
        {
            var candidates = NetworkInterface.GetAllNetworkInterfaces()
                .Where(ni => ni.OperationalStatus == OperationalStatus.Up &&
                             ni.NetworkInterfaceType != NetworkInterfaceType.Loopback &&
                             ni.NetworkInterfaceType != NetworkInterfaceType.Tunnel &&
                             !IsCellularOrVirtualInterface(ni.Name))
                .OrderByDescending(ni =>
                    ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ||
                    ni.Name.Contains("wlan", StringComparison.OrdinalIgnoreCase) ||
                    ni.Name.Contains("ap", StringComparison.OrdinalIgnoreCase) ||
                    ni.Name.Contains("eth", StringComparison.OrdinalIgnoreCase))
                .ToList();

            foreach (var ni in candidates)
            {
                foreach (var addr in ni.GetIPProperties().UnicastAddresses)
                {
                    if (addr.Address.AddressFamily != AddressFamily.InterNetwork)
                        continue;

                    var bytes = addr.Address.GetAddressBytes();
                    bool isPrivate = bytes[0] == 10 ||
                                     (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31) ||
                                     (bytes[0] == 192 && bytes[1] == 168);
                    if (isPrivate)
                        return addr.Address.ToString();
                }
            }
        }
        catch { }

        return null;
    }

    private static bool IsCellularOrVirtualInterface(string name)
    {
        return name.StartsWith("rmnet", StringComparison.OrdinalIgnoreCase) ||
               name.StartsWith("ccmni", StringComparison.OrdinalIgnoreCase) ||
               name.StartsWith("pdp", StringComparison.OrdinalIgnoreCase) ||
               name.StartsWith("dummy", StringComparison.OrdinalIgnoreCase) ||
               name.StartsWith("sit", StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<string?> LoadBundledWebAssetAsync(string fileName)
    {
        try
        {
            await using var stream = await FileSystem.OpenAppPackageFileAsync($"web/{fileName}");
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return await reader.ReadToEndAsync();
        }
        catch
        {
            return null;
        }
    }

    private void UpdateStatus(LocalWebServerStatus status)
    {
        CurrentStatus = status;
        StatusChanged?.Invoke(this, status);
    }

    private sealed class PayloadTooLargeException : Exception
    {
    }
}
