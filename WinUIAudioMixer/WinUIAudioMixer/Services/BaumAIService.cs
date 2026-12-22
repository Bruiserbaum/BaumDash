using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using WinUIAudioMixer.Models;

namespace WinUIAudioMixer.Services;

/// <summary>
/// Talks to a BaumAI server: chat, speech-to-text and device pairing.
/// Settings are read on every call, so saving them takes effect without a restart.
/// </summary>
public sealed class BaumAIService : IDisposable
{
    private const string ConfigFile         = "baumai-config.json";
    private const int    MaxHistoryMessages = 20;

    // The server may try several models in turn, each with its own 90 s limit.
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromMinutes(5) };

    private readonly List<(string Role, string Content)> _history = new();

    public bool IsConfigured
    {
        get
        {
            var cfg = LoadConfig();
            return NormalizeUrl(cfg.Url) != null && !string.IsNullOrEmpty(cfg.Token);
        }
    }

    /// <summary>Sends a message along with the recent conversation and returns the reply.</summary>
    public async Task<string> ChatAsync(string message, CancellationToken ct = default)
    {
        // Use whichever chat model the user picked in BaumAI's own settings.
        string backend, model;
        using (var settings = await SendAsync(HttpMethod.Get, "api/settings", null, ct))
        {
            backend = GetString(settings.RootElement, "chat_backend");
            model   = GetString(settings.RootElement, "chat_model");
        }

        var messages = _history
            .Append((Role: "user", Content: message))
            .Select(m => new { role = m.Role, content = m.Content });

        using var reply = await SendAsync(HttpMethod.Post, "api/chat",
            JsonBody(new { messages, backend, model }), ct);
        var answer = GetString(reply.RootElement, "message");

        _history.Add(("user", message));
        _history.Add(("assistant", answer));
        if (_history.Count > MaxHistoryMessages)
            _history.RemoveRange(0, _history.Count - MaxHistoryMessages);

        // BaumAI only proposes vault notes. Approving one needs the full BaumAI app.
        if (reply.RootElement.TryGetProperty("pending_vault_write", out var pending) &&
            pending.ValueKind == JsonValueKind.Object)
            answer += "\n\n(Nothing was saved. Notes can only be approved in the BaumAI app.)";

        return answer;
    }

    /// <summary>Turns a WAV recording into text. Returns an empty string if no speech was found.</summary>
    public async Task<string> TranscribeAsync(byte[] wav, CancellationToken ct = default)
    {
        var audio = new ByteArrayContent(wav);
        audio.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
        var form = new MultipartFormDataContent { { audio, "audio", "speech.wav" } };

        using var doc = await SendAsync(HttpMethod.Post, "api/transcribe", form, ct);
        return GetString(doc.RootElement, "text").Trim();
    }

    /// <summary>Exchanges a one-time pairing code for a device token.</summary>
    public static async Task<string> PairAsync(string url, string code, CancellationToken ct = default)
    {
        var baseUri = NormalizeUrl(url) ?? throw new Exception("Enter a valid server URL first.");
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(baseUri, "api/auth/pair/complete"))
        {
            Content = JsonBody(new { code, device_name = $"BaumDash ({Environment.MachineName})" }),
        };
        using var doc = await SendAsync(http, request, ct);
        return GetString(doc.RootElement, "token");
    }

    public static BaumAIConfig LoadConfig()
    {
        BaumAIConfig cfg;
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, ConfigFile);
            cfg = (File.Exists(path)
                ? JsonSerializer.Deserialize<BaumAIConfig>(
                    File.ReadAllText(path),
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                : null) ?? new BaumAIConfig();
        }
        catch { cfg = new BaumAIConfig(); }

        cfg.Token = SecureStorage.Load().BaumAIToken;
        return cfg;
    }

    public void Dispose() => _http.Dispose();

    // ── Helpers ───────────────────────────────────────────────────────────────

    /// <summary>Accepts "host:8100" as well as a full URL. Returns null if it isn't usable.</summary>
    private static Uri? NormalizeUrl(string? url)
    {
        url = url?.Trim().TrimEnd('/');
        if (string.IsNullOrEmpty(url)) return null;
        if (!url.Contains("://")) url = "http://" + url;
        return Uri.TryCreate(url + "/", UriKind.Absolute, out var uri) &&
               (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            ? uri
            : null;
    }

    private async Task<JsonDocument> SendAsync(
        HttpMethod method, string path, HttpContent? content, CancellationToken ct)
    {
        var cfg     = LoadConfig();
        var baseUri = NormalizeUrl(cfg.Url) ?? throw new Exception("The BaumAI server URL is missing or invalid.");

        using var request = new HttpRequestMessage(method, new Uri(baseUri, path)) { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", cfg.Token);
        return await SendAsync(_http, request, ct);
    }

    private static async Task<JsonDocument> SendAsync(
        HttpClient http, HttpRequestMessage request, CancellationToken ct)
    {
        string body;
        HttpStatusCode status;
        try
        {
            using var resp = await http.SendAsync(request, ct);
            status = resp.StatusCode;
            body   = await resp.Content.ReadAsStringAsync(ct);
        }
        catch (HttpRequestException ex)
        {
            throw new Exception($"Can't reach BaumAI at {request.RequestUri!.GetLeftPart(UriPartial.Authority)}: {ex.Message}", ex);
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new Exception("BaumAI took too long to respond.", ex);
        }

        if (status == HttpStatusCode.Unauthorized)
            throw new Exception("BaumAI rejected this device. Pair it again in Settings → BAUM AI.");

        // A login page in front of the server answers with HTML.
        if (body.TrimStart().StartsWith('<'))
            throw new Exception(
                $"The server sent a web page instead of an answer (HTTP {(int)status}). " +
                "Check the server URL in Settings → BAUM AI.");

        if ((int)status is < 200 or > 299)
            throw new Exception($"HTTP {(int)status}: {ErrorDetail(body)}");

        try { return JsonDocument.Parse(body); }
        catch (JsonException ex) { throw new Exception("BaumAI sent a response BaumDash couldn't read.", ex); }
    }

    private static string ErrorDetail(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("detail", out var d))
                return d.ValueKind == JsonValueKind.String ? d.GetString()! : d.GetRawText();
        }
        catch { }
        return body;
    }

    private static StringContent JsonBody(object value) =>
        new(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json");

    private static string GetString(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
}
