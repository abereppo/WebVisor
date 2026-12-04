using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Threading;
using System.Xml;
using System.Xml.Linq;

namespace WherePath;

public sealed class RemoteSources
{
    private static readonly HttpMethod PropFind = new("PROPFIND");
    private static readonly XNamespace Dav = "DAV:";
    private static readonly HttpClient Anonymous = CreateClient(null);
    private readonly ConcurrentDictionary<string, HttpClient> signedIn = new(StringComparer.Ordinal);
    private static readonly Lazy<Dispatcher> DeviceDispatcher = new(StartDeviceDispatcher);

    public static bool IsVirtual(string path) =>
        Uri.TryCreate(path, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" or "mtp";

    public static string NormalizeWebDav(string text)
    {
        if (!Uri.TryCreate(text.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http")
            || string.IsNullOrEmpty(uri.Host) || uri.UserInfo.Length != 0 ||
            uri.Query.Length != 0 || uri.Fragment.Length != 0)
            throw new ArgumentException("Use um endereço WebDAV HTTP(S) sem credenciais na URL.");
        return uri.GetLeftPart(UriPartial.Path).TrimEnd('/') + "/";
    }

    public static bool Within(string path, string root)
    {
        if (!IsVirtual(path) || !IsVirtual(root)) return false;
        var target = new Uri(path);
        var scope = new Uri(root);
        if (target.UserInfo.Length != 0 || target.Query.Length != 0 || target.Fragment.Length != 0) return false;
        string sourcePath = scope.AbsolutePath.TrimEnd('/');
        return target.Scheme == scope.Scheme && target.IdnHost == scope.IdnHost && target.Port == scope.Port &&
            (target.AbsolutePath.TrimEnd('/').Equals(sourcePath, StringComparison.Ordinal) ||
             target.AbsolutePath.StartsWith(sourcePath + "/", StringComparison.Ordinal));
    }

    public static string Child(string parent, string name) => parent.TrimEnd('/') + "/" + Uri.EscapeDataString(name);

    public static string? Parent(string path)
    {
        var uri = new Uri(path);
        string value = uri.GetLeftPart(UriPartial.Path).TrimEnd('/');
        int slash = value.LastIndexOf('/');
        return slash <= uri.GetLeftPart(UriPartial.Authority).Length
            ? uri.AbsolutePath.TrimEnd('/').Length == 0 ? null : uri.GetLeftPart(UriPartial.Authority) + "/"
            : value[..(slash + 1)];
    }

    public static string Name(string path)
    {
        var uri = new Uri(path);
        string segment = uri.AbsolutePath.TrimEnd('/').Split('/').Last();
        return segment.Length == 0 ? uri.Host : Uri.UnescapeDataString(segment);
    }

    public void SetCredentials(string scope, string username, string password)
    {
        var uri = new Uri(scope);
        if (uri.Scheme != "https") throw new ArgumentException("Para autenticação, escolha um endereço HTTPS.");
        var credential = new NetworkCredential(username, password);
        if (signedIn.TryRemove(scope, out var old)) old.Dispose();
        signedIn[scope] = CreateClient(credential);
    }

    public Task<IReadOnlyList<Volume>> DiscoverDevices() =>
        DeviceDispatcher.Value.InvokeAsync(Devices).Task;

    internal IEnumerable<ScanItem> Read(string path, CancellationToken token)
    {
        foreach (var item in ReadCore(path, token)) yield return item;
    }

    private IReadOnlyList<ScanItem> ReadCore(string path, CancellationToken token)
    {
        if (path.StartsWith("mtp://", StringComparison.OrdinalIgnoreCase))
            return DeviceDispatcher.Value.InvokeAsync(() => ReadPortable(path, token), DispatcherPriority.Normal, token).Task.GetAwaiter().GetResult();
        string scope = signedIn.Keys.Where(key => Within(path, key)).OrderByDescending(key => key.Length).FirstOrDefault() ?? "";
        var client = signedIn.TryGetValue(scope, out var found) ? found : Anonymous;
        var address = new Uri(path.TrimEnd('/') + "/");
        using var request = new HttpRequestMessage(PropFind, address)
        {
            Content = new StringContent(
                """<?xml version="1.0"?><d:propfind xmlns:d="DAV:"><d:prop><d:resourcetype/><d:getcontentlength/><d:getlastmodified/><d:creationdate/></d:prop></d:propfind>""",
                Encoding.UTF8, "application/xml")
        };
        request.Headers.TryAddWithoutValidation("Depth", "1");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        try
        {
            using HttpResponseMessage response = client.Send(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            response.EnsureSuccessStatusCode();
            using Stream body = response.Content.ReadAsStream(timeout.Token);
            // Cancel an outstanding body read as well as the HTTP headers.
            using var cancelBody = timeout.Token.Register(static stream => ((Stream)stream!).Dispose(), body);
            return ParseDav(body, address, timeout.Token);
        }
        catch (Exception e) when (timeout.IsCancellationRequested &&
            e is OperationCanceledException or ObjectDisposedException or IOException or HttpRequestException)
        {
            token.ThrowIfCancellationRequested();
            throw new IOException("O servidor WebDAV não respondeu dentro do prazo.", e);
        }
    }

    internal static IReadOnlyList<ScanItem> ParseDav(Stream body, Uri directory, CancellationToken token)
    {
        using var reader = XmlReader.Create(body, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
            MaxCharactersInDocument = 32L * 1024 * 1024
        });
        try
        {
            XDocument listing = XDocument.Load(reader);
            if (listing.Root?.Name != Dav + "multistatus")
                throw new IOException("A resposta não é uma listagem WebDAV.");
            var result = new List<ScanItem>();
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var row in listing.Root.Elements(Dav + "response"))
            {
                token.ThrowIfCancellationRequested();
                string? href = (string?)row.Element(Dav + "href");
                if (href is null || !Uri.TryCreate(directory, href, out var endpoint) ||
                    !Within(endpoint.AbsoluteUri, directory.AbsoluteUri)) continue;
                string relative = endpoint.AbsolutePath.TrimEnd('/');
                string prefix = directory.AbsolutePath.TrimEnd('/') + "/";
                if (!relative.StartsWith(prefix, StringComparison.Ordinal)) continue;
                string encoded = relative[prefix.Length..];
                if (encoded.Length == 0 || encoded.Contains('/')) continue;
                string name = Uri.UnescapeDataString(encoded);
                if (name is "." or ".." || name.Contains('/') || name.Contains('\\') || !names.Add(name)) continue;
                var successful = row.Elements(Dav + "propstat").Where(p =>
                    ((string?)p.Element(Dav + "status"))?.Split(' ').ElementAtOrDefault(1) == "200")
                    .SelectMany(p => p.Elements(Dav + "prop")).SelectMany(p => p.Elements()).ToArray();
                if (successful.Length == 0) continue;
                XElement? Get(string property) => successful.FirstOrDefault(p => p.Name == Dav + property);
                bool folder = Get("resourcetype")?.Element(Dav + "collection") is not null;
                long.TryParse((string?)Get("getcontentlength"), NumberStyles.None, CultureInfo.InvariantCulture, out long size);
                result.Add(new(name, folder ? FileAttributes.Directory : FileAttributes.Normal, size, null,
                    default, Date((string?)Get("getlastmodified")), Date((string?)Get("creationdate")), false));
            }
            return result;
        }
        catch (XmlException e) { throw new IOException("O servidor retornou XML WebDAV inválido.", e); }
    }

    private static DateTime Date(string? value) => DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture,
        DateTimeStyles.AssumeUniversal, out var result) ? result.UtcDateTime : default;

    private static HttpClient CreateClient(NetworkCredential? credential) => new(new HttpClientHandler
    {
        AllowAutoRedirect = false, UseCookies = false, Credentials = credential
    }) { Timeout = Timeout.InfiniteTimeSpan };

    private static Dispatcher StartDeviceDispatcher()
    {
        var ready = new TaskCompletionSource<Dispatcher>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            ready.SetResult(Dispatcher.CurrentDispatcher);
            Dispatcher.Run();
        }) { IsBackground = true, Name = "WherePath MTP" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return ready.Task.GetAwaiter().GetResult();
    }

    private static dynamic ShellItems()
    {
        Type shellType = Type.GetTypeFromProgID("Shell.Application") ?? throw new IOException("Shell do Windows indisponível.");
        dynamic shell = Activator.CreateInstance(shellType)!;
        return shell.NameSpace(17).Items();
    }

    private static IReadOnlyList<Volume> Devices()
    {
        try
        {
            var result = new List<Volume>();
            foreach (dynamic item in ShellItems())
            {
                if (!IsPortable(item)) continue;
                result.Add(new("mtp://" + DeviceId((string)item.Path) + "/", 0, 0, (string)item.Name));
            }
            return result;
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
        { throw new IOException("Não foi possível consultar os dispositivos do Explorador.", e); }
    }

    private static bool IsPortable(dynamic item)
    {
        if (!(bool)item.IsFolder || (bool)item.IsFileSystem) return false;
        string path = (string)item.Path;
        return path.Contains("usb#", StringComparison.OrdinalIgnoreCase) ||
            path.Contains("WPDBUSENUM", StringComparison.OrdinalIgnoreCase) ||
            path.Contains("WPD#", StringComparison.OrdinalIgnoreCase);
    }

    private static string DeviceId(string path) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path)))[..32].ToLowerInvariant();

    private static IReadOnlyList<ScanItem> ReadPortable(string path, CancellationToken token)
    {
        try
        {
            Uri address = new(path);
            dynamic? folder = null;
            foreach (dynamic item in ShellItems())
            {
                token.ThrowIfCancellationRequested();
                if (!IsPortable(item) || DeviceId((string)item.Path) != address.Host) continue;
                folder = item.GetFolder;
                break;
            }
            foreach (string segment in address.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                if (folder is null) break;
                string target = Uri.UnescapeDataString(segment);
                dynamic? next = null;
                foreach (dynamic item in folder.Items())
                {
                    token.ThrowIfCancellationRequested();
                    if ((bool)item.IsFolder && (string)item.Name == target)
                    {
                        next = item.GetFolder;
                        break;
                    }
                }
                folder = next;
            }
            if (folder is null) throw new IOException("O dispositivo não está conectado ou desbloqueado.");
            var result = new List<ScanItem>();
            foreach (dynamic item in folder.Items())
            {
                token.ThrowIfCancellationRequested();
                bool isDirectory = (bool)item.IsFolder;
                string name = (string)item.Name;
                if (name is "." or ".." || name.Length == 0) continue;
                object? raw = isDirectory ? null : item.ExtendedProperty("System.Size");
                long.TryParse(Convert.ToString(raw, CultureInfo.InvariantCulture), out long size);
                object? modified = item.ExtendedProperty("System.DateModified");
                result.Add(new(name, isDirectory ? FileAttributes.Directory : FileAttributes.Normal,
                    size, null, default, modified is DateTime date ? date.ToUniversalTime() : default, default, false));
            }
            return result;
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
        { throw new IOException("Não foi possível ler o dispositivo MTP.", e); }
    }
}
