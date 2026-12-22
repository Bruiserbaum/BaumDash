namespace WinUIAudioMixer.Models;

/// <summary>
/// Configuration for the Baum AI "bomb agent" — any OpenAI-compatible
/// /chat/completions endpoint (LM Studio, Ollama, OpenWebUI, etc.).
/// ApiKey lives in the DPAPI-encrypted secure store, never in this JSON file.
/// </summary>
public sealed class BombAgentConfig
{
    public string Url   { get; set; } = "http://localhost:1234/v1";
    public string Model { get; set; } = "bomb-agent";
    public string ApiKey { get; set; } = "";
}