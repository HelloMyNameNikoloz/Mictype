using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json.Serialization;

namespace MicType.Services;

public sealed class OllamaService : IDisposable
{
    private readonly HttpClient _http = new() { BaseAddress = new Uri("http://127.0.0.1:11434"), Timeout = TimeSpan.FromSeconds(12) };

    public async Task WarmAsync(string model)
    {
        try
        {
            using var response = await _http.PostAsJsonAsync("/api/generate", new
            {
                model,
                prompt = "",
                stream = false,
                keep_alive = "2h"
            });
            response.EnsureSuccessStatusCode();
        }
        catch { }
    }

    public async Task UnloadAsync(string model)
    {
        try
        {
            using var response = await _http.PostAsJsonAsync("/api/generate", new
            {
                model,
                prompt = "",
                stream = false,
                keep_alive = 0
            });
            response.EnsureSuccessStatusCode();
        }
        catch { }
    }

    public async Task<string> RewriteAsync(string transcript, RewriteMode mode, string model, bool keepWarm = true)
    {
        if (mode == RewriteMode.Literal || string.IsNullOrWhiteSpace(transcript)) return transcript;
        var instruction = mode switch
        {
            RewriteMode.Clean => "Correct punctuation, capitalization, obvious speech-recognition errors, and accidental repeated words. Preserve every idea and keep the speaker's wording. Do not reorganize or paraphrase.",
            RewriteMode.Polish => "Polish spoken dictation into natural written text. Fix grammar, punctuation, false starts, filler words, and small clarity issues. Preserve the speaker's tone, wording, intent, level of detail, and order of ideas. You may make only small local rewrites. Never add facts, explanations, or a different interpretation.",
            RewriteMode.Smart => "Rewrite the dictation into clear, concise written text. Preserve all facts and intent, but you may reorganize and paraphrase for clarity. Never invent information.",
            _ => "Return the transcript unchanged."
        };
        // GPT-OSS consumes part of num_predict for its mandatory low-effort reasoning,
        // so leave enough room for both the trace and the short final answer.
        var maxTokens = Math.Clamp(transcript.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length * 3 + 280, 320, 768);
        var request = new
        {
            model,
            system = instruction + " Return only the final text, without commentary, labels, or quotation marks.",
            prompt = transcript,
            stream = false,
            think = "low",
            keep_alive = keepWarm ? "2h" : "0",
            options = new { temperature = 0, num_predict = maxTokens, num_ctx = 2048 }
        };
        try
        {
            using var response = await _http.PostAsJsonAsync("/api/generate", request);
            response.EnsureSuccessStatusCode();
            var result = await response.Content.ReadFromJsonAsync<OllamaResponse>();
            var value = result?.Response?.Trim().Trim('"') ?? "";
            return string.IsNullOrWhiteSpace(value) ? transcript : value;
        }
        catch { return transcript; }
    }

    private sealed class OllamaResponse { [JsonPropertyName("response")] public string? Response { get; set; } }
    public void Dispose() => _http.Dispose();
}
