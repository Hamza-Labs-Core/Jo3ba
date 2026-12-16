using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace MakeItOffline.Avalonia.Services.Secrets;

/// <summary>
/// The fallback when the operating system's secret store cannot be used: AES-GCM with a random 256-bit key kept
/// in a file only this user can read (0600 on Unix; the user's own profile folder on Windows), and a random nonce
/// for every value. Weaker than the OS store, because anyone who can read the user's files can read the key.
/// </summary>
public sealed class FileKeyProtector : ISecretProtector
{
    private const int KeySize = 32;
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private static readonly byte[] AssociatedData = Encoding.UTF8.GetBytes("Make-It-Offline site login v1");

    private readonly object _lock = new();
    private byte[]? _key;

    public FileKeyProtector(string keyFile)
    {
        KeyFile = keyFile;
    }

    /// <summary>Where the key is: &lt;LocalRoot&gt;/Jo3ba/keys/credentials.key, so tests use their own.</summary>
    public static string DefaultKeyFile => Path.Combine(AppPaths.LocalDataFolder, "keys", "credentials.key");

    public string KeyFile { get; }

    public string Scheme => "aesgcm";

    public string Protect(string secret)
    {
        var key = GetKey(create: true)!;
        var plain = Encoding.UTF8.GetBytes(secret);
        var nonce = RandomNumberGenerator.GetBytes(NonceSize);
        var cipher = new byte[plain.Length];
        var tag = new byte[TagSize];
        using (var aes = new AesGcm(key, TagSize))
        {
            aes.Encrypt(nonce, plain, cipher, tag, AssociatedData);
        }

        var stored = new byte[NonceSize + cipher.Length + TagSize];
        nonce.CopyTo(stored, 0);
        cipher.CopyTo(stored, NonceSize);
        tag.CopyTo(stored, NonceSize + cipher.Length);
        CryptographicOperations.ZeroMemory(plain);
        return Convert.ToBase64String(stored);
    }

    public string Unprotect(string stored)
    {
        var key = GetKey(create: false)
            ?? throw new SecretUnavailableException("The key that protects saved passwords is missing on this computer.");
        try
        {
            var bytes = Convert.FromBase64String(stored);
            if (bytes.Length < NonceSize + TagSize)
                throw new SecretUnavailableException("The saved password is damaged.");

            var nonce = bytes.AsSpan(0, NonceSize);
            var cipher = bytes.AsSpan(NonceSize, bytes.Length - NonceSize - TagSize);
            var tag = bytes.AsSpan(bytes.Length - TagSize);
            var plain = new byte[cipher.Length];
            using var aes = new AesGcm(key, TagSize);
            aes.Decrypt(nonce, cipher, tag, plain, AssociatedData);
            var secret = Encoding.UTF8.GetString(plain);
            CryptographicOperations.ZeroMemory(plain);
            return secret;
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException)
        {
            // Never the value itself in the message
            throw new SecretUnavailableException("The saved password cannot be read with this computer's key.", ex);
        }
    }

    /// <summary>Nothing is kept outside the database.</summary>
    public void Delete(string stored)
    {
    }

    private byte[]? GetKey(bool create)
    {
        lock (_lock)
        {
            if (_key != null)
                return _key;

            if (File.Exists(KeyFile))
            {
                var existing = File.ReadAllBytes(KeyFile);
                if (existing.Length == KeySize)
                    return _key = existing;
                if (!create)
                    return null;
                throw new SecretUnavailableException($"The key file {KeyFile} is damaged; saved passwords must be entered again.");
            }

            if (!create)
                return null;

            Directory.CreateDirectory(Path.GetDirectoryName(KeyFile)!);
            var key = RandomNumberGenerator.GetBytes(KeySize);
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
            if (!OperatingSystem.IsWindows())
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var stream = new FileStream(KeyFile, options))
            {
                stream.Write(key);
            }

            return _key = key;
        }
    }
}
