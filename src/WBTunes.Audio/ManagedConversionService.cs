using System.Text.Json;
using WBTunes.Core;

namespace WBTunes.Audio;

public sealed record ManagedConversionResult(long TrackId, string Location, string? RetainedStagingPath);

/// <summary>Creates converted copies directly in the organized managed folder and registers each once.</summary>
public sealed class ManagedConversionService(LibraryStore store, string mediaRoot, string stagingRoot, string journalDirectory)
{
    private readonly object destinationLock = new();
    private readonly HashSet<string> reservedDestinations = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim registrationGate = new(1, 1);

    public async Task<ManagedConversionResult> ConvertAsync(Track source, string format, ConversionOptions options, CancellationToken cancellationToken = default)
    {
        _ = stagingRoot; // Kept in the constructor for settings/call-site compatibility; outputs no longer stage there.
        if (string.IsNullOrWhiteSpace(mediaRoot)) throw new InvalidOperationException("Choose a managed music folder in Preferences.");
        var extension = format.ToLowerInvariant() switch { "aac" or "alac" => ".m4a", "mp3" => ".mp3", "flac" => ".flac", "wav" => ".wav", "aiff" => ".aiff", _ => throw new ArgumentException("Unsupported conversion format.", nameof(format)) };
        var planTrack = new OrganizeTrack(source.Id, source.Location, source.Title, source.Artist, source.Album,
            source.AlbumArtist, source.TrackNumber, source.DiscNumber, source.Compilation);
        string destination;
        lock (destinationLock)
        {
            destination = FileOrganizer.BuildManagedPath(planTrack, mediaRoot, extension, reservedDestinations.Contains);
            reservedDestinations.Add(destination);
        }

        var journal = Path.Combine(journalDirectory, $"conversion-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.jsonl");
        var plan = JsonSerializer.Serialize(new { action = "plan", utc = DateTime.UtcNow, source = Path.GetFullPath(source.Location), destination, format });
        try
        {
            Directory.CreateDirectory(journalDirectory);
            await File.WriteAllTextAsync(journal, plan + "\n", cancellationToken).ConfigureAwait(false);
            var encoded = await new ConversionService().ConvertToPathWithMetadataAsync(source.Location, destination, format, options, cancellationToken).ConfigureAwait(false);
            var metadata = encoded.Metadata;
            var copy = new Track
            {
                Title = source.Title, Artist = source.Artist, AlbumArtist = source.AlbumArtist, Album = source.Album,
                Genre = source.Genre, Composer = source.Composer, Grouping = source.Grouping, TrackNumber = source.TrackNumber,
                TrackCount = source.TrackCount, DiscNumber = source.DiscNumber, DiscCount = source.DiscCount, Year = source.Year,
                Rating = source.Rating, SortTitle = source.SortTitle, SortArtist = source.SortArtist, SortAlbum = source.SortAlbum,
                SortAlbumArtist = source.SortAlbumArtist, SortComposer = source.SortComposer, Compilation = source.Compilation,
                Comments = source.Comments, DurationMs = metadata.DurationMs, BitRateKbps = metadata.BitRateKbps,
                SampleRate = metadata.SampleRate, Kind = metadata.DescribeKind(destination), Location = destination,
                SourceLocation = destination, DateAdded = DateTime.UtcNow
            };

            // Serialize the short SQLite write; the expensive decode/encode and disk I/O remain parallel.
            await registrationGate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
            long id;
            try { id = store.AddTrack(copy); }
            finally { registrationGate.Release(); }
            await File.AppendAllTextAsync(journal, JsonSerializer.Serialize(new { action = "complete", utc = DateTime.UtcNow, trackId = id, output = destination }) + "\n", CancellationToken.None).ConfigureAwait(false);
            return new(id, destination, null);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            var recovery = File.Exists(destination) ? $" The verified converted file remains at {destination}." : "";
            throw new IOException($"Conversion could not be completed. {recovery} {ex.Message}", ex);
        }
        finally
        {
            lock (destinationLock) reservedDestinations.Remove(destination);
        }
    }
}
