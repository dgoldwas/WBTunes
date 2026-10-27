using WBTunes.Core;

namespace WBTunes.Audio;

public sealed record ManagedConversionResult(long TrackId, string Location, string? RetainedStagingPath);

/// <summary>Creates a converted copy in the configured managed folder and registers it once.</summary>
public sealed class ManagedConversionService(LibraryStore store, string mediaRoot, string stagingRoot, string journalDirectory)
{
    public async Task<ManagedConversionResult> ConvertAsync(Track source, string format, ConversionOptions options, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(mediaRoot)) throw new InvalidOperationException("Choose a managed music folder in Preferences.");
        var staging = Path.Combine(stagingRoot, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        var completed = false;
        string? destination = null;
        try
        {
            var output = await new ConversionService().ConvertAsync(source.Location, staging, format, options, cancellationToken).ConfigureAwait(false);
            var metadata = await AudioMetadata.ReadAsync(output, cancellationToken).ConfigureAwait(false);
            var copy = new Track { Title = source.Title, Artist = source.Artist, AlbumArtist = source.AlbumArtist, Album = source.Album,
                Genre = source.Genre, Composer = source.Composer, Grouping = source.Grouping, TrackNumber = source.TrackNumber, TrackCount = source.TrackCount,
                DiscNumber = source.DiscNumber, DiscCount = source.DiscCount, Year = source.Year, Rating = source.Rating,
                SortTitle = source.SortTitle, SortArtist = source.SortArtist, SortAlbum = source.SortAlbum, SortAlbumArtist = source.SortAlbumArtist,
                SortComposer = source.SortComposer, Compilation = source.Compilation, Comments = source.Comments, DurationMs = metadata.DurationMs, BitRateKbps = metadata.BitRateKbps, SampleRate = metadata.SampleRate, Kind = metadata.DescribeKind(output),
                Location = output, DateAdded = DateTime.UtcNow };
            var organizer = new FileOrganizer();
            var plan = organizer.Preview(new[] { new OrganizeTrack(-1, output, copy.Title, copy.Artist, copy.Album, copy.AlbumArtist, copy.TrackNumber, copy.DiscNumber, copy.Compilation) }, mediaRoot);
            destination = (await organizer.ApplyAsync(plan, journalDirectory, cancellationToken).ConfigureAwait(false))[-1];
            // Once the verified file exists, register it even if cancellation was requested.
            copy.Location = destination; copy.SourceLocation = destination;
            var id = store.AddTrack(copy); completed = true;
            string? retained = null;
            try { File.Delete(output); }
            catch (IOException) { retained = output; }
            catch (UnauthorizedAccessException) { retained = output; }
            if (retained == null)
                try { Directory.Delete(staging); } catch (IOException) { retained = staging; } catch (UnauthorizedAccessException) { retained = staging; }
            return new(id, destination, retained);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { throw new IOException($"Conversion could not be completed. Any recoverable staging files are in {staging}." + (destination == null ? "" : $" A verified managed copy may remain at {destination}.") + $" {ex.Message}", ex); }
        finally
        {
            // Failed conversions may leave a complete staging file for recovery; only empty folders are removed.
            if (!completed && Directory.Exists(staging))
                try { if (!Directory.EnumerateFileSystemEntries(staging).Any()) Directory.Delete(staging); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
