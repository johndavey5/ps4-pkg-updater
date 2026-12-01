# PS4 PKG Updater

A Windows desktop app with a modern dark GUI for PS4 games and updates.

* 📦 **Load a game** from a PKG or a decrypted dump folder (for example a disc game dumped on your own PS4, or a PKG extracted with [ShadPs4Plus-PkgExtractor](#making-game-and-update-dumps-with-shadps4plus-pkgextractor)). It shows the game's icon, title, IDs, version, required firmware and size.
* ★ **PS4 Pro detection.** A gold **PS4 PRO READY** badge appears if the game, or its latest update, supports PS4 Pro enhanced mode. Games without Pro enhancements get a grey **STANDARD PS4** badge.
* 🌐 **Latest update from PlayStation servers.** It checks Sony's update service and shows the newest update's version, size and required firmware, and whether it adds PS4 Pro enhancements.
* ⬇ **Download updates.** Multi-part updates are joined into one file and each part's hash is checked. An interrupted download picks up where it stopped.
* ⚙ **Merge an update into a game.** The update's files are applied on top of the game and a new single PKG is built at the update's version, with PS4 Pro support if the update added it.
* 📦 **Dump → PKG.** Builds a PKG straight from a game dump folder, with no update needed.
* 📁 **Update dump files.** Applies the update straight to the game dump folder, with no PKG built. Nothing is deleted, every file is written safely, and the replaced game files are backed up. It can write an updated copy instead.
* ✅ **Verifies every build.** It re-opens the result and checks the package digests, keys, `param.sfo`, keystone, signed executables and every file's SHA-256, so problems that would stop the game from installing or starting are caught before you copy it to your PS4. ([details](docs/HOW-IT-WORKS.md#6e-verification-will-the-game-still-run))
* ⚙ **Advanced options:** Content ID override, automatic update check, PS4 Pro check, update dumps in place, and save the game icon next to the output.

![PS4 PKG Updater: game loaded, PS4 Pro ready, update available](docs/screenshots/02-game-loaded-update-check.png)

## Download

Get **`PS4PkgUpdater.exe`** from the [Releases page](https://github.com/johndavey5/ps4-pkg-updater/releases/latest). It's one self-contained file for Windows 10/11 x64, so you don't need to install .NET.

## Quick start

1. **Download** `PS4PkgUpdater.exe` from [Releases](https://github.com/johndavey5/ps4-pkg-updater/releases/latest) and run it. There's nothing to install.
2. **Load the game:** drop a game PKG or game dump folder on the window. The app shows the game, checks PlayStation servers for the latest update, and shows **★ PS4 PRO READY** or **STANDARD PS4**.
3. **Choose the update:** an update PKG or update dump folder, using **PKG…** / **Folder…** next to **Update**, or drop it on the window. To make dumps from fake PKGs, see [ShadPs4Plus-PkgExtractor](#making-game-and-update-dumps-with-shadps4plus-pkgextractor).
4. **Choose what to make** in **3 · BUILD**: **Merge update → PKG**, **Update dump files** or **Dump → PKG**.
5. **Click the big button.** The result is checked automatically. **Show output** opens it in Explorer.

## Requirements

| | |
|---|---|
| **PC** | Windows 10 or 11, 64-bit. The exe is self-contained, so you don't need to install .NET. |
| **Disk space** | **Merge update → PKG:** about 2× the game size plus the update size, free on the output drive. **Dump → PKG:** about the size of the game. **Update dump files:** about the size of the update (the backup goes on the same drive as the dump). The app warns when space is low. |
| **Internet** | Only for the update check and downloading official updates. Merging and building work offline. |
| **Input files** | Fake PKGs (fPKG) or decrypted dump folders. Retail and official update PKGs can be inspected and downloaded, but they can't be merged (see [What can be merged](#what-can-be-merged)). |
| **PS4** | A console that accepts fake PKGs, on system software at least the version the game or update needs (shown as *needs FW x.xx*). |

## Using the app

The window has the same layout as [PS3 Disc to PKG](https://github.com/johndavey5/ps3-disc-to-pkg):

* **1 · SOURCE:** the game you're working on.
* **2 · GAME:** what the app found out about it.
* **3 · BUILD:** one big button that does the job.
* **OUTPUT**, **Advanced options** and **ACTIVITY** are on the right.

| | |
|---|---|
| **1. Start.** Drop a PS4 game PKG or game dump folder on the window, or use **PKG** / **Dump folder** under **1 · SOURCE**. The drop-down remembers the games you opened recently.<br><br>You can also drag a PKG onto `PS4PkgUpdater.exe`, or run `PS4PkgUpdater.exe game.pkg`. | ![Start](docs/screenshots/01-start.png) |
| **2. Game info and update check.** **2 · GAME** shows the game's background art and icon, title, Title ID, region, version, size, and a source chip (**fPKG**, **Dump folder** or **Retail**). The app checks PlayStation servers straight away. The update chip shows the newest version, its size and the firmware it needs. **★ Update includes PS4 Pro enhancements** appears when the update adds Pro support, and the gold **★ PS4 PRO READY** badge sits on the icon. | ![Game loaded](docs/screenshots/02-game-loaded-update-check.png) |
| **3. Download the update.** Click **⬇ Download update**. Under the progress bar you see how much has downloaded, the speed and the time left. **Cancel** stops the download; the next download continues from where it stopped. Files go to `<output folder>\Updates`. | ![Downloading](docs/screenshots/03-downloading-official-update.png) |
| **4. Official updates are retail-encrypted.** You can download and inspect them, but you can't merge them. The status chip explains why. ([Why?](docs/HOW-IT-WORKS.md#7-which-inputs-can-be-merged)) | ![Retail update](docs/screenshots/04-official-update-is-retail-encrypted.png) |
| **5. Choose a mergeable update.** Next to **Update** in **3 · BUILD**, click **PKG…** for an fPKG update or **Folder…** for an update dump. You can also drop the update on the window. The status chip turns blue: *Ready*. | ![Ready to merge](docs/screenshots/05-ready-to-merge.png) |
| **6. Merge.** With **Merge update → PKG** selected, click the big button. Progress, the current step and the elapsed time are shown, and **Cancel** stops it. | ![Merging](docs/screenshots/06-merging.png) |
| **7. Done and verified.** The PKG is saved in the output folder as `<CONTENT-ID>-A<appver>-V<ver>-merged.pkg`, then checked. The status chip and activity log show the result (digests, keys, param.sfo, keystone, signed eboot and modules, every file's SHA-256). **Show output** opens it in Explorer. | ![Merge complete](docs/screenshots/07-merge-complete.png) |
| **8. The merged game.** Loading the result shows the game at the update's version (here v01.11), with PS4 Pro support built in. | ![Merged PKG](docs/screenshots/08-merged-pkg-loaded.png) |
| **9. Dump folders.** A game dump (for example a disc game dumped on your own PS4) and an update dump work the same way. | ![Dump folders](docs/screenshots/09-dump-folders.png) |
| **10. Update dump files (no PKG).** Select **Update dump files**. The update is applied to **the game dump folder itself**: files the update changes are replaced, new files are added, and nothing is deleted. Every file is written safely (to a temporary file first, then swapped in), so an error or **Cancel** never leaves a game file empty or missing. The game files that get replaced are kept in `<game folder>.backup-before-A<ver>` next to the dump, so you can undo it. Tick **Write an updated copy instead** to leave the game dump unchanged and write a new folder to the output folder. | ![Update dump files](docs/screenshots/10-update-dump-files-option.png) |
| **11. Game dump updated.** The game folder is now at the update's version with the PS4 Pro flag. The check confirms that every original game file is still there and shows how many were replaced, how many were added, and where the backup is. | ![Game dump updated](docs/screenshots/11-dump-files-updated.png) |
| **12. Dump → PKG (no update).** Load a game dump folder and select **Dump → PKG**. The button becomes **Build PKG from dump**. | ![Dump to PKG](docs/screenshots/12-build-pkg-from-dump.png) |
| **13. PKG built.** The PKG is saved as `<CONTENT-ID>-A<appver>-V<ver>.pkg`. Your dump folder isn't changed. | ![PKG built from dump](docs/screenshots/13-pkg-built-from-dump.png) |
| **14. Advanced options.** **Content ID** is filled in from the game; change it to build the PKG under another Content ID. Below it are tick boxes to check for updates automatically, check updates for PS4 Pro enhancements, update dump files in place, verify the output after building, and save the game icon next to the output. | ![Advanced options](docs/screenshots/14-advanced-options.png) |
| **15. Games without PS4 Pro enhancements.** When neither the game nor its latest update has the PS4 Pro flag, a grey **STANDARD PS4** badge is shown instead of PS4 PRO READY, along with **Update has no PS4 Pro enhancements** and a short explanation. (Live data shown: Bloodborne, CUSA00900, update v01.09.) If updates haven't been checked yet, no badge is shown, because an update could still add Pro support. | ![Standard PS4](docs/screenshots/15-standard-ps4-no-pro.png) |

> The screenshots come from the real app running on a GitHub Windows machine. The update data, PS4 Pro check and download are **live from Sony's servers** (CUSA00552, update v01.11). The game being merged is a generated **Demo Game** with dummy content. See [how the screenshots are made](docs/HOW-IT-WORKS.md#9-how-the-screenshots-are-made).

## Making game and update dumps with ShadPs4Plus-PkgExtractor

[ShadPs4Plus-PkgExtractor](https://github.com/Fennek88/shadPS4Plus-PkgExtractor) (GPL-2.0, a rework of shadPS4Plus) extracts a PS4 PKG into a folder. This app can then work with those folders, so you can merge an update without building intermediate PKGs.

> It decrypts with the same publicly known fake-PKG keys as this app, so it works with **fake PKGs (fPKG)**. Retail or official update PKGs (Sony's console keys) can't be extracted by it either.

**1. Get the extractor.** Download `pkg-extractor-windows-<version>.zip` from its [Releases page](https://github.com/Fennek88/shadPS4Plus-PkgExtractor/releases) and unzip it. `pkg_extractor.exe` is the window version and `pkg_extractor_cli.exe` is the command-line version.

**2. Extract the game PKG and the update PKG into the same folder.**
* *Window:* start `pkg_extractor.exe`, choose the PKG and an output folder (for example `D:\PS4 Dumps`), and click **Extract**. Do this once for the game and once for the update.
* *Command line:*

```powershell
.\pkg_extractor_cli.exe "D:\PKG\CUSA00552-game.pkg" "D:\PS4 Dumps"
```

```powershell
.\pkg_extractor_cli.exe "D:\PKG\CUSA00552-update.pkg" "D:\PS4 Dumps"
```

The extractor recognises what each PKG is and creates the folders automatically:

```
D:\PS4 Dumps\
├── CUSA00552\          ← game dump    (eboot.bin, sce_module\, data\…, sce_sys\param.sfo …)
└── CUSA00552-patch\    ← update dump  (the update's files, sce_sys\param.sfo …)
```

To check what a PKG is first, run `pkg_extractor_cli.exe <pkg> --print-type`, which prints `game`, `update` or `dlc`. Example output is in [docs/extractor-example.txt](docs/extractor-example.txt).

**3. Merge them in PS4 PKG Updater.**
1. Under **1 · SOURCE**, click **Dump folder** and choose `D:\PS4 Dumps\CUSA00552`, or drop the folder on the window.
2. In **3 · BUILD**, click **Folder…** next to **Update** and choose `D:\PS4 Dumps\CUSA00552-patch`, or drop it on the window.
3. Choose what to make:
   * **Merge update → PKG** gives one installable PKG with the update applied.
   * **Update dump files** updates the `CUSA00552` folder itself, and keeps a backup of the files it replaces.
4. Click the big button. The result is verified automatically.

The extractor also writes the package's own metadata into `sce_sys` (`digests`, `entry_keys`, `image_key`, `license.dat`, `playgo-chunk.dat` …). The app ignores those files and generates new ones when it builds a PKG, so you don't have to delete anything.

| | |
|---|---|
| **Both dumps loaded.** The game dump `PS4 Dumps\CUSA00552` is the source (chip **Dump folder**), and the update dump `PS4 Dumps\CUSA00552-patch` (v01.11, PS4 Pro) is the update. | ![Dumps loaded](docs/screenshots/16-extractor-dumps-loaded.png) |
| **Merging the update into the game.** | ![Merging dumps](docs/screenshots/17-merging-extracted-dumps.png) |
| **Merged and verified.** The result is one PKG at v01.11 with PS4 Pro support: all package digests valid, keystone and `param.sfo` correct, and all 11 game files match byte for byte. | ![Merged from dumps](docs/screenshots/18-merged-from-extracted-dumps.png) |

> These three screenshots were made by running the real **ShadPs4Plus-PkgExtractor v0.9.2** (`pkg_extractor_cli.exe`) on a GitHub Windows machine. It extracted the screenshot tool's demo game PKG and demo update PKG into `PS4 Dumps\CUSA00552` and `PS4 Dumps\CUSA00552-patch`, and those folders were then merged in this app. The game content is the generated Demo Game; the update data is live from Sony's servers.

## What can be merged

| Game ↓ / Update → | fPKG update | Update dump folder | Official / retail update PKG |
|---|---|---|---|
| **fPKG game** | ✅ | ✅ | ❌ |
| **Game dump folder** (e.g. a disc game dumped on your PS4) | ✅ | ✅ | ❌ |
| **Retail game PKG** | ❌ | ❌ | ❌ |

Every type of input can be **inspected** and **checked for PS4 Pro support and updates**. Retail packages, including the **official updates downloaded from Sony**, are encrypted with keys that only exist inside the console. This app doesn't include those keys and doesn't try to get around that encryption. To merge a game you own, use dumps from your own console: dump the game and its installed update, then merge the dump folders or fPKGs.

Only use this tool with games you own, and follow the laws where you live.

## Installing the merged PKG on a PS4

1. Copy the merged PKG (`<CONTENT-ID>-A<appver>-V<ver>-merged.pkg`) to a USB drive formatted as **exFAT** (FAT32 can't hold files over 4 GB), or send it over the network with the package installer you normally use.
2. Install it with the package installer on a console that accepts fake PKGs. If an older version of the game is installed, uninstall it first or install over it, depending on your installer.
3. Check that it worked:
   * The game's **Information** screen shows the **update's version** (for example 01.11).
   * The game starts normally.
   * If the update added PS4 Pro support, the game runs in Pro mode on a PS4 Pro.
4. The console must be on at least the system software shown as **needs FW x.xx**. On an older console the game won't start.

Before you copy it, check that the status chip says **verified ✔**. If it says the verification found problems, see [Troubleshooting](#troubleshooting--faq) below.

## Troubleshooting / FAQ

| Message or problem | What it means / what to do |
|---|---|
| **"The update PKG is retail-encrypted"** / **Retail (encrypted)** chip | Official updates from Sony and retail PKGs are encrypted with console keys, which this app doesn't have. Use a fake PKG of the update, or a decrypted dump folder of it. |
| **"Title IDs do not match"** | The update is for a different region or version of the game (for example CUSA00552 US vs CUSA00556 EU). Updates only work with the same Title ID. |
| **"That is an update (patch), not a game"** | You loaded the update as the game. Load the base game first (PKG or `CUSAxxxxx` dump), then the update. |
| **"No PS4 dump was found in …"** | Pick the folder that contains `sce_sys` (for example `CUSA00552` or `CUSA00552-patch`). The app also accepts the folder above it, the `sce_sys` folder, or `param.sfo`. |
| **"The output folder is inside the game dump folder"** | Choose an output folder outside the game and update dumps, so the app never writes into its own inputs. |
| **"Playgo Chunk hash file was not allocated enough space"** | Fixed in **v1.5.2**. Update the app. |
| **"Unsigned PFS images probably shouldn't have noncontiguous blocks"** | Fixed in **v1.5.3**. PKGs made with the official tools are now read correctly. Update the app. |
| **Verification found problems** | Something in the result doesn't match: a file, `param.sfo`, the keystone or a digest. Don't install it. Check that the inputs aren't damaged (re-copy or re-extract them), that there's enough free disk space, and build again. |
| **⚠ "eboot.bin is a decrypted ELF"** | The dump's executable isn't fake-signed (it isn't SELF/fSELF), so it won't start on a console. Use a dump that contains fSELF files. |
| **"Needs PS4 system software x.xx or newer"** | Information about what the game needs: the update's firmware requirement carries over to the merged game. |
| **STANDARD PS4 badge** | Neither the game nor its latest update supports PS4 Pro enhanced mode. With no badge at all, updates haven't been checked yet; click **Check for updates**. |
| **"Could not reach the update server"** | No internet, or a firewall blocked `*.playstation.net`. Merging still works offline. |
| **Low disk space warning** | Free up space on the output drive (see [Requirements](#requirements)), or pick another output folder. |
| **How do I undo "Update dump files"?** | Copy the files from `<game folder>.backup-before-A<ver>` (next to the dump) back over the game dump. Files the update added can be deleted by hand. |
| **The game doesn't start on the PS4** | Check that the build said **verified ✔**, that the console's system software is new enough, and that the console accepts fake PKGs. Then try the game PKG without the update. If that doesn't start either, the problem is the original game, not the merge. |

## Changelog

| Version | Changes |
|---|---|
| **v1.6.0** | Grey **STANDARD PS4** badge for games without PS4 Pro enhancements, and an "Update has no PS4 Pro enhancements" chip. |
| **v1.5.3** | PKGs made with the official tools can be read ("noncontiguous blocks" fix). Large folders are read correctly. Fixed a read past the end of a file. |
| **v1.5.2** | Fixed "Playgo Chunk hash file was not allocated enough space" when building PKGs (mostly big games). |
| **v1.5.1** | **Update dump files** updates the game dump folder safely and never deletes or damages game files. It keeps a backup of replaced files, handles read-only files, checks that no game file went missing, and has a *write an updated copy instead* option. |
| **v1.5.0** | Compressed files in PKGs are extracted decompressed (merged games could break before). Every build is verified automatically: digests, keys, `param.sfo`, keystone, signed executables, and every file's SHA-256. |
| **v1.4.0** | New design matching PS3 Disc to PKG, with recent sources, background art, three build modes, and progress with speed and time left. Advanced options: Content ID, update check, PS4 Pro check, update dumps in place, save icon. |
| **v1.3.0** | **Dump → PKG**: build a PKG from a game dump folder without an update. |
| **v1.2.0** | **Update dump files**: apply an update to a game dump folder without building a PKG. |
| **v1.1.1** | Easier merging with dump folders: folders are found automatically, dropped updates go to the update slot, and the app explains why a merge can't run. |
| **v1.1.0** | Game and update **dump folders**, screenshots of every feature, and [docs/HOW-IT-WORKS.md](docs/HOW-IT-WORKS.md). |
| **v1.0.0** | First release. Reads PS4 PKGs, detects PS4 Pro support, checks and downloads updates from PlayStation servers, and merges updates into fake PKGs. |

## How it works

The full technical explanation is in **[docs/HOW-IT-WORKS.md](docs/HOW-IT-WORKS.md)**. It covers the PKG format, how PS4 Pro detection works (`param.sfo` `ATTRIBUTE` bit `0x00800000`, read from Sony's servers with two small range requests), the update-server protocol, the download, the merge steps and a code map.

## Building from source

You need the .NET 8 SDK. On Windows, or on Linux/macOS with Microsoft's official SDK, which includes the WindowsDesktop targets.

```bash
dotnet test tests/PS4PkgUpdater.Tests
```

```bash
dotnet publish src/PS4PkgUpdater/PS4PkgUpdater.csproj -c Release -o publish
```

* `publish/PS4PkgUpdater.exe` is the single-file app.
* **Build workflow** (`.github/workflows/build.yml`): runs the tests and builds the exe on every push. When a GitHub release is published, it attaches `PS4PkgUpdater.exe` to it.
* **Screenshots workflow** (`.github/workflows/screenshots.yml`): runs `tools/ScreenshotTool` on Windows and publishes the images to the `screenshots` branch.

## License

MIT for this project's code. The bundled [LibOrbisPkg](https://github.com/maxton/LibOrbisPkg) is LGPL-3.0. See [LICENSE](LICENSE).
