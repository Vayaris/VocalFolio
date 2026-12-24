using NAudio.Wave;
using System.IO;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;

namespace ReunionLocale;

internal static class SpeechApi
{
    internal const string Model = "gpt-4o-transcribe-diarize";
    static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromMinutes(15)
    };

    internal static string[] Tracks(Meeting meeting)
    {
        var tracks = new[] { "pc", "mic" }.Where(track =>
            File.Exists(Path.Combine(meeting.Directory, track + ".wav"))).ToArray();
        if (tracks.Length == 0) throw new IOException("Aucune piste audio conservée pour cette réunion.");
        return tracks;
    }

    internal static async Task<List<Segment>> Transcribe(Meeting meeting, string[] tracks, int language,
        string key, Action<string,double> progress, CancellationToken ct, HttpClient? transport = null)
    {
        var result = new List<Segment>();
        for (int index = 0; index < tracks.Length; index++)
        {
            string track = tracks[index];
            using var reader = new WaveFileReader(Path.Combine(meeting.Directory, track + ".wav"));
            var format = reader.WaveFormat;
            int limit = 24_000_000 / format.BlockAlign * format.BlockAlign;
            int part = 0;
            while (reader.Position < reader.Length)
            {
                ct.ThrowIfCancellationRequested();
                double offset = reader.CurrentTime.TotalSeconds;
                double percent = 99d * (index + (double)reader.Position / reader.Length) / tracks.Length;
                progress($"OpenAI · piste {index+1}/{tracks.Length} · extrait {++part}", percent);
                using var buffer = new MemoryStream();
                using (var wav = new WaveFileWriter(new NAudio.Utils.IgnoreDisposeStream(buffer),format))
                {
                    int remaining = (int)Math.Min(limit, reader.Length - reader.Position);
                    byte[] block = new byte[65536];
                    while (remaining > 0)
                    {
                        ct.ThrowIfCancellationRequested();
                        int read = reader.Read(block,0,Math.Min(remaining,block.Length));
                        if (read == 0) throw new EndOfStreamException("Piste incomplète.");
                        wav.Write(block,0,read);
                        remaining -= read;
                    }
                }
                buffer.Position = 0;
                using var request = new HttpRequestMessage(HttpMethod.Post,"https://api.openai.com/v1/audio/transcriptions");
                request.Headers.Authorization = new("Bearer", key);
                var form = new MultipartFormDataContent();
                request.Content = form;
                form.Add(new StringContent(Model),"model");
                form.Add(new StringContent("diarized_json"),"response_format");
                form.Add(new StringContent("auto"),"chunking_strategy");
                if (language is 0 or 1) form.Add(new StringContent(language == 0 ? "fr" : "en"),"language");
                var audio = new StreamContent(buffer);
                audio.Headers.ContentType = new("audio/wav");
                form.Add(audio,"file","audio.wav");
                using var response = await (transport ?? Client).SendAsync(request,ct).ConfigureAwait(false);
                await ChatAccount.CheckResponse(response,ct);
                var body = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
                foreach (var item in body.GetProperty("segments").EnumerateArray())
                {
                    string speaker = item.GetProperty("speaker").ToString();
                    string text = item.GetProperty("text").GetString()?.Trim() ?? "";
                    if (text.Length == 0) continue;
                    result.Add(new Segment
                    {
                        Track = track, Text = text,
                        Start = offset + item.GetProperty("start").GetDouble(),
                        End = offset + item.GetProperty("end").GetDouble(),
                        VoiceId = track == "mic" ? "me" : $"api-{part}-{speaker}",
                        Speaker = track == "mic" ? "Moi" : part == 1 ? $"Voix {speaker}" : $"Voix {speaker} · extrait {part}",
                        Warning = track == "pc" && part > 1 ? "Vérifier la voix" : ""
                    });
                }
            }
        }
        if (result.Count == 0) throw new InvalidDataException("Aucune parole détectée. Audio conservé.");
        return result.OrderBy(row => row.Start).ToList();
    }
}
