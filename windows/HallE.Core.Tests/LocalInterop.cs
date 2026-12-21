using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using HallE.Core;

// Only the disposable HTTPS workers in coordinator/scripts/account-native-smoke.mjs.
internal static class LocalInterop
{
    public static async Task Run(string path)
    {
        var fixture = JsonSerializer.Deserialize<JsonElement>(File.ReadAllBytes(path));
        using var pin = X509Certificate2.CreateFromPem(File.ReadAllText(fixture.GetProperty("certificate").GetString()!));
        AccountClient Open(JsonElement service)
        {
            var origin = new Uri(service.GetProperty("origin").GetString()!);
            if (origin.Scheme != "https" || origin.Host != "127.0.0.1" || origin.IsDefaultPort)
                throw new InvalidDataException("Expected disposable loopback worker");
            return new AccountClient(origin.AbsoluteUri, new HttpClientHandler {
                UseProxy = false, AllowAutoRedirect = false, UseCookies = false,
                ServerCertificateCustomValidationCallback = (request, cert, _, _) =>
                    request.RequestUri?.Authority == origin.Authority && cert != null && cert.Equals(pin)
            });
        }

        static string Token(JsonElement service, string name) => service.GetProperty(name).GetProperty("token").GetString()!;
        var free = fixture.GetProperty("phoneLibrary");
        using var reader = Open(free);
        var owner = Token(free, "desktop");
        var meetings = (await reader.Meetings(owner)).Meetings;
        foreach (var filename in new[] { "android-local-transcript.json", "android-long-local-transcript.json" })
        {
            var receipt = JsonSerializer.Deserialize<JsonElement>(File.ReadAllBytes(Path.Combine(Path.GetDirectoryName(path)!, filename)));
            var meeting = meetings.Single(m => m.Id == receipt.GetProperty("meetingId").GetString());
            var recording = meeting.Recordings!.Single(r => r.Id == receipt.GetProperty("recordingId").GetString());
            var text = await reader.RecordingText(owner, meeting, recording);
            var digest = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
            if (digest != receipt.GetProperty("sha256").GetString()) throw new InvalidDataException("Android text changed");
        }
        Console.WriteLine("PASS Windows Core read both Android transcripts including 8 MiB, exact SHA-256.");
        using var client = Open(fixture);
        var token = Token(fixture, "desktop");
        var wav = Path.Combine(Path.GetDirectoryName(path)!, "windows-synthetic.wav");
        DirectSpeechChecks.Tone(wav);
        var identity = await client.Session(token);
        var speech = await client.DirectTranscription(new AccountCredentials(identity.UserId, token, identity.ExpiresAt, null),
            wav, () => true, null, default);
        if (speech.Text != "Prueba de reunión. Test complete.") throw new InvalidDataException("Unexpected Scribe reply");
        Console.WriteLine("PASS Windows WAV → account worker → simulated Scribe v2 → bilingual text.");
        var local = new MeetingRecord { Title = "Windows QA", DurationSeconds = 70 };
        var id = Guid.Parse(local.Id).ToString();
        var import = Guid.NewGuid().ToString();
        const string body = "Reunión de validación sintética";
        await client.CreateMeeting(token, local, null);
        await client.Publish(token, id, import, body, confirmed: true);
        await client.Publish(token, id, import, body, confirmed: true);
        var result = await client.SearchMeetings(token, (await client.Meetings(token)).Meetings, "sintetica reunion");
        if (result.Incomplete || result.Matches.Single().Id != id) throw new InvalidDataException("Search failed");
        var copy = result.Matches.Single().Recordings!.Single();
        try
        {
            await client.Transcript(Token(fixture, "stranger"), id, import);
            throw new InvalidDataException("Foreign read allowed");
        }
        catch (AccountHttpException ex) when (ex.Status is 403 or 404) { }
        await client.DeleteTranscript(token, id, copy, "delete");
        var after = (await client.Meetings(Token(fixture, "mobile"))).Meetings.Single(m => m.Id == id);
        if (after.Recordings?.Any(r => r.Id == import && r.TranscriptAvailable) == true)
            throw new InvalidDataException("Deleted import still readable");
        Console.WriteLine("PASS Windows Core create, publish, replay, search, foreign denial and delete across sessions.");
    }
}
