using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace WBTunes.Audio;

public static class MediaTools
{
    public static string Resolve(string name)
    {
        var setting = Environment.GetEnvironmentVariable("WBTUNES_" + name.ToUpperInvariant());
        if (!string.IsNullOrWhiteSpace(setting))
            return File.Exists(setting) ? setting : throw new FileNotFoundException($"Configured {name} does not exist.", setting);
        foreach (var directory in new[] { Path.Combine(AppContext.BaseDirectory, "tools"), AppContext.BaseDirectory }
                     .Concat((Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)))
        {
            var candidate = Path.Combine(directory.Trim('"'), name + ".exe");
            if (File.Exists(candidate))
                return candidate;
        }
        throw new FileNotFoundException($"{name} is required. Put {name}.exe in the application's tools folder, add it to PATH, or set WBTUNES_{name.ToUpperInvariant()}.");
    }

    internal static Process Start(string tool, IEnumerable<string> arguments)
    {
        var info = new ProcessStartInfo(Resolve(tool)) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        // ffmpeg/ffprobe always write UTF-8; without this, redirected output is decoded with the console codepage and accented tags turn into mojibake.
        info.StandardOutputEncoding = Encoding.UTF8;
        info.StandardErrorEncoding = Encoding.UTF8;
        foreach (var argument in arguments)
            info.ArgumentList.Add(argument);
        return Process.Start(info) ?? throw new IOException($"Could not start {tool}.");
    }

    internal static async Task<string> RunAsync(string tool, IEnumerable<string> arguments, CancellationToken cancellationToken)
    {
        using var process = Start(tool, arguments);
        using var registration = cancellationToken.Register(() => Kill(process));
        var stdout = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderr = process.StandardError.ReadToEndAsync(cancellationToken);
        try
        {
            await process.WaitForExitAsync(cancellationToken);
            var output = await stdout;
            var error = await stderr;
            if (process.ExitCode != 0)
                throw new IOException($"{tool} could not process this audio. Protected/DRM files are not supported. {error[..Math.Min(1400, error.Length)]}");
            return output;
        }
        catch (OperationCanceledException)
        {
            Kill(process);
            // Wait until the encoder releases its output before conversion cleanup deletes the temporary file.
            await process.WaitForExitAsync(CancellationToken.None);
            try
            {
                await Task.WhenAll(stdout, stderr);
            }
            catch (OperationCanceledException) { }
            throw;
        }
    }

    internal static void Kill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(true);
                // Termination is quick; waiting means the file it was reading is closed when this returns.
                process.WaitForExit(2000);
            }
        }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
    }
}

public sealed class AudioMetadata
{
    public string Title { get; init; } = "";
    public string Artist { get; init; } = "";
    public string Album { get; init; } = "";
    public string AlbumArtist { get; init; } = "";
    public string Genre { get; init; } = "";
    public string Composer { get; init; } = "";
    public string Grouping { get; init; } = "";
    public int TrackNumber
    {
        get; init;
    }
    public int DiscNumber
    {
        get; init;
    }
    public int Year
    {
        get; init;
    }
    public long DurationMs
    {
        get; init;
    }
    public int SampleRate
    {
        get; init;
    }
    public int Channels
    {
        get; init;
    }
    public int BitsPerSample
    {
        get; init;
    }
    public int BitRateKbps
    {
        get; init;
    }

    public string Codec { get; init; } = "";
    /// <summary>Worded as iTunes words it, so a song reads and filters the same however it reached the library.</summary>
    public string DescribeKind(string path)
    {
        var format = Codec.ToLowerInvariant() switch
        {
            "flac" => "FLAC", "alac" => "Apple Lossless", "aac" => "AAC", "mp3" => "MPEG",
            "vorbis" => "Ogg Vorbis", "opus" => "Opus", "wma2" or "wmav1" => "WMA",
            var c when c.StartsWith("pcm_") => Path.GetExtension(path).TrimStart('.').ToUpperInvariant(),
            _ => Path.GetExtension(path).TrimStart('.').ToUpperInvariant()
        };
        return string.IsNullOrWhiteSpace(format) ? "Audio file" : format + " audio file";
    }
    public static async Task<AudioMetadata> ReadAsync(string path, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(path))
            throw new FileNotFoundException("The audio file could not be found.", path);
        var json = await MediaTools.RunAsync("ffprobe", new[] { "-v", "error", "-show_format", "-show_streams", "-of", "json", path }, cancellationToken);
        using var document = JsonDocument.Parse(json);
        if (!document.RootElement.TryGetProperty("streams", out var streams) ||
            !streams.EnumerateArray().Any(s => s.TryGetProperty("codec_type", out var t) && t.GetString() == "audio"))
            throw new InvalidDataException("This file does not contain a supported audio stream.");
        var tags = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var audio = streams.EnumerateArray().First(s => s.TryGetProperty("codec_type", out var type) && type.GetString() == "audio");
        int StreamNumber(string name) => audio.TryGetProperty(name, out var element) && int.TryParse(element.ToString(), out var value) ? value : 0;
        var format = document.RootElement.GetProperty("format");
        foreach (var stream in streams.EnumerateArray())
            if (stream.TryGetProperty("tags", out var streamTags))
                ReadTags(streamTags);
        if (format.TryGetProperty("tags", out var formatTags))
            ReadTags(formatTags);
        void ReadTags(JsonElement source)
        {
            foreach (var tag in source.EnumerateObject())
                tags[tag.Name] = tag.Value.GetString() ?? "";
        }
        string Tag(params string[] names) => names.Select(n => tags.GetValueOrDefault(n)).FirstOrDefault(v => !string.IsNullOrEmpty(v)) ?? "";
        int Number(string value) => int.TryParse(value.Split('/')[0], out var number) ? number : 0;
        double.TryParse(format.TryGetProperty("duration", out var duration) ? duration.GetString() : "0", System.Globalization.CultureInfo.InvariantCulture, out var seconds);
        return new AudioMetadata
        {
            Title = Tag("title") is { Length: > 0 } title ? title : Path.GetFileNameWithoutExtension(path),
            Artist = Tag("artist"),
            Album = Tag("album"),
            AlbumArtist = Tag("album_artist", "albumartist"),
            Genre = Tag("genre"),
            Composer = Tag("composer"),
            Grouping = Tag("grouping", "contentgroup"),
            TrackNumber = Number(Tag("track")),
            DiscNumber = Number(Tag("disc")),
            Year = Number(Tag("date", "year").Split('-')[0]),
            DurationMs = (long)(seconds * 1000),
            SampleRate = StreamNumber("sample_rate"),
            Channels = StreamNumber("channels"),
            BitsPerSample = StreamNumber("bits_per_raw_sample") is > 0 and var rawBits ? rawBits : StreamNumber("bits_per_sample"),
            Codec = audio.TryGetProperty("codec_name", out var codec) ? codec.GetString() ?? "" : "",
            BitRateKbps = (StreamNumber("bit_rate") is > 0 and var bitrate ? bitrate : format.TryGetProperty("bit_rate", out var formatRate) && int.TryParse(formatRate.ToString(), out var b) ? b : 0) / 1000
        };
    }
}
