using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Text;
using System.Security.Cryptography;
using System.Web.Script.Serialization;

public sealed class Item
{
    public string Type { get; set; }
    public string Title { get; set; }
    public string[] Values { get; set; }

    public override string ToString() { return Title + "  ·  " + Type; }
}

// Keep the LV01 layout, salt, KDF and MAC compatible with the first release.
public static class Vault
{
    static readonly byte[] Magic = Encoding.ASCII.GetBytes("LV01");

    public static byte[] Random(int length)
    {
        byte[] bytes = new byte[length];
        using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(bytes);
        return bytes;
    }

    public static byte[] Key(string password, byte[] salt)
    {
        using (var kdf = new Rfc2898DeriveBytes(password, salt, 600000, HashAlgorithmName.SHA256))
            return kdf.GetBytes(64);
    }

    public static byte[] Salt(byte[] data)
    {
        if (data.Length < 84 || (data.Length - 68) % 16 != 0 || !data.Take(4).SequenceEqual(Magic))
            throw new InvalidDataException();
        return data.Skip(4).Take(16).ToArray();
    }

    public static byte[] Encode(List<Item> items, byte[] salt, byte[] key)
    {
        using (var aes = Aes.Create())
        using (var mac = new HMACSHA256(key.Skip(32).ToArray()))
        {
            aes.Key = key.Take(32).ToArray();
            aes.GenerateIV();
            byte[] plain = Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(items));
            try
            {
                using (var encrypt = aes.CreateEncryptor())
                {
                    byte[] cipher = encrypt.TransformFinalBlock(plain, 0, plain.Length);
                    byte[] body = Magic.Concat(salt).Concat(aes.IV).Concat(cipher).ToArray();
                    return body.Concat(mac.ComputeHash(body)).ToArray();
                }
            }
            finally { Array.Clear(plain, 0, plain.Length); }
        }
    }

    public static List<Item> Decode(byte[] data, byte[] key)
    {
        Salt(data);
        int length = data.Length - 32;
        using (var mac = new HMACSHA256(key.Skip(32).ToArray()))
        {
            byte[] tag = mac.ComputeHash(data, 0, length);
            int diff = 0;
            for (int i = 0; i < tag.Length; i++) diff |= tag[i] ^ data[length + i];
            if (diff != 0) throw new CryptographicException();
        }
        using (var aes = Aes.Create())
        {
            aes.Key = key.Take(32).ToArray();
            aes.IV = data.Skip(20).Take(16).ToArray();
            using (var decrypt = aes.CreateDecryptor())
            {
                byte[] plain = decrypt.TransformFinalBlock(data, 36, length - 36);
                try
                {
                    var records = new JavaScriptSerializer().Deserialize<List<Item>>(Encoding.UTF8.GetString(plain));
                    if (records == null) throw new InvalidDataException();
                    foreach (var row in records)
                    {
                        if (row == null || row.Values == null || row.Title == null || !Desk.Types.ContainsKey(row.Type))
                            throw new InvalidDataException();
                        // Old WeChat rows end with 备注. Append the password instead of shifting existing fields.
                        if (row.Type == "微信" && row.Values.Length == 3)
                            row.Values = row.Values.Concat(new[] { "" }).ToArray();
                        if (row.Type == "电子邮箱" && (row.Values.Length == 3 || row.Values.Length == 11))
                            row.Values = row.Values.Concat(Enumerable.Repeat("", Desk.Types[row.Type].Length - row.Values.Length)).ToArray();
                        if (row.Values.Length != Desk.Types[row.Type].Length || row.Values.Any(v => v == null))
                            throw new InvalidDataException();
                        Intake.UpdateLegacyTitle(row);
                    }
                    return records;
                }
                finally { Array.Clear(plain, 0, plain.Length); }
            }
        }
    }

    public static void Write(string path, byte[] data)
    {
        string tmp = path + "." + Guid.NewGuid() + ".tmp";
        try
        {
            using (var stream = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(data, 0, data.Length);
                stream.Flush(true);
            }
            if (File.Exists(path)) File.Replace(tmp, path, null);
            else File.Move(tmp, path);
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }
}

public sealed class LocalStore : IDisposable
{
    public readonly string FileName;
    public List<Item> Rows { get; private set; }
    byte[] key, salt;
    readonly FileStream guard;

    public LocalStore(string folder)
    {
        Directory.CreateDirectory(folder);
        FileName = Path.Combine(folder, "vault.lv");
        guard = new FileStream(Path.Combine(folder, "open.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    public void Open(string path, string password)
    {
        if (key != null) throw new InvalidOperationException();
        bool create = path == null;
        byte[] data = create ? null : File.ReadAllBytes(path);
        salt = create ? Vault.Random(16) : Vault.Salt(data);
        byte[] candidate = Vault.Key(password, salt);
        try
        {
            var rows = create ? new List<Item>() : Vault.Decode(data, candidate);
            if (create || !String.Equals(path, FileName, StringComparison.OrdinalIgnoreCase))
            {
                if (File.Exists(FileName)) throw new IOException();
                Vault.Write(FileName, create ? Vault.Encode(rows, salt, candidate) : data);
            }
            Rows = rows;
            key = candidate;
        }
        finally { if (key == null) Array.Clear(candidate, 0, candidate.Length); }
    }

    public void Commit(List<Item> rows)
    {
        var data = Vault.Encode(rows, salt, key);
        Vault.Write(FileName, data);
        Rows = rows;
    }

    public void Dispose()
    {
        guard.Dispose();
        if (key != null) Array.Clear(key, 0, key.Length);
        if (Rows != null) Rows.Clear();
    }
}
