using System;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia.Media;
using Avalonia.Threading;
using OpenUtau.App.Services;
using OpenUtau.Core;
using OpenUtau.Core.Util;
using ReactiveUI.SourceGenerators;
using Serilog;
using Velopack;
using Velopack.Exceptions;
using Velopack.Sources;

namespace OpenUtau.App.ViewModels {
    public partial class UpdaterViewModel : ViewModelBase {
        public const string UpdateRepoUrl = "https://github.com/chiakich/OpenUtau-chiaki";
        public const string UpdateReleasesUrl = UpdateRepoUrl + "/releases";
        public const string IssuesUrl = UpdateRepoUrl + "/issues";
        // Optional: a GitHub token raises the API's rate limit for listing releases.
        public const string UpdateTokenEnvVar = "OPENUTAU_CHIAKI_GITHUB_TOKEN";
        public const string VelopackPackId = "OpenUtau.Chiaki";

        public string AppVersion => $"v{Assembly.GetEntryAssembly()?.GetName().Version}";
        public bool IsDarkMode => ThemeManager.IsDarkMode;
        [Reactive] public partial string UpdaterStatus { get; set; }
        [Reactive] public partial string ReleaseNotes { get; set; }
        [Reactive] public partial bool HasReleaseNotes { get; set; }
        [Reactive] public partial bool UpdateAvailable { get; set; }
        [Reactive] public partial FontWeight UpdateButtonFontWeight { get; set; }
        /// <summary>When true, Update button opens GitHub instead of applying a Velopack package.</summary>
        [Reactive] public partial bool OpenGitHubOnUpdate { get; set; }
        public Action? CloseApplication { get; set; }

        UpdateManager? updateManager;
        UpdateInfo? updateInfo;
        bool updateAccepted;

        public UpdaterViewModel() {
            UpdaterStatus = string.Empty;
            ReleaseNotes = string.Empty;
            HasReleaseNotes = false;
            UpdateAvailable = false;
            UpdateButtonFontWeight = FontWeight.Normal;
            OpenGitHubOnUpdate = false;
            _ = InitAsync();
        }

        public static string GetVelopackChannel() {
            string rid = OS.GetUpdaterRid();
            return Preferences.Default.Beta ? $"{rid}-beta" : rid;
        }

        public static bool SupportsAutoUpdate => OS.IsWindows() || OS.IsMacOS();

        public static UpdateManager? TryCreateUpdateManager() {
            if (!SupportsAutoUpdate) {
                return null;
            }
            var token = Environment.GetEnvironmentVariable(UpdateTokenEnvVar);
            IUpdateSource source = new GithubSource(UpdateRepoUrl,
                accessToken: string.IsNullOrWhiteSpace(token) ? null : token,
                prerelease: Preferences.Default.Beta);
            // Betas are prereleases, never the latest release, so the fallback has no feed for them.
            if (!Preferences.Default.Beta) {
                source = new FallbackUpdateSource(source, UpdateRepoUrl);
            }
            var options = new UpdateOptions {
                ExplicitChannel = GetVelopackChannel(),
                AllowVersionDowngrade = true,
            };
            return new UpdateManager(source, options);
        }

        /// <summary>Quiet check for startup prompt. Velopack installs on Windows and macOS only.</summary>
        public static async Task<bool> IsUpdateAvailableQuietlyAsync() {
            try {
                var mgr = TryCreateUpdateManager();
                if (mgr == null || !mgr.IsInstalled) {
                    return false;
                }
                var info = await mgr.CheckForUpdatesAsync();
                if (info?.TargetFullRelease == null) {
                    return false;
                }
                string ver = info.TargetFullRelease.Version.ToString();
                if (ver == Preferences.Default.SkipUpdate) {
                    return false;
                }
                return true;
            } catch (NotInstalledException) {
                return false;
            } catch (Exception e) {
                Log.Warning(e, "Quiet update check failed.");
                return false;
            }
        }

        async Task InitAsync() {
            UpdaterStatus = ThemeManager.GetString("updater.status.checking");
            if (!SupportsAutoUpdate) {
                UpdaterStatus = ThemeManager.GetString("updater.status.manual");
                OpenGitHubOnUpdate = true;
                UpdateAvailable = true;
                UpdateButtonFontWeight = FontWeight.Bold;
                return;
            }

            try {
                updateManager = TryCreateUpdateManager();
                if (updateManager == null) {
                    UpdaterStatus = ThemeManager.GetString("updater.status.unknown");
                    return;
                }
                if (!updateManager.IsInstalled) {
                    UpdaterStatus = ThemeManager.GetString("updater.status.notinstalled");
                    OpenGitHubOnUpdate = true;
                    UpdateAvailable = true;
                    UpdateButtonFontWeight = FontWeight.Bold;
                    return;
                }

                updateInfo = await updateManager.CheckForUpdatesAsync();
                if (updateInfo?.TargetFullRelease == null) {
                    UpdaterStatus = ThemeManager.GetString("updater.status.notavailable");
                    return;
                }

                UpdaterStatus = string.Format(
                    ThemeManager.GetString("updater.status.available"),
                    updateInfo.TargetFullRelease.Version);
                SetReleaseNotes(updateInfo.TargetFullRelease.NotesMarkdown);
                UpdateAvailable = true;
                UpdateButtonFontWeight = FontWeight.Bold;
            } catch (NotInstalledException) {
                UpdaterStatus = ThemeManager.GetString("updater.status.notinstalled");
                OpenGitHubOnUpdate = true;
                UpdateAvailable = true;
                UpdateButtonFontWeight = FontWeight.Bold;
            } catch (Exception e) {
                Log.Error(e, "Failed to check for Velopack updates.");
                UpdaterStatus = ThemeManager.GetString("updater.status.unknown");
            }
        }

        void SetReleaseNotes(string? markdown) {
            string notes = (markdown ?? string.Empty).Trim();
            ReleaseNotes = notes;
            HasReleaseNotes = notes.Length > 0;
        }

        public void OnGithub() {
            try {
                OS.OpenWeb(UpdateReleasesUrl);
            } catch (Exception e) {
                DocManager.Inst.ExecuteCmd(new ErrorMessageNotification(e));
            }
        }

        public async void OnUpdate() {
            if (OpenGitHubOnUpdate || !SupportsAutoUpdate) {
                OnGithub();
                return;
            }
            if (updateManager == null || updateInfo?.TargetFullRelease == null) {
                return;
            }

            UpdateAvailable = false;
            updateAccepted = true;
            try {
                await updateManager.DownloadUpdatesAsync(updateInfo, progress => {
                    Dispatcher.UIThread.Post(() => {
                        UpdaterStatus = $"{progress}%";
                    });
                });
                UpdaterStatus = ThemeManager.GetString("updater.status.installing");
                // ApplyUpdatesAndRestart exits the process; CloseApplication is best-effort cleanup.
                CloseApplication?.Invoke();
                updateManager.ApplyUpdatesAndRestart(updateInfo.TargetFullRelease);
            } catch (Exception e) {
                Log.Error(e, "Velopack update failed.");
                UpdateAvailable = true;
                UpdaterStatus = ThemeManager.GetString("updater.status.unknown");
                DocManager.Inst.ExecuteCmd(new ErrorMessageNotification(e));
            }
        }

        public void OnClosing() {
            if (!updateAccepted && updateInfo?.TargetFullRelease != null) {
                string ver = updateInfo.TargetFullRelease.Version.ToString();
                Log.Information($"Skipping update {ver}");
                Preferences.Default.SkipUpdate = ver;
                Preferences.Save();
            }
        }
    }
}
