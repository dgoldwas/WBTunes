using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using WBTunes.Audio;
using WBTunes.Audio.Dlna;
using WBTunes.Core;

/// <summary>The DLNA media server (#11), run on loopback against a temporary library, with discovery off.</summary>
static class DlnaChecks
{
    static readonly XNamespace Didl = "urn:schemas-upnp-org:metadata-1-0/DIDL-Lite/", Dc = "http://purl.org/dc/elements/1.1/", Upnp = "urn:schemas-upnp-org:metadata-1-0/upnp/";

    public static async Task RunAsync(string root, Action<bool, string> check, Func<string, double, Task> generate)
    {
        var folder = Path.Combine(root, "dlna"); Directory.CreateDirectory(folder);
        var store = new LibraryStore(Path.Combine(folder, "library.db"));

        // A small library: an album with a cover, one without, a compilation, an awkward title, a protected file, an audiobook, a voice memo,
        // and 600 one-track albums by different artists so the long lists are split into letter folders.
        var covered = Path.Combine(folder, "covered.flac"); await generate(covered, 0.5);
        var cover = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+/aWQAAAAASUVORK5CYII=");
        AudioTagWriter.WriteArtwork(covered, cover);
        var bare = Path.Combine(folder, "bare.flac"); await generate(bare, 0.5);
        var bytes = Enumerable.Range(0, 1000).Select(i => (byte)(i % 251)).ToArray();
        string Fake(string name) { var path = Path.Combine(folder, name); File.WriteAllBytes(path, bytes); return path; }
        var awkward = "Rock & Roll <Live> \"Quoted\" 'single' Björk ☕ \u0001\u0007 end";
        var coveredId = store.AddTrack(new Track { Title = "Second", Artist = "Alpha", Album = "First Album", Genre = "Jazz", TrackNumber = 2, Year = 1999, Location = covered, DurationMs = 500 });
        var firstId = store.AddTrack(new Track { Title = "First", Artist = "Alpha", Album = "First Album", Genre = "Jazz", Composer = "Writer", TrackNumber = 1, Location = Fake("first.mp3"), DurationMs = 61_250, BitRateKbps = 320, SampleRate = 44100 });
        var bareId = store.AddTrack(new Track { Title = "Bare", Artist = "Beta", Album = "Bare Album", Genre = "Pop", Location = bare });
        var awkwardId = store.AddTrack(new Track { Title = awkward, Artist = awkward, Album = awkward, Genre = awkward, Location = Fake("awkward.mp3") });
        var compA = store.AddTrack(new Track { Title = "Comp A", Artist = "Singer A", Album = "Hits", Compilation = true, Location = Fake("comp-a.mp3") });
        var compB = store.AddTrack(new Track { Title = "Comp B", Artist = "Singer B", Album = "Hits", Compilation = true, Location = Fake("comp-b.mp3") });
        var protectedId = store.AddTrack(new Track { Title = "Protected", Artist = "Alpha", Album = "First Album", Location = Fake("protected.m4p") });
        var bookId = store.AddTrack(new Track { Title = "Chapter 1", Artist = "Author", Album = "A Book", MediaCategory = MediaCategories.Audiobook, Location = Fake("book.m4b") });
        var memoId = store.AddTrack(new Track { Title = "Memo", Artist = "Me", MediaCategory = MediaCategories.VoiceMemo, Genre = "Voice Memo", Location = Fake("memo.m4a") });
        var bigPath = Path.Combine(folder, "big.flac");
        using (var big = File.Create(bigPath)) big.SetLength(64L * 1024 * 1024);
        var bigId = store.AddTrack(new Track { Title = "Long one", Artist = "Longplayer", Album = "Long Album", Location = bigPath });
        var many = store.UpsertLocalTracks(Enumerable.Range(0, 600).Select(i => new Track
        {
            Title = $"Song {i}", Artist = $"{(char)('A' + i % 26)}rtist {i:000}", Album = $"{(char)('A' + i % 26)}lbum {i:000}", Genre = $"Genre {i:000}",
            Location = Path.Combine(folder, "many", $"{i}.mp3")
        }));
        // A genre (and its one artist) with 520 albums, some titled with a number; and a small genre whose album titles and artists sort differently.
        store.UpsertLocalTracks(Enumerable.Range(0, 520).Select(i => new Track
        {
            Title = $"Swing {i}", Artist = "Bandleader", Genre = "Big Band", Album = i % 40 == 0 ? $"{i} Big Band Hits" : $"{(char)('A' + i % 26)}ig Band Album {i:000}",
            Location = Path.Combine(folder, "band", $"{i}.mp3")
        }));
        store.UpsertLocalTracks(new[] { ("Zed", "Apple Album"), ("Abe", "Mango Album"), ("Moe", "Banana Album") }.Select(x => new Track
        {
            Title = x.Item2 + " song", Artist = x.Item1, Album = x.Item2, Genre = "Folk", Location = Path.Combine(folder, "folk", x.Item2 + ".mp3")
        }));
        var mix = store.CreatePlaylist("Mix");
        store.AddToPlaylist(mix, new[] { firstId, bareId, firstId, protectedId });
        var smart = store.CreateSmartPlaylist("Alpha songs", new TrackQuery { Artist = "Alpha" });
        var folderId = store.CreateFolder("Folder");
        var inside = store.CreatePlaylist("Inside", store.GetPlaylists().Single(p => p.Id == folderId).PersistentId);

        var artworkFolder = Path.Combine(folder, "art");
        var logLines = new List<string>();
        string[] Logged() { lock (logLines) return logLines.ToArray(); }
        using var server = new DlnaServer(store, new DlnaServerOptions
        {
            FriendlyName = "WBTunes: Test & <Library>", DeviceId = Guid.Parse("4d696e69-444c-4e41-9d00-000000000011"), Version = "test", Port = 0, Discovery = false,
            ArtworkFolder = artworkFolder, ResizeArtwork = (data, size) => Encoding.ASCII.GetBytes($"JPEG {size} from {data.Length}"),
            Log = line => { lock (logLines) logLines.Add(line); },
            Icons = new[] { new DlnaIcon(48, "image/png", new byte[] { 1, 2, 3 }) }
        });
        server.Start();
        check(server.Running && server.Port > 0, "DLNA server listens on a free port when asked for one");
        using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{server.Port}") };

        var description = XDocument.Parse(await http.GetStringAsync("/dlna/description.xml"));
        XNamespace device = "urn:schemas-upnp-org:device-1-0";
        check(description.Descendants(device + "friendlyName").Single().Value == "WBTunes: Test & <Library>" && description.Descendants(device + "UDN").Single().Value == "uuid:4d696e69-444c-4e41-9d00-000000000011"
            && description.Descendants(device + "serviceType").Select(e => e.Value).SequenceEqual(new[] { Ssdp.ContentDirectoryType, Ssdp.ConnectionManagerType, Ssdp.RegistrarType }), "Device description names the server, its UUID and its three services");
        foreach (var scpd in new[] { "/dlna/cd.xml", "/dlna/cm.xml", "/dlna/msrr.xml" }) XDocument.Parse(await http.GetStringAsync(scpd));
        check((await http.GetByteArrayAsync("/dlna/icon/48.png")).SequenceEqual(new byte[] { 1, 2, 3 }), "Service descriptions parse and icons are served");

        async Task<(int Status, XElement Response)> Soap(string service, string type, string action, params (string Name, string Value)[] arguments)
        {
            var body = $"<?xml version=\"1.0\"?><s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\"><s:Body><u:{action} xmlns:u=\"{type}\">"
                + string.Concat(arguments.Select(a => $"<{a.Name}>{System.Security.SecurityElement.Escape(a.Value)}</{a.Name}>")) + $"</u:{action}></s:Body></s:Envelope>";
            using var request = new HttpRequestMessage(HttpMethod.Post, "/dlna/control/" + service) { Content = new StringContent(body, Encoding.UTF8, "text/xml") };
            request.Headers.TryAddWithoutValidation("SOAPACTION", $"\"{type}#{action}\"");
            using var response = await http.SendAsync(request);
            var xml = XDocument.Parse(await response.Content.ReadAsStringAsync());
            return ((int)response.StatusCode, xml.Root!.Elements().Single().Elements().Single());
        }
        async Task<(XElement Didl, int Returned, int Total, int Status, string Error)> Browse(string id, string flag = "BrowseDirectChildren", int start = 0, int count = 0)
        {
            var (status, response) = await Soap("cd", Ssdp.ContentDirectoryType, "Browse", ("ObjectID", id), ("BrowseFlag", flag), ("Filter", "*"), ("StartingIndex", start.ToString()), ("RequestedCount", count.ToString()), ("SortCriteria", ""));
            if (status != 200) return (new XElement("none"), 0, 0, status, response.Descendants().FirstOrDefault(e => e.Name.LocalName == "errorCode")?.Value ?? "");
            var didl = XDocument.Parse(response.Element("Result")!.Value, LoadOptions.None).Root!;
            return (didl, int.Parse(response.Element("NumberReturned")!.Value), int.Parse(response.Element("TotalMatches")!.Value), status, "");
        }
        static IEnumerable<(string Id, string Title, string Class)> Objects(XElement didl) => didl.Elements().Select(e => ((string)e.Attribute("id")!, e.Element(Dc + "title")!.Value, e.Element(Upnp + "class")!.Value));

        var rootChildren = Objects((await Browse("0")).Didl).ToList();
        check(rootChildren.Select(o => o.Id).SequenceEqual(new[] { "music", "playlists", "audiobooks", "voicememos" }), "Root holds Music, Playlists, Audiobooks and Voice Memos");
        var music = Objects((await Browse("music")).Didl).Select(o => o.Title).ToList();
        check(music.SequenceEqual(new[] { "Artists", "Albums", "Genres", "Composers", "Recently Added" }), "Music holds Artists, Albums, Genres, Composers and Recently Added");

        // Over 500 artists, albums and genres: letter folders, # for names that don't start with A–Z.
        var artistBuckets = await Browse("artists");
        var bucketIds = Objects(artistBuckets.Didl).Select(o => o.Id).ToList();
        check(bucketIds.Contains("artists.A") && bucketIds.Contains("artists.Z") && bucketIds.Contains("artists.#") && bucketIds.All(id => id.StartsWith("artists.")), "A long artist list is split into A–Z and # folders");
        var bucketA = await Browse("artists.A");
        check(bucketA.Total == Objects(bucketA.Didl).Count() && Objects(bucketA.Didl).Any(o => o.Title == "Alpha") && Objects(bucketA.Didl).All(o => o.Class == "object.container.person.musicArtist"), "A letter folder lists that letter's artists");
        check(Objects((await Browse("artists.#")).Didl).Any(o => o.Title == "Compilations"), "Compilations are grouped as one artist when Group compilations is on");
        check(Objects((await Browse("albums")).Didl).All(o => o.Id.StartsWith("albums.")) && (await Browse("genres")).Didl.Elements().All(e => ((string)e.Attribute("id")!).StartsWith("genres.")), "Long album and genre lists are split by letter too");
        var alpha = Objects(bucketA.Didl).Single(o => o.Title == "Alpha");
        check(alpha.Id == "ar" + firstId.ToString() || alpha.Id == "ar" + coveredId.ToString(), "An artist's id is its lowest track id");
        var alphaAlbums = Objects((await Browse(alpha.Id)).Didl).ToList();
        var firstAlbumId = "al" + Math.Min(coveredId, firstId);
        check(alphaAlbums.Count == 1 && alphaAlbums[0].Id == firstAlbumId && alphaAlbums[0].Class == "object.container.album.musicAlbum", "An artist holds its albums, named by their lowest track id");
        var albumTracks = await Browse(firstAlbumId);
        var trackItems = albumTracks.Didl.Elements(Didl + "item").ToList();
        check(trackItems.Select(e => (string)e.Attribute("id")!).SequenceEqual(new[] { "t" + firstId, "t" + coveredId }), "An album lists its tracks in track order and leaves out protected files");
        var firstItem = trackItems[0];
        var res = firstItem.Element(Didl + "res")!;
        check(res.Value == $"http://127.0.0.1:{server.Port}/dlna/media/{firstId}.mp3" && ((string)res.Attribute("protocolInfo")!).StartsWith("http-get:*:audio/mpeg:DLNA.ORG_PN=MP3;DLNA.ORG_OP=01")
            && (string)res.Attribute("size")! == "1000" && (string)res.Attribute("duration")! == "0:01:01.250" && (string)res.Attribute("bitrate")! == "40000" && (string)res.Attribute("sampleFrequency")! == "44100",
            "A track's res carries its URL, protocol info, size, duration, bit rate and sample rate");
        var art = firstItem.Elements(Upnp + "albumArtURI").Select(e => e.Value).ToList();
        check(art.Count == 2 && art.All(url => url.Contains($"/dlna/art/{firstId}-")) && firstItem.Element(Upnp + "originalTrackNumber")!.Value == "1" && firstItem.Element(Upnp + "album")!.Value == "First Album", "A track names its album, number and the album's cover");

        // Paging
        var page = await Browse("artists.B", start: 3, count: 5);
        var whole = await Browse("artists.B");
        check(page.Returned == 5 && page.Total == whole.Total && Objects(page.Didl).Select(o => o.Id).SequenceEqual(Objects(whole.Didl).Skip(3).Take(5).Select(o => o.Id)), "Paging returns the requested slice with the full TotalMatches");
        var beyond = await Browse("artists.B", start: 1000, count: 5);
        check(beyond.Status == 200 && beyond.Returned == 0 && beyond.Total == whole.Total, "A page past the end is empty");
        check((await Browse("albums.A", count: 0)).Returned <= DlnaCatalog.BucketThreshold, "RequestedCount 0 returns at most 500 objects");

        var genresInJ = Objects((await Browse("genres.J")).Didl).ToList();
        check(genresInJ.Count == 1 && genresInJ[0].Title == "Jazz" && Objects((await Browse(genresInJ[0].Id)).Didl).Single().Id == firstAlbumId, "A genre holds its albums");
        var composers = Objects((await Browse("composers")).Didl).ToList();
        check(composers.Count == 1 && composers[0].Title == "Writer" && Objects((await Browse(composers[0].Id)).Didl).Single().Id == firstAlbumId, "A composer holds the albums with their work");
        // A genre lists its albums by title; one with over 500 albums is split into letter folders, as is an artist with that many.
        var folk = Objects((await Browse("genres.F")).Didl).Single(o => o.Title == "Folk");
        check(Objects((await Browse(folk.Id)).Didl).Select(o => o.Title).SequenceEqual(new[] { "Apple Album", "Banana Album", "Mango Album" }), "A genre lists its albums by title, not by artist");
        var bigBand = Objects((await Browse("genres.B")).Didl).Single(o => o.Title == "Big Band");
        var bigBandMeta = (await Browse(bigBand.Id, "BrowseMetadata")).Didl.Elements().Single();
        var bigBandFolders = await Browse(bigBand.Id);
        var folderIds = Objects(bigBandFolders.Didl).Select(o => o.Id).ToList();
        check(folderIds.First() == bigBand.Id + ".#" && folderIds.Skip(1).SequenceEqual(Enumerable.Range(0, 26).Select(i => $"{bigBand.Id}.{(char)('A' + i)}"))
            && Objects(bigBandFolders.Didl).All(o => o.Class == "object.container.storageFolder") && (string)bigBandMeta.Attribute("childCount")! == "27",
            "A genre with over 500 albums is split into # and A–Z folders");
        var bigBandC = await Browse(bigBand.Id + ".C");
        var cTitles = Objects(bigBandC.Didl).Select(o => o.Title).ToList();
        check(cTitles.Count > 0 && cTitles.All(t => t.StartsWith('C')) && cTitles.SequenceEqual(cTitles.OrderBy(t => t, StringComparer.InvariantCultureIgnoreCase))
            && bigBandC.Didl.Elements().All(e => (string)e.Attribute("parentID")! == bigBand.Id + ".C"), "A genre's letter folder lists that letter's albums by title");
        check(Objects((await Browse(bigBand.Id + ".#")).Didl).Select(o => o.Title).SequenceEqual(Enumerable.Range(0, 13).Select(i => $"{i * 40} Big Band Hits").OrderBy(t => t, StringComparer.InvariantCultureIgnoreCase)), "Album titles starting with a number are filed under #");
        var letterMeta = (await Browse(bigBand.Id + ".C", "BrowseMetadata")).Didl.Elements().Single();
        check((string)letterMeta.Attribute("parentID")! == bigBand.Id && letterMeta.Element(Dc + "title")!.Value == "C" && (string)letterMeta.Attribute("childCount")! == cTitles.Count.ToString(), "A genre's letter folder describes itself under its genre");
        var bandleader = Objects((await Browse("artists.B")).Didl).Single(o => o.Title == "Bandleader");
        check(Objects((await Browse(bandleader.Id)).Didl).Select(o => o.Id).Contains(bandleader.Id + ".S"), "An artist with over 500 albums is split into letter folders too");
        check((await Browse(bigBand.Id + ".c")).Error == "701" && (await Browse(folk.Id + ".A")).Error == "701" && (await Browse(alpha.Id + ".F", "BrowseMetadata")).Error == "701",
            "Letter folders exist only for long lists, in capitals");

        var recent = await Browse("recent");
        check(recent.Total == DlnaCatalog.RecentAlbums && Objects(recent.Didl).All(o => o.Class == "object.container.album.musicAlbum"), "Recently Added lists the newest albums");
        check(Objects((await Browse("audiobooks")).Didl).Single().Title == "A Book" && Objects((await Browse("voicememos")).Didl).Single().Id == "t" + memoId, "Audiobooks hold books and Voice Memos hold memos");

        // Playlists keep their order and repeats; servable tracks only.
        var playlistList = Objects((await Browse("playlists")).Didl).ToList();
        check(playlistList.Select(o => o.Title).SequenceEqual(new[] { "Alpha songs", "Folder", "Mix" }) && playlistList.Single(o => o.Title == "Folder").Class == "object.container.storageFolder", "Playlists list playlists and folders, folders holding their playlists");
        check(Objects((await Browse("pl" + folderId)).Didl).Single().Id == "pl" + inside, "A folder holds the playlists inside it");
        var mixItems = (await Browse("pl" + mix)).Didl.Elements(Didl + "item").ToList();
        var mixIds = mixItems.Select(e => (string)e.Attribute("id")!).ToList();
        check(mixIds.SequenceEqual(new[] { $"p{mix}.0", $"p{mix}.1", $"p{mix}.2" }) && mixItems[0].Element(Didl + "res")!.Value == mixItems[2].Element(Didl + "res")!.Value, "A playlist keeps its order and repeated tracks as separate entries");
        var smartItems = Objects((await Browse("pl" + smart)).Didl).ToList();
        check(smartItems.Count == 2 && smartItems.All(o => o.Title is "First" or "Second"), "A live smart playlist lists its current matches");

        // BrowseMetadata on each kind of id
        foreach (var (id, parent) in new[] { ("0", "-1"), ("music", "0"), ("artists", "music"), ("artists.A", "artists"), (alpha.Id, "artists.A"), (firstAlbumId, "albums.F"), ("t" + firstId, firstAlbumId),
            (genresInJ[0].Id, "genres.J"), (composers[0].Id, "composers"), ("recent", "music"), ("playlists", "0"), ("pl" + inside, "pl" + folderId), ($"p{mix}.2", "pl" + mix), ("voicememos", "0") })
        {
            var meta = await Browse(id, "BrowseMetadata");
            var element = meta.Didl.Elements().SingleOrDefault();
            check(meta.Returned == 1 && meta.Total == 1 && (string?)element?.Attribute("id") == id && (string?)element?.Attribute("parentID") == parent, $"BrowseMetadata describes {id} under {parent}");
        }
        foreach (var unknown in new[] { "nope", "t999999", "t" + protectedId, "al0", "ar01", "artists.a", "p1.x", "pl999" })
            check((await Browse(unknown)).Error == "701" && (await Browse(unknown, "BrowseMetadata")).Error == "701", $"Unknown id {unknown} returns UPnP error 701");
        check((await Browse("0", "Sideways")).Error == "402", "An unknown BrowseFlag returns UPnP error 402");

        // Awkward text survives as XML
        var awkwardAlbum = await Browse("al" + awkwardId, "BrowseMetadata");
        check(awkwardAlbum.Didl.Elements().Single().Element(Dc + "title")!.Value == "Rock & Roll <Live> \"Quoted\" 'single' Björk ☕  end", "Titles with &, <, quotes and non-ASCII text survive, and control characters are dropped");
        var awkwardTracks = await Browse("al" + awkwardId);
        check(awkwardTracks.Didl.Elements(Didl + "item").Single().Element(Upnp + "artist")!.Value.Contains("Björk ☕"), "Awkward track metadata parses as XML");

        // Other actions
        check((await Soap("cd", Ssdp.ContentDirectoryType, "GetSystemUpdateID")).Response.Element("Id")!.Value == ((uint)store.GetCatalogVersion()).ToString(), "GetSystemUpdateID reports the catalog version");
        var caps = await Soap("cd", Ssdp.ContentDirectoryType, "GetSearchCapabilities");
        check(caps.Status == 200 && caps.Response.Element("SearchCaps")!.Value == "" && (await Soap("cd", Ssdp.ContentDirectoryType, "GetSortCapabilities")).Response.Element("SortCaps")!.Value == "", "Search and sort capabilities are empty for now");
        var protocols = await Soap("cm", Ssdp.ConnectionManagerType, "GetProtocolInfo");
        check(protocols.Response.Element("Source")!.Value.Contains("http-get:*:audio/flac:") && protocols.Response.Element("Sink")!.Value == "", "GetProtocolInfo lists the formats served");
        check((await Soap("cm", Ssdp.ConnectionManagerType, "GetCurrentConnectionIDs")).Response.Element("ConnectionIDs")!.Value == "0"
            && (await Soap("cm", Ssdp.ConnectionManagerType, "GetCurrentConnectionInfo", ("ConnectionID", "0"))).Response.Element("Direction")!.Value == "Output", "ConnectionManager reports its one connection");
        check((await Soap("msrr", Ssdp.RegistrarType, "IsAuthorized", ("DeviceID", ""))).Response.Element("Result")!.Value == "1", "The media receiver registrar authorizes every device");

        // Media
        var mediaUrl = $"/dlna/media/{firstId}.mp3";
        using (var whole2 = await http.GetAsync(mediaUrl))
            check(whole2.StatusCode == HttpStatusCode.OK && (await whole2.Content.ReadAsByteArrayAsync()).SequenceEqual(bytes) && whole2.Content.Headers.ContentType!.MediaType == "audio/mpeg"
                && whole2.Headers.GetValues("contentFeatures.dlna.org").Single().StartsWith("DLNA.ORG_PN=MP3") && whole2.Headers.AcceptRanges.Contains("bytes"), "Media is served whole with its MIME type and DLNA headers");
        async Task<HttpResponseMessage> Ranged(string range, HttpMethod? method = null)
        {
            var request = new HttpRequestMessage(method ?? HttpMethod.Get, mediaUrl);
            if (range.Length > 0) request.Headers.TryAddWithoutValidation("Range", range);
            return await http.SendAsync(request);
        }
        using (var ab = await Ranged("bytes=10-19"))
            check(ab.StatusCode == HttpStatusCode.PartialContent && (await ab.Content.ReadAsByteArrayAsync()).SequenceEqual(bytes[10..20]) && ab.Content.Headers.ContentRange!.ToString() == "bytes 10-19/1000", "bytes=a-b returns that range");
        using (var open = await Ranged("bytes=990-"))
            check(open.StatusCode == HttpStatusCode.PartialContent && (await open.Content.ReadAsByteArrayAsync()).SequenceEqual(bytes[990..]), "bytes=a- returns the rest of the file");
        using (var suffix = await Ranged("bytes=-5"))
            check(suffix.StatusCode == HttpStatusCode.PartialContent && (await suffix.Content.ReadAsByteArrayAsync()).SequenceEqual(bytes[995..]), "A suffix range returns the end of the file");
        using (var unsatisfiable = await Ranged("bytes=5000-"))
            check(unsatisfiable.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable && unsatisfiable.Content.Headers.ContentRange!.ToString() == "bytes */1000", "An unsatisfiable range returns 416");
        using (var head = await Ranged("", HttpMethod.Head))
            check(head.StatusCode == HttpStatusCode.OK && head.Content.Headers.ContentLength == 1000 && (await head.Content.ReadAsByteArrayAsync()).Length == 0, "HEAD reports the length without a body");
        foreach (var missing in new[] { $"/dlna/media/{protectedId}.m4p", "/dlna/media/999999.mp3", "/dlna/media/../library.db", $"/dlna/media/0{firstId}.mp3" })
            using (var notFound = await http.GetAsync(missing)) check(notFound.StatusCode == HttpStatusCode.NotFound, $"{missing} isn't served");
        using (var book = await http.GetAsync($"/dlna/media/{bookId}.m4b")) check(book.StatusCode == HttpStatusCode.OK && book.Content.Headers.ContentType!.MediaType == "audio/mp4", "Audiobooks are served as MP4 audio");

        // Artwork
        var thumb = await http.GetByteArrayAsync($"/dlna/art/{coveredId}-160.jpg");
        var large = await http.GetByteArrayAsync($"/dlna/art/{coveredId}-600.jpg");
        check(Encoding.ASCII.GetString(thumb) == $"JPEG 160 from {cover.Length}" && Encoding.ASCII.GetString(large) == $"JPEG 600 from {cover.Length}", "The embedded cover is resized to thumbnail and large sizes");
        check(Directory.GetFiles(artworkFolder, "*.jpg").Length == 2, "Resized covers are cached on disk");
        using (var noCover = await http.GetAsync($"/dlna/art/{bareId}-160.jpg")) check(noCover.StatusCode == HttpStatusCode.NotFound, "A track without a cover returns 404");
        using (var oddSize = await http.GetAsync($"/dlna/art/{coveredId}-1000.jpg")) check(oddSize.StatusCode == HttpStatusCode.NotFound, "Only the two cover sizes are made");

        // Events: an initial event reaches the subscriber, and renewal and unsubscribing work.
        var callback = new TcpListener(IPAddress.Loopback, 0); callback.Start();
        var callbackPort = ((IPEndPoint)callback.LocalEndpoint).Port;
        var received = Task.Run(async () =>
        {
            using var client = await callback.AcceptTcpClientAsync();
            using var reader = new StreamReader(client.GetStream(), Encoding.UTF8);
            var text = new StringBuilder();
            string? line;
            while ((line = await reader.ReadLineAsync()) is { Length: > 0 }) text.AppendLine(line);
            var length = int.Parse(text.ToString().Split('\n').First(l => l.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)).Split(':')[1].Trim());
            var body = new char[length]; var read = 0;
            while (read < length) read += await reader.ReadAsync(body, read, length - read);
            var writer = client.GetStream(); await writer.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 0\r\n\r\n"));
            return text + new string(body);
        });
        using (var subscribe = new HttpRequestMessage(new HttpMethod("SUBSCRIBE"), "/dlna/event/cd"))
        {
            subscribe.Headers.TryAddWithoutValidation("CALLBACK", $"<http://127.0.0.1:{callbackPort}/events>");
            subscribe.Headers.TryAddWithoutValidation("NT", "upnp:event");
            subscribe.Headers.TryAddWithoutValidation("TIMEOUT", "Second-300");
            using var subscribed = await http.SendAsync(subscribe);
            var sid = subscribed.Headers.GetValues("SID").Single();
            check(subscribed.StatusCode == HttpStatusCode.OK && sid.StartsWith("uuid:") && subscribed.Headers.GetValues("TIMEOUT").Single() == "Second-300", "SUBSCRIBE returns a subscription id and timeout");
            var completed = await Task.WhenAny(received, Task.Delay(TimeSpan.FromSeconds(10)));
            var notification = completed == received ? await received : "";
            check(notification.StartsWith("NOTIFY /events") && notification.Contains("SID: " + sid) && notification.Contains("SEQ: 0") && notification.Contains("<SystemUpdateID>"), "The subscriber receives an initial SystemUpdateID event");
            using var renew = new HttpRequestMessage(new HttpMethod("SUBSCRIBE"), "/dlna/event/cd");
            renew.Headers.TryAddWithoutValidation("SID", sid);
            using (var renewed = await http.SendAsync(renew)) check(renewed.StatusCode == HttpStatusCode.OK && renewed.Headers.GetValues("SID").Single() == sid, "A subscription can be renewed");
            using var unsubscribe = new HttpRequestMessage(new HttpMethod("UNSUBSCRIBE"), "/dlna/event/cd");
            unsubscribe.Headers.TryAddWithoutValidation("SID", sid);
            using (var gone = await http.SendAsync(unsubscribe)) check(gone.StatusCode == HttpStatusCode.OK && server.SubscriptionCount == 0, "UNSUBSCRIBE ends the subscription");
        }
        callback.Stop();
        using (var outside = new HttpRequestMessage(new HttpMethod("SUBSCRIBE"), "/dlna/event/cd"))
        {
            outside.Headers.TryAddWithoutValidation("CALLBACK", "<http://8.8.8.8/events>");
            outside.Headers.TryAddWithoutValidation("NT", "upnp:event");
            using var refused = await http.SendAsync(outside);
            check(refused.StatusCode == HttpStatusCode.PreconditionFailed, "Event callbacks outside the local network are refused");
        }

        // A library change is picked up: the update id moves and a new album appears.
        var before = server.Catalog.UpdateId;
        store.AddTrack(new Track { Title = "New", Artist = "Alpha", Album = "Zulu Newest", Location = Fake("new.mp3") });
        await Task.Delay(2200);
        check(server.Catalog.UpdateId != before && Objects((await Browse("albums.Z")).Didl).Any(o => o.Title == "Zulu Newest"), "The catalog is rebuilt when the library changes");
        server.SetCatalogOptions(new DlnaCatalogOptions(UseAlbumArtists: false, GroupCompilations: false));
        var ungrouped = Objects((await Browse("artists.S")).Didl).Select(o => o.Title).ToList();
        check(ungrouped.Contains("Singer A") && ungrouped.Contains("Singer B") && !Objects((await Browse("artists.#")).Didl).Any(o => o.Title == "Compilations"), "Turning off Group compilations lists compilation artists by name");
        check(server.Status.Clients.Any(c => IPAddress.IsLoopback(c.Address)), "Connected devices are listed");

        // The request log: a numbered line when each request ends, with its status, size and time; a Browse names what was asked for and what was
        // returned; a player hanging up part way through a song is recorded with how much it got.
        await Browse("artists.B", start: 3, count: 5);
        await Task.Delay(200);
        check(Logged().Any(l => l.Contains("-> 200 OK") && l.Contains("Browse artists.B BrowseDirectChildren from 3 count 5 returned 5 of ")), "The log records what each Browse asked for and returned");
        await Browse("nope");
        await Task.Delay(200);
        check(Logged().Any(l => l.Contains("-> 500 Internal Server Error") && l.Contains("Browse nope") && l.Contains("UPnP error 701")), "The log records a failed Browse and its UPnP error");
        using (var hangUp = new TcpClient())
        {
            await hangUp.ConnectAsync(IPAddress.Loopback, server.Port);
            var wire = hangUp.GetStream();
            await wire.WriteAsync(Encoding.ASCII.GetBytes($"GET /dlna/media/{bigId}.flac HTTP/1.1\r\nHost: 127.0.0.1\r\nUser-Agent: HangUp/1.0\r\n\r\n"));
            var some = new byte[65536]; var got = 0;
            while (got < 1 << 20) { var n = await wire.ReadAsync(some); if (n == 0) break; got += n; }
            hangUp.Client.LingerState = new LingerOption(true, 0);
        }
        string? ended = null;
        for (var wait = 0; wait < 50 && ended == null; wait++) { await Task.Delay(100); ended = Logged().FirstOrDefault(l => l.Contains("-> 200 OK") && l.Contains("of 67108864") && l.Contains("connection closed by 127.0.0.1")); }
        var sent = ended == null ? -1 : long.Parse(System.Text.RegularExpressions.Regex.Match(ended, @"OK, ([\d,]+) bytes").Groups[1].Value.Replace(",", ""));
        check(sent is > 0 and < 64L * 1024 * 1024, $"A player hanging up part way through a song is logged with how much it was sent ({sent:N0} bytes)");
        var numbered = Logged().Where(l => l.StartsWith('#')).ToList();
        check(numbered.Count > 0 && numbered.Where(l => !l.Contains(" -> ")).All(start => numbered.Any(end => end.StartsWith(start.Split(' ')[0] + " -> "))), "Every logged request has a matching line when it ends");

        // Discovery leaves out virtual switches
        check(LocalNetwork.IsVirtualAdapter("vEthernet (Default Switch)", "Hyper-V Virtual Ethernet Adapter") && LocalNetwork.IsVirtualAdapter("Ethernet 3", "VirtualBox Host-Only Ethernet Adapter")
            && !LocalNetwork.IsVirtualAdapter("Ethernet 2", "Intel(R) Ethernet Controller I225-V") && !LocalNetwork.IsVirtualAdapter("Wi-Fi", "Intel(R) Wi-Fi 6E AX211 160MHz"), "Hyper-V, WSL and VirtualBox adapters are recognised as virtual");
        var mixed = new[] { new LocalSubnet(IPAddress.Parse("192.168.0.2"), IPAddress.Parse("255.255.255.0"), 5, "Ethernet 2"), new LocalSubnet(IPAddress.Parse("172.21.208.1"), IPAddress.Parse("255.255.240.0"), 9, "vEthernet (Default Switch)", Virtual: true) };
        check(LocalNetwork.ForDiscovery(mixed).Single().InterfaceName == "Ethernet 2" && LocalNetwork.ForDiscovery(mixed.Skip(1).ToArray()).Count == 1 && LocalNetwork.IsAllowed(IPAddress.Parse("172.21.208.9"), mixed),
            "Discovery uses only real adapters when there are any, while virtual ones may still connect");

        // SSDP messages, without the network
        var search = Ssdp.ParseSearch("M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1900\r\nMAN: \"ssdp:discover\"\r\nMX: 3\r\nST: urn:schemas-upnp-org:device:MediaServer:1\r\n\r\n");
        check(search == ("urn:schemas-upnp-org:device:MediaServer:1", 3), "An M-SEARCH is parsed");
        check(Ssdp.ParseSearch("M-SEARCH * HTTP/1.1\r\nST: ssdp:all\r\n\r\n") == null && Ssdp.ParseSearch("NOTIFY * HTTP/1.1\r\nNT: upnp:rootdevice\r\n\r\n") == null, "Messages that aren't discovery searches are ignored");
        var deviceId = Guid.Parse("4d696e69-444c-4e41-9d00-000000000011");
        check(Ssdp.Matches("ssdp:all", deviceId).Count == 6 && Ssdp.Matches("upnp:rootdevice", deviceId).Single().Usn == "uuid:4d696e69-444c-4e41-9d00-000000000011::upnp:rootdevice"
            && Ssdp.Matches("uuid:4d696e69-444c-4e41-9d00-000000000011", deviceId).Single().Usn == "uuid:4d696e69-444c-4e41-9d00-000000000011"
            && Ssdp.Matches(Ssdp.ContentDirectoryType, deviceId).Single().Usn.EndsWith("::" + Ssdp.ContentDirectoryType)
            && Ssdp.Matches("urn:schemas-upnp-org:device:MediaRenderer:1", deviceId).Count == 0 && Ssdp.Matches("urn:schemas-upnp-org:device:MediaServer:2", deviceId).Count == 0,
            "Searches are answered for everything, the root device, the UUID and each type, and not for other devices or newer versions");
        var reply = Ssdp.SearchResponse("upnp:rootdevice", "uuid:x::upnp:rootdevice", "http://192.168.1.5:47825/dlna/description.xml", "WBTunes", new DateTime(2026, 11, 25, 12, 0, 0, DateTimeKind.Utc));
        check(reply.StartsWith("HTTP/1.1 200 OK\r\n") && reply.Contains("\r\nST: upnp:rootdevice\r\n") && reply.Contains("\r\nLOCATION: http://192.168.1.5:47825/dlna/description.xml\r\n") && reply.Contains("\r\nEXT:\r\n")
            && reply.Contains("CACHE-CONTROL: max-age=1800") && reply.Contains("DATE: Wed, 25 Nov 2026 12:00:00 GMT") && reply.EndsWith("\r\n\r\n"), "A search response carries ST, USN, LOCATION, EXT and the cache time");
        var alive = Ssdp.Notify(Ssdp.DeviceType, "uuid:x::" + Ssdp.DeviceType, "http://192.168.1.5:47825/dlna/description.xml", "WBTunes", alive: true);
        var byebye = Ssdp.Notify(Ssdp.DeviceType, "uuid:x::" + Ssdp.DeviceType, null, "WBTunes", alive: false);
        check(alive.StartsWith("NOTIFY * HTTP/1.1\r\nHOST: 239.255.255.250:1900\r\n") && alive.Contains("NTS: ssdp:alive") && alive.Contains("LOCATION: ") && byebye.Contains("NTS: ssdp:byebye") && !byebye.Contains("LOCATION"), "Announcements and goodbyes are formatted");

        // Who may connect
        var home = new[] { new LocalSubnet(IPAddress.Parse("192.168.1.5"), IPAddress.Parse("255.255.255.0"), 1, "Ethernet") };
        check(LocalNetwork.IsAllowed(IPAddress.Parse("192.168.1.77"), home) && LocalNetwork.IsAllowed(IPAddress.Loopback, home) && LocalNetwork.IsAllowed(IPAddress.Parse("::ffff:192.168.1.9"), home)
            && !LocalNetwork.IsAllowed(IPAddress.Parse("192.168.2.77"), home) && !LocalNetwork.IsAllowed(IPAddress.Parse("8.8.8.8"), home) && !LocalNetwork.IsAllowed(IPAddress.Parse("100.101.102.103"), home),
            "Only this computer and its local subnets may connect");
        check(LocalNetwork.IsPrivate(IPAddress.Parse("10.1.2.3")) && LocalNetwork.IsPrivate(IPAddress.Parse("172.20.0.1")) && LocalNetwork.IsPrivate(IPAddress.Parse("192.168.0.1"))
            && !LocalNetwork.IsPrivate(IPAddress.Parse("172.32.0.1")) && !LocalNetwork.IsPrivate(IPAddress.Parse("100.64.0.1")), "Private ranges are recognised; Tailscale's are not private");
        check(LocalNetwork.AddressFacing(IPAddress.Parse("192.168.1.77"), home)!.Equals(IPAddress.Parse("192.168.1.5")) && LocalNetwork.AddressFacing(IPAddress.Parse("10.0.0.1"), home) == null, "The address a client is given is on its subnet");
        check(DlnaCatalog.Letter("Élan") == "E" && DlnaCatalog.Letter("  zed") == "Z" && DlnaCatalog.Letter("2Pac") == "#" && DlnaCatalog.Letter("") == "#" && DlnaCatalog.Letter("Ωmega") == "#", "Names are filed under their unaccented first letter, or #");
    }
}
