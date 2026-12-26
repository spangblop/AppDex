using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.IO.MemoryMappedFiles;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace GameShelf
{
    internal sealed class AppUpdate
    {
        internal Version Version;
        internal Uri Download;
        internal string ReleaseNotes;
        internal string ZipHash;
        internal long ZipSize;
    }

    internal sealed class UpdateCheckReport
    {
        internal Version NewestPublished;
        internal AppUpdate NewestInstallable;
    }

    internal sealed class AppRelease
    {
        internal string Tag;
        internal Version Version;
        internal AppUpdate Package;
        internal bool IsPreview => Tag.EndsWith("-preview", StringComparison.Ordinal);
        internal bool HasDeveloperSettings => Version != null && Version >= new Version(0, 6, 4);
        internal bool HasInAppUpdates => Version != null && Version >= new Version(0, 5, 9) && !IsPreview;
    }

    internal static class AppUpdates
    {
        private const string Repository = "spangblop/AppDex";
        private static readonly HttpClient ReleaseFeedClient = Client();
        private const int MaximumZip = 25 * 1024 * 1024, MaximumExecutable = 64 * 1024 * 1024;
        private static readonly Regex TagPattern = new Regex(@"\Av(?<version>[0-9]+\.[0-9]+\.[0-9]+)(?<channel>-beta|-preview)?\z");
        internal static Version CurrentVersion => typeof(AppUpdates).Assembly.GetName().Version;
        internal static Version BuildVersion => ToBuildVersion(CurrentVersion);
        internal static Version ToBuildVersion(Version version) => new Version(version.Major, version.Minor, version.Build);
        internal static string CurrentLabel => typeof(AppUpdates).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? CurrentVersion.ToString(3);

        [DataContract]
        private sealed class Release
        {
            [DataMember(Name = "tag_name")] public string Tag { get; set; }
            [DataMember(Name = "body")] public string Body { get; set; }
            [DataMember(Name = "draft")] public bool Draft { get; set; }
            [DataMember(Name = "assets")] public Asset[] Assets { get; set; }
        }

        [DataContract]
        private sealed class Asset
        {
            [DataMember(Name = "name")] public string Name { get; set; }
            [DataMember(Name = "state")] public string State { get; set; }
            [DataMember(Name = "size")] public long Size { get; set; }
            [DataMember(Name = "digest")] public string Digest { get; set; }
            [DataMember(Name = "browser_download_url")] public string Url { get; set; }
        }

        internal sealed class Poller
        {
            private static readonly TimeSpan RefreshInterval = TimeSpan.FromMinutes(3);
            private static readonly TimeSpan SignalFollowUpInterval = TimeSpan.FromSeconds(10);
            private const int SignalFollowUpChecks = 5;
            private readonly HttpClient client;
            private readonly MemoryMappedViewAccessor tray;
            private EntityTagHeaderValue signalTag;
            private DateTimeOffset signalRetryAt, metadataRetryAt, metadataRefreshAt;
            private int remainingFollowUpChecks;
            private AppUpdate available;

            internal Poller(HttpClient client = null, MemoryMappedViewAccessor tray = null)
            { this.client = client ?? ReleaseFeedClient; this.tray = tray; }

            internal async Task<AppUpdate> Check(CancellationToken token)
            {
                if (DateTimeOffset.UtcNow >= signalRetryAt)
                {
                    try
                    {
                        using (var request = new HttpRequestMessage(HttpMethod.Get, "https://github.com/" + Repository + "/releases.atom"))
                        {
                            request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true };
                            if (signalTag != null) request.Headers.IfNoneMatch.Add(signalTag);
                            PollingDiagnostics.Record(tray == null ? PollSource.ReleaseSignal : PollSource.TrayReleaseSignal, tray);
                            using (var response = await client.SendAsync(request, token).ConfigureAwait(false))
                            {
                                if (response.StatusCode != HttpStatusCode.NotModified)
                                {
                                    EnsureFeedSuccess(response);
                                    var tag = response.Headers.ETag;
                                    if (tag != null && !tag.Equals(signalTag))
                                    {
                                        metadataRefreshAt = DateTimeOffset.MinValue;
                                        if (signalTag != null) remainingFollowUpChecks = SignalFollowUpChecks;
                                    }
                                    signalTag = tag;
                                }
                            }
                        }
                    }
                    catch (Exception error) when (IsFeedFailure(error))
                    {
                        token.ThrowIfCancellationRequested();
                        signalRetryAt = RetryAt(error);
                    }
                }

                var now = DateTimeOffset.UtcNow;
                if (now < metadataRefreshAt || now < metadataRetryAt) return available;
                try
                {
                    Version previousVersion = available?.Version;
                    using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
                    {
                        timeout.CancelAfter(TimeSpan.FromSeconds(25));
                        available = await CheckReleasePages(client, BuildVersion, timeout.Token, tray: tray).ConfigureAwait(false);
                    }
                    // The release signal can change before GitHub's cached API response does.
                    // Check again on the next poll for up to five polls unless a newer update is found.
                    if (available != null && (previousVersion == null || available.Version > previousVersion))
                        remainingFollowUpChecks = 0;
                    if (remainingFollowUpChecks > 0)
                    {
                        remainingFollowUpChecks--;
                        metadataRefreshAt = DateTimeOffset.UtcNow + SignalFollowUpInterval;
                    }
                    else metadataRefreshAt = DateTimeOffset.UtcNow + RefreshInterval;
                }
                catch (Exception error) when (IsFeedFailure(error))
                {
                    token.ThrowIfCancellationRequested();
                    metadataRetryAt = RetryAt(error);
                }
                return available;
            }

            private static bool IsFeedFailure(Exception error) =>
                error is HttpRequestException || error is OperationCanceledException || error is IOException || error is SerializationException;

            private static DateTimeOffset RetryAt(Exception error)
            {
                var minimum = DateTimeOffset.UtcNow.AddMinutes(1);
                return error is FeedThrottled throttled && throttled.RetryAt > minimum ? throttled.RetryAt : minimum;
            }
        }

        private sealed class FeedThrottled : HttpRequestException
        {
            internal readonly DateTimeOffset RetryAt;
            internal FeedThrottled(DateTimeOffset retryAt) : base("GitHub is limiting update checks.") { RetryAt = retryAt; }
        }

        private static void EnsureFeedSuccess(HttpResponseMessage response)
        {
            if (response.StatusCode == HttpStatusCode.Forbidden || (int)response.StatusCode == 429)
            {
                var retry = response.Headers.RetryAfter;
                var now = DateTimeOffset.UtcNow;
                var next = retry?.Date ?? now + (retry?.Delta ?? TimeSpan.FromMinutes(1));
                if (response.Headers.TryGetValues("X-RateLimit-Remaining", out var remaining) && remaining.Contains("0") &&
                    response.Headers.TryGetValues("X-RateLimit-Reset", out var reset) && long.TryParse(reset.FirstOrDefault(), out long seconds) &&
                    seconds >= 0 && seconds <= DateTimeOffset.MaxValue.ToUnixTimeSeconds())
                {
                    var resetTime = DateTimeOffset.FromUnixTimeSeconds(seconds);
                    if (resetTime > next) next = resetTime;
                }
                throw new FeedThrottled(next);
            }
            response.EnsureSuccessStatusCode();
        }

        internal static async Task<AppUpdate> Check(CancellationToken token)
        {
            return await CheckFeed(CurrentVersion, token).ConfigureAwait(false);
        }

        internal static async Task<UpdateCheckReport> CheckForDiagnostics(CancellationToken token)
        {
            var report = new UpdateCheckReport();
            report.NewestInstallable = await CheckFeed(new Version(0, 0, 0), token, report).ConfigureAwait(false);
            return report;
        }

        private static Task<AppUpdate> CheckFeed(Version current, CancellationToken token, UpdateCheckReport report = null) =>
            CheckReleasePages(ReleaseFeedClient, current, token, report);

        internal static async Task<AppRelease[]> GetHistory(CancellationToken token)
        {
            var releases = new List<AppRelease>();
            await ReadReleasePages(ReleaseFeedClient, stream => releases.AddRange(ReadReleases(stream)), token).ConfigureAwait(false);
            return releases.OrderByDescending(release => release.Version).ThenBy(release => release.Tag, StringComparer.Ordinal).ToArray();
        }

        private static async Task<AppUpdate> CheckReleasePages(HttpClient client, Version current, CancellationToken token,
            UpdateCheckReport report = null, MemoryMappedViewAccessor tray = null)
        {
            AppUpdate latest = null;
            await ReadReleasePages(client, stream => latest = Latest(stream, latest?.Version ?? current, report) ?? latest, token, tray)
                .ConfigureAwait(false);
            return latest;
        }

        private static async Task ReadReleasePages(HttpClient client, Action<Stream> read, CancellationToken token, MemoryMappedViewAccessor tray = null)
        {
            const string feedUrl = "https://api.github.com/repos/" + Repository + "/releases?per_page=30&page=";
            for (int page = 1; ; page++)
            {
                using (var request = new HttpRequestMessage(HttpMethod.Get, feedUrl + page.ToString(CultureInfo.InvariantCulture)))
                {
                    request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true };
                    PollingDiagnostics.Record(tray == null ? PollSource.ReleaseMetadata : PollSource.TrayReleaseMetadata, tray);
                    using (var response = await client.SendAsync(request, token).ConfigureAwait(false))
                    {
                        EnsureFeedSuccess(response);
                        using (var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                            read(stream);

                        // Use GitHub's pagination signal while keeping requests pinned to the release endpoint.
                        if (!response.Headers.TryGetValues("Link", out var links) ||
                            !links.Any(link => Regex.IsMatch(link, @">\s*;\s*rel=""next""")))
                            return;
                    }
                }
            }
        }

        internal static AppUpdate Latest(Stream stream, Version current, UpdateCheckReport report = null)
        {
            var installed = ToBuildVersion(current);
            AppUpdate latest = null;
            foreach (var release in ReadReleases(stream))
            {
                var version = release.Version;
                if (version == null) continue;
                if (report != null && (report.NewestPublished == null || report.NewestPublished < version))
                    report.NewestPublished = version;
                if (release.Package != null && version > installed && (latest == null || version > latest.Version))
                    latest = release.Package;
            }
            return latest;
        }

        private static IEnumerable<AppRelease> ReadReleases(Stream stream)
        {
            var feed = (Release[])new DataContractJsonSerializer(typeof(Release[])).ReadObject(stream);
            if (feed == null) throw new InvalidDataException("GitHub returned an empty release feed.");
            foreach (var release in feed.Where(item => item != null && !item.Draft))
            {
                if (string.IsNullOrWhiteSpace(release.Tag)) continue;
                var entry = new AppRelease { Tag = release.Tag };
                var match = TagPattern.Match(release.Tag);
                if (!match.Success || !Version.TryParse(match.Groups["version"].Value, out Version version))
                {
                    yield return entry;
                    continue;
                }
                entry.Version = version;
                string channel = match.Groups["channel"].Value;
                string prefix = channel == "-beta" ? "Beta-" : channel == "-preview" ? "Preview-" : "";
                string name = "AppDex-" + prefix + version.ToString(3) + "-Windows.zip";
                string url = "https://github.com/" + Repository + "/releases/download/" + release.Tag + "/" + name;
                var asset = (release.Assets ?? Array.Empty<Asset>()).FirstOrDefault(item => item != null && item.Name == name &&
                    item.Url == url && item.State == "uploaded" && item.Size > 0 && item.Size <= MaximumZip &&
                    (item.Digest ?? "").StartsWith("sha256:", StringComparison.Ordinal) && ValidHash(item.Digest.Substring(7)));
                if (asset != null) entry.Package = new AppUpdate { Version = version, Download = new Uri(url),
                    ReleaseNotes = release.Body?.Trim(), ZipSize = asset.Size, ZipHash = asset.Digest.Substring(7) };
                yield return entry;
            }
        }

        private static HttpClient Client()
        {
            var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) {
                Timeout = TimeSpan.FromSeconds(20), MaxResponseContentBufferSize = 2 * 1024 * 1024 };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("AppDex/" + CurrentVersion.ToString(3));
            return client;
        }

        internal static async Task Download(AppUpdate update, string archive, CancellationToken token)
        {
            using (var client = Client())
            {
                Uri url = update.Download;
                for (int attempt = 0; attempt < 4; attempt++)
                {
                    using (var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false))
                    {
                        int code = (int)response.StatusCode;
                        if (code >= 300 && code < 400 && response.Headers.Location != null)
                        {
                            url = new Uri(url, response.Headers.Location);
                            if (url.Scheme != Uri.UriSchemeHttps || !url.IsDefaultPort || url.UserInfo.Length != 0 ||
                                (url.Host != "github.com" && url.Host != "release-assets.githubusercontent.com" &&
                                 url.Host != "objects.githubusercontent.com" && url.Host != "github-releases.githubusercontent.com"))
                                throw new InvalidDataException("GitHub redirected the update to an unexpected address.");
                            continue;
                        }
                        response.EnsureSuccessStatusCode();
                        using (var source = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                        using (var target = new FileStream(archive, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
                        {
                            var buffer = new byte[81920];
                            long size = 0;
                            int read;
                            while ((read = await source.ReadAsync(buffer, 0, buffer.Length, token).ConfigureAwait(false)) != 0)
                            {
                                size += read;
                                if (size > update.ZipSize) throw new InvalidDataException("The update download is larger than expected.");
                                await target.WriteAsync(buffer, 0, read, token).ConfigureAwait(false);
                            }
                            if (size != update.ZipSize) throw new InvalidDataException("The update download is incomplete.");
                        }
                        return;
                    }
                }
                throw new InvalidDataException("GitHub redirected the update too many times.");
            }
        }

        internal static string Unpack(AppUpdate update, string archive, string executable)
        {
            using (var package = File.OpenRead(archive))
            {
                if (package.Length != update.ZipSize || !string.Equals(Hash(package), update.ZipHash, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("The update download did not match GitHub's checksum.");
                package.Position = 0;
                using (var zip = new ZipArchive(package, ZipArchiveMode.Read))
                {
                    var entry = zip.Entries.Count == 1 ? zip.Entries[0] : null;
                    if (entry == null || entry.FullName != "AppDex.exe" || entry.Length <= 0 || entry.Length > MaximumExecutable)
                        throw new InvalidDataException("The update ZIP does not contain the expected AppDex executable.");
                    using (var source = entry.Open())
                    using (var target = new FileStream(executable, FileMode.CreateNew, FileAccess.Write))
                    {
                        var buffer = new byte[81920];
                        long size = 0;
                        int read;
                        while ((read = source.Read(buffer, 0, buffer.Length)) != 0)
                        {
                            size += read;
                            if (size > entry.Length) throw new InvalidDataException("The update executable is larger than expected.");
                            target.Write(buffer, 0, read);
                        }
                        if (size != entry.Length) throw new InvalidDataException("The update executable is incomplete.");
                        target.Flush(true);
                    }
                }
            }
            var version = ExecutableVersion(executable);
            if (version.Major != update.Version.Major || version.Minor != update.Version.Minor || version.Build != update.Version.Build)
                throw new InvalidDataException("The update executable has the wrong version.");
            return FileHash(executable);
        }

        internal static Version ExecutableVersion(string executable)
        {
            var identity = AssemblyName.GetAssemblyName(executable);
            if (identity.Name != "AppDex") throw new InvalidDataException("The update is not an AppDex executable.");
            return identity.Version;
        }

        internal static string FileHash(string path)
        {
            using (var stream = File.OpenRead(path)) return Hash(stream);
        }

        private static string Hash(Stream stream)
        {
            using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
        }

        internal static bool ValidHash(string value) => value != null && Regex.IsMatch(value, @"\A[0-9a-fA-F]{64}\z");
    }
}
