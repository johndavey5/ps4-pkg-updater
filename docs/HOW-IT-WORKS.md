# How PS4 PKG Updater works

This page explains what happens inside the app at each step: what a PS4 PKG contains, how the app finds and downloads updates, how it detects PS4 Pro support, and how a merge works.

- [1. What's inside a PS4 PKG](#1-whats-inside-a-ps4-pkg)
- [2. Loading a game](#2-loading-a-game)
- [3. Detecting PS4 Pro enhancements](#3-detecting-ps4-pro-enhancements)
- [4. Finding the latest update on PlayStation servers](#4-finding-the-latest-update-on-playstation-servers)
- [5. Downloading an update](#5-downloading-an-update)
- [6. Merging an update into a game](#6-merging-an-update-into-a-game)
- [6b. Updating dump files only (no PKG)](#6b-updating-dump-files-only-no-pkg)
- [6c. Building a PKG from a dump folder (no update)](#6c-building-a-pkg-from-a-dump-folder-no-update)
- [6e. Verification: will the game still run?](#6e-verification-will-the-game-still-run)
- [7. Which inputs can be merged](#7-which-inputs-can-be-merged)
- [8. Code map](#8-code-map)
- [9. How the screenshots are made](#9-how-the-screenshots-are-made)

---

## 1. What's inside a PS4 PKG

A PS4 `.pkg` file has two parts:

```
┌────────────────────────────────────────────────────────────┐
│ PKG header (magic 7F 43 4E 54 = "\x7FCNT", big-endian)      │
│   content ID, content type, offsets, flags                  │
├────────────────────────────────────────────────────────────┤
│ Entry table + entries ("sce_sys" metadata)                  │
│   param.sfo   ← title, versions, PS4 Pro flag   (plain)     │
│   icon0.png   ← game icon                       (plain)     │
│   keys, digests, license, PlayGo chunk data …               │
├────────────────────────────────────────────────────────────┤
│ PFS image  (the actual game files: eboot.bin, data, …)      │
│   outer PFS — encrypted (AES-XTS)                           │
│     └─ pfs_image.dat — inner PFS, compressed (PFSC)         │
└────────────────────────────────────────────────────────────┘
```

* **The metadata entries are not encrypted** (`param.sfo`, `icon0.png`). Any PKG's title, versions and PS4 Pro flag can be read, whether it's retail or fake.
* **The game files are encrypted.** The key to the PFS image (the *EKPFS*) is stored in the package in encrypted form:
  * **Fake PKGs (fPKG)** use publicly known "fake" keys, and either the zero passcode `00000000000000000000000000000000` or the fake RSA keyset. Their files can be decrypted.
  * **Retail PKGs** (games from the PlayStation Store and **official updates from Sony's servers**) are protected by keys that only exist inside the console. This app does **not** have those keys.

A **dump folder** is the decrypted form of a game or update. You can make one from a fake PKG with [ShadPs4Plus-PkgExtractor](../README.md#making-game-and-update-dumps-with-shadps4plus-pkgextractor) (games go to `<title-id>`, updates to `<title-id>-patch`). A dump folder is a folder with `sce_sys/param.sfo` next to `eboot.bin` and the other files. It's what a dumping tool writes when you dump a game you've installed on your own console, for example from a retail disc.

## 2. Loading a game

When you drop a PKG on the window (or use **PKG** / **Dump folder** under **1 · SOURCE**), [`PkgInspector`](../src/PS4PkgUpdater.Core/PkgInspector.cs) does the following:

1. Checks the magic bytes, then reads the header and entry table with LibOrbisPkg's `PkgReader`.
2. Reads `param.sfo`: `TITLE`, `TITLE_ID`, `CONTENT_ID`, `CATEGORY` (`gd` = game, `gp` = patch), `APP_VER`, `VERSION`, `SYSTEM_VER` (required firmware) and `ATTRIBUTE`.
3. Reads `icon0.png` (the icon) and `pic1.png` (the background art) and shows them in **2 · GAME**.
4. Checks whether the files can be decrypted. It computes the EKPFS from the zero passcode or the fake keys, then tries to open the inner `pfs_image.dat`. If that works, the PKG gets the **fPKG** badge; otherwise it gets **Retail (encrypted)**.
   For a dump folder, it reads `sce_sys/param.sfo` and `sce_sys/icon0.png` straight from disk. The folder gets the **Dump folder** badge.

![Game loaded](screenshots/02-game-loaded-update-check.png)

If the file is an update rather than a game, the app says so. It asks you to load the base game first, then select the update in step 2.

## 3. Detecting PS4 Pro enhancements

PS4 Pro support is a bit in the `ATTRIBUTE` field of `param.sfo`:

| Bit | Mask | Meaning |
|---|---|---|
| 14 | `0x00004000` | Supports PlayStation VR |
| **23** | **`0x00800000`** | **Supports NEO mode (PS4 Pro)** |
| 26 | `0x04000000` | Requires PlayStation VR |
| 29 | `0x20000000` | Supports HDR |

Many games got PS4 Pro support in a **patch**, not in the original release. So the app checks two places:

1. **The game's own `param.sfo`.** If the bit is set, you see "This game supports PS4 Pro enhanced mode".
2. **The latest update's `param.sfo`, fetched remotely.** The app doesn't download the whole update for this. It sends two small HTTP range requests:
   * bytes `0–64 KB` of the update file, to read the PKG header and entry table, find entry `0x1000` (`param.sfo`) and get its offset and size
   * exactly those bytes, to download `param.sfo` itself (a few KB)

   If that `param.sfo` has the NEO bit, you see **"★ This update includes PS4 Pro enhancements"**.

The badge on the game icon shows the result:

| Result | Badge |
|---|---|
| The game's `param.sfo`, its latest update, or the selected update PKG/dump has the NEO bit | gold **★ PS4 PRO READY** |
| Updates were checked and there is no update, or the update's `param.sfo` was read and has no NEO bit | grey **STANDARD PS4**, "Update has no PS4 Pro enhancements" |
| The game has no NEO bit, and updates weren't checked or the check failed | no badge; a line explains that an update could still add PS4 Pro support |

The app never shows STANDARD PS4 based on a guess. It only appears when the game and its latest update have both been checked.

![Standard PS4](screenshots/15-standard-ps4-no-pro.png)

## 4. Finding the latest update on PlayStation servers

[`PsnUpdateClient`](../src/PS4PkgUpdater.Core/PsnUpdateClient.cs) uses Sony's public title-update service, the same one the console uses:

```
https://gs-sec.ww.np.dl.playstation.net/plo/np/{TITLE_ID}/{HASH}/{TITLE_ID}-ver.xml
HASH = lowercase hex of HMAC-SHA256(key, "np_" + TITLE_ID)
key  = AD62E37F905E06BC19593142281C112CEC0E7EC3E97EFDCAEFCDBAAFA6378D84
```

The key is public and is used by open-source update checkers. It only turns a title ID into a URL; it can't decrypt anything. The XML looks like this:

```xml
<titlepatch titleid="CUSA00552">
  <tag name="…" mandatory="false">
    <package version="01.11" size="369232896" content_id="UP9000-CUSA00552_00-…"
             system_ver="…" type="cumulative" manifest_url="http://…/…json">
      <paramsfo><title>The Last of Us™ Remastered</title></paramsfo>
    </package>
  </tag>
</titlepatch>
```

`manifest_url` points to a JSON file that lists the download **pieces**. Large updates are split into parts of about 4 GB:

```json
{ "originalFileSize": 369232896, "numberOfSplitFiles": 1,
  "pieces": [ { "url": "http://gs2.ww.prod.dl.playstation.net/…_0.pkg",
                "fileOffset": 0, "fileSize": 369232896, "hashValue": "…sha1…" } ] }
```

A 404 response or an empty response means the title has no updates.
Sony's update hosts use certificates from Sony's own certificate authority. The app accepts those **only for `*.playstation.net`**; every other host gets normal certificate checks.

## 5. Downloading an update

![Downloading](screenshots/03-downloading-official-update.png)

* The app writes each piece straight to its `fileOffset` in a single output `.pkg`, so multi-part updates come out as one file.
* Each piece is hashed while it downloads (SHA-1, or SHA-256 when the hash is 64 hex characters) and checked against the manifest.
* Finished pieces are recorded in `<file>.pkg.progress`. If the download is interrupted, the next one skips the finished pieces.
* Network errors are retried up to 3 times, with an increasing wait between tries.
* Updates are saved to `<output folder>\Updates\`.

After downloading, the app loads the update as the merge input automatically. Official updates are retail-encrypted, so the app shows why it can't merge this file and disables the Merge button:

![Official update is retail encrypted](screenshots/04-official-update-is-retail-encrypted.png)

## 6. Merging an update into a game

![Ready to merge](screenshots/05-ready-to-merge.png)

[`PkgMerger`](../src/PS4PkgUpdater.Core/PkgMerger.cs) works in a temporary folder inside the output folder:

1. **Validate.** The game must be `CATEGORY=gd` and the update `CATEGORY=gp`. Both must have the same title ID, and both must be readable (fPKG or dump folder).
2. **Extract the game.**
   * *fPKG:* writes the `sce_sys` entries (`param.sfo`, icons, `changeinfo`, trophies, …) to `sce_sys/`, then decrypts the outer PFS and decompresses the inner PFS (PFSC) to extract every file.
   * *Dump folder:* copies the folder.
3. **Apply the update.** It extracts or copies the update **over** the game. Changed files are replaced, new files are added, and files the update doesn't touch stay the same. PS4 patches carry complete copies of changed files, so this is the same as installing the update.
4. **Fix the metadata.**
   * The update's `param.sfo` becomes the game's `param.sfo`, which brings the new `APP_VER` and the PS4 Pro flag. Its `CATEGORY` is changed from `gp` to `gd` so it's a game again. `PUBTOOLINFO`/`PUBTOOLVER` are removed and regenerated, and the creation date is kept.
   * `keystone` and package metadata (PlayGo chunks, license, digests) are deleted. The builder generates new ones.
5. **Build.** The app makes a GP4 project with every file and builds a new **fake PKG** using LibOrbisPkg's `PkgBuilder`. The output name is
   `<CONTENT-ID>-A<APP_VER>-V<VERSION>-merged.pkg`.
6. **Clean up.** It deletes the temporary folder. The output is written to a `.tmp` file first and renamed only when it's complete.

![Merging](screenshots/06-merging.png)
![Merge complete](screenshots/07-merge-complete.png)

The result is a single game PKG at the update's version. If the update added PS4 Pro support, the merged game has the Pro flag itself:

![Merged PKG loaded](screenshots/08-merged-pkg-loaded.png)

**Disk space:** a merge needs about twice the game size plus the update size free on the output drive. The app warns you if there's less.

## 6b. Updating dump files (no PKG)

Choose **Update dump files** in **3 · BUILD** to apply the update to the game's files without building a package. `PkgMerger.UpdateDumpAsync` does this:

1. **Validate** the inputs, the same as for a PKG merge. It also refuses layouts that would make the app write into its own inputs: the update dump being the game dump or inside it, or the output folder inside a dump.
2. **Choose where to write:**
   * *Game dump folder* (the default): the game dump folder itself is updated. Nothing is copied.
   * *Updated copy* (**Write an updated copy instead**): the game is copied to `<output folder>\<TITLEID>-app-A<appver>-updated` (with ` (2)`, ` (3)`, … added if needed) and updated there. The game dump isn't changed. If the game is a PKG, a copy is always written.
3. **Apply the update safely.** Each of the update's files (from a dump folder or an fPKG) is written like this:
   1. Write the new file to `<file>.ps4upd-tmp` next to the game file.
   2. If the game has that file, clear its read-only flag. With **Back up replaced files** on (the default), move the original into `<game folder>.backup-before-A<ver>\…`. This is on the same drive, so it's instant.
   3. Move the new file into place. If that fails, the original is moved back.

   So an error, a locked file, a full disk or **Cancel** never leaves a game file empty, cut short or missing. Files the update doesn't contain are never touched, and nothing is deleted.
   The game keeps **its own** `sce_sys/keystone` and PlayGo/licence files. The update's copies describe the patch package, not the game, so they're skipped.
4. **Fix `param.sfo`.** The update's `param.sfo` (new `APP_VER`, PS4 Pro flag, …) becomes the game's, with `CATEGORY` changed from `gp` back to `gd`.
5. **Check.** Every file that was in the game dump before must still be there. The report gives the number replaced and added and the backup folder. With verification on, every update file is also compared by SHA-256.

**Undo:** copy the files from the `.backup-before-A<ver>` folder back over the game dump, and the dump is as it was before the update. Files the update *added* can be deleted by hand if you want.

![Update dump files](screenshots/10-update-dump-files-option.png)
![Game dump updated](screenshots/11-dump-files-updated.png)

## 6c. Building a PKG from a dump folder (no update)

When the loaded game is a **game dump folder**, choose **Dump → PKG** in **3 · BUILD**; the button becomes **Build PKG from dump**. `PkgMerger.BuildPkgFromDumpAsync` does this:

1. Checks that the folder is a **game** dump (`CATEGORY=gd`) with a valid 36-character `CONTENT_ID`. Update dumps are refused, because LibOrbisPkg can't build update (patch) packages. To use an update, merge it into the game instead.
2. Builds a GP4 project that points at the dump folder **where it is**. Nothing is copied, so the only extra disk space needed is for the PKG itself.
3. Leaves out `sce_sys/keystone` and the PlayGo/licence files. The dump's keystone was made for the retail package; the builder creates a new one for the fake-PKG passcode, along with new PlayGo data, digests and licence entries.
4. Builds a **fake PKG** with LibOrbisPkg's `PkgBuilder`: `<CONTENT-ID>-A<APP_VER>-V<VERSION>.pkg` in the output folder. It's written as `.tmp` first and renamed only when it's complete.

The dump folder isn't changed.

![Build PKG from dump](screenshots/12-build-pkg-from-dump.png)
![PKG built from dump](screenshots/13-pkg-built-from-dump.png)

## 6d. Advanced options

| Option | What it does |
|---|---|
| **Content ID** | Filled in from the loaded game. If you change it, PKGs are built under the new Content ID: the package header, `param.sfo` `CONTENT_ID` and `TITLE_ID`, and the file name. It must be a valid 36-character ID such as `UP9000-CUSA00552_00-ABCDEFGHIJKLMNOP`. Your dump folder is never changed; a copy of `param.sfo` is used. |
| **Check for updates automatically when a game is loaded** | Asks PlayStation servers for the latest update as soon as you load a game. When it's off, use **Check for updates**. |
| **Check updates for PS4 Pro enhancements** | Reads the update's `param.sfo` (two small range requests) to see whether the update adds PS4 Pro support. |
| **Update dump files: update the game dump folder itself** | On by default. Turn it off (or tick **Write an updated copy instead** in BUILD) to write an updated copy and leave the game dump unchanged. |
| **Back up the game files an update replaces** | On by default. Replaced game files go to `<game folder>.backup-before-A<ver>` so the update can be undone. |
| **Save the game icon next to the output** | Saves `icon0.png` as `<output name>.png` next to the PKG or folder. |

Settings are saved in `%AppData%\PS4PkgUpdater\settings.json`.

## 6e. Verification: will the game still run?

Nothing short of starting the game on a PS4 can prove it runs. What the app can do is make sure the package is built correctly and catch the problems that usually stop merged games from installing or booting. After every build it re-opens the result and checks it (`PkgVerifier`; **Verify the output after building** in Advanced options, on by default):

| Check | Why it matters |
|---|---|
| All package **digests and signatures** are valid | A damaged or badly built PKG won't install |
| It **decrypts with the fake-PKG keys** | Consoles that accept fake PKGs use these keys |
| `param.sfo`: `CATEGORY` = `gd`, `CONTENT_ID` and `TITLE_ID` match the package, `APP_VER` = the update's version | A merged game left as `gp` (patch), or with mismatched IDs, doesn't show up or start |
| `sce_sys/keystone` matches the package passcode | A wrong keystone stops the game from starting |
| `eboot.bin` and the modules (`.prx`/`.sprx`) are **SELF / fSELF** files | A plain decrypted ELF won't run until it's fake-signed |
| **Every file** is in the package with the right size and the same **SHA-256** as the game-with-update files it was built from | Missing, truncated or corrupt files crash games |
| Required **system software** version | The update's firmware requirement carries over. An older console can't start the game |

For **Update dump files**, the app checks that every file from the update is in the dump with the same SHA-256, and also checks `param.sfo` and the executables.

The result appears in the status chip ("verified ✔", "verified with warnings" or "verification found problems"), in the activity log (one line per check) and in the completion message.

**Compressed files.** PS4 packages can store individual files PFSC-compressed. The app always extracts the real, decompressed contents (`PfsFiles`). LibOrbisPkg's own `File.Save()` doesn't decompress by default, so an extractor that relies on it would put compressed blobs into the merged game.

**Testing on your console:** install the merged PKG. The game should show the update's version in its information screen and start normally. If the update added PS4 Pro support, the Pro mode is active on a PS4 Pro.

## 7. Which inputs can be merged

| Game ↓ / Update → | fPKG update | Update dump folder | Official / retail update PKG |
|---|---|---|---|
| **fPKG game** | ✅ | ✅ | ❌ encrypted |
| **Game dump folder** (e.g. a disc game dumped on your PS4) | ✅ | ✅ | ❌ encrypted |
| **Retail game PKG** | ❌ encrypted | ❌ encrypted | ❌ encrypted |

![Dump folders](screenshots/09-dump-folders.png)

**Why official and retail packages can't be merged:** their files are encrypted with keys that only exist inside the PS4. Decrypting them would mean getting around Sony's copy protection, and this app doesn't do that. For a game you own, you can merge from dumps made on your own console: dump the game (for example from your disc) and the update you installed, then merge the two dump folders, or one dump folder and one fPKG.

## 8. Code map

| File | Responsibility |
|---|---|
| `src/PS4PkgUpdater.Core/PkgInspector.cs` | PKG and dump-folder metadata, decryptability check, header parser for remote probing |
| `src/PS4PkgUpdater.Core/PsnUpdateClient.cs` | Update XML URL, XML and manifest parsing, PS4 Pro probe with range requests, resumable verified download |
| `src/PS4PkgUpdater.Core/PkgMerger.cs` | Validation, extraction, overlay, `param.sfo` fixes, PKG build |
| `src/PS4PkgUpdater.Core/SfoAttributes.cs` | `ATTRIBUTE` flag bits |
| `src/PS4PkgUpdater/ViewModels/MainViewModel.cs` | GUI logic (MVVM): commands, progress, activity log |
| `src/PS4PkgUpdater/MainWindow.xaml`, `Theme.xaml` | The dark Fluent-style user interface |
| `external/LibOrbisPkg/` | PKG/PFS reading, decryption with fake keys, and PKG building (LGPL-3.0) |
| `tests/PS4PkgUpdater.Tests/` | Unit tests and end-to-end merge tests (fPKG and dump folder, in every combination) |
| `tools/ScreenshotTool/` | Runs the real app and captures the screenshots in this document |

## 9. How the screenshots are made

The screenshots aren't mock-ups. The [Screenshots workflow](../.github/workflows/screenshots.yml) runs [`tools/ScreenshotTool`](../tools/ScreenshotTool/Program.cs) on a GitHub Windows machine. The tool opens the real app window and runs through each feature:

* The **update information, PS4 Pro check and download are live from Sony's servers**, for title ID **CUSA00552** (*The Last of Us™ Remastered*). Its update v01.11 adds PS4 Pro support. The download in screenshot 3 is that real 352 MB official update.
* The **game and update being merged are a generated "Demo Game"** (random file contents, labelled DEMO and UPDATE). It uses the same title ID so that the live update data matches. No copyrighted game content is used.
* The paths shown (`C:\Users\runneradmin\…`) are the build machine's temporary folder.
