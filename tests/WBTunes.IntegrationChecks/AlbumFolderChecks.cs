using WBTunes.Audio;
using WBTunes.Core;

/// <summary>Clean Up Album Folders: albums iTunes put in one shortened folder get a folder each, with nothing lost or overwritten.</summary>
static class AlbumFolderChecks
{
    public static Task RunAsync(string temporary, Action<bool, string> check)
    {
        var root = Directory.CreateDirectory(Path.Combine(temporary, "cleanup-managed")).FullName;
        var journals = Path.Combine(temporary, "cleanup-journals");
        var store = new LibraryStore(Path.Combine(temporary, "cleanup.db"));
        // Each file holds its own first path, so a mix-up between files shows.
        Track Add(string path, string title, string album, int number, bool compilation = false, string artist = "Composer", bool onDisk = true)
        {
            path = Path.IsPathRooted(path) ? path : Path.Combine(root, path);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if (onDisk && !File.Exists(path)) File.WriteAllText(path, path);
            return store.GetTrack(store.AddTrack(new Track { Title = title, Artist = artist, Album = album, TrackNumber = number, Compilation = compilation, Location = path }))!;
        }
        AlbumFolderCleanup Read(params Track[] tracks) => AlbumFolderCleanup.Read(store, root, tracks.Select(track => track.Id).ToArray());
        List<string> Apply(AlbumFolderPlan plan) => plan.Moves.Select(move => AlbumFolderCleanup.Apply(store, move, journals, (_, change) => change())).OfType<string>().ToList();
        bool At(Track track, string path) => store.GetTrack(track.Id)!.Location == Path.Combine(root, path) && File.ReadAllText(Path.Combine(root, path)) == track.Location;

        var plain = Add(@"Composer\Film\01 Theme 1.mp3", "Theme", "Film", 1);
        var plainInPlace = Add(@"Composer\Film\02 Finale.mp3", "Finale", "Film", 2);
        var expanded = Add(@"Composer\Film\01 Theme.mp3", "Theme", "Film (Expanded)", 1);
        var cut = Add(@"Composer\Film\03 A Very Long Ti.mp3", "A Very Long Title", "Film: Rejected", 3);
        var below = Add(@"Composer\Film\Extras\01 Extra.mp3", "Extra", "Extras", 1);
        var sibling = Add(@"Composer\Film]\01 Sibling.mp3", "Sibling", "Sibling", 1);

        var alone = Read(plain).Plan(includeOthers: false);
        check(alone.Moves.Single().Destination == Path.Combine(root, @"Composer\Film\01 Theme (2).mp3") && alone.InPlace == 1, "Cleaning up one album alone never takes a name another album's file still has");
        var film = Read(plain); var plan = film.Plan(includeOthers: true);
        check(plan.Moves.Count == 3 && plan.InPlace == 1 && !film.Tracks.ContainsKey(below.Id) && !film.Tracks.ContainsKey(sibling.Id), "Cleanup reads the other albums in the folder, but not folders below or beside it");
        var problems = Apply(plan);
        check(problems.Count == 0 && At(plain, @"Composer\Film\01 Theme.mp3") && At(expanded, @"Composer\Film (Expanded)\01 Theme.mp3") && At(cut, @"Composer\Film_ Rejected\03 A Very Long Title.mp3")
            && At(plainInPlace, @"Composer\Film\02 Finale.mp3") && Directory.GetFiles(Path.Combine(root, "Composer", "Film")).Length == 2,
            "Albums in one folder get a folder each, take back their full names, and keep the right audio");
        check(Read(plain, expanded, cut).Plan(includeOthers: true).Moves.Count == 0, "Cleaning up again finds nothing to move");

        var first = Add(@"Composer\Swap\01 One.mp3", "Two", "Swap", 1); var second = Add(@"Composer\Swap\01 Two.mp3", "One", "Swap", 1);
        problems = Apply(Read(first).Plan(includeOthers: true));
        var swapped = new[] { first, second }.Select(track => store.GetTrack(track.Id)!.Location).ToArray();
        check(problems.Count == 0 && swapped.Distinct().Count() == 2 && File.ReadAllText(swapped[0]) == first.Location && File.ReadAllText(swapped[1]) == second.Location, "Two files that want each other's names never overwrite one another");

        var twinOne = Add(@"Composer\Twins\a.mp3", "Twin", "Twins", 1); var twinTwo = Add(@"Composer\Twins\b.mp3", "Twin", "Twins", 1);
        problems = Apply(Read(twinOne).Plan(includeOthers: true));
        check(problems.Count == 0 && At(twinOne, @"Composer\Twins\01 Twin.mp3") && At(twinTwo, @"Composer\Twins\01 Twin (2).mp3") && Read(twinOne).Plan(includeOthers: true).Moves.Count == 0, "Songs with the same name are numbered once and then left alone");

        var hits = Add(@"Compilations\Hits_ The\01 Song.mp3", "Song", "Hits: The Eighties", 1, compilation: true, artist: "Band");
        problems = Apply(Read(hits).Plan(includeOthers: true));
        check(problems.Count == 0 && At(hits, @"Compilations\Hits_ The Eighties\01 Song.mp3") && !Directory.Exists(Path.Combine(root, "Compilations", "Hits_ The")), "Compilations stay under Compilations and an emptied folder is removed");

        var outside = Add(Path.Combine(temporary, "cleanup-outside", "x.mp3"), "Outside", "Outside", 1);
        var gone = Add(@"Composer\Gone\x.mp3", "Gone", "Gone", 1, onDisk: false);
        var skipped = Read(outside, gone);
        check(skipped.Outside == 1 && skipped.Missing.Count == 1 && skipped.Plan(includeOthers: true).Moves.Count == 0 && File.Exists(outside.Location), "Files outside the managed folder and missing files are reported and left alone");

        var shared = Add(@"Composer\Loose\one.mp3", "One", "Shared", 1); var other = Add(Path.Combine(temporary, "cleanup-outside", "y.mp3"), "Two", "Shared", 2);
        other.Location = shared.Location; store.SaveTrack(other);
        problems = Apply(Read(shared).Plan(includeOthers: true));
        check(problems.Count == 0 && File.Exists(Path.Combine(root, @"Composer\Shared\01 One.mp3")) && File.Exists(Path.Combine(root, @"Composer\Shared\02 Two.mp3")) && !File.Exists(shared.Location), "A file two songs share is removed only after both have their own copy");

        var stale = Add(@"Composer\Stale\x.mp3", "Stale", "Moved", 1); var stalePlan = Read(stale).Plan(includeOthers: true);
        var moved = store.GetTrack(stale.Id)!; moved.Location = plainInPlace.Location; store.SaveTrack(moved);
        check(Apply(stalePlan).Count == 1 && File.Exists(stale.Location) && store.GetTrack(stale.Id)!.Location == plainInPlace.Location, "A song that changed after the preview is left alone");
        moved.Location = stale.Location; store.SaveTrack(moved);

        var locked = Add(@"Composer\Locked\01 Theme.mp3", "Theme", "Locked (Expanded)", 1); var waiting = Add(@"Composer\Locked\01 Theme 1.mp3", "Theme", "Locked", 1);
        var lockedPlan = Read(waiting).Plan(includeOthers: true);
        using (new FileStream(locked.Location, FileMode.Open, FileAccess.Read, FileShare.None)) problems = Apply(lockedPlan);
        check(problems.Count == 2 && At(locked, @"Composer\Locked\01 Theme.mp3") && At(waiting, @"Composer\Locked\01 Theme 1.mp3"), "A file in use stays put, and so does the one waiting for its name");

        // The whole library: only folders holding several albums, and a stopped run carries on.
        root = Directory.CreateDirectory(Path.Combine(temporary, "cleanup-all")).FullName; store = new LibraryStore(Path.Combine(temporary, "cleanup-all.db"));
        check(AlbumFolderCleanup.ReadShared(store, root).Plan(true).Moves.Count == 0, "A library with no shared folders has nothing to clean up");
        var pairs = new[] { "One", "Two" }.SelectMany(name => new[] { Add($@"{name}\Mix\01 A.mp3", "A", "Mix: Original", 1, artist: name), Add($@"{name}\Mix\01 A 1.mp3", "A", "Mix: More", 1, artist: name) }).ToArray();
        var single = Add(@"Three\Short na\01 A.mp3", "A", "Short name", 1, artist: "Three");
        var cased = new[] { Add(@"Four\Case\x.mp3", "A", "Case", 1, artist: "Four"), Add(@"Four\Case\y.mp3", "B", "case ", 2, artist: "Four") };
        Add(Path.Combine(temporary, "cleanup-outside", "Mix", "1.mp3"), "A", "Out one", 1); Add(Path.Combine(temporary, "cleanup-outside", "Mix", "2.mp3"), "A", "Out two", 1);
        var whole = AlbumFolderCleanup.ReadShared(store, root).Plan(true);
        check(whole.Moves.Count == 4 && whole.InPlace == 0 && whole.Batches().Count == 2, "Library-wide cleanup takes only managed folders that hold more than one album");
        problems = Apply(whole with { Moves = whole.Batches()[0] });
        check(problems.Count == 0 && AlbumFolderCleanup.ReadShared(store, root).Plan(true).Moves.Count == 2, "A cleanup stopped after a folder carries on with the rest");
        problems = Apply(AlbumFolderCleanup.ReadShared(store, root).Plan(true));
        check(problems.Count == 0 && At(pairs[0], @"One\Mix_ Original\01 A.mp3") && At(pairs[1], @"One\Mix_ More\01 A.mp3") && At(pairs[2], @"Two\Mix_ Original\01 A.mp3") && At(pairs[3], @"Two\Mix_ More\01 A.mp3")
            && File.Exists(single.Location) && cased.All(track => File.Exists(track.Location)) && AlbumFolderCleanup.ReadShared(store, root).Tracks.Count == 0, "Library-wide cleanup separates every shared folder and leaves the others alone");

        // iTunes cut names to 40 characters, and a space left at the end is dropped.
        var cutAt40 = Add(@"Six\Star Wars_ Episode 8 - The Last Jedi (ex\01 A.mp3", "A", "Star Wars: Episode 8 - The Last Jedi (expanded)", 1, artist: "Six");
        var cutAt39 = Add(@"Six\Chronicles of Narnia_ The Voyage of the\01 A.mp3", "A", "Chronicles of Narnia: The Voyage of the Dawn Treader", 1, artist: "Six");
        Add(@"Six\Star Wars_ Episode 8 - The Last Jedi\01 A.mp3", "A", "Star Wars: Episode 8 - The Last Jedi (Mine)", 1, artist: "Six");
        Add(@"Six\Exactly Forty Characters Long Album Name\x.mp3", "A", "Exactly Forty Characters Long Album Name", 1, artist: "Six");
        var cutPlan = AlbumFolderCleanup.ReadShared(store, root).Plan(true); problems = Apply(cutPlan);
        check(cutPlan.Moves.Count == 2 && problems.Count == 0 && At(cutAt40, @"Six\Star Wars_ Episode 8 - The Last Jedi (expanded)\01 A.mp3") && At(cutAt39, @"Six\Chronicles of Narnia_ The Voyage of the Dawn Treader\01 A.mp3")
            && AlbumFolderCleanup.ReadShared(store, root).Tracks.Count == 0, "Library-wide cleanup gives a lone album back the folder name iTunes cut short, and leaves shorter or whole names alone");

        var taker = Add(@"Five\Aaa\x.mp3", "A", "Bbb", 1, artist: "Five"); var giver = Add(@"Five\Bbb\01 A.mp3", "A", "Ccc", 1, artist: "Five");
        var linked = Read(taker, giver).Plan(true);
        problems = Apply(linked with { Moves = linked.Batches().SelectMany(batch => batch).ToArray() });
        check(linked.Batches().Count == 1 && problems.Count == 0 && At(taker, @"Five\Bbb\01 A.mp3") && At(giver, @"Five\Ccc\01 A.mp3"), "Folders that trade a name are cleaned up together, in order");
        return Task.CompletedTask;
    }
}
