using Microsoft.Data.Sqlite;

namespace WBTunes.Core;

/// <summary>Observes committed changes from other database connections.</summary>
public sealed class LibraryChangeMonitor : IDisposable
{
    private readonly SqliteConnection connection;
    public LibraryChangeMonitor(string databasePath)
    {
        connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = databasePath, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        connection.Open();
    }
    public long Version { get { using var cmd = connection.CreateCommand(); cmd.CommandText = "PRAGMA data_version"; return (long)cmd.ExecuteScalar()!; } }
    /// <summary>The generation the library XML records. It changes with what the XML lists, but not with play counts, skips or play dates.</summary>
    public long ExportGeneration { get { using var cmd = connection.CreateCommand(); cmd.CommandText = "SELECT value FROM radiostudio_generation WHERE id=1"; return (long)cmd.ExecuteScalar()!; } }
    public void Dispose() => connection.Dispose();
}
