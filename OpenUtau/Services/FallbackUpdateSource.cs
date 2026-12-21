using System;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Serilog;
using Velopack;
using Velopack.Logging;
using Velopack.Sources;

namespace OpenUtau.App.Services {
    // GitHub's API allows 60 unauthenticated requests an hour per IP, which a shared network can use up.
    // When listing releases through it fails, read the feed the latest release carries as an asset:
    // release downloads are not rate limited.
    public sealed class FallbackUpdateSource : IUpdateSource {
        readonly IUpdateSource primary;
        readonly IUpdateSource latestAssets;
        bool usingFallback;

        public FallbackUpdateSource(IUpdateSource primary, string repoUrl)
            : this(primary, new SimpleWebSource(repoUrl.TrimEnd('/') + "/releases/latest/download/")) {
        }

        public FallbackUpdateSource(IUpdateSource primary, IUpdateSource latestAssets) {
            this.primary = primary;
            this.latestAssets = latestAssets;
        }

        public async Task<VelopackAssetFeed> GetReleaseFeed(IVelopackLogger logger, string? appId, string channel,
                Guid? stagingId = null, VelopackAsset? latestLocalRelease = null) {
            try {
                var feed = await primary.GetReleaseFeed(logger, appId, channel, stagingId, latestLocalRelease);
                usingFallback = false;
                return feed;
            } catch (Exception e) when (e is HttpRequestException || e is TaskCanceledException) {
                // TaskCanceledException here is a timeout: nothing passes a cancellation token.
                Log.Warning(e, "Listing releases through the GitHub API failed; reading the latest release's feed instead.");
                var feed = await latestAssets.GetReleaseFeed(logger, appId, channel, stagingId, latestLocalRelease);
                usingFallback = true;
                return OnlyLatestVersion(feed, latestLocalRelease);
            }
        }

        // The feed also lists packages of older releases, which are not assets of the latest one. Without
        // them there is no delta chain, so the latest delta is kept only for the version it was built from.
        public static VelopackAssetFeed OnlyLatestVersion(VelopackAssetFeed feed, VelopackAsset? latestLocalRelease) {
            if (feed.Assets.Length == 0) {
                return feed;
            }
            var latest = feed.Assets.Max(a => a.Version);
            var deltaBase = feed.Assets.Where(a => a.Type == VelopackAssetType.Full && a.Version < latest)
                .Select(a => a.Version).DefaultIfEmpty().Max();
            bool deltaFits = deltaBase != null && latestLocalRelease?.Version == deltaBase;
            return new VelopackAssetFeed {
                Assets = feed.Assets.Where(a => a.Version == latest && (a.Type != VelopackAssetType.Delta || deltaFits)).ToArray(),
            };
        }

        public Task DownloadReleaseEntry(IVelopackLogger logger, VelopackAsset releaseEntry, string localFile,
                Action<int> progress, CancellationToken cancelToken = default) {
            return (usingFallback ? latestAssets : primary).DownloadReleaseEntry(logger, releaseEntry, localFile, progress, cancelToken);
        }
    }
}
