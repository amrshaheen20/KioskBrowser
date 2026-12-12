using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Security.Cryptography;
using System.Text;

namespace KioskBrowser.Services;

/// <summary>Small helpers so the same source builds for .NET 8 and .NET Framework 4.8.</summary>
public static class Compat
{
    public static int ProcessId
    {
        get
        {
#if NETFRAMEWORK
            using var p = Process.GetCurrentProcess();
            return p.Id;
#else
            return Environment.ProcessId;
#endif
        }
    }

    public static string? ProcessPath
    {
        get
        {
#if NETFRAMEWORK
            try { using var p = Process.GetCurrentProcess(); return p.MainModule?.FileName; }
            catch { return null; }
#else
            return Environment.ProcessPath;
#endif
        }
    }

    public static long TickCount64 => Stopwatch.GetTimestamp() * 1000L / Stopwatch.Frequency;

    public static void MoveOverwrite(string source, string target)
    {
#if NETFRAMEWORK
        if (File.Exists(target)) File.Delete(target);
        File.Move(source, target);
#else
        File.Move(source, target, true);
#endif
    }

    public static int Clamp(int value, int min, int max) => value < min ? min : value > max ? max : value;

    public static byte[] RandomBytes(int length)
    {
        var bytes = new byte[length];
#if NETFRAMEWORK
        using var rng = RandomNumberGenerator.Create();
        rng.GetBytes(bytes);
#else
        RandomNumberGenerator.Fill(bytes);
#endif
        return bytes;
    }

    public static byte[] Pbkdf2(string password, byte[] salt, int iterations, int length)
    {
#if NETFRAMEWORK
        using var kdf = new Rfc2898DeriveBytes(password, salt, iterations, HashAlgorithmName.SHA256);
        return kdf.GetBytes(length);
#else
        return Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, length);
#endif
    }

    public static bool FixedTimeEquals(byte[] a, byte[] b)
    {
        if (a.Length != b.Length) return false;
        var diff = 0;
        for (var i = 0; i < a.Length; i++) diff |= a[i] ^ b[i];
        return diff == 0;
    }

    public static string Sha256Hex(string text, int chars)
    {
        using var sha = SHA256.Create();
        var hash = sha.ComputeHash(Encoding.UTF8.GetBytes(text));
        var sb = new StringBuilder();
        foreach (var b in hash) sb.Append(b.ToString("X2"));
        return sb.ToString(0, Math.Min(chars, sb.Length));
    }

    public static string Sha256FileHex(string path)
    {
        using var sha = SHA256.Create();
        using var stream = File.OpenRead(path);
        var sb = new StringBuilder();
        foreach (var b in sha.ComputeHash(stream)) sb.Append(b.ToString("x2"));
        return sb.ToString();
    }

    public static void KillTree(Process process)
    {
#if NETFRAMEWORK
        try
        {
            using var killer = Process.Start(new ProcessStartInfo("taskkill.exe", "/PID " + process.Id + " /T /F")
            {
                CreateNoWindow = true,
                UseShellExecute = false
            });
            killer?.WaitForExit(5000);
        }
        catch { }
        try { if (!process.HasExited) process.Kill(); } catch { }
#else
        process.Kill(entireProcessTree: true);
#endif
    }

    public static T FirstOrFallback<T>(IEnumerable<T> items, Func<T, bool> predicate, T fallback)
    {
        foreach (var item in items) if (predicate(item)) return item;
        return fallback;
    }

    public static T LastOrFallback<T>(IEnumerable<T> items, Func<T, bool> predicate, T fallback)
    {
        var result = fallback;
        foreach (var item in items) if (predicate(item)) result = item;
        return result;
    }
}

#if NETFRAMEWORK
public static class NetFrameworkExtensions
{
    public static bool Contains(this string s, char c) => s.IndexOf(c) >= 0;
    public static bool StartsWith(this string s, char c) => s.Length > 0 && s[0] == c;
    public static bool EndsWith(this string s, char c) => s.Length > 0 && s[s.Length - 1] == c;
    public static bool Contains(this string s, string value, StringComparison comparison) => s.IndexOf(value, comparison) >= 0;

    public static void Deconstruct<TKey, TValue>(this KeyValuePair<TKey, TValue> pair, out TKey key, out TValue value)
    {
        key = pair.Key;
        value = pair.Value;
    }

    public static Task<string> GetStringAsync(this HttpClient client, string url, CancellationToken ct) =>
        GetStringCoreAsync(client, url, ct);

    private static async Task<string> GetStringCoreAsync(HttpClient client, string url, CancellationToken ct)
    {
        using var response = await client.GetAsync(url, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync().ConfigureAwait(false);
    }

    public static Task<string> ReadAsStringAsync(this HttpContent content, CancellationToken ct) =>
        content.ReadAsStringAsync();

    public static Task CopyToAsync(this Stream source, Stream destination, CancellationToken ct) =>
        source.CopyToAsync(destination, 81920, ct);

    public static Task<Stream> ReadAsStreamAsync(this HttpContent content, CancellationToken ct) =>
        content.ReadAsStreamAsync();
}
#endif
