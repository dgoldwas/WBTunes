using System.Diagnostics;
using System.Security.Cryptography;
using WBTunes.Audio;

var root = Path.Combine(Path.GetTempPath(), "WBTunes-audio-checks-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
var checks = 0;
void Check(bool condition, string text) { if (!condition) throw new Exception(text); checks++; Console.WriteLine("PASS " + text); }
try
{
    var source = Path.Combine(root, "source.wav");
    var info = new ProcessStartInfo(MediaTools.Resolve("ffmpeg")) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
    foreach (var arg in new[] { "-v", "error", "-f", "lavfi", "-i", "sine=frequency=440:duration=1.2", "-metadata", "title=Check Title", "-metadata", "artist=Check Artist", "-metadata", "album=Check Album", "-metadata", "track=3", source }) info.ArgumentList.Add(arg);
    using (var process = Process.Start(info)!) { var error = await process.StandardError.ReadToEndAsync(); await process.WaitForExitAsync(); Check(process.ExitCode == 0, "Generate synthetic audio " + error); }
    var originalHash = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(source)));
    var conversion = new ConversionService();
    var outputs = new List<string>();
    foreach (var format in ConversionService.Formats)
    {
        var output = await conversion.ConvertAsync(source, Path.Combine(root, "converted"), format);
        var metadata = await AudioMetadata.ReadAsync(output);
        Check(metadata.DurationMs is > 1100 and < 1400, format + " duration validated");
        Check(metadata.Title == "Check Title" && metadata.Artist == "Check Artist", format + " retains title/artist metadata");
        outputs.Add(output);
    }
    var customized = await conversion.ConvertAsync(source, Path.Combine(root,"custom"), "mp3", new ConversionOptions
    {
        BitRateKbps=128, SampleRate=48000, Channels=2,
        MetadataTags=new Dictionary<string,string>{{"title","Library title override"},{"album_artist","Library album artist"}}
    });
    var customizedMetadata=await AudioMetadata.ReadAsync(customized);
    Check(customizedMetadata.SampleRate==48000 && customizedMetadata.Channels==2 && customizedMetadata.BitRateKbps==128,"MP3 obeys explicit bitrate, sample rate and channel count");
    Check(customizedMetadata.Title=="Library title override" && customizedMetadata.AlbumArtist=="Library album artist","Conversion writes library metadata overrides");
    var vbrOutput = await conversion.ConvertAsync(source, Path.Combine(root, "vbr"), "aac", new ConversionOptions { RateMode = "vbr", BitRateKbps = 192, Channels = 2 });
    var vbrMeta = await AudioMetadata.ReadAsync(vbrOutput);
    Check(Path.GetExtension(vbrOutput) == ".m4a" && vbrMeta.Channels == 2 && vbrMeta.DurationMs > 0, "AAC VBR preset creates playable stereo M4A");
    var probeInfo = new ProcessStartInfo(MediaTools.Resolve("ffprobe")) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
    foreach (var arg in new[] { "-v", "error", "-select_streams", "a:0", "-show_entries", "packet=size", "-of", "csv=p=0", vbrOutput }) probeInfo.ArgumentList.Add(arg);
    using (var probe = Process.Start(probeInfo)!)
    {
        var packets = await probe.StandardOutput.ReadToEndAsync(); await probe.WaitForExitAsync();
        Check(probe.ExitCode == 0 && packets.Split('\n', StringSplitOptions.RemoveEmptyEntries).Distinct().Count() > 1, "AAC VBR output has variable packet sizes");
    }
    foreach(var (format,settings) in new[]{
        ("aac",new ConversionOptions{BitRateKbps=96,SampleRate=44100,Channels=1}),
        ("wav",new ConversionOptions{PcmBits=16,SampleRate=48000,Channels=2}),
        ("aiff",new ConversionOptions{PcmBits=32,SampleRate=96000,Channels=1}),
        ("flac",new ConversionOptions{PcmBits=24,SampleRate=88200,Channels=2}),
        ("alac",new ConversionOptions{PcmBits=16,SampleRate=192000,Channels=2})})
    {
        var selectedOutput=await conversion.ConvertAsync(source,Path.Combine(root,"custom"),format,settings);
        var selectedMetadata=await AudioMetadata.ReadAsync(selectedOutput);
        Check(selectedMetadata.SampleRate==settings.SampleRate && selectedMetadata.Channels==settings.Channels && (settings.PcmBits is null || selectedMetadata.BitsPerSample==settings.PcmBits),format+" obeys explicit encoding options");
    }
    foreach(var (format,settings) in new[]{
        ("mp3",new ConversionOptions{SampleRate=96000}),
        ("aac",new ConversionOptions{SampleRate=192000}),
        ("flac",new ConversionOptions{BitRateKbps=320}),
        ("alac",new ConversionOptions{PcmBits=32}),
        ("wav",new ConversionOptions{Channels=9})})
    {
        try{await conversion.ConvertAsync(source,Path.Combine(root,"invalid-settings"),format,settings);throw new Exception("Unsupported encoding option accepted");}
        catch(ArgumentException){Check(!Directory.Exists(Path.Combine(root,"invalid-settings")),format+" rejects unsupported encoding settings before writing output");}
    }
    var sameDirectory = await conversion.ConvertAsync(source, root, "wav");
    Check(!string.Equals(sameDirectory, source, StringComparison.OrdinalIgnoreCase), "Conversion never overwrites its source");
    var collision = await conversion.ConvertAsync(source, Path.Combine(root, "converted"), "mp3");
    Check(collision != outputs[0] && File.Exists(outputs[0]), "Conversion resolves existing output collision");
    using (var cancellation = new CancellationTokenSource())
    {
        cancellation.Cancel();
        try { await conversion.ConvertAsync(source, Path.Combine(root, "cancelled"), "flac", cancellation.Token); throw new Exception("Missing cancellation"); }
        catch (OperationCanceledException) { Check(!Directory.GetFiles(Path.Combine(root, "cancelled")).Any(), "Cancelled conversion cleans temporary output"); }
    }
    var organizer = new FileOrganizer();
    var plan = organizer.Preview(new[]
    {
        new OrganizeTrack(1,source,"A / title","CON","An: Album",TrackNumber:3,DiscNumber:1),
        new OrganizeTrack(2,source,"A / title","CON","An: Album",TrackNumber:3,DiscNumber:1),
        new OrganizeTrack(3,source,"Compilation","Ignored","Album",Compilation:true)
    }, Path.Combine(root, "managed"));
    Check(plan[0].Destination != plan[1].Destination, "Organizer distinguishes duplicate destination names");
    Check(plan[0].Destination.Contains("_CON") && plan[2].Destination.Contains("Various Artists"), "Organizer sanitizes reserved names and groups compilations");
    var results = await organizer.ApplyAsync(plan, Path.Combine(root, "journals"));
    Check(results.Count == 3 && results.Values.All(File.Exists), "Organizer copies and returns all track locations");
    Check(results.Values.All(p => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p))) == originalHash), "Every organized copy matches source SHA256");
    Check(File.Exists(source) && Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(source))) == originalHash, "Original source remains unchanged");
    Check(File.ReadAllText(Directory.GetFiles(Path.Combine(root, "journals")).Single()).Contains("\"action\":\"complete\""), "Organizer writes durable operation journal");
    try { await organizer.ApplyAsync(new[] { new OrganizeItem(99, source, Path.Combine(root,"escape.wav"),Path.Combine(root,"managed"),false) }, root); throw new Exception("Traversal was accepted"); }
    catch (InvalidDataException) { Check(true,"Organizer rejects target outside managed root"); }
    if (args.Contains("--playback"))
    {
        using var player = new AudioPlayer { Volume = 0 };
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var endingCount = 0;
        player.TrackEnded += (_, _) => { endingCount++; ended.TrySetResult(); };
        player.PlaybackFailed += (_, error) => ended.TrySetException(error);
        await player.PlayAsync(source);
        await ended.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Check(endingCount == 1,"Muted Windows playback reaches natural end once");
        await player.PlayAsync(source);
        await Task.Delay(150);
        player.Pause();
        Check(!player.IsPlaying,"Playback pauses");
        player.Resume();
        Check(player.IsPlaying,"Playback resumes");
        player.Stop();
        await Task.Delay(1600);
        Check(endingCount == 1,"Manual stop never reports a completed play");
    }
    Console.WriteLine($"{checks} audio checks passed.");
}
finally { Directory.Delete(root, recursive:true); }
