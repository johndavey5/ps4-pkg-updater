# PS4 PKG Updater

A Windows desktop app with a modern dark GUI for PS4 games and updates.

* 📦 **Load a game** from a PKG or a decrypted dump folder (for example a disc game dumped on your own PS4). It shows the game's icon, title, IDs, version, required firmware and size.
* ★ **PS4 Pro detection.** A gold **PS4 PRO READY** badge appears if the game, or its latest update, supports PS4 Pro enhanced mode.
* 🌐 **Latest update from PlayStation servers.** It checks Sony's update service and shows the newest update's version, size and required firmware, and whether it adds PS4 Pro enhancements.
* ⬇ **Download updates.** Multi-part updates are joined into one file and each part's hash is checked. An interrupted download picks up where it stopped.
* ⚙ **Merge an update into a game.** The update's files are applied on top of the game and a new single PKG is built at the update's version, with PS4 Pro support if the update added it.
* 📦 **Dump folder → PKG.** Builds a PKG straight from a game dump folder, with no update needed.
* 📁 **Update dump files only.** Applies the update to a game's dump files and keeps the result as a folder, with no PKG built. It can write a new folder or update the dump in place.

![PS4 PKG Updater: game loaded, PS4 Pro ready, update available](docs/screenshots/02-game-loaded-update-check.png)

## Download

Get **`PS4PkgUpdater.exe`** from the [Releases page](https://github.com/johndavey5/ps4-pkg-updater/releases/latest). It's one self-contained file for Windows 10/11 x64, so you don't need to install .NET.

## Using the app

| | |
|---|---|
| **1. Start.** Drop a game PKG or dump folder on the window, or use **Open game PKG…** / **Open dump folder…**.<br><br>You can also drag a PKG onto `PS4PkgUpdater.exe`, or run `PS4PkgUpdater.exe game.pkg`. | ![Start](docs/screenshots/01-start.png) |
| **2. Game info and update check.** The game card shows its metadata and a source badge (**fPKG**, **Dump folder** or **Retail**). The app checks PlayStation servers straight away. If the game or its update supports PS4 Pro, the gold **★ PS4 PRO READY** badge appears. | ![Game loaded](docs/screenshots/02-game-loaded-update-check.png) |
| **3. Download the update.** Click **⬇ Download update**. The status bar shows the part number, how much has downloaded and the speed. **Cancel** stops the download; the next download continues from where it stopped. Files go to `<output folder>\Updates`. | ![Downloading](docs/screenshots/03-downloading-official-update.png) |
| **4. Official updates are retail-encrypted.** You can download and inspect them, but you can't merge them. The app explains why and disables **Merge**. ([Why?](docs/HOW-IT-WORKS.md#7-which-inputs-can-be-merged)) | ![Retail update](docs/screenshots/04-official-update-is-retail-encrypted.png) |
| **5. Choose a mergeable update.** Click **PKG…** for an fPKG update, or **Folder…** for a decrypted update dump. The hint line confirms what will be built. | ![Ready to merge](docs/screenshots/05-ready-to-merge.png) |
| **6. Merge.** Click **⚙ Merge & build PKG**. The app extracts the game, applies the update and builds the new PKG, and shows progress in the status bar. | ![Merging](docs/screenshots/06-merging.png) |
| **7. Done.** The merged PKG is saved in the output folder as `<CONTENT-ID>-A<appver>-V<ver>-merged.pkg`. **Open folder** shows it in Explorer. | ![Merge complete](docs/screenshots/07-merge-complete.png) |
| **8. The merged game.** Loading the result shows the game at the update's version (here v01.11), with PS4 Pro support built in. | ![Merged PKG](docs/screenshots/08-merged-pkg-loaded.png) |
| **9. Dump folders.** A decrypted dump of a disc game and its update can be merged the same way. | ![Dump folders](docs/screenshots/09-dump-folders.png) |
| **10. Update the dump files only (no PKG).** Under **Create**, pick **Updated dump files only (no PKG)**. The button changes to **⚙ Update dump files**. By default a new folder `<TITLEID>-app-A<appver>-updated` is written to the output folder and your original dump isn't touched. Tick **Update the game dump itself** to overwrite the game dump folder directly; this saves disk space, and the app asks you to confirm first. | ![Dump files option](docs/screenshots/10-update-dump-files-option.png) |
| **11. Dump updated.** The folder now holds the game at the update's version, with the update's files applied and the PS4 Pro flag in its `param.sfo`. | ![Dump files updated](docs/screenshots/11-dump-files-updated.png) |
| **12. Build a PKG from a dump (no update).** When a game dump folder is loaded, **📦 Build PKG from this dump (no update)** appears at the bottom of the game card. It turns the dump into a fake PKG as it is, with no update merged. | ![Build PKG from dump](docs/screenshots/12-build-pkg-from-dump.png) |
| **13. PKG built.** The PKG is saved in the output folder as `<CONTENT-ID>-A<appver>-V<ver>.pkg`. Your dump folder isn't changed. | ![PKG built from dump](docs/screenshots/13-pkg-built-from-dump.png) |

> The screenshots come from the real app running on a GitHub Windows machine. The update data, PS4 Pro check and download are **live from Sony's servers** (CUSA00552, update v01.11). The game being merged is a generated **Demo Game** with dummy content. See [how the screenshots are made](docs/HOW-IT-WORKS.md#9-how-the-screenshots-are-made).

## What can be merged

| Game ↓ / Update → | fPKG update | Update dump folder | Official / retail update PKG |
|---|---|---|---|
| **fPKG game** | ✅ | ✅ | ❌ |
| **Game dump folder** (e.g. a disc game dumped on your PS4) | ✅ | ✅ | ❌ |
| **Retail game PKG** | ❌ | ❌ | ❌ |

Every type of input can be **inspected** and **checked for PS4 Pro support and updates**. Retail packages, including the **official updates downloaded from Sony**, are encrypted with keys that only exist inside the console. This app doesn't include those keys and doesn't try to get around that encryption. To merge a game you own, use dumps from your own console: dump the game and its installed update, then merge the dump folders or fPKGs.

Only use this tool with games you own, and follow the laws where you live.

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
