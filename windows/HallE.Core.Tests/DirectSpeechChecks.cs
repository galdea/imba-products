using HallE.Core;
using NAudio.Wave;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;

internal static class DirectSpeechChecks
{
    public static void Tone(string path, int rate = 48000)
    {
        using var writer = new WaveFileWriter(path, new WaveFormat(rate, 16, 2));
        for (int i = 0; i < rate * 2; i++)
        {
            var value = (float)(0.2 * Math.Sin(i * 440 * 2 * Math.PI / rate));
            writer.WriteSample(value);
            writer.WriteSample(value);
        }
    }

    public static async Task Run(string root, Action<bool,string> check)
    {
        var path = Path.Combine(root, "synthetic.wav");
        Tone(path);
        var hash = SHA256.HashData(File.ReadAllBytes(path));
        var parts = AccountClient.SpeechParts(path, default, 1).ToArray();
        check(parts.Length == 2 && parts.All(p => p.Length <= 32100), "ElevenLabs splits stereo at complete WAV boundaries");
        foreach (var part in parts)
        {
            using var wav = new WaveFileReader(new MemoryStream(part));
            check(wav.WaveFormat.SampleRate == 16000 && wav.WaveFormat.Channels == 1 &&
                wav.WaveFormat.BitsPerSample == 16 && wav.TotalTime.TotalSeconds > .99 &&
                part.Skip(48).Any(b => b != 0), "ElevenLabs 16 kHz mono audio retained");
        }
        var owner = new AccountCredentials("owner", "synthetic", DateTimeOffset.UtcNow.AddMinutes(30).ToUnixTimeMilliseconds(), null);
        var handler = new SpeechHandler();
        using var api = new AccountClient("https://speech.example.test", handler);
        Task<TranscriptionResult> Send(Func<bool> allowed, CancellationToken token = default) =>
            api.DirectTranscription(owner, path, allowed, null, token);
        async Task Fails(Func<bool> allowed, string name, CancellationToken token = default)
        {
            try { await Send(allowed, token); }
            catch (Exception ex) when (ex is InvalidOperationException or InvalidDataException or HttpRequestException or OperationCanceledException)
            { check(true, name); return; }
            throw new Exception("Unexpected success: " + name);
        }
        await Fails(() => false, "No consent");
        await Fails(() => true, "Cancelled before sending", new CancellationToken(true));
        check(handler.Requests == 0, "No network without permission");
        handler.Enabled = false;
        await Fails(() => true, "Disabled account");
        handler.Enabled = true;
        handler.User = "other";
        await Fails(() => true, "Wrong account");
        handler.User = "owner";
        var allowed = true;
        handler.OnSession = () => allowed = false;
        await Fails(() => allowed, "Permission withdrawn during preflight");
        check(handler.Posts == 0, "No audio for denied accounts");
        handler.OnSession = null;
        handler.Status = HttpStatusCode.TooManyRequests;
        await Fails(() => true, "Quota refusal");
        handler.Status = HttpStatusCode.OK;
        handler.Text = " ";
        await Fails(() => true, "Empty transcript rejected");
        handler.Drop = true;
        await Fails(() => true, "Ambiguous response not replayed");
        check(handler.Posts == 3, "No automatic duplicate uploads");
        handler.Drop = false;
        handler.Text = "Hola World";
        var result = await Send(() => true);
        check(result.Text == handler.Text && handler.Posts == 4, "Explicit retry saves mixed-language text");
        handler.Provider = "speechmatics";
        await Fails(() => true, "Reject mismatched provider and model");
        handler.Model = "melia-1";
        var backup = await Send(() => true);
        check(backup.Text == handler.Text && backup.Provider == "Speechmatics Melia-1", "Identify server fallback");
        check(hash.SequenceEqual(SHA256.HashData(File.ReadAllBytes(path))), "Original WAV remains identical");
    }

    private sealed class SpeechHandler : HttpMessageHandler
    {
        public int Requests, Posts;
        public string Provider = "elevenlabs", Model = "scribe_v2", User = "owner", Text = "test";
        public bool Enabled = true, Drop;
        public HttpStatusCode Status = HttpStatusCode.OK;
        public Action? OnSession;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Requests++;
            if (request.Headers.Authorization?.ToString() != "Bearer synthetic") throw new Exception("Auth");
            if (request.Method == HttpMethod.Get && request.RequestUri!.AbsolutePath == "/account/v1/auth/session")
            {
                OnSession?.Invoke();
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(new { userId = User,
                    expiresAt = 4102444800000L, features = new { directCloudTranscription = Enabled } }) };
            }
            Posts++;
            if (request.Method != HttpMethod.Post || request.RequestUri!.PathAndQuery != "/account/v1/transcribe/direct" ||
                request.Headers.GetValues("X-Imba-Fallback").Single() != "speechmatics:us1" ||
                request.Content?.Headers.ContentType?.MediaType != "audio/wav" ||
                !(await request.Content.ReadAsByteArrayAsync(token)).AsSpan().StartsWith("RIFF"u8)) throw new Exception("Audio contract");
            if (Drop) throw new HttpRequestException("Lost reply");
            return new(Status) { Content = JsonContent.Create(new { provider = Provider, model = Model, text = Text, error = "beta_monthly_quota_exceeded" }) };
        }
    }
}
