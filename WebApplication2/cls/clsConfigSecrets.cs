using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Primitives;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace WebApplication2.cls
{
    /// <summary>
    /// AES-256-GCM encryption for secret values in appsettings*.json, written as "ENC:v1:...".
    /// Values are decrypted in memory at startup; the key lives in SecretsKey.txt (same folders as SqlCon.txt)
    /// and must never be committed. Dev and server must share the same key because appsettings.json is published.
    /// </summary>
    public static class clsConfigSecrets
    {
        public const string KeyFileName = "SecretsKey.txt";
        public const string Prefix = "ENC:v1:";
        const int KeySize = 32;
        const int NonceSize = 12;
        const int TagSize = 16;

        public static bool IsEncrypted(string value) =>
            value != null && value.StartsWith(Prefix, StringComparison.Ordinal);

        public static string FindKeyFile()
        {
            string[] startingDirs = { AppContext.BaseDirectory, Directory.GetCurrentDirectory() };
            foreach (var start in startingDirs)
            {
                if (string.IsNullOrWhiteSpace(start)) continue;

                var dirInfo = new DirectoryInfo(start);
                for (int i = 0; i < 8 && dirInfo != null; i++, dirInfo = dirInfo.Parent)
                {
                    var path = Path.Combine(dirInfo.FullName, KeyFileName);
                    if (File.Exists(path)) return path;

                    var projectPath = Path.Combine(dirInfo.FullName, "WebApplication2", KeyFileName);
                    if (File.Exists(projectPath)) return projectPath;
                }
            }
            return null;
        }

        /// <summary>Returns null when SecretsKey.txt is missing.</summary>
        public static byte[] LoadKey(out string path)
        {
            path = FindKeyFile();
            if (path == null) return null;

            string line = File.ReadAllLines(path)
                .Select(l => l.Trim())
                .FirstOrDefault(l => l.Length > 0 && !l.StartsWith("#"));
            if (string.IsNullOrEmpty(line))
                throw new InvalidDataException($"{path} is empty.");

            byte[] key = Convert.FromBase64String(line);
            if (key.Length != KeySize)
                throw new InvalidDataException($"{path} must contain a base64 {KeySize * 8}-bit key.");
            return key;
        }

        public static string GenerateKey() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(KeySize));

        public static string Encrypt(string plainText, byte[] key)
        {
            byte[] plain = Encoding.UTF8.GetBytes(plainText ?? "");
            byte[] nonce = RandomNumberGenerator.GetBytes(NonceSize);
            byte[] cipher = new byte[plain.Length];
            byte[] tag = new byte[TagSize];

            using (var aes = new AesGcm(key, TagSize))
                aes.Encrypt(nonce, plain, cipher, tag);

            byte[] payload = new byte[NonceSize + TagSize + cipher.Length];
            Buffer.BlockCopy(nonce, 0, payload, 0, NonceSize);
            Buffer.BlockCopy(tag, 0, payload, NonceSize, TagSize);
            Buffer.BlockCopy(cipher, 0, payload, NonceSize + TagSize, cipher.Length);
            return Prefix + Convert.ToBase64String(payload);
        }

        public static string Decrypt(string protectedText, byte[] key)
        {
            if (!IsEncrypted(protectedText)) return protectedText;

            byte[] payload = Convert.FromBase64String(protectedText.Substring(Prefix.Length));
            if (payload.Length < NonceSize + TagSize)
                throw new CryptographicException("Encrypted value is truncated.");

            byte[] nonce = payload.AsSpan(0, NonceSize).ToArray();
            byte[] tag = payload.AsSpan(NonceSize, TagSize).ToArray();
            byte[] cipher = payload.AsSpan(NonceSize + TagSize).ToArray();
            byte[] plain = new byte[cipher.Length];

            using (var aes = new AesGcm(key, TagSize))
                aes.Decrypt(nonce, cipher, tag, plain);
            return Encoding.UTF8.GetString(plain);
        }

        public static IConfigurationBuilder AddDecryptedSecrets(this IConfigurationBuilder builder)
        {
            IConfigurationRoot snapshot = builder.Build();
            return builder.Add(new DecryptedSecretsConfigurationSource(snapshot));
        }

        /// <summary>
        /// Command line: dotnet WebApplication2.dll secrets newkey | encrypt [value] | decrypt [value]
        /// When value is omitted it is read from stdin so it does not land in shell history.
        /// </summary>
        public static int RunCli(string[] args)
        {
            string command = args.Length > 0 ? args[0].ToLowerInvariant() : "";
            try
            {
                if (command == "newkey")
                {
                    string target = args.Length > 1 ? args[1] : Path.Combine(Directory.GetCurrentDirectory(), KeyFileName);
                    if (File.Exists(target))
                    {
                        Console.Error.WriteLine($"Refusing to overwrite existing key: {target}");
                        return 1;
                    }
                    File.WriteAllText(target,
                        "# MT Softs appsettings secrets key. Keep server-only, never commit. Losing it makes ENC: values unreadable."
                        + Environment.NewLine + GenerateKey() + Environment.NewLine);
                    Console.WriteLine($"Created {target}");
                    return 0;
                }

                if (command == "check")
                    return RunCheck();

                if (command != "encrypt" && command != "decrypt")
                {
                    Console.Error.WriteLine("Usage: secrets newkey [path] | encrypt [value] | decrypt [value] | check");
                    return 1;
                }

                byte[] key = LoadKey(out string keyPath);
                if (key == null)
                {
                    Console.Error.WriteLine($"{KeyFileName} not found. Run: secrets newkey");
                    return 1;
                }

                string value = args.Length > 1 ? args[1] : Console.In.ReadLine();
                Console.WriteLine(command == "encrypt" ? Encrypt(value, key) : Decrypt(value, key));
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"secrets {command} failed: {ex.Message}");
                return 1;
            }
        }

        /// <summary>Loads appsettings the same way the API does and reports (without printing values) whether each ENC: value decrypts.</summary>
        static int RunCheck()
        {
            string env = Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") ?? "Production";
            string dir = Directory.GetCurrentDirectory();
            IConfigurationRoot raw = new ConfigurationBuilder()
                .SetBasePath(dir)
                .AddJsonFile("appsettings.json", optional: true)
                .AddJsonFile($"appsettings.{env}.json", optional: true)
                .Build();
            IConfigurationRoot decrypted = new ConfigurationBuilder()
                .AddConfiguration(raw)
                .AddDecryptedSecrets()
                .Build();

            Console.WriteLine($"Folder: {dir}  Environment: {env}  Key: {FindKeyFile() ?? "NOT FOUND"}");
            int failures = 0;
            foreach (var kv in raw.AsEnumerable().Where(kv => IsEncrypted(kv.Value)).OrderBy(kv => kv.Key))
            {
                string plain = decrypted[kv.Key];
                bool ok = !string.IsNullOrEmpty(plain) && !IsEncrypted(plain);
                if (!ok) failures++;
                Console.WriteLine($"  {(ok ? "OK    " : "FAILED")} {kv.Key}");
            }
            return failures == 0 ? 0 : 1;
        }
    }

    public sealed class DecryptedSecretsConfigurationSource : IConfigurationSource
    {
        readonly IConfigurationRoot _inner;

        public DecryptedSecretsConfigurationSource(IConfigurationRoot inner) => _inner = inner;

        public IConfigurationProvider Build(IConfigurationBuilder builder) => new DecryptedSecretsConfigurationProvider(_inner);
    }

    public sealed class DecryptedSecretsConfigurationProvider : ConfigurationProvider
    {
        readonly IConfigurationRoot _inner;

        public DecryptedSecretsConfigurationProvider(IConfigurationRoot inner)
        {
            _inner = inner;
            ChangeToken.OnChange(_inner.GetReloadToken, () =>
            {
                Load();
                OnReload();
            });
        }

        public override void Load()
        {
            var data = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var encrypted = _inner.AsEnumerable().Where(kv => clsConfigSecrets.IsEncrypted(kv.Value)).ToList();
            if (encrypted.Count > 0)
            {
                byte[] key = null;
                string keyError = null;
                try
                {
                    key = clsConfigSecrets.LoadKey(out _);
                    if (key == null) keyError = $"{clsConfigSecrets.KeyFileName} not found";
                }
                catch (Exception ex)
                {
                    keyError = ex.Message;
                }

                foreach (var kv in encrypted)
                {
                    // Blank on failure so the ciphertext itself can never act as a password.
                    data[kv.Key] = "";
                    if (key == null)
                    {
                        Console.Error.WriteLine($"[Secrets] {kv.Key} not decrypted: {keyError}");
                        continue;
                    }
                    try
                    {
                        data[kv.Key] = clsConfigSecrets.Decrypt(kv.Value, key);
                    }
                    catch (Exception ex)
                    {
                        Console.Error.WriteLine($"[Secrets] {kv.Key} not decrypted: {ex.Message}");
                    }
                }
            }
            Data = data;
        }
    }
}
