using Microsoft.Data.Sqlite;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WBTunes.Audio;

namespace WBTunes.Desktop;

// A disposable sidecar keeps thumbnails out of catalog backups. A covering index lets
// the gallery read just paths and colors, even when the image data is hundreds of MB.
internal sealed class SpectrumCache(string databasePath)
{
    internal const double Missing = 420;
    readonly string path = databasePath + ".spectrum.db";
    readonly SemaphoreSlim writer = new(1);

    SqliteConnection Open()
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, DefaultTimeout = 5 }.ToString());
        db.Open();
        return db;
    }

    public Dictionary<string, double> Colors(CancellationToken token)
    {
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = """
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS covers(path TEXT COLLATE NOCASE PRIMARY KEY, color REAL NOT NULL, image BLOB);
            CREATE INDEX IF NOT EXISTS palette ON covers(path,color);
            """;
        command.ExecuteNonQuery();
        command.CommandText = "SELECT path,color FROM covers INDEXED BY palette";
        using var reader = command.ExecuteReader();
        var colors = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        while (reader.Read())
        {
            token.ThrowIfCancellationRequested();
            colors[reader.GetString(0)] = reader.GetDouble(1);
        }
        return colors;
    }

    public async Task InvalidateAsync(string[] paths)
    {
        if (!File.Exists(path)) return;
        await writer.WaitAsync();
        try
        {
            await Task.Run(() =>
            {
                using var db = Open();
                using var transaction = db.BeginTransaction();
                using var command = db.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = "DELETE FROM covers WHERE path=$path COLLATE NOCASE";
                var key = command.Parameters.Add("$path", SqliteType.Text);
                foreach (var file in paths)
                {
                    key.Value = file;
                    command.ExecuteNonQuery();
                }
                transaction.Commit();
            });
        }
        finally { writer.Release(); }
    }

    // Called on a worker. Never keep a database transaction open during file I/O.
    public async Task ScanAsync(string[] files, Func<bool> playing, Action<Dictionary<string, double>> report,
        CancellationToken token, Func<string, byte[]?>? read = null)
    {
        read ??= AudioTagWriter.ReadCoverOnly;
        using var db = Open();
        foreach (var batch in files.Chunk(16))
        {
            await writer.WaitAsync(token).ConfigureAwait(false);
            try
            {
                var results = new Dictionary<string, double>();
                var images = new Dictionary<string, byte[]?>();
                foreach (var file in batch)
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        var bytes = read(file);
                        (results[file], images[file]) = bytes == null ? (Missing, null) : Sample(bytes);
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException and not OperationCanceledException)
                    {
                        // Offline or unreadable. Retry only when requested, not on every visit.
                        results[file] = Missing + 1;
                        images[file] = null;
                    }
                    if (playing()) await Task.Delay(25, token).ConfigureAwait(false);
                }
                token.ThrowIfCancellationRequested();
                using var transaction = db.BeginTransaction();
                using var command = db.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = "INSERT OR REPLACE INTO covers VALUES ($path,$color,$image)";
                var key = command.Parameters.Add("$path", SqliteType.Text);
                var color = command.Parameters.Add("$color", SqliteType.Real);
                var image = command.Parameters.Add("$image", SqliteType.Blob);
                foreach (var file in batch)
                {
                    key.Value = file;
                    color.Value = results[file];
                    image.Value = (object?)images[file] ?? DBNull.Value;
                    command.ExecuteNonQuery();
                }
                transaction.Commit();
                report(results);
            }
            finally { writer.Release(); }
            await Task.Delay(15, token).ConfigureAwait(false);
        }
    }

    static (double, byte[]) Sample(byte[] bytes)
    {
        var cover = AlbumArtLoader.DecodeImage(bytes, 192);
        var small = new TransformedBitmap(cover, new ScaleTransform(64d / cover.PixelWidth, 64d / cover.PixelHeight));
        var pixels = new FormatConvertedBitmap(small, PixelFormats.Bgra32, null, 0);
        var buffer = new byte[pixels.PixelWidth * pixels.PixelHeight * 4];
        pixels.CopyPixels(buffer, pixels.PixelWidth * 4, 0);
        var (hue, _, brightness) = ArtworkAmbience.CoverColor(buffer);
        var encoder = new JpegBitmapEncoder { QualityLevel = 82 };
        encoder.Frames.Add(BitmapFrame.Create(cover));
        using var output = new MemoryStream();
        encoder.Save(output);
        return (hue ?? 360 + brightness * 59, output.ToArray());
    }

    public BitmapImage? Thumbnail(string file, int size)
    {
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = "SELECT image FROM covers WHERE path=$path";
        command.Parameters.AddWithValue("$path", file);
        return command.ExecuteScalar() is byte[] data ? AlbumArtLoader.DecodeImage(data, size) : null;
    }
}
