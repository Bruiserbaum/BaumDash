using NAudio.Utils;
using NAudio.Wave;

namespace WinUIAudioMixer.Services;

/// <summary>Records one spoken message from the default Windows microphone.</summary>
public static class VoiceRecorder
{
    private const int SampleRate = 16000;   // what Whisper works with internally

    /// <summary>
    /// Records until the speaker pauses or <paramref name="stop"/> is cancelled.
    /// Returns a WAV file, or null if it timed out without hearing any speech.
    /// </summary>
    public static Task<byte[]?> RecordAsync(CancellationToken stop) => Task.Run(async () =>
    {
        var endpointer = new SpeechEndpointer(SampleRate);
        var finished   = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        using var wav    = new MemoryStream();
        using var waveIn = new WaveInEvent
        {
            DeviceNumber       = -1,   // the Windows default input device
            WaveFormat         = new WaveFormat(SampleRate, 16, 1),
            BufferMilliseconds = 50,
        };

        using (var writer = new WaveFileWriter(new IgnoreDisposeStream(wav), waveIn.WaveFormat))
        {
            waveIn.DataAvailable += (_, e) =>
            {
                writer.Write(e.Buffer, 0, e.BytesRecorded);
                if (endpointer.Add(e.Buffer.AsSpan(0, e.BytesRecorded)) || stop.IsCancellationRequested)
                    waveIn.StopRecording();
            };
            waveIn.RecordingStopped += (_, e) =>
            {
                if (e.Exception != null) finished.TrySetException(e.Exception);
                else finished.TrySetResult();
            };

            waveIn.StartRecording();
            await finished.Task;
        }

        // When the user ends it by hand, let the server decide whether there was speech.
        return endpointer.HeardSpeech || stop.IsCancellationRequested ? wav.ToArray() : null;
    });
}
