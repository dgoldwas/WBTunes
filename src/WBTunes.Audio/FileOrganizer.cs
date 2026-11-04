using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace WBTunes.Audio;

public sealed record OrganizeTrack(long Id, string Location, string Title, string Artist, string Album,
    string AlbumArtist = "", int TrackNumber = 0, int DiscNumber = 0, bool Compilation = false);

public sealed record OrganizeItem(long TrackId, string Source, string Destination, string Root, bool AlreadyOrganized);

/// <summary>Copies a library into an organized root. Sources are never moved or deleted.</summary>
public sealed class FileOrganizer
{
    public static string BuildManagedPath(OrganizeTrack track, string root, string outputExtension, Func<string, bool>? isReserved = null)
    {
        root = Path.GetFullPath(root);
        if (string.IsNullOrWhiteSpace(outputExtension) || outputExtension[0] != '.') throw new ArgumentException("An output extension is required.", nameof(outputExtension));
        var artist = track.Compilation ? "Various Artists" : string.IsNullOrWhiteSpace(track.AlbumArtist) ? track.Artist : track.AlbumArtist;
        var prefix = (track.DiscNumber > 0 ? track.DiscNumber + "-" : "") + (track.TrackNumber > 0 ? track.TrackNumber.ToString("D2") + " " : "");
        var directory = Path.Combine(root, SafeName(artist, "Unknown Artist"), SafeName(track.Album, "Unknown Album"));
        var filename = SafeName(prefix + track.Title, Path.GetFileNameWithoutExtension(track.Location));
        var destination = Path.Combine(directory, filename + outputExtension);
        for (var suffix = 2; File.Exists(destination) || isReserved?.Invoke(destination) == true; suffix++)
            destination = Path.Combine(directory, $"{filename} ({suffix}){outputExtension}");
        ValidateTarget(root, destination);
        return destination;
    }

    // Paths this long still open in older Windows programs and the Explorer.
    const int MaxPathLength = 259;
    /// <summary>The path a file should have after its title changes, in the same folder. Whatever comes before the old title in the name, such as a track number, stays.</summary>
    public static string RenamedForTitle(string location, string previousTitle, string title, int trackNumber, int discNumber, int discCount)
    {
        var directory = Path.GetDirectoryName(location)!; var extension = Path.GetExtension(location); var stem = Path.GetFileNameWithoutExtension(location);
        var previous = SafeName(previousTitle, stem);
        var prefix = stem.EndsWith(previous, StringComparison.OrdinalIgnoreCase) ? stem[..^previous.Length]
            : (discNumber > 1 || discCount > 1 ? discNumber + "-" : "") + (trackNumber > 0 ? trackNumber.ToString("D2") + " " : "");
        var name = SafeName(prefix + title, stem);
        // Leaves room for a " (2)" suffix. A folder too deep for a useful name keeps the file as it is.
        var room = MaxPathLength - directory.Length - 1 - extension.Length - 4;
        if (room < prefix.Length + 8) return location;
        if (name.Length > room) name = Shorten(name, room);
        var destination = Path.Combine(directory, name + extension);
        for (var suffix = 2; !string.Equals(destination, location, StringComparison.OrdinalIgnoreCase) && File.Exists(destination); suffix++)
            destination = Path.Combine(directory, $"{name} ({suffix}){extension}");
        return destination;
    }
    // Never cuts a character such as an emoji in half, which would make an invalid name.
    static string Shorten(string text, int length)
    {
        if (char.IsHighSurrogate(text[length - 1])) length--;
        return text[..length].TrimEnd('.', ' ');
    }

    public IReadOnlyList<OrganizeItem> Preview(IEnumerable<OrganizeTrack> tracks, string root)
    {
        root = Path.GetFullPath(root);
        var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<OrganizeItem>();
        foreach (var track in tracks)
        {
            var source = Path.GetFullPath(track.Location);
            if (!File.Exists(source))
                throw new FileNotFoundException("A source file is missing. No files have been organized.", source);
            var artist = track.Compilation ? "Various Artists" : string.IsNullOrWhiteSpace(track.AlbumArtist) ? track.Artist : track.AlbumArtist;
            var prefix = (track.DiscNumber > 0 ? track.DiscNumber + "-" : "") + (track.TrackNumber > 0 ? track.TrackNumber.ToString("D2") + " " : "");
            var extension = Path.GetExtension(source);
            var directory = Path.Combine(root, SafeName(artist, "Unknown Artist"), SafeName(track.Album, "Unknown Album"));
            var filename = SafeName(prefix + track.Title, Path.GetFileNameWithoutExtension(source));
            var destination = Path.Combine(directory, filename + extension);
            // A prior consolidation may have chosen a numbered name because another
            // track owns the preferred name. Recognize that existing copy on reruns.
            for (var suffix = 2; !string.Equals(source, destination, StringComparison.OrdinalIgnoreCase) &&
                 (File.Exists(destination) || reserved.Contains(destination)); suffix++)
                destination = Path.Combine(directory, $"{filename} ({suffix}){extension}");
            var same = string.Equals(source, destination, StringComparison.OrdinalIgnoreCase);
            ValidateTarget(root, destination);
            reserved.Add(destination);
            result.Add(new OrganizeItem(track.Id, source, destination, root, same));
        }
        return result;
    }

    public async Task<IReadOnlyDictionary<long, string>> ApplyAsync(IEnumerable<OrganizeItem> plan, string journalDirectory, CancellationToken cancellationToken = default)
    {
        var items = plan.ToList();
        foreach (var item in items)
        {
            ValidateTarget(item.Root, item.Destination);
            if (!File.Exists(item.Source))
                throw new FileNotFoundException("Source disappeared. No files have been organized.", item.Source);
            if (!item.AlreadyOrganized && File.Exists(item.Destination))
                throw new IOException($"Destination already exists: {item.Destination}. Preview the plan again.");
        }
        Directory.CreateDirectory(journalDirectory);
        var journal = Path.Combine(journalDirectory, $"organize-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.jsonl");
        await File.WriteAllTextAsync(journal, JsonSerializer.Serialize(new
        {
            action = "plan",
            utc = DateTime.UtcNow,
            items
        }) + "\n", cancellationToken);
        var locations = new Dictionary<long, string>();
        foreach (var item in items)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (item.AlreadyOrganized)
            {
                if (!string.Equals(Path.GetFullPath(item.Source), Path.GetFullPath(item.Destination), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("An unchanged item must reference the original file.");
                locations[item.TrackId] = item.Source;
                continue;
            }
            ValidateTarget(item.Root, item.Destination);
            Directory.CreateDirectory(Path.GetDirectoryName(item.Destination)!);
            ValidateTarget(item.Root, item.Destination);
            var temporary = item.Destination + ".wbtunes-" + Guid.NewGuid().ToString("N") + ".partial";
            try
            {
                string hash;
                await using (var source = new FileStream(item.Source, FileMode.Open, FileAccess.Read, FileShare.Read, 131072, true))
                {
                    await using (var copy = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 131072, true))
                    {
                        await source.CopyToAsync(copy, cancellationToken);
                        await copy.FlushAsync(cancellationToken);
                        copy.Flush(flushToDisk: true);
                    }
                    source.Position = 0;
                    hash = Convert.ToHexString(await SHA256.HashDataAsync(source, cancellationToken));
                    await using var verify = new FileStream(temporary, FileMode.Open, FileAccess.Read, FileShare.Read, 131072, true);
                    if (source.Length != verify.Length || hash != Convert.ToHexString(await SHA256.HashDataAsync(verify, cancellationToken)))
                        throw new IOException("The organized copy failed verification; the original is unchanged.");
                }
                cancellationToken.ThrowIfCancellationRequested();
                File.Move(temporary, item.Destination, overwrite: false);
                // Journal contains the complete plan even if interruption occurs before this completion record.
                await File.AppendAllTextAsync(journal, JsonSerializer.Serialize(new
                {
                    action = "copied",
                    item.TrackId,
                    item.Source,
                    item.Destination,
                    sha256 = hash
                }) + "\n", CancellationToken.None);
                locations[item.TrackId] = item.Destination;
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
        await File.AppendAllTextAsync(journal, JsonSerializer.Serialize(new
        {
            action = "complete",
            utc = DateTime.UtcNow
        }) + "\n", CancellationToken.None);
        return locations;
    }

    public static string SafeName(string value, string fallback)
    {
        static string Clean(string text)
        {
            var invalid = Path.GetInvalidFileNameChars();
            var cleaned = new string(text.Select(c => invalid.Contains(c) || char.IsControl(c) ? '_' : c).ToArray()).Trim().TrimEnd('.', ' ');
            if (Regex.IsMatch(cleaned, @"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(?:\.|$)", RegexOptions.IgnoreCase))
                cleaned = "_" + cleaned;
            return cleaned.Length > 100 ? Shorten(cleaned, 100) : cleaned;
        }
        var result = Clean(value ?? "");
        return result.Length > 0 ? result : Clean(fallback) is { Length: > 0 } safeFallback ? safeFallback : "Unknown";
    }

    private static void ValidateTarget(string root, string target)
    {
        root = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        target = Path.GetFullPath(target);
        if (!target.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The destination must stay inside the selected media folder.");
        for (var directory = Path.GetDirectoryName(target); directory is not null; directory = Path.GetDirectoryName(directory))
        {
            if (Directory.Exists(directory) && (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Managed folders cannot pass through a symbolic link or junction.");
        }
    }
}
