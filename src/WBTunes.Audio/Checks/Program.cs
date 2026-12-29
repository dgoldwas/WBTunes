using System.Diagnostics;
using System.Security.Cryptography;
using WBTunes.Audio;

if (args.Contains("--playback") && !args.Contains("--use-sound-device"))
{
    Console.Error.WriteLine("Nothing was checked: --playback opens this computer's real sound device, though at volume 0. Add --use-sound-device if the person at this computer agrees.");
    Environment.ExitCode = 3; return;
}
var root = Path.Combine(Path.GetTempPath(), "WBTunes-audio-checks-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
var checks = 0;
void Check(bool condition, string text) { if (!condition) throw new Exception(text); checks++; Console.WriteLine("PASS " + text); }
try
{
    {
        // Share zips: names, album order and / between folders; then the server that offers them through Funnel.
        WBTunes.Core.Track Song(string title, int disc, int number, string file) => new() { Title = title, Artist = "Artist", AlbumArtist = "Band", Album = "Album: Live", DiscNumber = disc, TrackNumber = number, Location = Path.Combine(root, file) };
        var album = new[] { Song("Second", 1, 2, "b.wav"), Song("First", 1, 1, "a.mp3"), Song("Encore?", 2, 1, "c.flac") };
        foreach (var song in album) File.WriteAllBytes(song.Location, RandomNumberGenerator.GetBytes(1000));
        var shareName = ShareZip.Name(album, DateTime.Now);
        Check(shareName == "Band - Album_ Live", "Share zip is named after the album");
        var entries = ShareZip.Entries(album, shareName);
        Check(entries.Select(entry => entry.Name).SequenceEqual(new[] { "Band - Album_ Live/1-01 First.mp3", "Band - Album_ Live/1-02 Second.wav", "Band - Album_ Live/2-01 Encore_.flac" }), "Share zip lists an album in disc and track order");
        var mixed = ShareZip.Entries(new[] { album[2], album[0] }.Select((song, i) => new WBTunes.Core.Track { Title = song.Title, Artist = "Artist " + i, Album = "Album " + i, Location = song.Location }).ToArray(), "Mix");
        Check(mixed.Select(entry => entry.Name).SequenceEqual(new[] { "Mix/01 Artist 0 - Encore_.flac", "Mix/02 Artist 1 - Second.wav" }), "Share zip keeps a mixed selection's order");
        var zipPath = Path.Combine(root, "share.zip");
        ShareZip.Write(zipPath, entries, null, CancellationToken.None);
        using (var zip = System.IO.Compression.ZipFile.OpenRead(zipPath))
            Check(zip.Entries.Count == 3 && zip.Entries.All(entry => !entry.FullName.Contains('\\') && entry.FullName.StartsWith("Band - Album_ Live/")) && zip.Entries.Select(entry => entry.Length).All(length => length == 1000), "Share zip uses / and holds every file whole");
        var shared = Path.Combine(root, "Shared"); Directory.CreateDirectory(shared);
        var sharedZip = Path.Combine(shared, "Band - Album_ Live.zip"); File.Copy(zipPath, sharedZip);
        using (var server = new ShareServer(shared))
        using (var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{ShareServer.Port}") })
        {
            server.Start();
            var link = server.Add(sharedZip, "pc.tail.ts.net");
            Check(link.StartsWith("https://pc.tail.ts.net/wbtunes/s/"), "Share link is the computer's Funnel address");
            var linkPath = new Uri(link).AbsolutePath;
            Check(linkPath.StartsWith("/wbtunes/s/") && linkPath.EndsWith("/Band%20-%20Album_%20Live.zip"), "Share link sits under /wbtunes with the zip's name");
            var whole = await http.GetAsync(linkPath);
            Check(whole.IsSuccessStatusCode && (await whole.Content.ReadAsByteArrayAsync()).SequenceEqual(File.ReadAllBytes(sharedZip)) && whole.Content.Headers.ContentDisposition?.FileNameStar == "Band - Album_ Live.zip", "Share server sends the whole zip as a download");
            var unmounted = await http.GetAsync(linkPath["/wbtunes".Length..]);
            Check(unmounted.IsSuccessStatusCode, "Share server also answers when Funnel strips /wbtunes");
            var ranged = new HttpRequestMessage(HttpMethod.Get, linkPath); ranged.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(10, 19);
            var part = await http.SendAsync(ranged);
            Check(part.StatusCode == System.Net.HttpStatusCode.PartialContent && (await part.Content.ReadAsByteArrayAsync()).SequenceEqual(File.ReadAllBytes(sharedZip).Skip(10).Take(10)), "Share server resumes a download from a byte range");
            Check((await http.GetAsync("/wbtunes/s/guessed/Band%20-%20Album_%20Live.zip")).StatusCode == System.Net.HttpStatusCode.NotFound, "Share server refuses links it didn't make");
            Check((await http.GetAsync("/wbtunes/s/../shares.json")).StatusCode == System.Net.HttpStatusCode.NotFound, "Share server serves nothing but shared zips");
            var listed = server.Shares().Single();
            Check(listed.Downloads == 2 && listed.Link == link && !listed.HasPassword && listed.Size == new FileInfo(sharedZip).Length, "Active Shares counts downloads from the start, not resumed ones");

            // A password: the link opens a sign-in page, the right password sets a cookie, and the cookie lets downloads resume.
            server.SetPassword(listed.Token, "open sesame");
            Check(server.Password(listed.Token) == "open sesame" && server.Shares().Single().HasPassword, "A share's password is kept and can be copied again");
            var locked = await http.GetAsync(linkPath);
            Check(locked.StatusCode == System.Net.HttpStatusCode.Unauthorized && (await locked.Content.ReadAsStringAsync()).Contains("name=\"password\""), "A password-protected link shows a sign-in page instead of the zip");
            HttpResponseMessage Post(string password) => http.PostAsync(linkPath, new FormUrlEncodedContent(new Dictionary<string, string> { ["password"] = password })).Result;
            var wrong = Post("open says me");
            Check(wrong.StatusCode == System.Net.HttpStatusCode.Unauthorized && (await wrong.Content.ReadAsStringAsync()).Contains("That password isn") && !wrong.Headers.Contains("Set-Cookie"), "A wrong password gets no cookie");
            using (var browser = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) { BaseAddress = http.BaseAddress })
            {
                var right = await browser.PostAsync(linkPath, new FormUrlEncodedContent(new Dictionary<string, string> { ["password"] = "open sesame" }));
                var cookie = right.Headers.GetValues("Set-Cookie").Single();
                Check(right.StatusCode == System.Net.HttpStatusCode.SeeOther && right.Headers.Location?.OriginalString == linkPath && cookie.Contains("HttpOnly") && cookie.Contains("Secure"), "The right password sends the browser back to the link with a cookie");
                var signedIn = new HttpRequestMessage(HttpMethod.Get, linkPath); signedIn.Headers.Add("Cookie", cookie.Split(';')[0]); signedIn.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(5, 9);
                var resumed = await browser.SendAsync(signedIn);
                Check(resumed.StatusCode == System.Net.HttpStatusCode.PartialContent && (await resumed.Content.ReadAsByteArrayAsync()).SequenceEqual(File.ReadAllBytes(sharedZip).Skip(5).Take(5)), "With the cookie, the zip downloads and resumes");
                server.SetPassword(listed.Token, "new one");
                var stale = new HttpRequestMessage(HttpMethod.Get, linkPath); stale.Headers.Add("Cookie", cookie.Split(';')[0]);
                Check((await browser.SendAsync(stale)).StatusCode == System.Net.HttpStatusCode.Unauthorized, "Changing the password signs out the old cookie");
                for (var i = 0; i < 5; i++) Post("guess " + i);
                Check((await Post("new one").Content.ReadAsStringAsync()).Contains("Too many"), "Five wrong passwords lock the share for a minute");
            }
            server.SetPassword(listed.Token, null);
            Check((await http.GetAsync(linkPath)).IsSuccessStatusCode, "Removing the password opens the link again");

            server.Remove(listed.Token);
            Check((await http.GetAsync(linkPath)).StatusCode == System.Net.HttpStatusCode.NotFound && server.Shares().Count == 0 && File.Exists(sharedZip), "Stopping a share ends its link");
            var again = new Uri(server.Add(sharedZip, "pc.tail.ts.net")).AbsolutePath;
            File.Delete(sharedZip);
            Check((await http.GetAsync(again)).StatusCode == System.Net.HttpStatusCode.NotFound && server.Shares().Count == 0, "Deleting a shared zip ends its link");
        }
        using (var reopened = new ShareServer(shared)) Check(reopened.Shares().Count == 0 && File.Exists(Path.Combine(shared, "shares.json")), "Shares are kept in the shared files folder");
        // Another program, such as a backup or a virus scanner, holds the list of shares while WBTunes opens it.
        {
            var held = Path.Combine(root, "Held"); Directory.CreateDirectory(held);
            var listPath = Path.Combine(held, "shares.json"); var firstZip = Path.Combine(held, "First.zip"); var secondZip = Path.Combine(held, "Second.zip");
            File.Copy(zipPath, firstZip); File.Copy(zipPath, secondZip);
            string firstLink; using (var before = new ShareServer(held)) { firstLink = before.Add(firstZip, "pc.tail.ts.net"); before.SetPassword(before.Shares().Single().Token, "open sesame"); }
            var list = File.ReadAllBytes(listPath);
            var refused = ""; ShareServer? opened = null;
            using (new FileStream(listPath, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                try { opened = new ShareServer(held); }
                catch (IOException ex) { refused = ex.Message; }
            }
            using (opened) opened?.Add(secondZip, "pc.tail.ts.net");
            Check(File.ReadAllBytes(listPath).SequenceEqual(list), "A list of shares that couldn't be read is never replaced");
            Check(refused.Contains(listPath) && refused.Contains("nother program"), "A list of shares that couldn't be read says so");
            var brief = new FileStream(listPath, FileMode.Open, FileAccess.Read, FileShare.None);
            var letGo = Task.Run(() => { Thread.Sleep(150); brief.Dispose(); });
            using (var after = new ShareServer(held))
            {
                await letGo;
                brief = new FileStream(listPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                letGo = Task.Run(() => { Thread.Sleep(150); brief.Dispose(); });
                after.Add(secondZip, "pc.tail.ts.net"); await letGo;
                var kept = after.Shares().Single(share => share.Name == "First.zip");
                Check(after.Shares().Count == 2 && kept.Link == firstLink && after.Password(kept.Token) == "open sesame", "A list of shares held for a moment is read and saved, with every link and password");
            }
            File.WriteAllText(listPath, "{");
            using (var damaged = new ShareServer(held)) Check(damaged.Shares().Count == 0 && damaged.Add(firstZip, "pc.tail.ts.net").Length > 0, "A damaged list of shares starts over");
        }
        Check(ShareServer.ParseRange("bytes=0-", 100) == (0, 99) && ShareServer.ParseRange("bytes=-10", 100) == (90, 99) && ShareServer.ParseRange("bytes=200-", 100) == (-1, -1) && ShareServer.ParseRange("bytes=0-1,5-6", 100) == null, "Share server reads byte ranges");
        const string funnelOn = """{"TCP":{"443":{"HTTPS":true}},"Web":{"pc.tail.ts.net:443":{"Handlers":{"/wbtunes":{"Proxy":"http://127.0.0.1:47824"}}}},"AllowFunnel":{"pc.tail.ts.net:443":true}}""";
        Check(TailscaleFunnel.IsConfigured(funnelOn, "pc.tail.ts.net", "http://127.0.0.1:47824") && !TailscaleFunnel.IsConfigured(funnelOn.Replace("\"AllowFunnel\":{\"pc.tail.ts.net:443\":true}", "\"AllowFunnel\":{}"), "pc.tail.ts.net", "http://127.0.0.1:47824")
            && !TailscaleFunnel.IsConfigured("""{"Web":{"pc.tail.ts.net:8766":{"Handlers":{"/":{"Proxy":"http://127.0.0.1:8765"}}}}}""", "pc.tail.ts.net", "http://127.0.0.1:47824"), "Funnel counts as on only when it serves /wbtunes publicly");
    }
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
    {
        // Artwork Cleanup: header sizes, swapping a cover in place, and a scan that groups an album's tracks and reuses what it read.
        static byte[] FakeJpeg(int width, int height, int length)
        {
            var data = RandomNumberGenerator.GetBytes(length);
            byte[] head = { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x04, 0x4A, 0x46, 0xFF, 0xC2, 0x00, 0x11, 0x08, (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width, 0x03 };
            head.CopyTo(data, 0); data[^2] = 0xFF; data[^1] = 0xD9; return data;
        }
        Check(ImageHeader.Read(FakeJpeg(3000, 2000, 5000)) == new ImageInfo("JPEG", 3000, 2000), "Artwork size is read from a progressive JPEG header");
        var png = new byte[40]; new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 0x49, 0x48, 0x44, 0x52, 0, 0, 0x05, 0xDC, 0, 0, 0x04, 0xB0 }.CopyTo(png, 0);
        Check(ImageHeader.Read(png) == new ImageInfo("PNG", 1500, 1200), "Artwork size is read from a PNG header");
        Check(ImageHeader.Read(new byte[] { 0xFF, 0xD8, 0xFF, 0xC0, 0x00 }) == null && ImageHeader.Read(new byte[] { 1, 2, 3 }) == null, "A cut-off or unknown image has no size");
        byte[] brokenExif = { 0xFF, 0xD8, 0xFF, 0xE1, 0x00, 0x04, 0x45, 0x78, 0xFF, 0xE2, 0x00, 0x03, 0x01, 0xFF, 0xDA, 0x00, 0x02, 0x11, 0x22, 0xFF, 0xD9 };
        Check(ImageHeader.WithoutJpegMetadata(brokenExif) is { } stripped && stripped.SequenceEqual(new byte[] { 0xFF, 0xD8, 0xFF, 0xE2, 0x00, 0x03, 0x01, 0xFF, 0xDA, 0x00, 0x02, 0x11, 0x22, 0xFF, 0xD9 }), "A JPEG's EXIF can be dropped while its colour profile and image data stay");
        var rules = new ArtworkCleanupRules();
        Check(rules.Flagged(200_000, 3000, 3000, "JPEG") && rules.Flagged(900_000, 1000, 1000, "PNG") && !rules.Flagged(200_000, 1200, 1200, "JPEG") && !rules.Flagged(900_000, 3000, 3000, "GIF"), "Covers over 1400 px or 600 KB are flagged; GIF isn't");
        Check(rules.Worthwhile(1_000_000, 300_000) && !rules.Worthwhile(1_000_000, 800_000) && !rules.Worthwhile(120_000, 40_000) && !rules.Worthwhile(1_000_000, 0), "A cover is offered only when it gets much smaller");

        var big = FakeJpeg(3000, 3000, 1_500_000); var small = FakeJpeg(1200, 1200, 150_000); var back = FakeJpeg(500, 500, 20_000);
        // iTunes puts moov before the audio, so shrinking it moves the audio; ffmpeg's +faststart makes that layout.
        var faststart = Path.Combine(root, "faststart.m4a");
        var fastInfo = new ProcessStartInfo(MediaTools.Resolve("ffmpeg")) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        foreach (var arg in new[] { "-v", "error", "-i", source, "-c:a", "aac", "-movflags", "+faststart", faststart }) fastInfo.ArgumentList.Add(arg);
        using (var process = Process.Start(fastInfo)!) { await process.StandardError.ReadToEndAsync(); await process.WaitForExitAsync(); }
        async Task<string> DecodedAudio(string path)
        {
            var decode = new ProcessStartInfo(MediaTools.Resolve("ffmpeg")) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var arg in new[] { "-v", "error", "-i", path, "-map", "0:a", "-f", "md5", "-" }) decode.ArgumentList.Add(arg);
            using var process = Process.Start(decode)!; var hash = await process.StandardOutput.ReadToEndAsync(); await process.WaitForExitAsync(); return hash.Trim();
        }
        foreach (var output in outputs.Where(o => Path.GetExtension(o) is ".mp3" or ".m4a" or ".flac").Append(faststart))
        {
            var copy = Path.Combine(root, "art-" + Path.GetFileName(output)); File.Copy(output, copy);
            using (var file = TagLib.File.Create(copy))
            {
                // MP4 doesn't keep picture types, so there the cover is simply the first picture.
                var cover = new TagLib.Picture(new TagLib.ByteVector(big)) { Type = TagLib.PictureType.FrontCover, MimeType = "image/jpeg", Description = "Cover" };
                var other = new TagLib.Picture(new TagLib.ByteVector(back)) { Type = TagLib.PictureType.BackCover, MimeType = "image/jpeg" };
                file.Tag.Pictures = copy.EndsWith(".m4a") ? new TagLib.IPicture[] { cover, other } : new TagLib.IPicture[] { other, cover };
                file.Save();
            }
            var art = AudioTagWriter.ReadArtworkDetails(copy)!;
            Check(art.Index == (copy.EndsWith(".m4a") ? 0 : 1) && art.Info == new ImageInfo("JPEG", 3000, 3000) && art.Hash == AudioTagWriter.HashPicture(big), Path.GetExtension(copy) + " cover details are read with its place and size");
            var before = new FileInfo(copy).Length; var audio = await DecodedAudio(copy);
            var stale = false; try { AudioTagWriter.ReplaceArtwork(copy, AudioTagWriter.HashPicture(small), small); } catch (InvalidDataException) { stale = true; }
            Check(stale && new FileInfo(copy).Length == before, Path.GetExtension(copy) + " cover isn't replaced when it changed since the scan");
            File.SetAttributes(copy, FileAttributes.ReadOnly);
            var readOnly = false; try { AudioTagWriter.ReplaceArtwork(copy, art.Hash, small); } catch (IOException) { readOnly = true; }
            File.SetAttributes(copy, FileAttributes.Normal);
            Check(readOnly && new FileInfo(copy).Length == before && !Directory.EnumerateFiles(root, "~wbtunes-artwork-*").Any(), Path.GetExtension(copy) + " read-only file is left alone, with no copy beside it");
            AudioTagWriter.ReplaceArtwork(copy, art.Hash, small);
            var after = new FileInfo(copy).Length;
            Check(before - after > 1_300_000, $"{Path.GetExtension(copy)} file shrinks when its cover is optimized ({before:N0} → {after:N0})");
            using (var file = TagLib.File.Create(copy))
            {
                var pictures = file.Tag.Pictures;
                Check(pictures.Length == 2 && pictures.Any(p => p.Data.Data.AsSpan().SequenceEqual(back)) && pictures.Any(p => p.Data.Data.AsSpan().SequenceEqual(small)) && AudioTagWriter.ReadArtwork(copy)!.AsSpan().SequenceEqual(small),
                    Path.GetExtension(copy) + " keeps its other pictures and shows the new cover");
                Check(file.Properties.Duration.TotalMilliseconds is > 1100 and < 1400, Path.GetExtension(copy) + " audio is intact after the cover swap");
            }
            Check(audio.Length > 0 && await DecodedAudio(copy) == audio, Path.GetFileName(copy) + " decodes to the same audio after the cover swap");
            Check(!Directory.EnumerateFiles(root, "~wbtunes-artwork-*").Any(), "No temporary copies are left behind");
        }

        foreach (var output in outputs.Where(o => Path.GetExtension(o) is ".m4a" or ".mp3"))
        {
            var edited = Path.Combine(root, "edited-" + Path.GetFileName(output)); File.Copy(output, edited);
            AudioTagWriter.WriteArtwork(edited, big); AudioTagWriter.WriteArtwork(edited, small);
            using var file = TagLib.File.Create(edited);
            Check(file.Tag.Pictures.Length == 1 && AudioTagWriter.ReadArtwork(edited)!.AsSpan().SequenceEqual(small), Path.GetFileName(edited) + ": editing the artwork replaces the cover rather than adding another");
        }

        // Another program holds the song while its tag is written. A short hold is waited out; a longer one leaves every byte as it was and says why.
        // This computer's own scanner may have the file just then, so the check waits for its turn to hold it.
        static FileStream Hold(string path, FileShare share)
        {
            for (var tries = 0; ; tries++)
                try { return new FileStream(path, FileMode.Open, FileAccess.Read, share); } catch (IOException) when (tries < 200) { Thread.Sleep(25); }
        }
        var details = new AudioTagMetadata("Held title", "", "", "", "", "", "", 0, 0, 0, "", false, "", "", "", "", "");
        var writers = new (string Name, bool HasCover, Action<string> Write, Func<string, bool> Written)[]
        {
            ("Artwork", true, path => AudioTagWriter.WriteArtwork(path, small), path => AudioTagWriter.ReadArtwork(path)!.AsSpan().SequenceEqual(small)),
            ("Removing artwork", true, path => AudioTagWriter.WriteArtwork(path, null), path => AudioTagWriter.ReadArtwork(path) == null),
            ("Lyrics", true, path => AudioTagWriter.WriteLyrics(path, "Held words"), path => AudioTagWriter.ReadLyrics(path) == "Held words"),
            ("Song details", true, path => AudioTagWriter.WriteMetadata(path, details, new HashSet<string> { "Title" }), path => { using var file = TagLib.File.Create(path); return file.Tag.Title == "Held title"; }),
            ("A smaller cover", true, path => AudioTagWriter.ReplaceArtwork(path, AudioTagWriter.HashPicture(big), small), path => AudioTagWriter.ReadArtwork(path)!.AsSpan().SequenceEqual(small)),
            ("Missing artwork", false, path => AudioTagWriter.AddMissingArtwork(path, back), path => AudioTagWriter.ReadArtwork(path)!.AsSpan().SequenceEqual(back)),
        };
        foreach (var output in outputs.Where(o => Path.GetExtension(o) is ".mp3" or ".m4a" or ".flac" or ".wav" or ".aiff"))
        {
            var held = Path.Combine(root, "held-" + Path.GetFileName(output)); var audio = await DecodedAudio(output);
            foreach (var (name, hasCover, write, written) in writers)
            {
                File.Copy(output, held, overwrite: true); AudioTagWriter.WriteArtwork(held, hasCover ? big : null);
                var before = File.ReadAllBytes(held);
                // Other programs either keep the file to themselves or still let it be read.
                foreach (var share in new[] { FileShare.None, FileShare.Read })
                {
                    var refused = "";
                    using (Hold(held, share))
                        try { write(held); } catch (IOException ex) { refused = ex.Message; }
                    Check(refused.Contains("Another program is using " + Path.GetFileName(held)) && File.ReadAllBytes(held).AsSpan().SequenceEqual(before) && !Directory.EnumerateFiles(root, "~wbtunes-artwork-*").Any(),
                        $"{Path.GetFileName(held)}: {name} says another program has the file ({share}) and leaves it whole");
                }
                var brief = Hold(held, FileShare.None);
                var letGo = Task.Run(() => { Thread.Sleep(150); brief.Dispose(); });
                write(held); await letGo;
                Check(written(held) && await DecodedAudio(held) == audio, $"{Path.GetFileName(held)}: {name} waits for a file held for a moment, and the audio is the same");
            }
        }
        {
            // A virus scanner looks at the new copy as soon as it is written, before it takes the song's place.
            var scanned = Path.Combine(root, "scanned.mp3"); File.Copy(outputs.Single(o => o.EndsWith(".mp3")), scanned); AudioTagWriter.WriteArtwork(scanned, big);
            var stop = false; var holds = 0;
            var scanner = new Thread(() =>
            {
                var seen = new HashSet<string>();
                while (!Volatile.Read(ref stop))
                {
                    foreach (var copy in Directory.EnumerateFiles(root, "~wbtunes-artwork-*").Where(copy => !seen.Contains(copy)))
                        try { using (new FileStream(copy, FileMode.Open, FileAccess.Read, FileShare.Read)) { seen.Add(copy); holds++; Thread.Sleep(60); } } catch (IOException) { }
                }
            });
            scanner.Start();
            try { AudioTagWriter.ReplaceArtwork(scanned, AudioTagWriter.HashPicture(big), small); } finally { Volatile.Write(ref stop, true); scanner.Join(); }
            Check(holds > 0 && AudioTagWriter.ReadArtwork(scanned)!.AsSpan().SequenceEqual(small) && !Directory.EnumerateFiles(root, "~wbtunes-artwork-*").Any(), "A new cover is saved while a scanner holds the copy it is made in");
        }

        var store = new WBTunes.Core.LibraryStore(Path.Combine(root, "artwork.db"));
        var mp3 = outputs.Single(o => o.EndsWith(".mp3"));
        var albumTracks = new List<long>();
        for (var i = 1; i <= 3; i++)
        {
            var path = Path.Combine(root, $"album-{i}.mp3"); File.Copy(mp3, path);
            AudioTagWriter.WriteArtwork(path, i < 3 ? big : back);
            albumTracks.Add(store.AddTrack(new WBTunes.Core.Track { Title = $"Song {i}", Album = "Big Cover", AlbumArtist = "Band", Artist = "Band", Location = path }));
        }
        var encodes = 0;
        var service = new ArtworkCleanupService(store, (image, side, quality) => { Interlocked.Increment(ref encodes); return image.Length > 1_000_000 ? small : null; });
        var report = await service.ScanAsync();
        Check(report.Candidates is [{ Album: "Big Cover", Artist: "Band", Width: 3000, Tracks.Count: 2 }] && report.Candidates[0].OptimizedBytes == small.Length && report.WithArtwork == 3 && report.Reread == 3 && encodes == 1,
            "A scan finds the album's oversized cover once, across its tracks, with its real new size");
        var again = await service.ScanAsync();
        Check(again.Reread == 0 && again.Candidates.Count == 1 && encodes == 1, "A second scan reuses what it read from unchanged files");
        var touched = new List<string>();
        var result = await service.OptimizeAsync(again.Candidates, Path.Combine(root, "Artwork Backup"), (path, change) => { touched.Add(path); change(); });
        Check(result is { Files: 2, Covers: 1, Cancelled: false, Errors.Count: 0 } && result.BytesSaved > 2_600_000 && touched.Count == 2, "Optimizing rewrites each of the album's files once and measures the space saved");
        Check(File.ReadAllBytes(Path.Combine(root, "Artwork Backup", again.Candidates[0].Hash + ".jpg")).AsSpan().SequenceEqual(big), "The original cover is backed up once");
        Check(store.GetTrack(albumTracks[0])!.FileSizeBytes == new FileInfo(store.GetTrack(albumTracks[0])!.Location).Length, "The library records each file's new size");
        var after2 = await service.ScanAsync();
        Check(after2.Candidates.Count == 0 && after2.Reread == 0, "After optimizing, the scan finds nothing left and needn't reopen the files");

        var empty = Path.Combine(root, "empty.mp3");
        File.Copy(mp3, empty);
        AudioTagWriter.WriteArtwork(empty, null);
        var emptyId = store.AddTrack(new WBTunes.Core.Track { Title = "Missing", Album = "Big Cover", AlbumArtist = "Band", Location = empty });
        Check((await service.FindMissingAsync([])).Albums.Length == 0 && (await service.FindMissingAsync(albumTracks)).Albums.Length == 0,
            "Empty selections and covered selections never fall back to a library scan");
        Check(store.ReadArtworkScanTracks().Single(t => t.Id == emptyId).Cached == null, "Unselected files are never scanned");
        var single = await service.FindMissingAsync([emptyId, emptyId]);
        Check(single.Albums is [{ Songs.Length: 1, ExistingCoverPath: null }], "Selection excludes other tracks on the same album and deduplicates playlist entries");
        var gaps = await service.FindMissingAsync([.. albumTracks, emptyId]);
        Check(gaps.Albums is [{ Songs.Length: 1, ExistingCoverPath: not null }] && gaps.Albums[0].Songs[0].Location == empty,
            "Only uncovered songs in a partial album are offered");
        foreach (var invalid in new[] { FakeJpeg(801, 600, 20000), FakeJpeg(600, 801, 20000) })
        {
            try { AudioTagWriter.AddMissingArtwork(empty, invalid); throw new Exception("Oversized artwork accepted"); }
            catch (InvalidDataException) { }
        }
        var addedCover = FakeJpeg(800, 640, 20000);
        AudioTagWriter.AddMissingArtwork(empty, addedCover);
        try { AudioTagWriter.AddMissingArtwork(empty, back); throw new Exception("Existing artwork overwritten"); }
        catch (InvalidDataException) { }
        Check(AudioTagWriter.ReadArtwork(empty)!.SequenceEqual(addedCover) && (await service.FindMissingAsync([emptyId])).Albums.Length == 0,
            "Adding a missing cover respects both bounds, preserves existing art and clears the album from the scan");
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    }
    var accented = Path.Combine(root, "12 Cello Étude Suite.flac");
    var accentedInfo = new ProcessStartInfo(MediaTools.Resolve("ffmpeg")) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
    foreach (var arg in new[] { "-v", "error", "-i", source, "-metadata", "title=Cello Étude Suite", "-metadata", "artist=Dvořák", accented }) accentedInfo.ArgumentList.Add(arg);
    using (var process = Process.Start(accentedInfo)!) { await process.StandardError.ReadToEndAsync(); await process.WaitForExitAsync(); }
    var accentedMeta = await AudioMetadata.ReadAsync(accented);
    Check(accentedMeta.Title == "Cello Étude Suite" && accentedMeta.Artist == "Dvořák", "Accented tags are read as UTF-8");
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
    var mp3V0=await AudioMetadata.ReadAsync(await conversion.ConvertAsync(source,Path.Combine(root,"mp3-modes"),"mp3",new ConversionOptions{RateMode="vbr",VbrQuality=0,EncoderQuality=0}));
    var mp3V9=await AudioMetadata.ReadAsync(await conversion.ConvertAsync(source,Path.Combine(root,"mp3-modes"),"mp3",new ConversionOptions{RateMode="vbr",VbrQuality=9,EncoderQuality=9}));
    Check(mp3V0.Codec=="mp3" && mp3V9.Codec=="mp3" && mp3V0.BitRateKbps>mp3V9.BitRateKbps,"MP3 VBR level changes the encoded bitrate (V0 above V9)");
    var mp3Abr=await AudioMetadata.ReadAsync(await conversion.ConvertAsync(source,Path.Combine(root,"mp3-modes"),"mp3",new ConversionOptions{RateMode="abr",BitRateKbps=160,Channels=2,JointStereo=false,LowpassHz=17000}));
    Check(mp3Abr.Codec=="mp3" && mp3Abr.Channels==2 && mp3Abr.DurationMs>0,"MP3 ABR with simple stereo and lowpass creates playable MP3");
    var flacFast=await conversion.ConvertAsync(source,Path.Combine(root,"flac-levels"),"flac",new ConversionOptions{CompressionLevel=0});
    var flacSmall=await conversion.ConvertAsync(source,Path.Combine(root,"flac-levels"),"flac",new ConversionOptions{CompressionLevel=8});
    Check(new FileInfo(flacSmall).Length<=new FileInfo(flacFast).Length && (await AudioMetadata.ReadAsync(flacSmall)).Codec=="flac","FLAC compression level 8 is no larger than level 0");
    foreach(var (format,settings) in new[]{
        ("aac",new ConversionOptions{RateMode="abr",BitRateKbps=160}),
        ("aac",new ConversionOptions{RateMode="vbr",VbrQuality=7}),
        ("mp3",new ConversionOptions{RateMode="vbr",VbrQuality=10}),
        ("mp3",new ConversionOptions{CompressionLevel=8}),
        ("mp3",new ConversionOptions{Channels=1,JointStereo=true}),
        ("flac",new ConversionOptions{EncoderQuality=2}),
        ("flac",new ConversionOptions{CompressionLevel=9}),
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

        var playing = Path.Combine(root, "playing.flac"); var renamed = Path.Combine(root, "playing renamed.flac");
        var longInfo = new ProcessStartInfo(MediaTools.Resolve("ffmpeg")) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        foreach (var arg in new[] { "-v", "error", "-f", "lavfi", "-i", "sine=frequency=440:duration=8", "-metadata", "title=Before", playing }) longInfo.ArgumentList.Add(arg);
        using (var process = Process.Start(longInfo)!) { await process.StandardError.ReadToEndAsync(); await process.WaitForExitAsync(); }
        Exception? failure = null; player.PlaybackFailed += (_, error) => failure = error;
        AudioTagMetadata Titled(string title) => new(title, "", "", "", "", "", "", 0, 0, 0, "", false, "", "", "", "", "");
        await player.PlayAsync(playing);
        await Task.Delay(1500);
        var before = player.Position;
        await Task.Run(() => player.ReleaseSourceWhile(playing, () => { AudioTagWriter.WriteMetadata(playing, Titled(new string('L', 4000)), new HashSet<string> { "Title" }); File.Move(playing, renamed); return renamed; }));
        await Task.Delay(400);
        Check(failure == null && player.IsPlaying && player.Position >= before, "Retagging and renaming the playing file keeps playing from the same place");
        Check((await AudioMetadata.ReadAsync(renamed)).Title.Length == 4000, "Playing file's tags are rewritten");
        player.Pause(); var paused = player.Position;
        await Task.Run(() => player.ReleaseSourceWhile(renamed, () => { AudioTagWriter.WriteMetadata(renamed, Titled("After"), new HashSet<string> { "Title" }); return null; }));
        await Task.Delay(400);
        Check(failure == null && !player.IsPlaying && player.WantsPlayback == false && Math.Abs((player.Position - paused).TotalMilliseconds) < 50, "Retagging a paused file stays paused in place");
        player.Resume(); await Task.Delay(300);
        Check(player.IsPlaying && player.Position > paused, "Playback resumes after a paused retag");
        player.Stop();
        await Task.Delay(500); // Stop closes the decoder in the background.
    }
    Console.WriteLine($"{checks} audio checks passed.");
}
finally { Directory.Delete(root, recursive:true); }
