using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Experimental.Rendering;

namespace ProjectIcon.Editor
{
#if UNITY_6000_5_OR_NEWER
    // Icon timers and cached state belong to the Editor session and must survive Play mode.
    [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup]
#endif
    internal static partial class EditorIconApplier
    {
        const string CacheDirectory = "Library/com.martincalander.projecticon";
        const double StartupForceReapplyDurationSeconds = 120d;
        const double StartupForceReapplyIntervalSeconds = 2d;
        const double FocusForceReapplyDurationSeconds = 6d;
        const double FocusForceReapplyIntervalSeconds = 0.25d;
        const double MaintenanceForceReapplyIntervalSeconds = 30d;

        static readonly BuildTargetGroup[] s_buildTargetGroups =
            ((BuildTargetGroup[])Enum.GetValues(typeof(BuildTargetGroup))).Distinct()
                .Where(IsQueryableBuildTargetGroup).ToArray();

        static bool IsQueryableBuildTargetGroup(BuildTargetGroup group)
        {
#if UNITY_6000_0_OR_NEWER
            // Unity's icon API first maps the group to a NamedBuildTarget. Reject obsolete
            // enum values once instead of throwing on every fallback scan.
            try
            {
                UnityEditor.Build.NamedBuildTarget.FromBuildTargetGroup(group);
                return true;
            }
            catch (ArgumentException)
            {
                return false;
            }
#else
            return true;
#endif
        }

        static double s_lastApplyTime = -MaintenanceForceReapplyIntervalSeconds;
        static double s_forceReapplyUntilTime;
        static double s_fastReapplyUntilTime;
        static bool s_applyRequested;
        static bool s_autoApplyWasEnabled;
        static Texture2D s_readableIconSource;
        static uint s_readableIconUpdateCount;
        static Hash128 s_readableIconContentsHash;
        static string s_readableIconPath;
        static DateTime s_readableIconWriteTime;
        static long s_readableIconLength;
#if UNITY_EDITOR_OSX && !UNITY_2022_3_OR_NEWER
        static bool s_editorHadFocus = UnityEditorInternal.InternalEditorUtility.isApplicationActive;
#endif

#if UNITY_6000_5_OR_NEWER
        [Unity.Scripting.LifecycleManagement.OnCodeInitializing]
#else
        [InitializeOnLoadMethod]
#endif
        internal static void Initialize()
        {
            Cleanup();
#if !UNITY_6000_5_OR_NEWER
            AssemblyReloadEvents.beforeAssemblyReload += Cleanup;
#endif
#if UNITY_EDITOR_OSX
            s_autoApplyWasEnabled = AutoApplyEnabled;
            s_applyRequested = s_autoApplyWasEnabled;
            if (s_autoApplyWasEnabled)
                StartForceReapplyWindow();

            EditorApplication.delayCall += ResetIconIfAutoApplyDisabled;
            EditorApplication.projectChanged += OnProjectChanged;
#if UNITY_2022_3_OR_NEWER
            EditorApplication.focusChanged += OnEditorFocusChanged;
#endif
            EditorApplication.update += ReapplyAfterDelay;
#endif
        }

#if UNITY_6000_5_OR_NEWER
        [Unity.Scripting.LifecycleManagement.OnCodeUnloading]
#endif
        internal static void Cleanup()
        {
#if !UNITY_6000_5_OR_NEWER
            AssemblyReloadEvents.beforeAssemblyReload -= Cleanup;
#endif
#if UNITY_EDITOR_OSX
            EditorApplication.delayCall -= ResetIconIfAutoApplyDisabled;
            EditorApplication.projectChanged -= OnProjectChanged;
#if UNITY_2022_3_OR_NEWER
            EditorApplication.focusChanged -= OnEditorFocusChanged;
#endif
            EditorApplication.update -= ReapplyAfterDelay;
            ResetOwnedIcon();
#endif
            s_applyRequested = false;
            s_readableIconSource = null;
        }

        static void OnProjectChanged()
        {
            // Any asset change can reassign the Player icon. Reapply once on the next update;
            // the PNG cache already detects changed textures and copies.
            s_applyRequested = AutoApplyEnabled;
        }

        static void ResetIconIfAutoApplyDisabled()
        {
            // Only reset an icon this package applied earlier in the Editor session.
            if (AutoApplyEnabled || !EditorIconNative.AppliedThisSession)
                return;

            ResetOwnedIcon();
        }

        static void ResetOwnedIcon()
        {
            if (EditorIconNative.AppliedThisSession)
                EditorIconNative.TryResetApplicationIcon(out _);
        }

        static void OnEditorFocusChanged(bool hasFocus)
        {
            if (!AutoApplyEnabled)
                return;

            // Losing focus gets one apply. The native observers already reassert on resign.
            if (hasFocus)
                StartFastReapplyWindow();
            TryApplyPlayerIcon(out _);
        }

        static void StartForceReapplyWindow()
        {
            s_forceReapplyUntilTime = Math.Max(
                s_forceReapplyUntilTime,
                EditorApplication.timeSinceStartup + StartupForceReapplyDurationSeconds);
        }

        static void StartFastReapplyWindow()
        {
            s_fastReapplyUntilTime = Math.Max(
                s_fastReapplyUntilTime,
                EditorApplication.timeSinceStartup + FocusForceReapplyDurationSeconds);
        }

        static void ReapplyAfterDelay()
        {
#if UNITY_EDITOR_OSX && !UNITY_2022_3_OR_NEWER
            // Older Editors keep focusChanged internal, so detect transitions during the existing update.
            bool editorHasFocus = UnityEditorInternal.InternalEditorUtility.isApplicationActive;
            if (editorHasFocus != s_editorHadFocus)
            {
                s_editorHadFocus = editorHasFocus;
                OnEditorFocusChanged(editorHasFocus);
            }
#endif

            bool autoApplyEnabled = AutoApplyEnabled;
            if (!autoApplyEnabled)
            {
                if (s_autoApplyWasEnabled)
                    ResetOwnedIcon();

                s_autoApplyWasEnabled = false;
                s_applyRequested = false;
                return;
            }

            if (!s_autoApplyWasEnabled)
            {
                s_autoApplyWasEnabled = true;
                s_applyRequested = true;
                StartForceReapplyWindow();
            }

            if (!s_applyRequested && !IsReapplyDue(EditorApplication.timeSinceStartup))
                return;

            TryApplyPlayerIcon(out _);
        }

        static bool IsReapplyDue(double now)
        {
            if (now <= s_fastReapplyUntilTime)
                return now - s_lastApplyTime >= GetRetryInterval(
                    s_fastReapplyUntilTime, FocusForceReapplyDurationSeconds, FocusForceReapplyIntervalSeconds);

            if (now <= s_forceReapplyUntilTime)
                return now - s_lastApplyTime >= GetRetryInterval(
                    s_forceReapplyUntilTime, StartupForceReapplyDurationSeconds, StartupForceReapplyIntervalSeconds);

            // Maintenance waits while in Play Mode. The first update after leaving it finds the interval overdue.
            return now - s_lastApplyTime >= MaintenanceForceReapplyIntervalSeconds && !EditorApplication.isPlaying;
        }

        static double GetRetryInterval(double windowEndTime, double windowDuration, double minimumInterval)
        {
            // Wait as long as the window had been running at the last apply, so retries thin out over the window.
            double elapsedAtLastApply = s_lastApplyTime - (windowEndTime - windowDuration);
            return Math.Min(Math.Max(elapsedAtLastApply, minimumInterval), MaintenanceForceReapplyIntervalSeconds);
        }

        internal static bool AutoApplyEnabled
        {
            get => EditorIconPreferences.AutoApplyPlayerIcon;
            set => EditorIconPreferences.AutoApplyPlayerIcon = value;
        }

        internal static EditorIconMode ApplicationIconMode
        {
            get => EditorIconPreferences.ApplicationIconMode;
            set
            {
                EditorIconMode previousMode = EditorIconPreferences.ApplicationIconMode;
                EditorIconPreferences.ApplicationIconMode = value;
                EditorIconMode currentMode = EditorIconPreferences.ApplicationIconMode;
                if (currentMode == previousMode)
                    return;

#if UNITY_EDITOR_OSX
                if (AutoApplyEnabled)
                {
                    StartFastReapplyWindow();
                    TryApplyPlayerIcon(out _);
                }
#endif
            }
        }

        static bool TryApplyPlayerIcon(out string error)
        {
            s_lastApplyTime = EditorApplication.timeSinceStartup;
            s_applyRequested = false;

            Texture2D icon = GetCurrentPlayerIcon();
            return TryApplyPlayerIcon(icon, out error);
        }

        internal static bool TryApplyPlayerIcon(Texture2D icon, out string error)
        {
            if (icon == null)
            {
                ResetOwnedIcon();
                error = "No Player icon is assigned for this project.";
                return false;
            }

            return TryApplyIcon(icon, ApplicationIconMode, out error);
        }

        internal static bool TryApplyIcon(Texture2D icon, EditorIconMode mode, out string error)
        {
            if (icon == null)
            {
                error = "No Player icon is assigned for this project.";
                return false;
            }

#if !UNITY_EDITOR_OSX
            error = EditorIconNative.PlatformSupportMessage;
            return false;
#else
            if (mode != EditorIconMode.Badge && mode != EditorIconMode.IconReplacement)
            {
                error = "The icon appearance is not supported.";
                return false;
            }

            if (!TryGetIconImagePath(icon, out string iconPath, out bool isSourceFile, out error))
                return false;

            if (EditorIconNative.TrySetApplicationIcon(iconPath, mode, out error, out bool imageRejected))
                return true;

            // Unity can import textures whose source files AppKit cannot decode, such as .asset files.
            // Missing native libraries cannot recover by converting the texture.
            if (!isSourceFile || !imageRejected || !TryWriteReadableIconCopy(icon, out iconPath, out error))
                return false;

            return EditorIconNative.TrySetApplicationIcon(iconPath, mode, out error);
#endif
        }

        static Texture2D GetCurrentPlayerIcon()
        {
            BuildTargetGroup buildTargetGroup = BuildPipeline.GetBuildTargetGroup(EditorUserBuildSettings.activeBuildTarget);
#pragma warning disable 618
            return GetCurrentPlayerIcon(buildTargetGroup, PlayerSettings.GetIconsForTargetGroup);
#pragma warning restore 618
        }

        internal static Texture2D GetCurrentPlayerIcon(
            BuildTargetGroup buildTargetGroup, Func<BuildTargetGroup, IconKind, Texture2D[]> getIcons)
        {
            Texture2D icon = GetFirstIconForBuildTargetGroup(buildTargetGroup, getIcons);
            if (icon != null)
                return icon;

            if (buildTargetGroup != BuildTargetGroup.Unknown)
            {
                icon = GetFirstIconForBuildTargetGroup(BuildTargetGroup.Unknown, getIcons);
                if (icon != null)
                    return icon;
            }

            foreach (BuildTargetGroup targetGroup in s_buildTargetGroups)
            {
                if (targetGroup == buildTargetGroup || targetGroup == BuildTargetGroup.Unknown)
                    continue;

                icon = GetFirstIconForBuildTargetGroup(targetGroup, getIcons);
                if (icon != null)
                    return icon;
            }

            return null;
        }

        static Texture2D GetFirstIconForBuildTargetGroup(
            BuildTargetGroup buildTargetGroup, Func<BuildTargetGroup, IconKind, Texture2D[]> getIcons)
        {
            return GetFirstIcon(buildTargetGroup, IconKind.Application, getIcons) ??
                   GetFirstIcon(buildTargetGroup, IconKind.Any, getIcons);
        }

        static Texture2D GetFirstIcon(BuildTargetGroup group, IconKind kind,
            Func<BuildTargetGroup, IconKind, Texture2D[]> getIcons)
        {
            try
            {
                return FirstAssignedIcon(getIcons(group, kind));
            }
            catch
            {
                return null;
            }
        }

        static Texture2D FirstAssignedIcon(Texture2D[] icons)
        {
            if (icons == null)
                return null;

            foreach (Texture2D icon in icons)
            {
                if (icon != null)
                    return icon;
            }

            return null;
        }

        static bool TryGetIconImagePath(
            Texture2D icon, out string iconPath, out bool isSourceFile, out string error)
        {
            isSourceFile = false;
            if (TryGetReadableIconCopy(icon, out iconPath))
            {
                error = null;
                return true;
            }

            string assetPath = AssetDatabase.GetAssetPath(icon);
            if (!string.IsNullOrEmpty(assetPath))
            {
                string fullPath = GetProjectRelativeFullPath(assetPath);
                if (!File.Exists(fullPath) && assetPath.StartsWith("Packages/", StringComparison.Ordinal))
                {
                    var package = UnityEditor.PackageManager.PackageInfo.FindForAssetPath(assetPath);
                    if (package != null)
                        fullPath = Path.Combine(package.resolvedPath, assetPath.Substring(package.assetPath.Length + 1));
                }
                if (File.Exists(fullPath))
                {
                    iconPath = fullPath;
                    isSourceFile = true;
                    error = null;
                    return true;
                }
            }

            return TryWriteReadableIconCopy(icon, out iconPath, out error);
        }

        static bool TryGetReadableIconCopy(Texture2D icon, out string iconPath)
        {
            iconPath = s_readableIconPath;
            if (icon == null || icon != s_readableIconSource ||
                icon.updateCount != s_readableIconUpdateCount ||
                icon.imageContentsHash != s_readableIconContentsHash)
                return false;

            try
            {
                var file = new FileInfo(iconPath);
                return file.Exists &&
                    file.LastWriteTimeUtc == s_readableIconWriteTime &&
                    file.Length == s_readableIconLength;
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
            {
                // The next conversion reports any persistent access failure to the caller.
                return false;
            }
        }

        internal static bool TryWriteReadableIconCopy(Texture2D icon, out string iconPath, out string error)
        {
            try
            {
                if (TryGetReadableIconCopy(icon, out iconPath))
                {
                    error = null;
                    return true;
                }

                string directory = GetProjectRelativeFullPath(CacheDirectory);
                Directory.CreateDirectory(directory);

                iconPath = Path.Combine(directory, "ProjectIcon.png");
                byte[] pngBytes = TryEncodeTexture(icon);
                if (pngBytes == null || pngBytes.Length == 0)
                    throw new InvalidOperationException("The texture could not be encoded as PNG.");

                // Invalidate before replacing the shared file so a failed write cannot reuse stale contents.
                s_readableIconSource = null;
                File.WriteAllBytes(iconPath, pngBytes);
                var file = new FileInfo(iconPath);
                s_readableIconWriteTime = file.LastWriteTimeUtc;
                s_readableIconLength = file.Length;
                s_readableIconUpdateCount = icon.updateCount;
                s_readableIconContentsHash = icon.imageContentsHash;
                s_readableIconPath = iconPath;
                s_readableIconSource = icon;
                error = null;
                return true;
            }
            catch (Exception exception)
            {
                iconPath = null;
                error = $"Could not prepare the Player icon image for macOS: {exception.Message}";
                return false;
            }
        }

        static byte[] TryEncodeTexture(Texture2D icon)
        {
            // Unsupported encodes can log errors without throwing. Convert those textures directly.
            TextureFormat format = icon.format;
            bool isHdr = format == TextureFormat.RGBAHalf || format == TextureFormat.RGBAFloat ||
                format == TextureFormat.RGHalf || format == TextureFormat.RGFloat ||
                format == TextureFormat.RGB9e5Float;
            // Direct PNG encoding fills the missing blue channel with white for these formats.
            // GPU conversion matches how Unity displays the texture, with blue set to zero.
            bool isTwoChannel = format == TextureFormat.RG16 || format == TextureFormat.RG32;
            // Single-channel RHalf and RFloat are supported grayscale PNG inputs.
            if (icon.isReadable && !isHdr && !isTwoChannel &&
                !GraphicsFormatUtility.IsCompressedFormat(icon.graphicsFormat))
            {
                try
                {
                    byte[] pngBytes = icon.EncodeToPNG();
                    if (pngBytes != null && pngBytes.Length > 0)
                        return pngBytes;
                }
                catch
                {
                }
            }

            return EncodeTextureViaRenderTexture(icon);
        }

        static string GetProjectRelativeFullPath(string relativePath)
        {
            string projectRoot = Path.GetDirectoryName(Application.dataPath);
            if (string.IsNullOrEmpty(projectRoot))
                return Path.GetFullPath(relativePath);

            return Path.GetFullPath(Path.Combine(projectRoot, relativePath));
        }

        static byte[] EncodeTextureViaRenderTexture(Texture2D icon)
        {
            if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null)
                throw new InvalidOperationException("A graphics device is required to read this texture.");

            RenderTexture previous = RenderTexture.active;
            bool previousSRGBWrite = GL.sRGBWrite;
            RenderTexture renderTexture = RenderTexture.GetTemporary(icon.width, icon.height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            Texture2D readableTexture = null;

            try
            {
                // Unity 7000.0.0a23 honors a disabled sRGB write during Blit, which stores linear values in this
                // sRGB target and darkens the copy. Enable it for the copy and restore the caller's state.
                GL.sRGBWrite = true;
                Graphics.Blit(icon, renderTexture);
                RenderTexture.active = renderTexture;

                readableTexture = new Texture2D(icon.width, icon.height, TextureFormat.RGBA32, false);
                readableTexture.ReadPixels(new Rect(0, 0, icon.width, icon.height), 0, 0, false);
                return readableTexture.EncodeToPNG();
            }
            finally
            {
                GL.sRGBWrite = previousSRGBWrite;
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(renderTexture);

                if (readableTexture != null)
                    UnityEngine.Object.DestroyImmediate(readableTexture);
            }
        }
    }
}
