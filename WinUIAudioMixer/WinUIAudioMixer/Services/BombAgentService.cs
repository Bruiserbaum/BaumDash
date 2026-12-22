using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using WinUIAudioMixer.Models;

namespace WinUIAudioMixer.Services;

/// <summary>
/// Chat client for the Baum AI "bomb agent" — an OpenAI-compatible
/// /v1/chat/completions endpoint (LM Studio, Ollama, or any other
/// OpenAI-compatible server). Keeps a rolling conversation history.
/// </summary>
public sealed class BombAgentService : IDisposable
{
    private readonly HttpClient _http;
    private readonly string     _model;
    private readonly List<Dictionary<string, string>> _messages = new();

    public bool   IsConfigured { get; }
    public string Model        => _model;
    public string Url          => _http.BaseAddress?.ToString() ?? "";

    public BombAgentService(BombAgentConfig cfg)
    {
        _model = string.IsNullOrWhiteSpace(cfg.Model) ? "bomb-agent" : cfg.Model;

        // A URL is required; the API key is optional — local servers like
        // LM Studio accept any value (or none) but most still expect the header.
        IsConfigured = !string.IsNullOrWhiteSpace(cfg.Url) &&
                       Uri.TryCreate(cfg.Url.Trim(), UriKind.Absolute, out _);

        _http = new HttpClient
        {
            BaseAddress = new Uri(IsConfigured ? cfg.Url.TrimEnd('/') : "http://localhost"),
            Timeout     = TimeSpan.FromMinutes(5),
        };
        if (!string.IsNullOrEmpty(cfg.ApiKey))
            _http.DefaultRequestHeaders.Authorization =
                new AuthenticationHeaderValue("Bearer", cfg.ApiKey);
    }

    public async Task<string> ChatAsync(string message, CancellationToken ct = default)
    {
        _messages.Add(new Dictionary<string, string> { ["role"] = "user", ["content"] = message });

        var body = JsonSerializer.Serialize(new { model = _model, messages = _messages });
        using var content = new StringContent(body, Encoding.UTF8, "application/json");
        var resp = await _http.PostAsync("/chat/completions", content, ct);
        var json = await resp.Content.ReadAsStringAsync(ct);

        if (!resp.IsSuccessStatusCode)
        {
            string detail = json;
            try
            {
                using var errDoc = JsonDocument.Parse(json);
                if (errDoc.RootElement.TryGetProperty("error", out var err) &&
                    err.TryGetProperty("message", out var m))
                    detail = m.GetString() ?? json;
            }
            catch (JsonException) { }
            _messages.RemoveAt(_messages.Count - 1); // don't keep failed message in history
            throw new Exception($"HTTP {(int)resp.StatusCode}: {detail}");
        }

        using var doc = JsonDocument.Parse(json);
        var text = doc.RootElement
            .GetProperty("choices")[0]
            .GetProperty("message")
            .GetProperty("content")
            .GetString() ?? "";

        _messages.Add(new Dictionary<string, string> { ["role"] = "assistant", ["content"] = text });
        return text;
    }

    public void ClearHistory() => _messages.Clear();

    public static BombAgentConfig? LoadConfig()
    {
        var secure = SecureStorage.Load();
        var path   = Path.Combine(AppContext.BaseDirectory, "bomb-agent-config.json");
        BombAgentConfig cfg;
        try
        {
            cfg = (File.Exists(path)
                ? JsonSerializer.Deserialize<BombAgentConfig>(
                    File.ReadAllText(path),
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                : null) ?? new BombAgentConfig();
        }
        catch { cfg = new BombAgentConfig(); }

        cfg.ApiKey = secure.BombAgentApiKey;
        return cfg;
    }

    public void Dispose() => _http.Dispose();
}