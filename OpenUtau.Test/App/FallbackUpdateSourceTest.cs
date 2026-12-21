using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using OpenUtau.App.Services;
using Velopack;
using Velopack.Logging;
using Velopack.Sources;
using Xunit;

namespace OpenUtau.App {
    public class FallbackUpdateSourceTest {
        sealed class FakeSource : IUpdateSource {
            public VelopackAsset[]? Assets;
            public int Downloads;
            public Task<VelopackAssetFeed> GetReleaseFeed(IVelopackLogger logger, string? appId, string channel,
                    Guid? stagingId = null, VelopackAsset? latestLocalRelease = null) {
                if (Assets == null) {
                    throw new HttpRequestException("rate limit exceeded", null, HttpStatusCode.Forbidden);
                }
                return Task.FromResult(new VelopackAssetFeed { Assets = Assets });
            }
            public Task DownloadReleaseEntry(IVelopackLogger logger, VelopackAsset releaseEntry, string localFile,
                    Action<int> progress, CancellationToken cancelToken = default) {
                Downloads++;
                return Task.CompletedTask;
            }
        }

        static VelopackAsset Asset(string version, VelopackAssetType type) => new VelopackAsset {
            PackageId = "OpenUtau.Chiaki", Version = SemanticVersion.Parse(version), Type = type,
            FileName = $"OpenUtau.Chiaki-{version}-osx-arm64-{type.ToString().ToLowerInvariant()}.nupkg",
        };

        [Fact]
        public async Task FallsBackToTheLatestReleaseFeedWhenTheApiFails() {
            var api = new FakeSource();
            var latest = new FakeSource {
                Assets = new[] {
                    Asset("1.3.0", VelopackAssetType.Full), Asset("1.3.0", VelopackAssetType.Delta), Asset("1.2.1", VelopackAssetType.Full),
                },
            };
            var source = new FallbackUpdateSource(api, latest);
            var feed = await source.GetReleaseFeed(NullVelopackLogger.Instance, "OpenUtau.Chiaki", "osx-arm64",
                latestLocalRelease: Asset("1.2.1", VelopackAssetType.Full));
            // 1.2.1 is an asset of an older release, not of the latest one.
            Assert.All(feed.Assets, a => Assert.Equal("1.3.0", a.Version.ToString()));
            Assert.Equal(2, feed.Assets.Length);
            await source.DownloadReleaseEntry(NullVelopackLogger.Instance, feed.Assets[0], "x", _ => { });
            Assert.Equal(1, latest.Downloads);
            Assert.Equal(0, api.Downloads);
        }

        [Theory]
        [InlineData("1.2.1", true)]
        [InlineData("1.2.0", false)]
        [InlineData(null, false)]
        public void KeepsTheDeltaOnlyForItsBaseVersion(string? local, bool keepsDelta) {
            var feed = new VelopackAssetFeed {
                Assets = new[] {
                    Asset("1.3.0", VelopackAssetType.Full), Asset("1.3.0", VelopackAssetType.Delta), Asset("1.2.1", VelopackAssetType.Full),
                },
            };
            var filtered = FallbackUpdateSource.OnlyLatestVersion(feed, local == null ? null : Asset(local, VelopackAssetType.Full));
            Assert.Contains(filtered.Assets, a => a.Type == VelopackAssetType.Full && a.Version.ToString() == "1.3.0");
            Assert.Equal(keepsDelta, filtered.Assets.Any(a => a.Type == VelopackAssetType.Delta));
        }

        [Fact]
        public async Task UsesTheApiWhenItAnswers() {
            var api = new FakeSource { Assets = new[] { Asset("1.2.1", VelopackAssetType.Full), Asset("1.3.0", VelopackAssetType.Full) } };
            var latest = new FakeSource { Assets = new VelopackAsset[0] };
            var source = new FallbackUpdateSource(api, latest);
            var feed = await source.GetReleaseFeed(NullVelopackLogger.Instance, "OpenUtau.Chiaki", "osx-arm64");
            Assert.Equal(2, feed.Assets.Length);
            await source.DownloadReleaseEntry(NullVelopackLogger.Instance, feed.Assets[0], "x", _ => { });
            Assert.Equal(1, api.Downloads);
            Assert.Equal(0, latest.Downloads);
        }
    }
}
