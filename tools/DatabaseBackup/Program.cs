using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.SqlClient;

if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException("Run on the existing Linux deployment host.");
const string keyPath = "/etc/zphiro/backup-aes.key";
const UnixFileMode privateFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;
try
{
    if (args is ["check-source"])
    {
        await CheckSource();
        Console.WriteLine("Confirmed the local SQL Server contains only Zphiro and uses the expected data and log files.");
        return 0;
    }

    if (!File.Exists(keyPath))
    {
        using var stream = new FileStream(keyPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            4096, FileOptions.None);
        File.SetUnixFileMode(keyPath, privateFile);
        stream.Write(RandomNumberGenerator.GetBytes(32));
    }
    File.SetUnixFileMode(keyPath, privateFile);
    var key = await File.ReadAllBytesAsync(keyPath);
    if (key.Length != 32) throw new InvalidOperationException("Invalid backup key.");
    if (args.Length == 3 && args[0] == "decrypt")
    {
        var encoded = await File.ReadAllBytesAsync(args[1]);
        if (encoded.Length < 28) throw new InvalidDataException("Invalid encrypted backup.");
        var plaintext = new byte[encoded.Length - 28];
        using var cipher = new AesGcm(key, 16);
        cipher.Decrypt(encoded.AsSpan(0, 12), encoded.AsSpan(28), encoded.AsSpan(12, 16), plaintext);
        using var destination = new FileStream(args[2], FileMode.CreateNew, FileAccess.Write, FileShare.None);
        File.SetUnixFileMode(args[2], privateFile);
        await destination.WriteAsync(plaintext);
        Console.WriteLine("Backup authenticated and decrypted to the specified private file.");
        return 0;
    }
    if (args.Length != 1 || !System.Text.RegularExpressions.Regex.IsMatch(args[0], "^[0-9]{14}-[a-f0-9]{8}$"))
        throw new ArgumentException("Provide the deployment release ID.");
    var directory = Path.Combine("/var/backups/zphiro", args[0]);
    Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    var backup = Path.Combine(directory, "before-migration.tar.gz");
    var encrypted = backup + ".aesgcm";
    if (!File.Exists(backup) || File.Exists(encrypted)) throw new InvalidOperationException("Expected a new cold backup archive.");
    File.SetUnixFileMode(backup, privateFile);
    if (new FileInfo(backup).Length > 256 * 1024 * 1024) throw new InvalidOperationException("Backup exceeds the configured encryption memory budget.");
    var contents = await File.ReadAllBytesAsync(backup);
    var nonce = RandomNumberGenerator.GetBytes(12);
    var tag = new byte[16];
    var ciphertext = new byte[contents.Length];
    using (var cipher = new AesGcm(key, 16)) cipher.Encrypt(nonce, contents, ciphertext, tag);
    using (var stream = new FileStream(encrypted, FileMode.CreateNew, FileAccess.Write, FileShare.None))
    {
        File.SetUnixFileMode(encrypted, privateFile);
        await stream.WriteAsync(nonce); await stream.WriteAsync(tag); await stream.WriteAsync(ciphertext);
    }
    // Authenticate the saved ciphertext and compare the recovered archive before removing plaintext.
    var saved = await File.ReadAllBytesAsync(encrypted);
    var recovered = new byte[contents.Length];
    using (var cipher = new AesGcm(key, 16)) cipher.Decrypt(saved.AsSpan(0, 12), saved.AsSpan(28), saved.AsSpan(12, 16), recovered);
    if (!CryptographicOperations.FixedTimeEquals(SHA256.HashData(contents), SHA256.HashData(recovered)))
        throw new CryptographicException("Backup verification failed.");
    File.Delete(backup);
    Console.WriteLine($"Verified encrypted database backup: {encrypted}");
    return 0;
}
catch (Exception error)
{
    // Do not print connection/provider exception text, which may contain sensitive metadata.
    var reason = error is SqlException sqlError ? $"SQL error {sqlError.Number}" : error.GetType().Name;
    Console.Error.WriteLine($"Database backup failed ({reason}); deployment must remain on the previous version.");
    return 1;
}

static async Task CheckSource()
{
    using var settings = JsonDocument.Parse(await File.ReadAllTextAsync("/etc/zphiro/appsettings.Production.json"));
    var connection = new SqlConnectionStringBuilder(settings.RootElement.GetProperty("ConnectionStrings").GetProperty("DefaultConnection").GetString())
        {ConnectTimeout = 5};
    await using var database = new SqlConnection(connection.ConnectionString);
    await database.OpenAsync();
    await using var command = database.CreateCommand();
    command.CommandText = """
        SELECT CONVERT(nvarchar(128), SERVERPROPERTY('MachineName')), DB_NAME(), HAS_PERMS_BY_NAME(NULL, NULL, 'VIEW ANY DATABASE');
        SELECT name FROM sys.databases WHERE database_id > 4;
        SELECT physical_name FROM sys.database_files;
        """;
    await using var reader = await command.ExecuteReaderAsync();
    if (!await reader.ReadAsync() || !string.Equals(reader.GetString(0), Environment.MachineName, StringComparison.OrdinalIgnoreCase) ||
        !string.Equals(reader.GetString(1), "Zphiro", StringComparison.OrdinalIgnoreCase) || reader.IsDBNull(2) || reader.GetInt32(2) != 1)
        throw new InvalidOperationException("Could not verify the dedicated local SQL Server.");

    await reader.NextResultAsync();
    if (!await reader.ReadAsync() || !string.Equals(reader.GetString(0), "Zphiro", StringComparison.OrdinalIgnoreCase) || await reader.ReadAsync())
        throw new InvalidOperationException("The SQL Server is not dedicated to Zphiro.");

    await reader.NextResultAsync();
    var files = new HashSet<string>(StringComparer.Ordinal);
    while (await reader.ReadAsync()) files.Add(reader.GetString(0));
    if (!files.SetEquals(["/var/opt/mssql/data/Zphiro.mdf", "/var/opt/mssql/data/Zphiro_log.ldf"]))
        throw new InvalidOperationException("The database files did not match the production backup paths.");
}
