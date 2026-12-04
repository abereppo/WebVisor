using System.IO;
using System.Security;
using System.Text.Json;

namespace WherePath;

public record Volume(string Path, long Total, long Free)
{
    public string Name => $"Disco {Path.TrimEnd('\\')}";
    public long Used => Total - Free;
    public int Status => Total == 0 || Free * 1.0 / Total >= .20 ? 0 : Free * 1.0 / Total >= .10 ? 1 : 2;
}

public record Entry(string Path, string Name, bool Folder, long Size);
public record Snapshot(IReadOnlyList<Entry> Folders, IReadOnlyList<Entry> Files, int Skipped);
public record Origin(Uri? Download, Uri? Referrer);

public sealed class Storage
{
    public static IReadOnlyList<Volume> Drives() => DriveInfo.GetDrives()
        .Where(d => d.DriveType is DriveType.Fixed or DriveType.Removable)
        .Select(ReadVolume).OfType<Volume>().ToArray();

    private static Volume? ReadVolume(DriveInfo drive)
    {
        try
        {
            return drive.IsReady ? new(drive.Name, drive.TotalSize, drive.AvailableFreeSpace) : null;
        }
        catch (Exception e) when (IsReadError(e)) { return null; }
    }

    public static bool Allowed(string path, IEnumerable<string> allowed)
    {
        string? root = Path.GetPathRoot(Path.GetFullPath(path));
        return allowed.Contains(root, StringComparer.OrdinalIgnoreCase);
    }

    public Snapshot Scan(string path, IReadOnlyCollection<string> allowed, CancellationToken token)
    {
        if (!Allowed(path, allowed)) throw new UnauthorizedAccessException();
        token.ThrowIfCancellationRequested();
        for (var directory = new DirectoryInfo(path); directory.Parent is not null; directory = directory.Parent)
        {
            try
            {
                if ((directory.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new UnauthorizedAccessException("O caminho passa por um ponto de nova análise.");
            }
            catch (IOException)
            {
                return new([], [], 1);
            }
        }
        var folders = new List<Entry>();
        var files = new List<Entry>();
        int skipped = 0;
        Visit(path, entry =>
        {
            if (entry is DirectoryInfo folder)
                folders.Add(new(folder.FullName, folder.Name, true, Measure(folder.FullName, token, ref skipped)));
            else if (entry is FileInfo file)
                files.Add(new(file.FullName, file.Name, false, file.Length));
        }, token, ref skipped);
        return new(folders.OrderByDescending(f => f.Size).ThenBy(f => f.Name).ToArray(),
            files.OrderByDescending(f => f.Size).ThenBy(f => f.Name).ToArray(), skipped);
    }

    private static long Measure(string root, CancellationToken token, ref int skipped)
    {
        long total = 0;
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.TryPop(out string? current))
        {
            Visit(current, entry =>
            {
                if (entry is DirectoryInfo folder) pending.Push(folder.FullName);
                else if (entry is FileInfo file) total += file.Length;
            }, token, ref skipped);
        }
        return total;
    }

    private static void Visit(string path, Action<FileSystemInfo> action, CancellationToken token, ref int skipped)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            var directory = new DirectoryInfo(path);
            if (directory.Parent is not null && (directory.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                skipped++;
                return;
            }
            foreach (var entry in directory.EnumerateFileSystemInfos())
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    if ((entry.Attributes & FileAttributes.ReparsePoint) != 0) { skipped++; continue; }
                    action(entry);
                }
                catch (Exception e) when (IsReadError(e)) { skipped++; }
            }
        }
        catch (Exception e) when (IsReadError(e)) { skipped++; }
    }

    public static Origin ReadOrigin(string path)
    {
        Uri? host = null, referer = null;
        try
        {
            using var stream = new FileStream(path + ":Zone.Identifier", FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            char[] buffer = new char[16 * 1024];
            int count = reader.ReadBlock(buffer, 0, buffer.Length);
            foreach (string line in new string(buffer, 0, count).Split('\n'))
            {
                int separator = line.IndexOf('=');
                if (separator < 0 ||
                    !Uri.TryCreate(line[(separator + 1)..].Trim(), UriKind.Absolute, out var uri) ||
                    uri.Scheme is not ("http" or "https") || uri.Host.Length == 0) continue;
                string field = line[..separator].Trim();
                if (field.Equals("HostUrl", StringComparison.OrdinalIgnoreCase)) host = uri;
                if (field.Equals("ReferrerUrl", StringComparison.OrdinalIgnoreCase)) referer = uri;
            }
        }
        catch (Exception e) when (IsReadError(e)) { }
        return new(host, referer);
    }

    private static bool IsReadError(Exception e) => e is IOException or UnauthorizedAccessException or SecurityException;

    public static string Format(long bytes) => bytes switch
    {
        >= 1L << 40 => $"{bytes / Math.Pow(1024, 4):0.#} TB",
        >= 1L << 30 => $"{bytes / Math.Pow(1024, 3):0.#} GB",
        >= 1L << 20 => $"{bytes / Math.Pow(1024, 2):0.#} MB",
        >= 1L << 10 => $"{bytes / 1024d:0.#} KB",
        _ => $"{bytes} B"
    };
}

public sealed class Preferences
{
    public bool Configured { get; set; }
    public List<string> Drives { get; set; } = [];
    public string Theme { get; set; } = "WherePath";
    public Dictionary<string, string> Colors { get; set; } = [];
    public string Motion { get; set; } = "Sistema";
    public bool Float { get; set; } = true;
    public bool StatusLabels { get; set; } = true;
    public double TextScale { get; set; } = 1;
    public bool Columns { get; set; }
}

public sealed class PreferenceStore(string? path = null)
{
    private readonly string file = path ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WherePath", "settings.json");

    public Preferences Load()
    {
        try { return JsonSerializer.Deserialize<Preferences>(File.ReadAllText(file)) ?? new(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return new(); }
    }

    public void Save(Preferences value)
    {
        string? directory = Path.GetDirectoryName(file);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        string temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(value));
            File.Move(temp, file, true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }
}
