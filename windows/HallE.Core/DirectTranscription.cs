using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace HallE.Core;

public sealed partial class AccountClient
{
    private sealed record DirectReply(string Provider, string Model, string Text);
    private const int Rate = 16000;
    private const int PartSeconds = 12 * 60;

    // Keep the original WAV open read-only. Each request is a complete PCM WAV,
    // at most 23,040,044 bytes, with one continuous resampler across boundaries.
    public static IEnumerable<byte[]> SpeechParts(string path, CancellationToken cancellation, int seconds = PartSeconds)
    {
        if (seconds is < 1 or > PartSeconds) throw new ArgumentOutOfRangeException(nameof(seconds));
        using var reader = new WaveFileReader(path);
        var samples = reader.ToSampleProvider();
        if (samples.WaveFormat.Channels == 2) samples = new StereoToMonoSampleProvider(samples);
        if (samples.WaveFormat.Channels != 1) throw new InvalidDataException("Expected mono or stereo audio.");
        if (samples.WaveFormat.SampleRate != Rate) samples = new WdlResamplingSampleProvider(samples, Rate);
        var pcm = new SampleToWaveProvider16(samples);
        var buffer = new byte[32768];
        while (true)
        {
            using var part = new MemoryStream();
            var remaining = seconds * Rate * 2;
            using (var writer = new WaveFileWriter(part, pcm.WaveFormat))
            {
                while (remaining > 0)
                {
                    cancellation.ThrowIfCancellationRequested();
                    int count = pcm.Read(buffer, 0, Math.Min(buffer.Length, remaining));
                    if (count == 0) break;
                    writer.Write(buffer, 0, count);
                    remaining -= count;
                }
            }
            if (remaining == seconds * Rate * 2) yield break;
            yield return part.ToArray();
            if (remaining > 0) yield break;
        }
    }

    public async Task<TranscriptionResult> DirectTranscription(AccountCredentials owner, string path,
        Func<bool> authorized, IProgress<string>? progress, CancellationToken cancellation)
    {
        void Check()
        {
            cancellation.ThrowIfCancellationRequested();
            if (!authorized() || owner.ExpiresAt <= DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())
                throw new InvalidOperationException("ElevenLabs permission expired. Review Account before retrying.");
        }
        Check();
        using var preflight = new HttpRequestMessage(HttpMethod.Get, new Uri(endpoint, "auth/session"));
        preflight.Headers.Authorization = new AuthenticationHeaderValue("Bearer", owner.Token);
        using var identity = await http.SendAsync(preflight, cancellation);
        if (identity.StatusCode != HttpStatusCode.OK) throw new InvalidOperationException("Check your Imba sign-in and internet connection.");
        var session = await identity.Content.ReadFromJsonAsync<AccountSessionInfo>(Json, cancellation);
        if (session?.UserId != owner.UserId || !(session.ExpiresAt > DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()) ||
            session.Features?.DirectCloudTranscription != true)
            throw new InvalidOperationException("ElevenLabs is unavailable for this account.");
        Check();
        var text = new List<string>();
        var sources = new List<string>();
        foreach (var bytes in SpeechParts(path, cancellation))
        {
            Check();
            progress?.Report($"Imba · part {text.Count + 1}");
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(endpoint, "transcribe/direct"));
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", owner.Token);
            request.Headers.Add("X-Imba-Fallback", "speechmatics:us1");
            request.Content = new ByteArrayContent(bytes);
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
            // Never replay an uncertain POST. The service may already have consumed quota.
            using var response = await http.SendAsync(request, cancellation);
            if (response.StatusCode != HttpStatusCode.OK)
            {
                var code = await TryReadErrorCodeAsync(response);
                throw new InvalidOperationException(code switch
                {
                    "beta_monthly_quota_exceeded" => "Monthly Imba quota reached.",
                    "provider_busy" => "ElevenLabs is busy. Try again later.",
                    _ => $"Transcription failed ({(int)response.StatusCode}). Check usage before retrying."
                });
            }
            var reply = await response.Content.ReadFromJsonAsync<DirectReply>(Json, cancellation);
            Check();
            if (string.IsNullOrWhiteSpace(reply?.Text))
                throw new InvalidDataException("No usable text. Check the recording before retrying.");
            sources.Add((reply.Provider, reply.Model) switch
            {
                ("elevenlabs", "scribe_v2") => "ElevenLabs Scribe v2",
                ("speechmatics", "melia-1") => "Speechmatics Melia-1",
                _ => throw new InvalidDataException("Unexpected transcription provider.")
            });
            text.Add(reply.Text.Trim());
        }
        if (text.Count == 0) throw new InvalidDataException("No recorded audio.");
        return new TranscriptionResult(string.Join("\n\n", text), string.Join(" + ", sources.Distinct()));
    }
}
