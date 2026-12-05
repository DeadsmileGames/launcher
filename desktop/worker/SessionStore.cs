using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Deadsmile.Core;

namespace Deadsmile.Worker;

internal sealed class SessionStore(Storage storage)
{
    private sealed record SavedCookie(string Name, string Value, string Path, bool Secure, bool HttpOnly, DateTime Expires);
    private readonly object gate = new();

    public CookieContainer Load()
    {
        var container = new CookieContainer();
        try
        {
            var file = storage.FilePath("winui-session.dat");
            if (!File.Exists(file) || new FileInfo(file).Length > 1024 * 1024) return container;
            var bytes = Transform(File.ReadAllBytes(file), false);
            var values = JsonSerializer.Deserialize<SavedCookie[]>(bytes, Storage.JsonOptions) ?? [];
            foreach (var item in values)
            {
                if (item.Expires != DateTime.MinValue && item.Expires <= DateTime.UtcNow) continue;
                container.Add(ApiClient.BaseUri, new Cookie(item.Name, item.Value, item.Path)
                { Secure = item.Secure, HttpOnly = item.HttpOnly, Expires = item.Expires });
            }
        }
        catch { storage.Log("SESSION_RESTORE_UNAVAILABLE"); }
        return container;
    }

    public void Save(CookieContainer container)
    {
        lock (gate)
        {
            try
            {
                var values = container.GetCookies(ApiClient.BaseUri).Cast<Cookie>()
                    .Where(cookie => !cookie.Expired)
                    .Select(cookie => new SavedCookie(cookie.Name, cookie.Value, cookie.Path,
                        cookie.Secure, cookie.HttpOnly, cookie.Expires)).ToArray();
                var bytes = JsonSerializer.SerializeToUtf8Bytes(values, Storage.JsonOptions);
                Storage.AtomicWrite(storage.FilePath("winui-session.dat"), Transform(bytes, true));
            }
            catch { storage.Log("SESSION_PERSIST_UNAVAILABLE"); }
        }
    }

    private static byte[] Transform(byte[] bytes, bool protect)
    {
        var input = new Blob { Size = bytes.Length, Data = Marshal.AllocHGlobal(bytes.Length) };
        try
        {
            Marshal.Copy(bytes, 0, input.Data, bytes.Length);
            Blob output;
            var success = protect
                ? CryptProtectData(ref input, null, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 1, out output)
                : CryptUnprotectData(ref input, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 1, out output);
            if (!success) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                var result = new byte[output.Size];
                Marshal.Copy(output.Data, result, 0, result.Length);
                return result;
            }
            finally { LocalFree(output.Data); }
        }
        finally { Marshal.FreeHGlobal(input.Data); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Blob { public int Size; public IntPtr Data; }

    [DllImport("crypt32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectData(ref Blob input, string? description, IntPtr entropy,
        IntPtr reserved, IntPtr prompt, uint flags, out Blob output);

    [DllImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(ref Blob input, IntPtr description, IntPtr entropy,
        IntPtr reserved, IntPtr prompt, uint flags, out Blob output);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr ptr);
}

internal static class DesktopIntegration
{
    public static void Shortcut(InstalledGame install, Game game)
    {
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        if (string.IsNullOrEmpty(desktop)) return;
        var safe = string.Concat(game.Title.Where(character => !Path.GetInvalidFileNameChars().Contains(character)))
            .Trim().TrimEnd('.', ' ');
        if (safe.Length > 100) safe = safe[..100];
        if (System.Text.RegularExpressions.Regex.IsMatch(safe.Split('.')[0],
            "^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            safe = "Deadsmile " + safe;
        if (string.IsNullOrEmpty(safe)) safe = "Deadsmile Game";
        var path = Path.Combine(desktop, safe + ".url");
        if (File.Exists(path) && !PointsTo(path, game.Id))
            path = Path.Combine(desktop, safe + " - Deadsmile " + game.Id[..8] + ".url");
        var text = "[InternetShortcut]\r\nURL=deadsmile://launch/" + Urls.Id(game.Id) +
            "\r\nIconFile=" + install.Path + "\r\nIconIndex=0\r\n";
        Storage.AtomicWrite(path, Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(text)).ToArray());
    }

    public static void RemoveShortcuts(string id)
    {
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        if (!Directory.Exists(desktop)) return;
        try
        {
            foreach (var file in Directory.EnumerateFiles(desktop, "*.url"))
            {
                try
                {
                    if (new FileInfo(file).Length < 32768 && PointsTo(file, id))
                        File.Delete(file);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static bool PointsTo(string file, string id) =>
        new FileInfo(file).Length < 32768 &&
        File.ReadAllLines(file).Any(line => line.Trim().Equals(
            "URL=deadsmile://launch/" + id, StringComparison.OrdinalIgnoreCase));
}