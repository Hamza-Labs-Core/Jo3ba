// Simple script to check database content
#r "nuget: Microsoft.Data.Sqlite, 9.0.0"
using Microsoft.Data.Sqlite;

// Jo3ba keeps the name makeitoffline.db for a library made before the rename
var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Jo3ba");
var dbPath = Path.Combine(folder, "jo3ba.db");
if (!File.Exists(dbPath))
    dbPath = Path.Combine(folder, "makeitoffline.db");

Console.WriteLine($"Database path: {dbPath}");
Console.WriteLine($"Exists: {File.Exists(dbPath)}");

if (File.Exists(dbPath))
{
    using var conn = new SqliteConnection($"Data Source={dbPath}");
    conn.Open();

    using var cmd = conn.CreateCommand();
    cmd.CommandText = "SELECT COUNT(*) FROM Videos";
    Console.WriteLine($"Videos: {cmd.ExecuteScalar()}");

    cmd.CommandText = "SELECT COUNT(*) FROM Channels";
    Console.WriteLine($"Channels: {cmd.ExecuteScalar()}");

    cmd.CommandText = "SELECT COUNT(*) FROM Playlists";
    Console.WriteLine($"Playlists: {cmd.ExecuteScalar()}");

    // Check thumbnail data
    cmd.CommandText = "SELECT COUNT(*) FROM Videos WHERE ThumbnailUrl IS NOT NULL AND ThumbnailUrl != ''";
    Console.WriteLine($"Videos with ThumbnailUrl: {cmd.ExecuteScalar()}");

    cmd.CommandText = "SELECT COUNT(*) FROM Videos WHERE ThumbnailFilePath IS NOT NULL AND ThumbnailFilePath != ''";
    Console.WriteLine($"Videos with ThumbnailFilePath: {cmd.ExecuteScalar()}");

    // Check video file path data
    cmd.CommandText = "SELECT COUNT(*) FROM Videos WHERE FilePath IS NOT NULL AND FilePath != ''";
    Console.WriteLine($"Videos with FilePath: {cmd.ExecuteScalar()}");

    cmd.CommandText = "SELECT COUNT(*) FROM Videos WHERE Status = 2"; // 2 = Complete
    Console.WriteLine($"Videos with Status=Complete: {cmd.ExecuteScalar()}");

    cmd.CommandText = "SELECT COUNT(*) FROM Videos WHERE ThumbnailFilePath IS NOT NULL AND ThumbnailFilePath != ''";
    Console.WriteLine($"Videos with ThumbnailFilePath: {cmd.ExecuteScalar()}");

    cmd.CommandText = "SELECT COUNT(*) FROM Videos WHERE ThumbnailUrl IS NOT NULL AND ThumbnailUrl != ''";
    Console.WriteLine($"Videos with ThumbnailUrl: {cmd.ExecuteScalar()}");

    // Sample videos with file paths
    cmd.CommandText = "SELECT Title, FilePath, ThumbnailFilePath, ThumbnailUrl, Status FROM Videos WHERE FilePath IS NOT NULL AND FilePath != '' LIMIT 5";
    using var reader = cmd.ExecuteReader();
    Console.WriteLine("\nSample videos with file paths:");
    while (reader.Read())
    {
        var title = reader.GetString(0);
        Console.WriteLine($"  Title: {title.Substring(0, Math.Min(50, title.Length))}");
        Console.WriteLine($"    FilePath: {(reader.IsDBNull(1) ? "(null)" : reader.GetString(1))}");
        Console.WriteLine($"    ThumbnailFilePath: {(reader.IsDBNull(2) ? "(null)" : reader.GetString(2))}");
        Console.WriteLine($"    ThumbnailUrl: {(reader.IsDBNull(3) ? "(null)" : reader.GetString(3))}");
        Console.WriteLine($"    Status: {reader.GetInt32(4)}");
        Console.WriteLine();
    }
}
