using System;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;
using Serilog;

namespace OpenUtau.App {
    /// <summary>
    /// Registers .ustx with OpenUtau Chiaki under HKCU (Velopack Setup / Portable).
    /// ProgId + Default Programs capability + Open With; claims the default only when unset
    /// or already ours so we do not fight another editor the user chose.
    /// </summary>
    [SupportedOSPlatform("windows")]
    static class WindowsUstxAssociation {
        const string Extension = ".ustx";
        /// <summary>ProgId must stay under 39 characters.</summary>
        const string ProgId = "OpenUtau.Chiaki.ustx";
        const string AppUniqueName = "OpenUtau-Chiaki";
        const string CapabilityPath = @"Software\OpenUtau-Chiaki\Capabilities";
        const string FriendlyTypeName = "OpenUtau Chiaki Project";
        const string ApplicationName = "OpenUtau Chiaki";
        const string ApplicationDescription = "OpenUtau Chiaki, a fork of OpenUtau Lunai with the CHiAKi voicebank";

        /// <summary>Install or refresh associations so Explorer shows the app icon and Open With.</summary>
        public static void Install() {
            if (!OperatingSystem.IsWindows()) {
                return;
            }
            try {
                if (!TryGetExePath(out var exePath)) {
                    return;
                }
                string icon = $"\"{exePath}\",0";
                string openCmd = $"\"{exePath}\" \"%1\"";

                using (var classes = Registry.CurrentUser.CreateSubKey(@"Software\Classes")) {
                    if (classes == null) {
                        return;
                    }

                    using (var prog = classes.CreateSubKey(ProgId)) {
                        prog.SetValue(null, FriendlyTypeName);
                        using (var iconKey = prog.CreateSubKey("DefaultIcon")) {
                            iconKey.SetValue(null, icon);
                        }
                        using (var cmd = prog.CreateSubKey(@"Shell\Open\Command")) {
                            cmd.SetValue(null, openCmd);
                        }
                    }

                    using (var ext = classes.CreateSubKey(Extension)) {
                        using (var openWith = ext.CreateSubKey("OpenWithProgids")) {
                            openWith.SetValue(ProgId, string.Empty);
                        }
                        // Claim default only when free or already pointing at us — never steal.
                        var current = ext.GetValue(null) as string;
                        if (string.IsNullOrWhiteSpace(current) || string.Equals(current, ProgId, StringComparison.OrdinalIgnoreCase)) {
                            ext.SetValue(null, ProgId);
                        }
                    }
                }

                using (var capability = Registry.CurrentUser.CreateSubKey(CapabilityPath)) {
                    capability.SetValue("ApplicationName", ApplicationName);
                    capability.SetValue("ApplicationDescription", ApplicationDescription);
                    capability.SetValue("ApplicationIcon", icon);
                    using (var fileAssoc = capability.CreateSubKey("FileAssociations")) {
                        fileAssoc.SetValue(Extension, ProgId);
                    }
                }

                using (var registered = Registry.CurrentUser.CreateSubKey(@"Software\RegisteredApplications")) {
                    registered.SetValue(AppUniqueName, CapabilityPath);
                }

                NotifyShellAssocChanged();
                Log.Information("Registered {Extension} file association → {Exe}", Extension, exePath);
            } catch (Exception e) {
                Log.Warning(e, "Failed to register {Extension} file association", Extension);
            }
        }

        /// <summary>Remove association keys on uninstall.</summary>
        public static void Uninstall() {
            if (!OperatingSystem.IsWindows()) {
                return;
            }
            try {
                using (var classes = Registry.CurrentUser.OpenSubKey(@"Software\Classes", writable: true)) {
                    if (classes != null) {
                        using (var ext = classes.OpenSubKey(Extension, writable: true)) {
                            if (ext != null) {
                                if (string.Equals(ext.GetValue(null) as string, ProgId, StringComparison.OrdinalIgnoreCase)) {
                                    ext.SetValue(null, string.Empty);
                                }
                                using (var openWith = ext.OpenSubKey("OpenWithProgids", writable: true)) {
                                    openWith?.DeleteValue(ProgId, throwOnMissingValue: false);
                                }
                            }
                        }
                        try {
                            classes.DeleteSubKeyTree(ProgId, throwOnMissingSubKey: false);
                        } catch (ArgumentException) {
                            // Missing key — fine.
                        }
                    }
                }

                using (var registered = Registry.CurrentUser.OpenSubKey(@"Software\RegisteredApplications", writable: true)) {
                    registered?.DeleteValue(AppUniqueName, throwOnMissingValue: false);
                }

                try {
                    Registry.CurrentUser.DeleteSubKeyTree(CapabilityPath, throwOnMissingSubKey: false);
                    // Parent "Software\OpenUtau-Chiaki" if empty
                    using (var app = Registry.CurrentUser.OpenSubKey(@"Software\OpenUtau-Chiaki", writable: true)) {
                        if (app != null && app.GetSubKeyNames().Length == 0 && app.GetValueNames().Length == 0) {
                            Registry.CurrentUser.DeleteSubKey(@"Software\OpenUtau-Chiaki", throwOnMissingSubKey: false);
                        }
                    }
                } catch (ArgumentException) {
                    // Missing tree — fine.
                }

                NotifyShellAssocChanged();
                Log.Information("Unregistered {Extension} file association", Extension);
            } catch (Exception e) {
                Log.Warning(e, "Failed to unregister {Extension} file association", Extension);
            }
        }

        static bool TryGetExePath([NotNullWhen(true)] out string? exePath) {
            exePath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exePath)) {
                exePath = null;
                return false;
            }
            // `dotnet run` → skip; only bind a real app host.
            if (!exePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                || Path.GetFileNameWithoutExtension(exePath).Equals("dotnet", StringComparison.OrdinalIgnoreCase)) {
                exePath = null;
                return false;
            }
            // Prefer OpenUtau-Chiaki.exe next to the process when Update.exe / stubs appear.
            string dir = Path.GetDirectoryName(exePath) ?? string.Empty;
            string main = Path.Combine(dir, "OpenUtau-Chiaki.exe");
            if (File.Exists(main)) {
                exePath = main;
            }
            return true;
        }

        static void NotifyShellAssocChanged() {
            SHChangeNotify(SHCNE_ASSOCCHANGED, SHCNF_IDLIST, IntPtr.Zero, IntPtr.Zero);
        }

        const uint SHCNE_ASSOCCHANGED = 0x08000000;
        const uint SHCNF_IDLIST = 0x0000;

        [DllImport("Shell32.dll")]
        static extern void SHChangeNotify(uint wEventId, uint uFlags, IntPtr dwItem1, IntPtr dwItem2);
    }
}
