namespace WBTunes.Audio;

/// <summary>Turns an audio file into a loudness outline that is cheap enough to draw on every playback tick.</summary>
public static class WaveformReader
{
    // Enough for the shape of the loudness; decoding at full rate would only cost time.
    private const int SampleRate = 4000;
    private const int SamplesPerWindow = 200;

    /// <summary>Returns <paramref name="bars"/> values from 0 to 1, or an empty array when the audio can't be decoded.</summary>
    public static async Task<float[]> ReadAsync(string path, int bars, CancellationToken cancellationToken)
    {
        using var process = MediaTools.Start("ffmpeg", new[] { "-v", "error", "-nostdin", "-i", path, "-vn", "-ac", "1", "-ar", SampleRate.ToString(), "-f", "s16le", "-" });
        try { process.PriorityClass = System.Diagnostics.ProcessPriorityClass.BelowNormal; } catch (InvalidOperationException) { } catch (System.ComponentModel.Win32Exception) { }
        using var registration = cancellationToken.Register(() => MediaTools.Kill(process));
        var errors = process.StandardError.ReadToEndAsync(CancellationToken.None);
        var windows = new List<float>(); var buffer = new byte[64 * 1024];
        double squares = 0; int samples = 0, pending = -1;
        try
        {
            int read;
            while ((read = await process.StandardOutput.BaseStream.ReadAsync(buffer, cancellationToken)) > 0)
                for (var i = 0; i < read; i++)
                {
                    if (pending < 0) { pending = buffer[i]; continue; }
                    double sample = (short)(pending | buffer[i] << 8) / 32768d; pending = -1;
                    squares += sample * sample;
                    if (++samples == SamplesPerWindow) { windows.Add((float)Math.Sqrt(squares / samples)); squares = 0; samples = 0; }
                }
        }
        catch (IOException) when (cancellationToken.IsCancellationRequested) { }
        if (samples > 0) windows.Add((float)Math.Sqrt(squares / samples));
        try { await process.WaitForExitAsync(CancellationToken.None); await errors; } catch (InvalidOperationException) { }
        cancellationToken.ThrowIfCancellationRequested();
        return Reduce(windows, bars);
    }

    /// <summary>Fits loudness windows to a bar count and scales them so the loudest bar reaches 1.</summary>
    public static float[] Reduce(IReadOnlyList<float> windows, int bars)
    {
        if (windows.Count == 0 || bars <= 0) return Array.Empty<float>();
        var result = new float[bars]; var loudest = 0f;
        for (var bar = 0; bar < bars; bar++)
        {
            var start = (int)((long)bar * windows.Count / bars);
            var end = Math.Max(start + 1, (int)((long)(bar + 1) * windows.Count / bars));
            var sum = 0f;
            for (var i = start; i < end; i++) sum += windows[i];
            result[bar] = sum / (end - start);
            loudest = Math.Max(loudest, result[bar]);
        }
        if (loudest > 0) for (var bar = 0; bar < bars; bar++) result[bar] /= loudest;
        return result;
    }
}
