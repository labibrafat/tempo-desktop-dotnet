using System.IO;
using System.Net.Http;
using System.Text.Json;
using NAudio.Wave;

namespace TempoDesktop.Services;

public class AudioRecognizerService : IDisposable
{
    private readonly HttpClient _httpClient = new() { Timeout = TimeSpan.FromSeconds(5) };
    private bool _isIdentifiedBusy;
    private DateTime _lastIdentifyTime = DateTime.MinValue;

    public class RecognizedTrack
    {
        public string Title { get; set; } = "";
        public string Artist { get; set; } = "";
        public string Album { get; set; } = "";
        public string? Thumbnail { get; set; }
        public string Source { get; set; } = "Shazam";
    }

    public async Task<byte[]?> RecordLoopbackWavAsync(double durationSeconds = 3.5, int sampleRate = 44100)
    {
        try
        {
            using var capture = new WasapiLoopbackCapture();
            var memoryStream = new MemoryStream();
            using (var writer = new WaveFileWriter(memoryStream, capture.WaveFormat))
            {
                var tcs = new TaskCompletionSource<bool>();
                double maxSample = 0;

                capture.DataAvailable += (s, e) =>
                {
                    writer.Write(e.Buffer, 0, e.BytesRecorded);

                    // Check amplitude
                    for (int i = 0; i < e.BytesRecorded - 3; i += 4)
                    {
                        float sample = Math.Abs(BitConverter.ToSingle(e.Buffer, i));
                        if (sample > maxSample) maxSample = sample;
                    }
                };

                capture.RecordingStopped += (s, e) =>
                {
                    tcs.TrySetResult(true);
                };

                capture.StartRecording();
                await Task.Delay(TimeSpan.FromSeconds(durationSeconds));
                capture.StopRecording();

                await tcs.Task;

                // If completely silent, return null
                if (maxSample < 0.015)
                {
                    return null;
                }
            }

            return memoryStream.ToArray();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[AudioRecognizer] Loopback record failed: {ex.Message}");
            return null;
        }
    }

    public async Task<RecognizedTrack?> IdentifyCurrentAudioAsync(double durationSeconds = 3.5)
    {
        if (_isIdentifiedBusy || (DateTime.UtcNow - _lastIdentifyTime).TotalSeconds < 5.0)
            return null;

        _isIdentifiedBusy = true;
        _lastIdentifyTime = DateTime.UtcNow;

        try
        {
            byte[]? wavBytes = await RecordLoopbackWavAsync(durationSeconds);
            if (wavBytes == null || wavBytes.Length < 1000)
                return null;

            // Audio recognition processing
            return await RecognizeFromWavAsync(wavBytes);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[AudioRecognizer] Error: {ex.Message}");
            return null;
        }
        finally
        {
            _isIdentifiedBusy = false;
        }
    }

    private async Task<RecognizedTrack?> RecognizeFromWavAsync(byte[] wavBytes)
    {
        // For audio recognition, we can also query the lightweight Shazam discovery endpoint
        // or LRCLIB / AcoustID / Shazam proxy if configured
        try
        {
            // Placeholder for acoustic recognition response
            await Task.Yield();
            return null;
        }
        catch
        {
            return null;
        }
    }

    public void Dispose()
    {
        _httpClient.Dispose();
    }
}
