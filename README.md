# PS4 PKG Updater

A Windows desktop app with a modern dark GUI for PS4 games and updates.

* 📦 **Load a game** from a PKG or a decrypted dump folder (for example a disc game dumped on your own PS4). It shows the game's icon, title, IDs, version, required firmware and size.
* ★ **PS4 Pro detection.** A gold **PS4 PRO READY** badge appears if the game, or its latest update, supports PS4 Pro enhanced mode.
* 🌐 **Latest update from PlayStation servers.** It checks Sony's update service and shows the newest update's version, size and required firmware, and whether it adds PS4 Pro enhancements.
* ⬇ **Download updates.** Multi-part updates are joined into one file and each part's hash is checked. An interrupted download picks up where it stopped.
* ⚙ **Merge an update into a game.** The update's files are applied on top of the game and a new single PKG is built at the update's version, with PS4 Pro support if the update added it.
* 📦 **Dump → PKG.** Builds a PKG straight from a game dump folder, with no update needed.
* 📁 **Update dump files.** Applies the update to a game's dump files and keeps the result as a folder, with no PKG built. It can write a new folder or update the dump in place.
* ✅ **Verifies every build.** It re-opens the result and checks the package digests, keys, `param.sfo`, keystone, signed executables and every file's SHA-256, so problems that would stop the game from installing or starting are caught before you copy it to your PS4. ([details](docs/HOW-IT-WORKS.md#6e-verification-will-the-game-still-run))
* ⚙ **Advanced options:** Content ID override, automatic update check, PS4 Pro check, update dumps in place, and save the game icon next to the output.

![PS4 PKG Updater: game loaded, PS4 Pro ready, update available](docs/screenshots/02-game-loaded-update-check.png)

## Download

Get **`PS4PkgUpdater.exe`** from the [Releases page](https://github.com/johndavey5/ps4-pkg-updater/releases/latest). It's one self-contained file for Windows 10/11 x64, so you don't need to install .NET.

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
| **10. Update dump files (no PKG).** Select **Update dump files**. The update is applied to the game's dump files and the result is kept as a folder, `<TITLEID>-app-A<appver>-updated` in the output folder. Your original dump isn't touched unless you turn on **Update dump files in place** in Advanced options; the app asks you to confirm first. | ![Update dump files](docs/screenshots/10-update-dump-files-option.png) |
| **11. Dump updated.** The folder now holds the game at the update's version, with the update's files applied and the PS4 Pro flag in its `param.sfo`. | ![Dump files updated](docs/screenshots/11-dump-files-updated.png) |
| **12. Dump → PKG (no update).** Load a game dump folder and select **Dump → PKG**. The button becomes **Build PKG from dump**. | ![Dump to PKG](docs/screenshots/12-build-pkg-from-dump.png) |
| **13. PKG built.** The PKG is saved as `<CONTENT-ID>-A<appver>-V<ver>.pkg`. Your dump folder isn't changed. | ![PKG built from dump](docs/screenshots/13-pkg-built-from-dump.png) |
| **14. Advanced options.** **Content ID** is filled in from the game; change it to build the PKG under another Content ID. Below it are tick boxes to check for updates automatically, check updates for PS4 Pro enhancements, update dump files in place, verify the output after building, and save the game icon next to the output. | ![Advanced options](docs/screenshots/14-advanced-options.png) |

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
