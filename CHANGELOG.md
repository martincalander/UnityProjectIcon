# Changelog

All notable changes to this package are documented in this file.

## [Unreleased]

### Fixed

- Apply on the next update after enabling Auto Apply or initializing, even when
  the last maintenance check was recent.
- Reset only icons owned by Project Icon when disabling Auto Apply, removing the
  last Player icon, or unloading the managed code. Release pending callbacks,
  native observers, and the cached texture reference on unload.
- Continue to general icons when a target rejects the application-icon lookup,
  and avoid duplicate queries for aliased build targets or the Unknown target.
- Reject invalid native modes and null characters in paths before image loading
  or texture conversion.
- Convert RG16 and RG32 textures through the GPU so PNG fallback matches Unity's
  displayed colors instead of filling the missing blue channel with white.
- Keep the colors of unreadable icon textures when sRGB writes are disabled.
  Unity 7000.0.0a23 honors that setting during the GPU copy, which made the
  Player icon image darker.

- Reapply the icon once after a project change instead of restarting the
  two-minute startup retry window on every asset save, and keep the PNG cache.
- Stop probing a missing or incompatible native bundle on every retry until code
  reloads.
- Reset the application icon at load only when Project Icon applied one earlier
  in the Editor session, leaving other tools' icons alone.
- Resolve icon files in Git and registry package caches before converting their
  textures, and avoid unsupported PNG encodes for unreadable textures.
- Reject missing textures and report when texture conversion needs an
  unavailable graphics device.
- Retry with a readable PNG when AppKit cannot decode the Player texture's
  source file, including serialized Texture2D assets.
- Contain native AppKit exceptions during icon application, reset and deferred
  callbacks, and restore the previous pinned icon after a failed update.
- Fixed native bundle architecture validation with the current macOS `lipo` tool.
- Restored compilation on Unity 6.0 and 6.1, which lack the public entity ID
  API, by no longer tracking applied icons by object ID.
- Restored macOS compilation on Unity 2021.3 and early 2022 releases by polling
  application focus, using the public focus event from Unity 2022.3 onward.
- Restored native plugin loading on Unity 2021.3 and 2022.3 by saving the
  importer in the older plugin format without changing its GUID.

### Changed

- Space out icon retries after a script reload or Editor focus change. Each
  retry now waits as long as the retry window had been running, between the old
  minimum and 30 seconds. A script reload applies about 8 times in two minutes
  instead of about 60, and gaining focus about 6 times in six seconds instead of
  about 25.
- Apply once when the Editor loses focus, without starting a retry window.
- Skip the 30-second maintenance apply during Play Mode. The first update after
  leaving Play Mode applies.
- Skip obsolete build-target enum values that Unity 6 and newer cannot map to
  icon settings, avoiding repeated exceptions during fallback icon searches.
- Add opt-in managed and native benchmark tools and measured optimization
  tradeoffs in the performance guide.
- Reuse generated PNG copies until their texture changes or the cache file is
  deleted or overwritten, avoiding repeated readback, encoding and native
  composition during icon retries.
- Coalesce native notification and apply bursts into one pending set of deferred
  retries, and cancel pending retries when resetting the icon.
- Build the native bundle with compiler optimization enabled.
- Remove the duplicate general-icon lookup when a build target has no assigned
  Player icon.
- Standardized managed assemblies and namespaces, native symbols and bundle,
  preference keys, cache paths, package artwork filename, and Preferences
  navigation on Project Icon. Existing Unity asset GUIDs are preserved.
- Replaced previous compile-disable symbols with `PROJECT_ICON_DISABLE_ALL`.
  Preferences use new keys and start with their default values after upgrading.
- Reuse the composed macOS icon for unchanged files during startup, focus and
  maintenance reapply, avoiding repeated image decoding and rendering.
- Removed unreachable managed icon-cache and scheduling state, and consolidated
  redundant package tests.

- Paired icon callback registration with code-unload cleanup and added tests
  for repeated Play sessions with domain reload disabled.

- Explicitly preserve Editor icon scheduling and cached state across Play Mode
  transitions under Unity's newer static lifecycle system.
- Moved the repository to Martin Calander's personal GitHub account and renamed
  the package to `com.martincalander.projecticon`.
- Renamed the GitHub repository from `com.martincalander.projecticon` to
  `UnityProjectIcon` without changing the package ID or installation path.
- Renamed the user Preferences entry to **Project Icon**.
- Added focused user, compatibility, troubleshooting, and native-maintainer
  guides, including the default Auto Apply behavior, icon fallback order, and
  macOS-only support boundary.

## [0.3.0] - 2026-08-22

### Added

- Added a user-scoped Appearance preference for choosing a Unity-icon badge or a full Player-icon replacement.
- Added a mode-aware native entry point while retaining the badge entry point.

### Changed

- Introduced the user-facing name **Project Icon**.
- Added a package-specific compile-disable option.
- Clarified in the Preferences page and README that icon application is supported on macOS only; Windows and Linux load the package but do not change Editor icons.

## [0.2.0] - 2026-08-22

### Added

- Restored the icon feature as a standalone package after its temporary integration into an extensions package.
- Added user-scoped auto-apply preferences and focused EditMode coverage.
- Added package-owned native bundle, importer, identity, and menu contract tests.

### Changed

- Normalized the package to root `Editor`, `Native~`, and `Tests/Editor` folders while preserving existing Unity asset GUIDs.
- Restricted the native bundle importer explicitly to the macOS Editor.
- Updated the native build script for the standalone package layout and whole-bundle signing and validation.

## [0.1.0] - 2026-07-12

### Added

- Added automatic macOS Unity Editor icon badging from the active Player icon.
- Added the universal Intel and Apple-silicon AppKit bundle, managed native bridge, and native build source.
