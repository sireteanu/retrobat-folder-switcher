# RetroBat Folder Switcher

<img src="docs/icon.png" width="96" alt="App icon">

A small Windows tool for RetroBat that:

1. **Switches the roms folder** on launch: by which drives are plugged in, by whether your home server is on the local network, or a default.
2. **Builds library folders** made of links to system folders spread across several drives.
3. **Adds media links** to rom folders that were copied without their `media` folders.
4. **Runs robocopy syncs** one job at a time, with a preview and the full output in the log.

Everything is set up in one settings window (pages on the left, a fold-away **Activity** log at the bottom). Launching RetroBat through the exe is silent.

## Install

1. Download `RetroBatFolderSwitcher.zip` from [Releases](../../releases) and put `RetroBatFolderSwitcher.exe` next to `retrobat.exe`.
2. Hold **Shift** while opening it (or run `RetroBatFolderSwitcher.exe --settings`) to open settings.
3. Click **Desktop shortcuts** if you want a "RetroBat (Folder Switcher)" launcher and a settings shortcut.
4. Launch RetroBat through `RetroBatFolderSwitcher.exe` from Steam, a desktop shortcut, Playnite and so on.

It needs .NET Framework 4.8, which ships with Windows 10 and 11.

**Tip:** turn on **Developer Mode** (Settings → System → For developers). It lets the tool create symlinks without "Run as administrator", which matters for network drives. Links between local drives work either way.

## Launch (folder switching)

![Launch](docs/settings.png)

| Rule | Condition | Roms folder used |
|---|---|---|
| 1. Docked | All your dock drives are connected (recognised by name, not letter) | Docked folder |
| 2. Home network | Your home server is on the local network (wired or Wi-Fi, never through a VPN) | Home folder |
| 3. Anywhere else | Nothing above matched | Default folder (your original `roms`) |

Rules are checked from top to bottom, and the first one that matches wins. Each of the first two can be turned off.

RetroBat always reads `RetroBat\roms`. The tool turns `roms` into a **link** and points it at the chosen folder each launch, so `es_systems.cfg` (which RetroBat overwrites on updates) is never edited. A rule's folder can be a name inside the RetroBat folder or a full path, such as a library below.

- **First run:** if `roms` is a real folder, it's renamed to the default folder (`roms-default`). Nothing is ever deleted or merged.
- If a rule's folder doesn't exist, it falls back to the default. If RetroBat is already running, the link is left alone.
- **Right now** shows which rule would win at this moment, and **Test (dry run)** shows exactly what would happen.
- **Before launching** can update library links and/or media links first, so new systems show up automatically.

### Dock drives

Drive letters change (after a reinstall, or when you plug drives in a different order), so the Docked rule recognises drives by **name and serial number** instead. Click **Choose...**, tick the drives in your dock, and OK. A drive that isn't plugged in right now can be added by typing its name as shown in File Explorer. Settings from older versions (`G:\`, `H:\`) keep working as "any drive at this letter" until you choose the real drives.

### Network systems

- **Hide network systems when away** (on by default): when the home server isn't on the local network, systems in the roms folder that link to the network are renamed to `<system>.offline` for that launch, so EmulationStation skips them instead of waiting on network timeouts. They come back automatically the next time you launch at home. Only links are renamed; nothing is deleted.
- **Use 'Parse gamelists only' with network systems** (on by default): while network systems are in the roms folder, EmulationStation's *Parse gamelists only* is turned on, so it reads each `gamelist.xml` instead of scanning every folder over the network. That's a much faster start; the catch is that new games only appear once their gamelist is updated. The tool turns the option back off when there are no network systems, but only if it was the one that turned it on. It edits just that one line in `RetroBat\emulationstation\.emulationstation\es_settings.cfg` and keeps a backup (`es_settings.cfg.folderswitcher.bak`) the first time.
### How "Home network" works

A ping can't tell home from away when a VPN such as WireGuard is always on: the server answers either way. Instead, the tool sends an **ARP** request for the server from each wired or Wi-Fi adapter on the server's subnet. ARP only works on the physical network and never crosses a VPN tunnel. So if the server answers, it's on your local network, whether you're wired or on Wi-Fi.

- **Server address:** your server's IP or name (e.g. `192.168.1.6`).
- **Server MAC (optional, recommended):** many networks use `192.168.1.x`, so a hotel or a friend's network could have a different device at the same address. With the MAC set, only *your* server counts. Click **Use current** once while you're at home to fill it in.
- **Check** shows what was found in Activity.
- If Windows would still send traffic to the server through the VPN while you're at home, you get a warning. That happens when WireGuard's `AllowedIPs` includes your home subnet.

## Libraries

![Libraries](docs/libraries.png)

Each library is an output folder filled with one link per system folder (`nes`, `snes`, ...) found in its sources:

- **Sources are checked in order.** If two sources have the same system, the first one wins.
- Anything already in the output folder is left alone, and missing sources (an unplugged drive) are skipped with a warning.
- **Build** adds links for new systems in every included library. **Rebuild** removes and recreates the links, which you need after changing the source order. Only links are ever removed. **Preview** shows what Build would do.
- **Link type:** *Auto* makes a symlink if Windows allows it, otherwise a junction. *Symlink* needs Developer Mode or admin, and is required for network sources. *Junction* needs no admin but only works for local drives.

## Media links

![Media links](docs/media.png)

For rom folders copied without media (`robocopy ... /XD media`), this puts the media back with links:

```
E:\Roms\nes\media  ->  C:\Games\RetroBat\media\nes\media
```

- Every system folder in each **rom folder** gets a `media` link, when `<media folder>\<system>\media` exists.
- Systems without media are skipped, and an existing real `media` folder is never touched.
- `robocopy /MIR /XD media` never removes these links, so you can re-sync any time.
- **Create links** adds missing ones. **Recreate** removes and recreates them, never real folders.
- Libraries that link to these rom folders pick up the media automatically.

## Sync (robocopy)

![Sync](docs/sync.png)

Two lists of mirror jobs. Select one or more jobs and run only those, so a full sync never happens unless you ask for it.

| List | Command | You set |
|---|---|---|
| Rom sync | `robocopy IN OUT /MIR /XD media` | input folder, output folder |
| Media sync | `robocopy IN OUT /MIR /XD <excluded>` | input folder, output folder, excluded folders |

- Select jobs with Ctrl- or Shift-click (Ctrl+A selects all). Double-click a job to edit it.
- **Preview** runs robocopy with `/L`, which lists what would be copied and deleted without changing anything.
- **Run** shows the exact commands and asks for confirmation first.
- Robocopy's full output streams into the Activity log and `FolderSwitcher.log`. Each job ends with its exit code and a short summary: files copied (and their size), deleted and unchanged, then every file that failed (first 25) with the reason.
- **File names Windows can't use:** files whose names on the server contain characters like `? : * " < > |` reach Windows only under a stand-in short name (`297TIT~9.TXT`) and can't be copied. The summary says so in plain words, and **Preview** warns about them before you copy, so you can rename them on the server first.
- **Last run** shows when each job last ran and the result (copied, in sync, failed or stopped). It's kept in `FolderSwitcher.state.json`.
- **Stop** (next to the Activity status) cancels the running job, and any remaining jobs are skipped.
- **Only run when the home server is on the local network** (on by default): before running, the tool does the same check as the Home network rule. If the server can only be reached through WireGuard, the sync is skipped.
- **Extra robocopy options** (default `/R:2 /W:5 /NP /MT:16`) are added to every job. `/R:2 /W:5` stops robocopy from retrying a locked file for days, and `/MT:16` copies 16 files at once, which is much faster for thousands of small rom and media files.
- Excluded folders are separated by spaces or commas. Put quotes around names that contain spaces: `"my folder"`.
- **Disk images as input:** a job's input can be a `.vhdx` (or `.vhd`) file instead of a folder (**Image...** in the job dialog). It's mounted read-only, mirrored into the output like a folder, so the output is a normal folder of files, and unmounted when the run ends. Only changed files are copied, as with a folder. Mounting uses Windows' own virtual disk functions and needs admin rights: if the app isn't running as administrator, Windows asks once per run (for all images in it), and a small elevated copy of the app does the mounting and unmounts everything afterwards, even if the app is closed. An image that was already mounted is used as it is and left mounted. Images on the NAS work too, as long as the network path opens without asking for a password. An image is copied whole, its `media` folder included (rom jobs skip `media` only for normal folders), so one image can hold a complete system folder (games, `gamelist.xml`, `media`).
- **Disk images inside a rom job's input:** a `.vhdx` (or `.vhd`) at the top of a rom job's input folder (romm-tools links images there when you map them, as `segaer.vhdx`) isn't copied as a file: after the job's normal mirror, each image is mounted and mirrored into a folder of its name in the output (`D:\Roms\segaer`), and the main mirror leaves that folder alone. All images of a run are mounted with one admin prompt.
- **Add images...** (Rom sync): pick a folder of `.vhdx` files and an output root such as `D:\Roms`; a table lists one row per image with its folder name guessed (`adrenaline-retrobat` -> `adrenaline`, `RGS_Teknoparrot_Segaer_V1.0` -> `segaer`), which you can change or untick before **Add jobs**. Images that already have a job and unfinished `.partial.vhdx` files are left out, so running it again later adds only new images.
- **Jobs inside jobs:** when one job's output sits inside another's (a big rom job into `D:\Roms` and an image job into `D:\Roms\segaer`), the outer job leaves the inner folder alone instead of deleting it as an extra.
- **Safety checks:** a job won't run if the input is missing or empty (mirroring an empty folder or disk image would wipe the output), if the output is a whole drive or a system folder, or if the input and output overlap.

## Network paths

NAS locations are written as network addresses (`\\192.168.1.6\Emulation\...`) rather than mapped drive letters, so a missing `X:` or `Z:` after a reinstall can't break anything. When older settings are loaded, paths on mapped network drives (and the old `X:` NAS drive and `Z:\Sync\Platform\RetroBat\NETWORK`) are converted automatically; press **Save** to keep them.

## Updates

The settings window checks GitHub for a newer release when it opens. If there is one, **Get vX.Y.Z** appears at the bottom left. Click it to download and install the new version in place: the app swaps its own `.exe` (the old one is kept as `RetroBatFolderSwitcher.exe.old` until the next start) and reopens the settings window. Your settings files aren't touched. If a release has no zip, the link opens the download page instead. Click **Check for updates** there to check again.

## Settings file

Everything is saved in `FolderSwitcher.json` next to the exe. Unknown or missing keys fall back to defaults, so older files keep working. `FolderSwitcher.state.json` holds things the app remembers (sync history), not settings.

## Command line

| Option | Does |
|---|---|
| *(none)* | Update links if *Before launching* says so, switch the folder, launch RetroBat |
| `--settings` | Open the settings window (same as holding Shift) |
| `--dry-run` | Log what would happen, change nothing, don't launch |
| `--no-launch` | Switch the folder but don't start RetroBat |
| `--build-libraries` | Build libraries and media links, then exit (`--dry-run` to preview) |
| `--rebuild-libraries` | Remove and recreate library and media links, then exit |

Everything is logged to `FolderSwitcher.log` next to the exe. In settings, the **Activity** area shows the same output: right-click it for *Copy all*, *Clear* and *Open log file*. **Ctrl+S** saves.

## Build

```
dotnet build src/FolderSwitcher.csproj -c Release
```

Every push to `main` builds the exe on GitHub Actions. Bump `<Version>` in `src/FolderSwitcher.csproj` and push to publish a new release.
