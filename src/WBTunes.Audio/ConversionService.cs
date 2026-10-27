namespace WBTunes.Audio;

public sealed record ConversionOptions
{
    /// <summary>"bitrate" uses a target average rate; "vbr" uses the native AAC encoder's average-bitrate VBR mode.</summary>
    public string RateMode { get; init; } = "bitrate";
    public int? BitRateKbps
    {
        get; init;
    }
    public int? SampleRate
    {
        get; init;
    }
    public int? Channels
    {
        get; init;
    }
    /// <summary>Null preserves source depth for FLAC/ALAC; WAV/AIFF default to 24 bits.</summary>
    public int? PcmBits
    {
        get; init;
    }
    public IReadOnlyDictionary<string, string>? MetadataTags
    {
        get; init;
    }
}

public sealed class ConversionService
{
    public static IReadOnlyList<string> Formats { get; } = new[] { "mp3", "aac", "flac", "wav", "alac", "aiff" };
    public static IReadOnlyList<int> SampleRates { get; } = new[] { 44100, 48000, 88200, 96000, 192000 };
    public static IReadOnlyList<int> Mp3BitRates { get; } = new[] { 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320 };

    public Task<string> ConvertAsync(string input, string outputDirectory, string format, CancellationToken cancellationToken = default)
        => ConvertAsync(input, outputDirectory, format, new ConversionOptions(), cancellationToken);

    public async Task<string> ConvertAsync(string input, string outputDirectory, string format, ConversionOptions settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        input = Path.GetFullPath(input);
        if (!File.Exists(input))
            throw new FileNotFoundException("The source audio file could not be found.", input);
        format = format.ToLowerInvariant();
        ValidateOptions(format, settings);
        var pcmBits = settings.PcmBits ?? 24;
        var (extension, codec, options) = format switch
        {
            "mp3" => (".mp3", "libmp3lame", new[] { "-b:a", $"{settings.BitRateKbps ?? 320}k" }),
            // AAC ABR retains the requested long-term target while allowing the rate to follow content.
            // The unconstrained -q:a quality mode is deliberately not used for the 192 kbps preset.
            "aac" => (".m4a", "aac", settings.RateMode == "vbr"
                ? new[] { "-b:a", $"{settings.BitRateKbps ?? 192}k", "-aac_rc", "abr" }
                : new[] { "-b:a", $"{settings.BitRateKbps ?? 256}k" }),
            "flac" => (".flac", "flac", Array.Empty<string>()),
            "wav" => (".wav", $"pcm_s{pcmBits}le", Array.Empty<string>()),
            "alac" => (".m4a", "alac", Array.Empty<string>()),
            "aiff" => (".aiff", $"pcm_s{pcmBits}be", new[] { "-write_id3v2", "1" }),
            _ => throw new ArgumentException("Choose MP3, AAC, FLAC, WAV, ALAC or AIFF.", nameof(format))
        };
        Directory.CreateDirectory(outputDirectory);
        var basename = Path.GetFileNameWithoutExtension(input);
        var target = Path.Combine(Path.GetFullPath(outputDirectory), basename + extension);
        for (var i = 2; File.Exists(target) || string.Equals(target, input, StringComparison.OrdinalIgnoreCase); i++)
            target = Path.Combine(Path.GetFullPath(outputDirectory), $"{basename} ({i}){extension}");
        var temporary = Path.Combine(outputDirectory, $".wbtunes-{Guid.NewGuid():N}{extension}");
        try
        {
            var arguments = new List<string> { "-hide_banner", "-nostdin", "-v", "error", "-n", "-i", input, "-map", "0:a:0", "-map_metadata", "0", "-vn", "-c:a", codec };
            arguments.AddRange(options);
            if (settings.SampleRate is { } sampleRate)
                arguments.AddRange(new[] { "-ar", sampleRate.ToString(System.Globalization.CultureInfo.InvariantCulture) });
            if (settings.Channels is { } channels)
                arguments.AddRange(new[] { "-ac", channels.ToString(System.Globalization.CultureInfo.InvariantCulture) });
            if (settings.PcmBits is { } bits && format is "flac" or "alac")
            {
                arguments.AddRange(new[] { "-sample_fmt", bits == 16 ? (format == "alac" ? "s16p" : "s16") : (format == "alac" ? "s32p" : "s32"), "-bits_per_raw_sample", bits.ToString(System.Globalization.CultureInfo.InvariantCulture) });
            }
            if (settings.MetadataTags is { } metadata)
                foreach (var (key, value) in metadata)
                    arguments.AddRange(new[] { "-metadata", key + "=" + value });
            arguments.Add(temporary);
            try { await MediaTools.RunAsync("ffmpeg", arguments, cancellationToken); }
            catch (IOException ex) when (format == "aac" && settings.RateMode == "vbr" &&
                (ex.Message.Contains("aac_rc", StringComparison.OrdinalIgnoreCase) || ex.Message.Contains("unrecognized option", StringComparison.OrdinalIgnoreCase)))
            {
                throw new NotSupportedException("This FFmpeg build does not support bitrate-targeted AAC VBR (-aac_rc abr). Update FFmpeg to a build with AAC ABR support, then try again. WBTunes did not create a CBR substitute.", ex);
            }
            cancellationToken.ThrowIfCancellationRequested();
            // FFmpeg maps only the audio stream above, so preserve embedded artwork explicitly.
            byte[]? artwork;
            try { artwork = AudioTagWriter.ReadArtwork(input); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            { throw new IOException($"Could not read the source artwork; conversion was not imported: {ex.Message}", ex); }
            if (artwork is { Length: > 0 })
            {
                try
                {
                    AudioTagWriter.WriteArtwork(temporary, artwork);
                    var copiedArtwork = AudioTagWriter.ReadArtwork(temporary);
                    if (copiedArtwork == null || !copiedArtwork.SequenceEqual(artwork))
                        throw new InvalidDataException("The embedded artwork did not survive verification.");
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                { throw new IOException($"Could not preserve artwork in the converted {format.ToUpperInvariant()} file: {ex.Message}", ex); }
            }
            var result = await AudioMetadata.ReadAsync(temporary, cancellationToken);
            if (result.DurationMs <= 0 || new FileInfo(temporary).Length == 0)
                throw new InvalidDataException("The converted file did not pass validation.");
            if (settings.SampleRate is { } expectedRate && result.SampleRate != expectedRate)
                throw new InvalidDataException("The encoder did not produce the requested sample rate.");
            if (settings.Channels is { } expectedChannels && result.Channels != expectedChannels)
                throw new InvalidDataException("The encoder did not produce the requested channel count.");
            if (settings.PcmBits is { } expectedBits && format is "wav" or "aiff" or "flac" or "alac" && result.BitsPerSample != expectedBits)
                throw new InvalidDataException("The encoder did not produce the requested bit depth.");
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, target, overwrite: false);
            return target;
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    public static void ValidateOptions(string format, ConversionOptions settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (!Formats.Contains(format))
            throw new ArgumentException("Choose MP3, AAC, FLAC, WAV, ALAC or AIFF.", nameof(format));
        if (settings.SampleRate is { } sampleRate && (!SampleRates.Contains(sampleRate) || format == "mp3" && sampleRate > 48000 || format == "aac" && sampleRate > 96000))
            throw new ArgumentException("Choose 44100, 48000, 88200, 96000 or 192000 Hz. MP3 supports up to 48000 Hz and AAC up to 96000 Hz.", nameof(settings));
        if (settings.Channels is not (null or 1 or 2))
            throw new ArgumentException("Choose source channels, mono (1) or stereo (2).", nameof(settings));
        if (settings.PcmBits is { } bits && (format is "mp3" or "aac" || bits is not (16 or 24 or 32) || bits == 32 && format is not ("wav" or "aiff")))
            throw new ArgumentException("Lossless bit depth must be 16 or 24 bits; WAV and AIFF also support 32 bits. Leave bit depth unset for MP3/AAC.", nameof(settings));
        if (settings.RateMode is not ("bitrate" or "vbr") || settings.RateMode == "vbr" && (format != "aac" || settings.BitRateKbps != 192))
            throw new ArgumentException("Quality-based VBR is available for the AAC approximately 192 kbps preset.", nameof(settings));
        if (settings.BitRateKbps is { } rate && (format == "mp3" ? !Mp3BitRates.Contains(rate) : format != "aac" || rate is < 16 or > 512))
            throw new ArgumentException("Choose a standard MP3 bitrate from 32 to 320 kbps, or AAC from 16 to 512 kbps. Lossless formats do not use a target bitrate.", nameof(settings));
        if (settings.MetadataTags is { } tags)
            foreach (var (key, value) in tags)
                if (string.IsNullOrWhiteSpace(key) || key.Length > 64 || key.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or ' ')) || value is null || value.Contains('\0'))
                    throw new ArgumentException("Metadata keys must contain letters, numbers, spaces, underscores or hyphens, and values cannot contain null characters.", nameof(settings));
    }
}
