<img src="assets/d2rextractor.png" width="72" alt="">

# Lean D2R Extractor

Unpacks Diablo II: Resurrected's game archives once, into a shared store, and links
the files into the game folder (and any mod folders you name). One native exe, no
window beyond a progress bar, no installer, no .NET to install.

Lean D2R Extractor is a fork of [levinium/D2RExtractor](https://github.com/levinium/D2RExtractor)
rebuilt as a small command-less tool. The original's WPF interface, updater and
per-folder extraction are gone; what is kept is the part that knows how to read the
game's storage.

## Using it

1. Copy `LeanD2RExtractor.exe` and `LeanD2RExtractor.ini` into the game folder (the one
   containing `D2R.exe`).
2. Open the `.ini` and set where the files should be unpacked and which language you want
   (see [Settings](#settings)). Do this first: the first run unpacks about 45 GB.
3. Run the exe. A progress bar shows while it works, and a message box reports the result.

If you run the exe without an `.ini`, it writes the default one and stops, so you can edit it.
On later runs it works out what changed since — a game patch, a new language, a missing
file — and does only that. There is no Extract/Update choice to make.

Windows needs to allow symbolic links: turn on **Developer Mode** (Settings → Updates &
Security → For developers), or run the exe as administrator. It checks first and says so,
before it spends any time unpacking.

## What it makes

```
<game folder>\
  LeanD2RExtractor.exe
  LeanD2RExtractor.ini        settings
  LeanD2RExtractor.log         what the last run did
  d2r-store\               the one real copy of the files
    base\data\...            from the game's own archives
    locale\<lang>\data\...   the chosen language, kept apart from the base files
  Data\global\, hd\, local\  one symlink per file, pointing into the store
```

Links are made per file, never per folder, so a mod can replace one file without
touching the rest. The sync only ever deletes or replaces a link that points into the
store: a real file, or a link to anywhere else, is treated as a mod's and left alone.
The one exception is a real file whose content is identical to the stored original, such
as what a mod tool writes back when you uninstall a mod: the next run turns it back into a
link.

## Settings

`LeanD2RExtractor.ini`, a plain `Key = value` file with comments, downloaded beside the exe. Paths are written as they are (`D:\Mods\D2R`, no doubled backslashes). Relative paths start from the
exe's folder.

| Key | Default | Meaning |
| --- | --- | --- |
| `Store` | `.\d2r-store` | Where the real files live. |
| `Language` | empty | A locale to unpack too, e.g. `itIT`. It sits in its own layer, so changing it repoints links without re-extracting. |
| `Destination` | `.` | Folder that receives links; `.` is the game folder. Repeat the line to add a mod folder and give it a full set too. |
| `Verify contents` | `false` | Checksum every stored file each run. Slow (reads the whole store), but catches damage that does not change a file's size. |
| `Overwrite mismatching files` | `false` | Replace files in a destination that do not match the stored original (edited files, links to elsewhere) with links. Off: they are left alone as a mod's. |
| `Link sync threads` | `1` | How many destinations are linked at once (1–64). Helps with several destinations, most of all on different drives. Destinations that overlap (the same folder, or whose `data` folders are the same or inside each other) are refused. |
| `Log level` | `error` | `error` keeps only errors in `LeanD2RExtractor.log`; `info` also records what the run did, including the list of mismatching files in each destination. |
| `Read only store` | `false` | Mark stored files read-only so a mod tool cannot write through a link into the store. Off while tools like D2RMM's direct mode need to overwrite in place. |

Known languages: `deDE enUS esES esMX frFR itIT jaJP koKR plPL ptBR ruRU zhCN zhTW`.

## Mods

Because links point into the store, a tool that overwrites a file in place writes into
the store itself, and every destination sees the change. Where possible, install mods so
the tool replaces the link rather than writing through it: delete the link, then put the
mod's file where it was. With `Read only store` on, a write-through is refused instead of
silently succeeding (and Windows Explorer reports that refusal as needing administrator
rights).

## Both launchers

The storage format is detected from the folder. Battle.net installs use the classic
CASC layout, read through Ladislav Zezula's [CascLib](https://github.com/ladislav-zezula/CascLib),
which is compiled from source and linked into the exe. Steam's newer self-contained
storage (game build 93236+) is read by a native reader in this repository, from files
already on disk and with no internet connection.

## Building

Needs the .NET 8 SDK and the Visual Studio C++ build tools (MSVC, Windows SDK, CMake;
the Build Tools edition is enough).

```powershell
git submodule update --init external/CascLib
.\publish.ps1
```

That builds CascLib, runs the tests and publishes `dist\LeanD2RExtractor.exe` with a SHA-256
beside it. `.\build-casclib.ps1` builds just the library. Pushing a `LeanD2RExtractor_v*`
tag runs the same script in CI and opens a draft release.

```
D2RExtractor/
  Program.cs               the run: config, checks, sync, link, report
  Models/                  AppConfig, StoreManifest
  Services/
    Synchronizer.cs          archives -> store, writing only differences
    LinkSync.cs              store -> destinations, one symlink per file
    StoreFiles.cs            the store's manifest and file list
    Steam/                   native reader for Steam's storage format
    IExtractionBackend.cs    CascLib and Steam readers behind one interface
  Native/CascLib.cs        P/Invoke declarations, resolved at link time
  Ui/                      TaskDialog progress bar and message boxes
external/CascLib/          submodule, built to a static library
CascDiagnostic/            tool for inspecting a CASC storage (run .\build-casclib.ps1 -Dll first)
```

## Third-party components

| Component | License | Used for |
| --- | --- | --- |
| [CascLib](https://github.com/ladislav-zezula/CascLib) | MIT | reading classic CASC storage (Battle.net) |

Diablo II: Resurrected is a trademark of Blizzard Entertainment. This is an unofficial
tool and is not affiliated with or endorsed by Blizzard.

## License

MIT. See [LICENSE](LICENSE). The Diablo II trademark notice above is unaffected by it:
that is a statement about Blizzard, not a licence over this code.
