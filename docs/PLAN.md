# Windows Cleaner: build plan

Status: **approved, being built** (started 23 December 2026).
Name: **Prism Cleaner** (WinSweep was already taken; mockups still show the old name). Icon: the color ring, `assets/prism-cleaner.svg`. Current mockup: [mockups-v2.html](mockups-v2.html). Earlier versions: [original](mockups.html), [colorful](mockups-colorful.html), [classic](mockups-classic.html)

## 1. Purpose

Find and clear out files and apps that are no longer needed, explain why each one is suggested, and track the rest from scan to scan. Everything else in the app is secondary. The structure is inspired by CleanMyMac and CCleaner, with our own names and look.

Decisions made: colorful look; C# and WPF; for the owner plus family and friends; own files go to the Recycle Bin, rebuildable junk is deleted outright.

### What a read-only check of a real PC taught us (23 December 2026)
1.3 million files on two drives were listed in 87 seconds.

| Found | What the app does about it |
|---|---|
| About 103 GB in the Recycle Bin, one drive's bin within 1 GB of its limit | Shows bin size per drive. Warns when a removal would not fit or would push older items out |
| The same large game installed on two paths, one copy unchanged for over a year | "Installed twice" check |
| 18 GB in the user temp folder, 12.6 GB of it older than a day | Temp files are the first Cleanup group |
| Over 15 GB of graphics and shader caches | Own Cleanup item |
| About 2 GB of setup files kept by app updaters | Own Cleanup item |
| Simple name matching flagged 100 of 231 app folders as leftovers, including several apps in daily use | Name matching alone is not good enough, see Leftovers below |

## 2. Sections

### Smart Scan
One scan fills every section. Shows what is safe to clean now, what is worth reviewing, and what changed since the last scan. Also holds PC health.

### Cleanup
- **Temporary files**: user and Windows temp older than 24 hours, logs, crash dumps, unfinished downloads (including partial AI model downloads)
- **Caches**: graphics and shader, browser, app, Windows Update downloads; developer caches unticked
- **Left by app updaters**: old setup files
- **Project build files, never ticked**: `node_modules`, Python environments, Rust, .NET and web build output. Only inside a recognized project, with the date it was last worked on
- **Check first, never ticked**: Recycle Bin, old driver versions, previous Windows installation. For drivers, only versions Windows lists as replaced and no device uses, after making a restore point
- "Show files" lists every path and size before anything is deleted

### Applications
- **Not needed?**: installed twice; not opened in 6 months (from Windows' own record of launched programs, and file dates for games); unwanted trials and toolbars. Also a full app list with sorting.
- **Moving apps to another drive**: offered only where there is a safe way, and always says first what stays on C:
  - Games: opens the launcher's own move feature. Store apps: opens the Windows setting
  - Regular desktop apps: "Reinstall to move", with a backup of the app's settings folder first. The backup can be put back from History
  - Never moves an app folder directly, and never uses hidden links (junctions) to fake it
- **Leftovers**, the part that must be right:
  - Looks in Program Files, ProgramData, AppData (Local, LocalLow, Roaming), Start menu, startup entries, services, scheduled tasks and uninstall entries
  - Keeps a dated list of installed apps, so it knows when an app disappeared. Before the first uninstall it sees, it relies on the other evidence
  - Checks evidence *against* removal: matching app or publisher still installed, a running program or service using the folder, a shortcut or task pointing into it, or recent changes. Any of these excludes the folder
  - Rates each result Strong, Possible, or May hold your own files (saves, projects, documents), and shows the reasons
  - Never pre-ticked. Folders go to the Recycle Bin; registry entries are exported first
  - Runs automatically after each uninstall
- **New installs** (install tracking): on each scan, new apps are matched to the folders, startup items, services and tasks that appeared with them, and apps that arrived together are flagged. This record is what makes later uninstalls complete
- **Updates** through winget. **Drivers** through Windows Update only.

### My Files
- **Large files**, grouped as Probably not needed (used installers, old disk images, superseded files), Your call, Part of an app (offers uninstall, never single files), and Used by Windows (hibernation file, page file)
- **Duplicates** (byte-identical, one copy always kept, hard links ignored), **Photos** (similar photos, plus screenshots by age), **Downloads**, **Cloud** (OneDrive first)
- **AI models**: the same model in several formats, older versions, not used lately, unfinished downloads. Models an installed app points to are marked as in use. Shared model stores such as Ollama's are cleaned through the app that owns them
- **Move to another drive**: copies, verifies, then removes the original, with Move back in History. For your own files only; for apps see Applications

### Storage Map
Colored by file type, with a list beside it for ticking files. System and app folders are locked.

### Protection
Defender scan, adware and hijack checks, browser extensions, privacy (tracking cookies, history, recent files), app permissions. Works with Defender and does not replace an antivirus.

### Performance
Startup switches, services, running apps and memory, maintenance tasks, restore points.

### History
- **Removed**: every clean, with Restore for anything still in the Recycle Bin
- **Tracked**: anything answered with "Not now" can be tracked or always kept. Tracked items are re-checked on every scan, along with folders that grew
- **Recover deleted files**: possible later addition, for memory cards, USB sticks and hard drives only

### Settings
Automatic scans (never automatic cleaning), change tracking, low-space alert, growth alert, always-keep list, "not used" period, tray icon.

### Left out on purpose
General registry cleaning, drivers from outside Windows Update, file shredder and drive wipe (unreliable on SSDs), online mailbox cleanup, AI assistant.

## 3. Safety rules

1. Nothing is removed without a review screen showing exact paths and sizes.
2. Your own files are never ticked for you, and go to the Recycle Bin. If one is too big for the bin, the app says it will be deleted for good.
3. Permanent deletions are labelled as permanent, separately from caches that get rebuilt.
4. A hard-coded protected list (Windows, Program Files, profile roots, cloud roots, credential stores) is checked at the moment of deletion, not only during scanning.
5. Junctions and symbolic links are never followed when deleting.
6. Files in use are skipped and reported, and the space figure shown is what was really freed.
7. Files belonging to an installed app are never offered individually.
8. Cleaning an online-only cloud file must never trigger a download or remove the cloud copy.
9. Moving a file never removes the original until the copy has been verified.
10. No telemetry and no accounts. Scan history stays on this PC. Network use is limited to winget, Windows Update and Defender updates.

## 4. Technical approach

**C# on .NET 10 with WPF.** Long-term support release, supported to November 14, 2028. It gives direct access to the Windows APIs this app depends on and avoids bundling a browser as Electron would. The .NET 10 SDK is installed.

```
PrismCleaner.App       WPF interface, runs as a normal user
PrismCleaner.Core      scanners, cleaners, safety rules; no interface code
PrismCleaner.Elevated  small helper started only for admin tasks, after a Windows prompt
PrismCleaner.Tests     unit tests plus tests on throwaway folder trees
```

- The installer is a standard Windows package (MSI) made with WiX. It installs to Program Files, so other programs cannot alter the app, and it includes .NET.
- `build-installer.ps1` runs the tests, then builds the installer into `artifacts`. `tools/check-window.ps1` drives the real window and saves pictures.
- The helper accepts a fixed list of named operations, never arbitrary paths or commands, and re-checks the safety rules itself.
- Every module implements the same `Scan -> Findings -> Clean` interface, so Smart Scan is just all of them together.
- Cleanup locations live in a readable JSON file, so adding an app does not need code changes.
- Scans run in the background, can be cancelled, and report progress.

## 5. Build order

Each stage ends with something you can run.

**Progress, 23 December 2026 (version 0.3.0):** everything in this plan is built, except what was left out on purpose. 149 tests pass, and `tools/check-window.ps1` works through the window on a made-up PC (`tools/make-test-pc.ps1`), including an automatic scan with the window closed.

Settings sits at the bottom of the left menu, apart from the tools. Automatic scans, the growth alert and the low space alert each have a switch there, and are off at first.

Not tried on a real PC yet: removing old drivers or a previous Windows installation, installing drivers, moving an app through winget, removing Store apps, and changing services.

The real Recycle Bin was tested with one small file (sent, found, restored; nothing else in the bin changed).

Not tried on a real PC yet: a full scan with this version, administrator jobs after the Windows prompt, winget, Defender, a real uninstaller, OneDrive, and installing or removing Prism Cleaner itself.

Not covered by the scan yet, because they need administrator access: the Windows temp folder, Windows Update downloads and old driver versions.

1. **Foundation**: app window, safety rules with tests, history, tracking database
2. **Scan and Cleanup**, including project build files, scan-only at first
3. **Large files and Storage Map**
4. **Applications**: install tracking first, then not needed, uninstall, leftovers
5. **Restore, Tracked, "since last scan" and alerts**
6. **Duplicates, photos and screenshots, downloads, AI models, cloud, move to another drive**
7. **Protection and Performance**, with the admin helper
8. Updates, driver updates, old driver versions, installer
9. Recover deleted files, only if still wanted

Leftover detection is tested by installing and removing real sample apps and checking that nothing belonging to a remaining app is ever suggested. Deletion is tested only on generated folders. The first real clean is yours to start.

## 6. Known limits

- Without a paid code-signing certificate, Windows SmartScreen will warn when the app is installed on *other* PCs.
- Defender's documentation calls for administrator rights for command-line scans, so expect a prompt.
- Leftover detection improves over time, because it learns what was installed. On the first scan it will miss some.
- "Last opened" is an estimate. Windows does not record it for every app, and backup or antivirus software can change file dates.
- The menu always stays on the left. In a narrow window it shrinks to icons.
- Must fit a 1366x768 screen and support Windows high-contrast themes.

## 7. Sources

- [CleanMyMac feature list](https://macpaw.com/support/cleanmymac/knowledgebase/feature-plans), [concepts](https://macpaw.com/support/cleanmymac/knowledgebase/concepts-and-usage), [redesign announcement](https://macpaw.com/news/introducing-new-cleanmymac), [similar images](https://macpaw.com/support/cleanmymac/knowledgebase/similar-images)
- [Defender command line](https://learn.microsoft.com/en-us/defender-endpoint/command-line-arguments-microsoft-defender-antivirus)
- [OneDrive file states](https://learn.microsoft.com/en-us/onedrive/files-on-demand-windows), [Google Drive streaming and mirroring](https://support.google.com/drive/answer/13401938?hl=en)
- [.NET support policy](https://dotnet.microsoft.com/en-us/platform/support/policy/dotnet-core)
- [Microsoft on registry cleaners](https://support.microsoft.com/kb/2563254)
