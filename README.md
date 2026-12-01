# PS4 PKG Updater

A Windows desktop app with a modern dark GUI for PS4 `.pkg` files. It can:

- **Read a game PKG.** Drop it on the window to see its icon, title, Title ID, Content ID, version, required firmware and size.
- **Detect PS4 Pro enhancements.** If the game or its latest update sets the PS4 Pro ("NEO mode") flag in `param.sfo`, a gold **★ PS4 PRO READY** badge appears.
- **Check Sony's servers for the latest update.** It asks the official PlayStation update server for the newest patch. It then reads just a few KB of that patch to tell whether the update adds PS4 Pro support, without downloading the whole thing.
- **Download the update.** It downloads all parts, joins them into one `.pkg` and checks each part's hash. An interrupted download picks up where it stopped.
- **Merge the update into the game.** It builds a new single game PKG with the update applied. The patched files replace the old ones, new files are added, and the update's `param.sfo` (new version and PS4 Pro flag) is used.

## Download

Get `PS4PkgUpdater.exe` from the [Releases](https://github.com/johndavey5/ps4-pkg-updater/releases) page. You can also open the latest successful [Build run](https://github.com/johndavey5/ps4-pkg-updater/actions/workflows/build.yml) and download the `PS4PkgUpdater-win-x64` artifact. It is one self-contained file, so you don't need to install .NET. It needs Windows 10 or 11, x64.

## How to use

1. Start `PS4PkgUpdater.exe`, then drag a game PKG onto the window (or click **Open game PKG…**).
2. The app checks for updates right away. When an update is available you'll see its version, size, required firmware, and whether it includes PS4 Pro enhancements.
3. Click **⬇ Download update**. Updates are saved to `<output folder>\Updates`. If you already have the update PKG, click **Browse…** instead.
4. Click **⚙ Merge & build PKG**. The merged package is written to the output folder as
   `<CONTENT-ID>-A<appver>-V<ver>-merged.pkg`.

Merging needs free disk space of about **2× the game size plus the update size**, because the content is unpacked to a temporary folder first.

## ⚠ Important limitation: encryption

PKG metadata such as `param.sfo`, the icon and the PS4 Pro flag is not encrypted, so the app can **inspect any PKG** and **download any update**.
The game data inside a PKG (the PFS image) is encrypted, though:

| Package | Inspect / Pro check | Download | Merge |
|---|---|---|---|
| Fake PKG (fPKG, zero passcode / public fake keys) | ✅ | n/a | ✅ |
| Retail PKG / **official updates downloaded from Sony** | ✅ | ✅ | ❌ |

Official updates are encrypted with Sony's console keys. This app does not include those keys and does not try to get around that encryption.
To merge, **both** the game and the update must be fake PKGs, such as packages you built or converted yourself. The app labels each PKG as **fPKG** or **Retail** and explains why a merge can't run.

Only use this tool with games you own, and follow the laws where you live.

## Building from source

Requirements: .NET 8 SDK (Windows, or Linux/macOS with the official Microsoft SDK, which includes the WindowsDesktop targets).

```bash
dotnet test tests/PS4PkgUpdater.Tests
dotnet publish src/PS4PkgUpdater/PS4PkgUpdater.csproj -c Release -o publish
```

`publish/PS4PkgUpdater.exe` is the single-file app. GitHub Actions (`.github/workflows/build.yml`) builds and tests every push. When you push a `v*` tag, it attaches the exe to the matching GitHub release.

### Project layout

| Path | Purpose |
|---|---|
| `src/PS4PkgUpdater` | WPF GUI (MVVM, custom dark theme) |
| `src/PS4PkgUpdater.Core/PkgInspector.cs` | Reads PKG header, `param.sfo`, icon, PS4 Pro flag |
| `src/PS4PkgUpdater.Core/PsnUpdateClient.cs` | Sony update-server client: update XML, manifest, ranged Pro probe, resumable download |
| `src/PS4PkgUpdater.Core/PkgMerger.cs` | Extracts base and patch, overlays files, fixes `param.sfo`, rebuilds the PKG |
| `external/LibOrbisPkg` | Vendored [LibOrbisPkg](https://github.com/maxton/LibOrbisPkg) (LGPL-3.0) for PKG/PFS reading and building |
| `tests/` | xUnit tests, including an end-to-end merge of generated fake PKGs |

### Technical notes

- Update XML: `https://gs-sec.ww.np.dl.playstation.net/plo/np/{TITLEID}/{HMAC-SHA256("np_"+TITLEID)}/{TITLEID}-ver.xml`, using the well-known public key that open-source update checkers use.
- Sony's update hosts use certificates from Sony's own CA. The app relaxes TLS validation **only** for `*.playstation.net`.
- The PS4 Pro flag is `param.sfo` `ATTRIBUTE` bit 23 (`0x00800000`, "supports NEO mode").

## License

MIT for this project's code. LibOrbisPkg is LGPL-3.0, see `LICENSE`.
