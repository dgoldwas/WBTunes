namespace WBTunes.Audio;

public sealed record ConversionOutput(string Path, AudioMetadata Metadata);

public sealed record ConversionOptions
{
    /// <summary>"bitrate" uses a constant target rate; "vbr" is quality-based variable bitrate (AAC and MP3); "abr" is MP3 average bitrate.</summary>
    public string RateMode { get; init; } = "bitrate";
    /// <summary>AAC: native encoder quality from 1 (higher quality) to 5 (smaller files). MP3: LAME V0 (higher quality) to V9 (smallest files).</summary>
    public int? VbrQuality { get; init; }
    /// <summary>MP3 only: LAME algorithm quality from 0 (slowest, best) to 9 (fastest). Null keeps LAME's default of 3.</summary>
    public int? EncoderQuality { get; init; }
    /// <summary>MP3 stereo only: false forces simple left/right stereo. Null or true lets LAME use joint stereo.</summary>
    public bool? JointStereo { get; init; }
    /// <summary>MP3 only: lowpass cutoff in Hz. Null lets LAME choose one for the bitrate.</summary>
    public int? LowpassHz { get; init; }
    /// <summary>FLAC only: compression from 0 (fastest) to 8 (smallest). Null keeps the encoder default of 5.</summary>
    public int? CompressionLevel { get; init; }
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
    /// <summary>One encoder per physical core. Each FFmpeg audio encode is single-threaded, so batch speed comes from running files side by side.</summary>
    public static int DefaultParallelism => Math.Max(1, Environment.ProcessorCount / 2);

    public Task<string> ConvertAsync(string input, string outputDirectory, string format, CancellationToken cancellationToken = default)
        => ConvertAsync(input, outputDirectory, format, new ConversionOptions(), cancellationToken);

    public async Task<string> ConvertAsync(string input, string outputDirectory, string format, ConversionOptions settings, CancellationToken cancellationToken = default)
        => (await ConvertWithMetadataAsync(input, outputDirectory, format, settings, cancellationToken).ConfigureAwait(false)).Path;

    public async Task<ConversionOutput> ConvertWithMetadataAsync(string input, string outputDirectory, string format, ConversionOptions settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        input = Path.GetFullPath(input);
        if (!File.Exists(input))
            throw new FileNotFoundException("The source audio file could not be found.", input);
        format = format.ToLowerInvariant();
        ValidateOptions(format, settings);
        var extension = format switch { "mp3" => ".mp3", "aac" or "alac" => ".m4a", "flac" => ".flac", "wav" => ".wav", "aiff" => ".aiff", _ => throw new ArgumentException("Choose MP3, AAC, FLAC, WAV, ALAC or AIFF.", nameof(format)) };
        Directory.CreateDirectory(outputDirectory);
        var basename = Path.GetFileNameWithoutExtension(input);
        var target = Path.Combine(Path.GetFullPath(outputDirectory), basename + extension);
        for (var i = 2; File.Exists(target) || string.Equals(target, input, StringComparison.OrdinalIgnoreCase); i++)
            target = Path.Combine(Path.GetFullPath(outputDirectory), $"{basename} ({i}){extension}");
        return await ConvertToPathWithMetadataAsync(input, target, format, settings, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Encodes to a temporary file beside the requested destination, validates it, then atomically places it there.</summary>
    public async Task<ConversionOutput> ConvertToPathWithMetadataAsync(string input, string outputPath, string format, ConversionOptions settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        input = Path.GetFullPath(input);
        if (!File.Exists(input)) throw new FileNotFoundException("The source audio file could not be found.", input);
        format = format.ToLowerInvariant();
        ValidateOptions(format, settings);
        var target = Path.GetFullPath(outputPath);
        if (File.Exists(target)) throw new IOException($"Destination already exists: {target}");
        var outputDirectory = Path.GetDirectoryName(target)!;
        Directory.CreateDirectory(outputDirectory);
        var extension = Path.GetExtension(target);
        if (!string.Equals(extension, format switch { "aac" or "alac" => ".m4a", _ => "." + format }, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Destination extension does not match the selected conversion format.", nameof(outputPath));
        var pcmBits = settings.PcmBits ?? 24;
        static string Invariant(int value) => value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var (codec, options) = format switch
        {
            "mp3" => ("libmp3lame", settings.RateMode switch
            {
                "vbr" => new[] { "-q:a", Invariant(settings.VbrQuality ?? 2) },
                "abr" => new[] { "-abr", "1", "-b:a", $"{settings.BitRateKbps ?? 192}k" },
                _ => new[] { "-b:a", $"{settings.BitRateKbps ?? 320}k" }
            }),
            "aac" => ("aac", settings.RateMode == "vbr" ? new[] { "-q:a", Invariant(settings.VbrQuality ?? 2) } : new[] { "-b:a", $"{settings.BitRateKbps ?? 256}k" }),
            "flac" => ("flac", settings.CompressionLevel is { } level ? new[] { "-compression_level", Invariant(level) } : Array.Empty<string>()),
            "wav" => ($"pcm_s{pcmBits}le", Array.Empty<string>()),
            "alac" => ("alac", Array.Empty<string>()),
            "aiff" => ($"pcm_s{pcmBits}be", new[] { "-write_id3v2", "1" }),
            _ => throw new ArgumentException("Choose MP3, AAC, FLAC, WAV, ALAC or AIFF.", nameof(format))
        };
        var temporary = Path.Combine(outputDirectory, $".wbtunes-{Guid.NewGuid():N}{extension}");
        try
        {
            var arguments = new List<string> { "-hide_banner", "-nostdin", "-v", "error", "-n", "-i", input, "-map", "0:a:0", "-map_metadata", "0", "-vn", "-c:a", codec };
            arguments.AddRange(options);
            // libmp3lame reads compression_level as LAME's -q algorithm quality and cutoff as its lowpass.
            if (settings.EncoderQuality is { } encoderQuality)
                arguments.AddRange(new[] { "-compression_level", Invariant(encoderQuality) });
            if (settings.JointStereo is { } joint)
                arguments.AddRange(new[] { "-joint_stereo", joint ? "1" : "0" });
            if (settings.LowpassHz is { } lowpass)
                arguments.AddRange(new[] { "-cutoff", Invariant(lowpass) });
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
            catch (IOException ex) when (format == "aac" && settings.RateMode == "vbr" && ex.Message.Contains("q:a", StringComparison.OrdinalIgnoreCase))
            { throw new NotSupportedException("This FFmpeg build does not support quality-based AAC VBR. Update FFmpeg, then try again.", ex); }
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
            return new ConversionOutput(target, result);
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
        if (settings.RateMode is not ("bitrate" or "vbr" or "abr") || settings.RateMode == "vbr" && format is not ("aac" or "mp3") || settings.RateMode == "abr" && format != "mp3")
            throw new ArgumentException("Variable bitrate is available for AAC and MP3; average bitrate is available for MP3.", nameof(settings));
        if (settings.VbrQuality is { } vbrQuality && (format == "mp3" ? vbrQuality is < 0 or > 9 : vbrQuality is < 1 or > 5))
            throw new ArgumentException("Choose an AAC VBR quality from 1 (higher quality) to 5 (smaller files), or an MP3 VBR level from V0 to V9.", nameof(settings));
        if ((settings.EncoderQuality is not null || settings.JointStereo is not null || settings.LowpassHz is not null) && format != "mp3")
            throw new ArgumentException("Encoder quality, joint stereo and lowpass are MP3 settings.", nameof(settings));
        if (settings.EncoderQuality is < 0 or > 9)
            throw new ArgumentException("Choose an MP3 encoder quality from 0 (highest) to 9 (fastest).", nameof(settings));
        if (settings.JointStereo is not null && settings.Channels == 1)
            throw new ArgumentException("Joint stereo applies only to stereo MP3 output.", nameof(settings));
        if (settings.LowpassHz is < 5000 or > 22000)
            throw new ArgumentException("Choose an MP3 lowpass from 5000 to 22000 Hz, or leave it automatic.", nameof(settings));
        if (settings.CompressionLevel is { } compression && (format != "flac" || compression is < 0 or > 8))
            throw new ArgumentException("FLAC compression level must be 0 (fastest) to 8 (smallest).", nameof(settings));
        if (settings.BitRateKbps is { } rate && (format == "mp3" ? !Mp3BitRates.Contains(rate) : format != "aac" || rate is < 16 or > 512))
            throw new ArgumentException("Choose a standard MP3 bitrate from 32 to 320 kbps, or AAC from 16 to 512 kbps. Lossless formats do not use a target bitrate.", nameof(settings));
        if (settings.MetadataTags is { } tags)
            foreach (var (key, value) in tags)
                if (string.IsNullOrWhiteSpace(key) || key.Length > 64 || key.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or ' ')) || value is null || value.Contains('\0'))
                    throw new ArgumentException("Metadata keys must contain letters, numbers, spaces, underscores or hyphens, and values cannot contain null characters.", nameof(settings));
    }
}
