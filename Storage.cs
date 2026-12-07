using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Enumeration;
using System.Net.Http;
using System.Security;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace WherePath;

public record Volume(string Path, long Total, long Free, string? Label = null)
{
    public string Name => Label ?? $"Disco {Path.TrimEnd('\\')}";
    public long Used => Math.Max(0, Total - Free);
    public int Status => Total <= 0 ? -1 : Free * 1.0 / Total >= .20 ? 0 : Free * 1.0 / Total >= .10 ? 1 : 2;
}

public record Entry(string Path, string Name, bool Folder, long Size)
{
    public long? Allocated { get; init; }
    public long FileCount { get; init; }
    public DateTime Accessed { get; init; }
    public DateTime Modified { get; init; }
    public DateTime Created { get; init; }
    public FileAttributes Attributes { get; init; }
    public bool Complete { get; init; } = true;
}

public record Snapshot(IReadOnlyList<Entry> Folders, IReadOnlyList<Entry> Files, int Skipped)
{
    public int Measured { get; init; }
    public int Discovered { get; init; }
    public bool Complete { get; init; } = true;
}
public record Origin(Uri? Download, Uri? Referrer);
public enum Metric { Logical, Allocated, Files, Percentage }
public record ScanFilter(string Text = "", string Mode = "Nome", bool HideEmpty = false, bool Branches = false)
{
    public Func<string, string, bool> Compile()
    {
        var includes = new List<Func<string, string, bool>>();
        var excludes = new List<Func<string, string, bool>>();
        foreach (string rule in Text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string value = rule.StartsWith('!') ? rule[1..].Trim() : rule;
            if (value.Length == 0) continue;
            (rule.StartsWith('!') ? excludes : includes).Add(Build(value));
        }
        bool Match(Func<string, string, bool> rule, string name, string path)
        {
            if (rule(name, path)) return true;
            if (!Branches) return false;
            if (RemoteSources.IsVirtual(path))
            {
                for (string? p = RemoteSources.Parent(path); p is not null; p = RemoteSources.Parent(p))
                    if (rule(RemoteSources.Name(p), p)) return true;
            }
            else
            {
                for (string? p = Path.GetDirectoryName(path); p is not null; p = Path.GetDirectoryName(p))
                    if (rule(Path.GetFileName(Path.TrimEndingDirectorySeparator(p)), p)) return true;
            }
            return false;
        }
        return (name, path) => (includes.Count == 0 || includes.Any(rule => Match(rule, name, path))) &&
            !excludes.Any(rule => Match(rule, name, path));
    }

    private Func<string, string, bool> Build(string input) =>
        Mode switch
        {
            "Expressão regular" => BuildRegex(input),
            "Curinga" => (name, _) => FileSystemName.MatchesSimpleExpression(input, name),
            "Caminho" => (_, path) => path.Contains(input, StringComparison.OrdinalIgnoreCase),
            "Nome exato" => (name, _) => name.Equals(input, StringComparison.OrdinalIgnoreCase),
            _ => (name, _) => name.Contains(input, StringComparison.OrdinalIgnoreCase)
        };
    private static Func<string, string, bool> BuildRegex(string text)
    {
        var expression = new Regex(text, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
        return (name, _) => expression.IsMatch(name);
    }
}

public sealed class Storage
{
    private const int CacheLimit = 120_000;
    private static readonly ScanFilter DefaultFilter = new();
    private readonly object cacheLock = new();
    private readonly Dictionary<(string Path, ScanFilter Filter), Totals> cache = [];
    private StartupIndex? startupIndex;
    private long generation;
    private long directoriesRead;
    internal long ReadVersion => Interlocked.Read(ref generation);
    public long DirectoriesRead => Interlocked.Read(ref directoriesRead);
    public RemoteSources Remote { get; } = new();

    public static IReadOnlyList<Volume> Drives() => DriveInfo.GetDrives()
        .Where(d => d.DriveType is DriveType.Fixed or DriveType.Removable or DriveType.Network)
        .Select(ReadVolume).OfType<Volume>().ToArray();

    public static Volume? ReadVolume(DriveInfo drive)
    {
        // Discovery lists network mappings without reading their contents.
        if (drive.DriveType == DriveType.Network) return new(drive.Name, 0, 0, $"Rede {drive.Name.TrimEnd('\\')}");
        try
        {
            if (!drive.IsReady) return null;
            string label = "";
            try { label = drive.VolumeLabel; }
            catch (Exception error) when (IsReadError(error)) { }
            return new(drive.Name, drive.TotalSize, drive.TotalFreeSpace,
                string.IsNullOrWhiteSpace(label) ? null : $"{label} ({drive.Name.TrimEnd('\\')})");
        }
        catch (Exception e) when (IsReadError(e)) { return null; }
    }

    public static bool Allowed(string path, IEnumerable<string> allowed)
    {
        return allowed.Any(root => Within(path, root));
    }

    public static string TargetKey(string path) => RemoteSources.IsVirtual(path)
        ? new Uri(path).GetLeftPart(UriPartial.Path).TrimEnd('/')
        : Path.TrimEndingDirectorySeparator(path).ToUpperInvariant();

    public static bool SameTarget(string first, string second) => TargetKey(first) == TargetKey(second);

    public static bool Within(string path, string root)
    {
        if (RemoteSources.IsVirtual(path) || RemoteSources.IsVirtual(root))
            return RemoteSources.Within(path, root);
        try
        {
            string candidate = Path.GetFullPath(path);
            string scope = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
            string prefix = Path.EndsInDirectorySeparator(scope) ? scope : scope + Path.DirectorySeparatorChar;
            return string.Equals(Path.TrimEndingDirectorySeparator(candidate), scope, StringComparison.OrdinalIgnoreCase)
                || candidate.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception error) when (error is ArgumentException or IOException or NotSupportedException) { return false; }
    }

    public void Invalidate()
    {
        lock (cacheLock) { generation++; cache.Clear(); startupIndex = null; }
    }

    public Snapshot Scan(string path, IReadOnlyCollection<string> allowed, CancellationToken token) =>
        Scan(path, allowed, DefaultFilter, null, token);

    public Snapshot Scan(string path, IReadOnlyCollection<string> allowed, ScanFilter filter,
        Action<Snapshot>? progress, CancellationToken token) =>
        ScanCore(path, allowed, filter, progress, token);

    internal Snapshot WarmUp(string path, Action<StartupScanProgress> progress, CancellationToken token)
    {
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal))
            throw new IOException("O disco do Windows não está disponível.");
        path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

        long version;
        lock (cacheLock) version = generation;
        var run = new StartupScanRun(progress);
        var snapshot = ScanCore(path, [path], DefaultFilter, null, token, run);
        run.Report(force: true);
        lock (cacheLock)
        {
            token.ThrowIfCancellationRequested();
            if (version == generation) startupIndex = new(path, run.TotalsByPath);
        }
        return snapshot;
    }

    private Snapshot ScanCore(string path, IReadOnlyCollection<string> allowed, ScanFilter filter,
        Action<Snapshot>? progress, CancellationToken token, StartupScanRun? startup = null)
    {
        if (!Allowed(path, allowed)) throw new UnauthorizedAccessException();
        token.ThrowIfCancellationRequested();
        bool remote = RemoteSources.IsVirtual(path);
        if (!remote && !VerifyPath(path))
        {
            if (startup is not null) throw new DirectoryNotFoundException("O disco do Windows não está disponível.");
            return new([], [], 1);
        }
        long version;
        lock (cacheLock) version = generation;
        if (!remote && startup is null && filter == DefaultFilter) path = ResolveStartupPath(path);
        var matches = filter.Compile();
        var folders = new List<Entry>();
        var files = new List<Entry>();
        int skipped = 0;
        foreach (var item in Read(path, true, remote, token, () => skipped++, startup, requireReadable: startup is not null))
        {
            string fullName = Combine(path, item.Name, remote);
            if (item.Folder)
                folders.Add(ToEntry(fullName, item) with { Complete = false });
            else if (matches(item.Name, fullName))
                files.Add(ToEntry(fullName, item));
        }
        var fileArray = files.OrderByDescending(f => f.Size).ThenBy(f => f.Name).ToArray();
        var updates = Stopwatch.StartNew();
        progress?.Invoke(new(folders.ToArray(), fileArray, skipped) { Complete = false, Discovered = folders.Count });
        for (int index = 0; index < folders.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            Entry folder = folders[index];
            var total = Measure(folder.Path, filter, matches, remote, version, token,
                progress is null ? null : part =>
                {
                    folders[index] = folder with { Size = part.Bytes, Allocated = part.Allocated, FileCount = part.Files };
                    progress(new(folders.ToArray(), fileArray, skipped + part.Skipped)
                        { Complete = false, Measured = index, Discovered = folders.Count });
                    updates.Restart();
                }, startup);
            folders[index] = folder with { Size = total.Bytes, Allocated = total.Allocated,
                FileCount = total.Files, Complete = true };
            skipped += total.Skipped;
            if (progress is not null && updates.ElapsedMilliseconds >= 140)
            {
                progress(new(folders.ToArray(), fileArray, skipped)
                    { Complete = false, Measured = index + 1, Discovered = folders.Count });
                updates.Restart();
            }
        }
        var visible = filter.HideEmpty ? folders.Where(f => f.FileCount > 0) : folders;
        return new(visible.OrderByDescending(f => f.Size).ThenBy(f => f.Name).ToArray(), fileArray, skipped)
            { Measured = folders.Count, Discovered = folders.Count };
    }

    private sealed class Frame(string path, IEnumerator<ScanItem> entries)
    {
        public string Path { get; } = path;
        public IEnumerator<ScanItem> Entries { get; } = entries;
        public Totals Total = new(0, 0, 0, 0);
    }

    private readonly record struct Totals(long Bytes, long? Allocated, long Files, int Skipped)
    {
        public Totals Add(Totals other) => new(Bytes + other.Bytes,
            Allocated + other.Allocated, Files + other.Files, Skipped + other.Skipped);
    }

    private sealed record StartupIndex(string Root, Dictionary<string, Totals> TotalsByPath);

    private string ResolveStartupPath(string path)
    {
        StartupIndex? index;
        lock (cacheLock) index = startupIndex;
        if (index is null || !Within(path, index.Root)) return path;

        string fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (fullPath == index.Root || index.TotalsByPath.ContainsKey(fullPath)) return fullPath;
        string? normalized = NativeDirectory.NormalizedLocalPath(fullPath);
        return normalized is not null && (normalized == index.Root || index.TotalsByPath.ContainsKey(normalized))
            ? normalized : path;
    }

    private sealed class StartupScanRun(Action<StartupScanProgress> progress)
    {
        private readonly Stopwatch elapsed = Stopwatch.StartNew();
        private long visited;
        private int skipped;
        public Dictionary<string, Totals> TotalsByPath { get; } = new(StringComparer.Ordinal);

        public void Visit()
        {
            visited++;
            Report(force: visited == 1);
        }

        public void Skip() => skipped++;

        public void Report(bool force = false)
        {
            if (!force && elapsed.ElapsedMilliseconds < 150) return;
            progress(new(visited, skipped));
            elapsed.Restart();
        }
    }

    private Totals Measure(string path, ScanFilter filter, Func<string, string, bool> matches, bool remote,
        long version, CancellationToken token, Action<Totals>? partial, StartupScanRun? startup)
    {
        if (startup is null && Cached(path, filter, version, out var existing)) return existing;
        bool names = !string.IsNullOrWhiteSpace(filter.Text) || remote;
        Frame Open(string value)
        {
            Frame? result = null;
            var entries = Read(value, names, remote, token,
                () => result!.Total = result.Total with { Skipped = result.Total.Skipped + 1 }, startup).GetEnumerator();
            return result = new(value, entries);
        }
        var stack = new Stack<Frame>();
        var elapsed = Stopwatch.StartNew();
        int processed = 0;
        stack.Push(Open(path));
        try
        {
            while (stack.TryPeek(out var frame))
            {
                token.ThrowIfCancellationRequested();
                if (!frame.Entries.MoveNext())
                {
                    stack.Pop().Entries.Dispose();
                    if (startup is null) Store(frame.Path, filter, version, frame.Total);
                    else startup.TotalsByPath[frame.Path] = frame.Total;
                    if (!stack.TryPeek(out var parent)) return frame.Total;
                    parent.Total = parent.Total.Add(frame.Total);
                    continue;
                }
                ScanItem item = frame.Entries.Current;
                if (item.Folder)
                {
                    string nested = Combine(frame.Path, item.Name, remote);
                    if (startup is null && Cached(nested, filter, version, out var cached))
                        frame.Total = frame.Total.Add(cached);
                    else
                        stack.Push(Open(nested));
                }
                else if (!names || matches(item.Name, Combine(frame.Path, item.Name, remote)))
                {
                    frame.Total = frame.Total.Add(new(item.Size, item.Allocated, 1, 0));
                }
                if (partial is not null && (++processed & 1023) == 0 && elapsed.ElapsedMilliseconds >= 220)
                {
                    var progress = new Totals(0, 0, 0, 0);
                    foreach (Frame active in stack) progress = progress.Add(active.Total);
                    partial(progress);
                    elapsed.Restart();
                }
            }
            return default;
        }
        finally { foreach (var frame in stack) frame.Entries.Dispose(); }
    }

    private bool Cached(string path, ScanFilter filter, long version, out Totals totals)
    {
        lock (cacheLock)
        {
            if (version == generation)
            {
                if (filter == DefaultFilter && startupIndex is not null && startupIndex.TotalsByPath.TryGetValue(path, out totals))
                    return true;
                return cache.TryGetValue((path, filter), out totals);
            }
            totals = default;
            return false;
        }
    }

    private void Store(string path, ScanFilter filter, long version, Totals total)
    {
        lock (cacheLock)
        {
            if (version == generation && cache.Count < CacheLimit)
                cache[(path, filter)] = total;
        }
    }

    private IEnumerable<ScanItem> Read(string path, bool names, bool remote, CancellationToken token, Action skipped,
        StartupScanRun? startup = null, bool requireReadable = false)
    {
        token.ThrowIfCancellationRequested();
        Interlocked.Increment(ref directoriesRead);
        startup?.Visit();
        using var iterator = (remote ? Remote.Read(path, token) : NativeDirectory.Read(path, names)).GetEnumerator();
        while (true)
        {
            token.ThrowIfCancellationRequested();
            bool more;
            try { more = iterator.MoveNext(); }
            catch (Exception e) when (IsReadError(e) || e is HttpRequestException or TaskCanceledException)
            {
                token.ThrowIfCancellationRequested();
                if (requireReadable) throw;
                skipped();
                startup?.Skip();
                yield break;
            }
            if (!more) yield break;
            if (iterator.Current.Redirect)
            {
                skipped();
                startup?.Skip();
            }
            else yield return iterator.Current;
        }
    }

    private static Entry ToEntry(string path, ScanItem item) => new(path, item.Name, item.Folder, item.Size)
    {
        Allocated = item.Allocated, FileCount = item.Folder ? 0 : 1, Attributes = item.Attributes,
        Accessed = item.Accessed, Created = item.Created, Modified = item.Modified
    };

    private static string Combine(string path, string name, bool remote) =>
        remote ? RemoteSources.Child(path, name) : Path.Combine(path, name);

    public IReadOnlyList<Entry> ListFolders(string path, IReadOnlyCollection<string> allowed, CancellationToken token)
    {
        if (!Allowed(path, allowed)) throw new UnauthorizedAccessException();
        bool remote = RemoteSources.IsVirtual(path);
        if (!remote && !VerifyPath(path)) return [];
        return Read(path, false, remote, token, () => { }).Where(item => item.Folder)
            .Select(item => ToEntry(Combine(path, item.Name, remote), item)).ToArray();
    }

    public static bool VerifyPath(string path)
    {
        try
        {
            for (var directory = new DirectoryInfo(path); directory.Parent is not null; directory = directory.Parent)
            {
                if ((directory.Attributes & FileAttributes.ReparsePoint) != 0 &&
                    directory.LinkTarget is not null)
                    throw new UnauthorizedAccessException("O caminho passa por um ponto de nova análise.");
                if (!directory.Exists) return false;
            }
            return Directory.Exists(path);
        }
        catch (IOException) { return false; }
    }

    public static Origin ReadOrigin(string path, IReadOnlyCollection<string> allowed)
    {
        if (!Allowed(path, allowed) || RemoteSources.IsVirtual(path)) return new(null, null);
        try
        {
            string? parent = Path.GetDirectoryName(path);
            if (parent is null || !VerifyPath(parent) || new FileInfo(path).LinkTarget is not null) return new(null, null);
            return ReadOrigin(path);
        }
        catch (Exception e) when (IsReadError(e)) { return new(null, null); }
    }

    public static Origin ReadOrigin(string path)
    {
        if (RemoteSources.IsVirtual(path)) return new(null, null);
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

    internal static bool IsReadError(Exception e) => e is IOException or UnauthorizedAccessException or SecurityException or Win32Exception;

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
    public List<string> Sources { get; set; } = [];
    public Dictionary<string, string> PortableLabels { get; set; } = [];
    public string Theme { get; set; } = "WherePath";
    public Dictionary<string, string> Colors { get; set; } = [];
    public string Motion { get; set; } = "Sistema";
    public bool Float { get; set; } = true;
    public bool StatusLabels { get; set; } = true;
    public double TextScale { get; set; } = 1;
    public bool Columns { get; set; }
    public string View { get; set; } = "";
    public Metric Metric { get; set; }
    public string Unit { get; set; } = "Automática";
    public int Precision { get; set; } = 1;
    public bool Details { get; set; } = true;
    public bool ShowMetadata { get; set; }
    public bool ShowTreemapFiles { get; set; }
    public bool ShowTreemapLabels { get; set; } = true;
    public bool TreemapDepth { get; set; }
    public bool ShowTreemapFree { get; set; } = true;
    public bool TreemapRelief { get; set; }
    public int TreemapLimit { get; set; } = 30;
    public bool TreemapBottom { get; set; }
    public bool TreemapLegend { get; set; } = true;
    public bool EnableDragDrop { get; set; }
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
