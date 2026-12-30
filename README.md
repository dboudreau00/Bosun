<p align="center"><img src="docs/logo.png" width="96" alt="Bosun logo"></p>

<h1 align="center">Bosun</h1>

<p align="center">Housekeeping for a Windows PC: windows, clutter, settings and disks.</p>

Bosun started as one job: bring back the window that opened on the screen in the other room, on a display that is switched off, or on a TV nobody is looking at. It now looks after the rest of the ship too:

- **Display**: move windows between monitors, rescue windows that are off screen, and save window layouts.
- **Hygiene**: survey, then clean, temporary files, caches and usage traces.
- **Rigging**: stop the settings that record what you do, choose what starts with Windows, and schedule chains of jobs such as clean, then shut down.
- **Anchors**: System Restore points before changes.
- **Hull**: free space, disk health, big folders and drive optimizing.

The name comes from the bosun, the deckhand who looks after a ship's rigging, anchors and hull, and from the bosun's chair window cleaners ride down the side of a skyscraper to reach any pane.

![Home, with one tile for each job](docs/screenshots/00-home.png)

## Download

Get it from the [latest release](https://github.com/dboudreau00/Bosun/releases/latest), installed or portable:

- **`BosunSetup.exe`** installs Bosun for your account in `%LOCALAPPDATA%\Programs\Bosun`, with a Start menu shortcut (and a desktop one if you tick it) and an entry in **Settings > Apps** to remove it. It shows the MIT license, needs no admin rights, and running a newer one updates Bosun in place. Installing keeps Bosun at a fixed path, which schedules rely on.
- **`Bosun.exe`** is the same program as one portable file: run it from anywhere, nothing to set up.

Removing Bosun from **Settings > Apps** can also remove its settings, logbook and saved layouts, and its schedules in Task Scheduler (that part asks for admin). For scripts: `BosunSetup.exe --quiet` installs (`--desktop` adds the desktop shortcut), and `"Uninstall Bosun.exe" --uninstall --quiet` removes it (`--settings` and `--schedules` remove those too).

- Windows 10 or 11, 64-bit. It runs on the .NET Framework 4.8 that ships with Windows.
- The files are not code-signed, so SmartScreen may say "Windows protected your PC". Click **More info**, then **Run anyway**. Each release lists the files' SHA-256 so you can check them first.

## Use

Bosun opens on **Home**, with one tile for each job. Each tile shows a live status, such as how many windows are away from your main display. Click a tile, or press **Enter** on it, to open that job. The back arrow or **Esc** returns to Home. To open a job directly from a shortcut, give its name on the command line: `Bosun.exe display`.

When a window is off your main display, the **Display** tile says so in orange and already has focus, so **Enter** goes straight to it.

### Display

1. Windows that are not on your main display are listed first, with an orange tag that says where they are. A window that is on no monitor at all, for example after a monitor was unplugged, is listed above them with a red **Off screen** tag.
2. The first window is already selected. Pick another one if needed, or type in the search box to find it.
3. Under **Move to**, the main display is already selected. Click another monitor on the map if you want it there instead.
4. Click the button or press **Enter**. Double-clicking a window works too.

The window comes back to the monitor you picked and is brought to the front.

**Bring all here** moves every window that is on another monitor, or off screen, to the monitor picked under **Move to**, in one go. The button shows how many windows that is. Minimized windows stay minimized and open on the new monitor next time.

The map under **Move to** shows your monitors as they are arranged in Windows display settings. Click one to send windows there; the button names the monitor it will use. Point at a monitor to see its resolution, scaling and refresh rate.

**Identify** (or **Ctrl+I**) shows a large label on each monitor for a moment: **Main** on the main display and the number on the others, the same labels the map uses.

**Layouts** saves where every window is under a name (for example Docked or Laptop only) and puts them back later: each saved window goes to the open window of the same program and title, or failing that the same program, with its size and whether it was maximized or minimized. Layouts are kept in `%LOCALAPPDATA%\Bosun\layouts.json`, which exists only once you save one.

Search matches the window title and the program name.

The button at the top right picks the colours: the Windows setting (the default), light, or dark. With the Windows setting, Bosun switches when Windows does.

![Home in dark mode](docs/screenshots/05-home-dark.png)

### Hygiene

Hygiene clears the temporary files and usage records Windows piles up. It always works in two steps:

1. Tick what to clean (**Select all** and **Deselect all** are at the top), then click **Survey**. Nothing is changed: each row shows how much it would remove. To check one item without changing what is ticked, right-click it and choose **Survey only this**.
2. Click **Clean**. It is only enabled after a survey of the same selection, so you always see the numbers first.

![Hygiene after a survey](docs/screenshots/06-hygiene.png)

Each row has a risk tag (Low, Medium or High) and a shield when part of it needs administrator rights. The arrow at the bottom right of a row lists exactly which folders or registry keys it touches. Files that are in use are skipped and counted, never forced.

While a survey or clean runs, a progress bar at the bottom shows which item is running, how many are done and the time so far; a band keeps moving across the item in progress, so a long step such as **Old Windows components** (DISM can take ten minutes or more) visibly keeps going.

While a clean runs, Bosun stays on the Hygiene page: Back, Esc and the shortcuts wait until it finishes (**Stop** ends it early at a safe point). Closing the window asks first, and **Stop and close** lets the clean stop safely before Bosun closes. The same goes for anything else that changes the PC: a setting, a startup entry, a schedule, a restore point or Optimize. A survey or a scan never holds the page.

| Item | What it removes |
| --- | --- |
| Temporary files | The contents of your temp folder and the Windows temp folder. **Keep files from the last 24 hours** is on by default, so an installer waiting on a restart keeps its files; turn it off to clear everything that is not in use. |
| Prefetch data | The `*.pf` and `*.db` files in `%WINDIR%\Prefetch`, which record which programs ran and when. Windows rebuilds them as programs start. Needs admin. |
| Recent items and jump lists | The shortcuts in `%APPDATA%\Microsoft\Windows\Recent` (including the jump lists in Start and the taskbar) and Office's recent list. Items pinned to a jump list go too, which is why it is Medium and off by default. Settings and saved sign-ins are not touched. |
| Clipboard | Whatever is copied now, and the Win+V clipboard history when it is turned on. Windows keeps pinned history items. |
| DNS cache | The names of sites and servers this PC looked up recently (`ipconfig /flushdns`). The survey shows how many are cached. |
| Folder history (ShellBags) | The `Bags` and `BagMRU` keys under `HKCU` where Explorer remembers every folder you opened, including on USB and network drives that are long gone. Explorer also forgets each folder's view settings, so it is Medium and off by default. It fully takes effect after you sign out. |
| Run box history | The commands typed into Win+R (`RunMRU`). |
| Explorer search and address history | Searches typed into File Explorer (`WordWheelQuery`) and paths typed into its address bar (`TypedPaths`). |
| Program name cache (MUICache) | The list of paths and display names of programs that have run on your account. Windows fills it again as programs run. |
| Deep scan | Searches your profile, or the folders listed under **Folders...**, for leftovers that tools make again on their own. Each kind is its own option: project `node_modules` folders (only next to a `package.json`), Python virtual environments (only a folder that holds nothing but the venv), `__pycache__`, Angular's `.angular` cache, Vim swap files (left alone while Vim runs), `Thumbs.db`, `.DS_Store` and Office temp files, and backup copies (`*.bak`, `name.ext~`). It never goes inside AppData, a profile's dot-folders, `.git`, Windows, Program Files, links or Never touch folders, nor inside a dependency folder it leaves. Folders synced by OneDrive and the like are searched only when the last option is ticked or when you add one to the list yourself: a deletion there also reaches the cloud copy, and files kept only in the cloud are never touched. The arrow shows what the survey found, by kind and biggest folders first; right-click and **Found items...** lists all of it, opens any of it in Explorer, and adds what you pick to **Never touch**. Medium and off by default. |
| Wipe free space | Overwrites the free space of the drives you tick, so files deleted earlier cannot be recovered. It works in a new hidden folder at the root of the drive, keeps 512 MB free throughout, never touches existing files, and removes its own files when it finishes or when you stop it. It is slow (it writes the whole free space once), High risk, off by default, and asks again before it starts. On an SSD, Windows and the drive may keep copies it cannot reach; **Retrim afterwards** (on by default) lets the drive discard the fill. Needs admin. |
| Recycle Bin | Empties the Recycle Bin on every drive, through Windows. What was in it cannot be restored afterwards, so it is Medium and off by default. |
| Thumbnail and icon cache | The `thumbcache_*.db` and `iconcache_*.db` files Explorer keeps for picture previews and icons. Explorer holds most of them open, so those are left and counted; they go after you sign out and run it again. |
| Crash dumps | Memory dumps saved when a program crashed (`%LOCALAPPDATA%\CrashDumps`) or Windows did (`%WINDIR%\Minidump` and `MEMORY.DMP`, which need admin). They can hold whatever was in memory at the time. |
| Error reports | Windows Error Reporting files in `ReportArchive` and `ReportQueue`, for your account and (with admin) for the PC. |
| Graphics shader caches | Compiled shaders kept by DirectX (`D3DSCache`) and the NVIDIA, AMD and Intel drivers under `%LOCALAPPDATA%`. They rebuild themselves; games may stutter once while they do. |
| Browser caches | Only the `Cache`, `Code Cache` and `GPUCache` folders of each Edge, Chrome, Brave and Vivaldi profile, and Firefox's `cache2`. Never cookies, history, saved passwords or open tabs, so you stay signed in. A browser that is open is skipped; close it to clean it. |
| App caches | The `Cache`, `Code Cache` and `GPUCache` folders of Discord, VS Code, Teams (classic) and Slack. Sign-ins and settings stay. An app that is open is skipped. |
| Claude Code data | What Claude Code leaves in `%USERPROFILE%\.claude`: shell snapshots, caches, config backups, telemetry that failed to send, and the scratch of past sessions. Two options go further, both off by default: **Old file checkpoints** (`file-history`, which rewind uses) and **Old conversations** (`projects\*\<session>.jsonl` with its folder, which `claude --resume` reopens). Settings, `CLAUDE.md`, memory folders, skills, agents, plugins and prompt history are never touched. **Keep anything from the last 24 hours** is on by default, and whatever happens, nothing newer than the oldest running Claude is touched; a session is kept or removed as a whole. Medium and off by default. |
| Delivery Optimization cache | Pieces of Windows and Microsoft Store updates kept to share with other PCs, cleared with Windows' own `Delete-DeliveryOptimizationCache`. Needs admin. |
| Windows Update downloads | Update files already downloaded to `%WINDIR%\SoftwareDistribution\Download`. Windows Update and BITS are stopped while it runs and started again afterwards; it is skipped while an update is installing. An update that was waiting downloads again, so it is Medium and off by default. Needs admin. |
| Old Windows components | Superseded component versions kept after updates, removed with `DISM /StartComponentCleanup`. The survey runs DISM's own analysis. It is slow, and installed updates cannot be uninstalled afterwards, so it is Medium and off by default. Needs admin. |
| Program use counts (UserAssist) | The `Count` values under `UserAssist`, where Explorer records how often and when each program and shortcut was opened. |
| Recent files lists | `RecentDocs`, and the `OpenSavePidlMRU` and `LastVisitedPidlMRU` lists behind the Open and Save dialogs of every program. |
| Event logs | The logs in Event Viewer, cleared through the event log service, the same way as its **Clear Log...**: the Windows logs (Application, System, Setup, Forwarded Events) and every Administrative and Operational log under Applications and Services. The **Security log** (sign-ins and audit records) is its own option, off by default. Analytic and Debug logs are left. Windows writes one event in each cleared log saying it was cleared. Troubleshooting and security tools rely on these logs, so it is High, off by default, and asks again before it starts. Needs admin. |
| Activity history | Windows' timeline database (`ActivitiesCache.db`) of apps, files and sites used. The service that keeps it is usually holding it, so it is often freed only after you sign out; Medium and off by default. |

Bosun never follows a link out of the folder it is cleaning. Each file is opened and its real location checked before it is deleted through that same handle, and folders such as your profile, Windows or Program Files are refused outright.

![Deep scan after a survey, with its options and what it found](docs/screenshots/11-deep-scan.png)

![Found items: everything Deep scan found, biggest first](docs/screenshots/12-found-items.png)

**Folders.** **Folders...** at the top of the page holds two lists: where **Deep scan** looks (your profile until you change it), and **Never touch**, folders Hygiene must leave alone. Nothing inside them is counted or deleted by any item, including scheduled cleans, and a folder reached through a link or a short name is recognised as the same folder. Changing the list asks for a new survey before **Clean** is enabled again.

**Admin rights.** Bosun itself runs as you. The first time a survey or clean includes a part that needs admin, Windows asks once (UAC), and Bosun starts a second copy of itself with admin rights for the rest of the session. That copy only accepts the names of Bosun's own built-in items over a private channel, never commands or paths to clean (the only paths it is given are your Never touch folders, which can only make it leave more alone), and it closes when Bosun closes. If you say no, the parts that need admin are skipped and the rest still runs.

`Bosun.exe --survey hygiene.temp-files,hygiene.clear-prefetch` prints a survey of the named items without opening the window. It never cleans.

**Plans.** A plan is a saved selection: the ticked items, their options, and whether to make a restore point first. Tick what you want, then **Plans**, **Save the ticked items as**, and pick Plan 1 to 9; **Load** ticks a plan's items again. Each plan runs from the command line without opening the window:

```
Bosun.exe --execute1             clean with Plan 1
Bosun.exe --execute2 --dry-run   count only, change nothing
Bosun.exe --plans                list the saved plans
```

A plan run from the command line does not stop for a survey, so survey it in the window first, or with `--dry-run`. Parts that need admin ask once (UAC) unless the console is already elevated. Every item it cleans is written to the Logbook. The exit code is 0 when everything ran, 1 when an item failed and 2 when the plan is not saved. Bosun is a windowed program, so in `cmd` use `start /wait Bosun.exe --execute1` when a script needs to wait for it.

### Rigging

Rigging holds Windows settings and background parts. **Stop recording** lists the settings that keep a record of what you do. Each one shows whether it is recording and has one button. Stopping asks first, and Bosun keeps the values from before (in `HKCU\Software\Bosun\Undo`), so **Turn back on** puts back exactly what was there. Changing these needs admin.

![Rigging: schedules and the settings that record what you do](docs/screenshots/07-rigging.png)

| Setting | What stopping it does |
| --- | --- |
| Prefetch and SysMain | Sets `EnablePrefetcher` and `EnableSuperfetch` to 0 and disables the SysMain service, so Windows stops recording which programs start and when. Programs may take a little longer to start. |
| Fast Startup | Sets `HiberbootEnabled` to 0, so shutting down no longer saves the running session to disk and every start is a clean cold boot. It has no effect while hibernation is off. |
| Hibernation | Runs `powercfg /hibernate off`, which removes `hiberfil.sys` (a copy of memory, often several GB) and also turns off Fast Startup. Turning it back on runs `powercfg /hibernate on`. |

**Starts with Windows** lists what starts when you sign in: the `Run` entries for your account and for all users (64- and 32-bit), and the Startup folders. Each row shows the program and its publisher, whether it is on, and a button to turn it off or on. Bosun uses the same on/off flags as Task Manager's Startup apps page (`StartupApproved`), so it never deletes an entry and both tools always agree. Entries for all users need admin. **Show startup delays** reads Windows' own record of programs that slowed the boot (the Diagnostics-Performance log, which needs admin) and adds the last delay to each matching row.

Below that are read-only lists, each filled when you click **Show**:

- **Services that start automatically**: services set to Automatic that are not Microsoft's, with their publisher, program and whether they are running. A service with no publisher is tagged in orange.
- **Scheduled tasks**: tasks outside Windows' own folder that are not Microsoft's, with their folder, publisher, program and next run, or Disabled. Some tasks are visible to administrators only.

**Schedules** run a chain of steps on their own: once, every day, every week on the days you pick, or at sign-in. **New schedule** opens the editor: a name, when it runs, and the steps in order (as many as you need):

| Step | Does |
| --- | --- |
| Clean the items ticked in Hygiene | Cleans the items ticked in Hygiene when the step is added, with their options |
| Clean with Plan 1 (to 9) | A saved plan's items and options as they are when the step is added, after a restore point if the plan makes one |
| Make a restore point | As in Anchors |
| Bring all windows to the main display | As Bring all in Display |
| Wait | 1 to 240 minutes |
| Optimize a drive | As Optimize in Hull |
| Shut down, Restart | With a 60-second warning from Windows; `shutdown /a` cancels |
| Sleep, Sign out | Right away |

Steps after Shut down, Restart or Sign out never run, and the editor says so. Each schedule shows when it runs next and what its last run did; **Run now** starts it at once.

A schedule that shuts down, restarts, sleeps or signs out runs only if the PC is on at its time. If the PC was off then, the run is skipped, not made up at the next start. Other schedules run as soon as they can after a missed time.

A plan can be scheduled from the command line too (this asks for admin once, like saving a schedule in the window):

```
Bosun.exe --schedule1 23:00 --shutdown                 every day at 23:00: Plan 1, then shut down
Bosun.exe --schedule2 02:30 --weekly Sat,Sun           Plan 2 on weekends
Bosun.exe --schedule1 18:00 --once --restart           today at 18:00 (or tomorrow if that has passed)
Bosun.exe --schedule1 23:00 --once 2026-12-24 --sleep  on that date
Bosun.exe --schedules                                  list the schedules
Bosun.exe --unschedule "Plan 1 shutdown 2300"          delete one
```

Without `--daily`, `--weekly` or `--once` it runs every day. The schedule is named after the plan, the last step and the time unless `--name` gives it a name. Like the editor's plan step, it keeps a copy of the plan as it is now.

Each schedule is a task in Task Scheduler's `\Bosun` folder that runs with your account's highest rights while you are signed in (a locked PC counts), so saving one needs admin. Bosun writes the task itself: the program is always this `Bosun.exe`, and the steps are stored only in the task, which only an administrator can change. If you move `Bosun.exe`, save its schedules again. The editor's copy is kept in `%LOCALAPPDATA%\Bosun\schedules.json`.

![The schedule editor](docs/screenshots/08-schedule.png)

### Anchors

Anchors makes System Restore points, so a change can be undone from Windows' own **System Restore**. **Make a restore point** creates one (needs admin). Hygiene has a **Make a restore point first** box, ticked by default whenever a Medium or High item is selected.

![Anchors, with the list of restore points](docs/screenshots/09-anchors.png)

**Show restore points** lists the existing ones, newest first, with what made them and how much space System Restore uses (reading the list needs admin, so it waits for the button). **Open System Restore** starts Windows' own tool to roll back.

- Bosun makes restore points and never deletes one.
- If System Protection is off for the system drive, Bosun says so and does not turn it on.
- Windows makes at most one restore point a day by default. When it skips one, Bosun says so rather than claiming it worked.

### Hull

Hull is about the disks. **Drives** shows one bar per drive with its free space, size, file system and whether it is an SSD or a hard disk; the bar turns orange below 10% free. **Optimize** on a drive runs Windows' own `defrag`: a retrim (`/L`) on an SSD, or `/O` on a hard disk (needs admin). The Home tile shows the system drive's free space.

![Hull: drives, disk health and system files](docs/screenshots/10-hull.png)

**Disk health** lists each physical disk (model, NVMe/SATA/USB, SSD or hard disk, size) with the health Windows reports for it. **Show wear and temperature** reads the disks' reliability counters (needs admin): how worn an SSD is, its temperature, hours powered on and any unrecoverable read errors. Some disks, especially USB and virtual ones, report none.

**Big folders** finds what takes space. **Scan...** picks your profile or a drive and adds up every folder in the background (links are not followed, and **Stop** ends it). The 20 largest folders inside are listed with a bar against the total; click one to look inside it, **Up** to go back, and **Open** to show it in Explorer. It reads only; nothing is moved or deleted.

**System files** shows the size of Windows' own big files at each drive root: `pagefile.sys` (virtual memory), `hiberfil.sys` (hibernation; **Hibernation settings** goes to the switch in Rigging that removes it) and `swapfile.sys`.

### Logbook

The **Logbook** link under the tiles on Home (or `Bosun.exe logbook`) opens an optional record of what Bosun did. It is off by default. When on, each action adds one line to `%LOCALAPPDATA%\Bosun\logbook.txt`, for example `2026-12-05T21:14:03Z hygiene.temp-files ok 812 items 1.7 GB in-use 14`. It holds counts and sizes only: never file names, window titles or registry values. **Clear** deletes the file.

## Keyboard

| Key | Does |
| --- | --- |
| Ctrl+1 to Ctrl+9 | Open the job with that number on Home |
| Esc or Alt+Left | Back to Home (in Display, clears the search first) |
| Arrow keys | On Home, move between tiles |
| Enter | On Home, open the tile. In Display, move the selected window |
| Ctrl+F | Search |
| Ctrl+I | In Display, show each monitor's label on it |
| Down | From the search box, go to the list |
| Left / Right | On the monitor map, pick the next monitor |
| F5 | Refresh the list |
| Ctrl+A / Ctrl+Shift+A | In Hygiene, select all / deselect all |
| Space | In Hygiene, tick or untick the focused item |
| Menu key or Shift+F10 | In Hygiene, the focused item's menu |

The list also refreshes each time you switch back to Bosun.

Right-click works on Hygiene items (select, select only this, survey only this, details, reset its options, copy the result, and for Deep scan the found items), on Startup entries (turn on or off, open file location, copy command) and on schedules (edit, run now, copy steps, delete).

## What a move does

- A minimized window is restored first.
- A maximized window comes back maximized on the new monitor.
- Any other window keeps its size, shrunk only if it is bigger than the new monitor, and is centred there.
- Bosun itself always opens on the main display.

## Limits

- Windows will not let a normal program move a window that runs as administrator. Bosun says so when it happens; right-click `Bosun.exe` and choose **Run as administrator** for those.
- Bosun keeps its settings (colours, the Hygiene selection and options, when it last cleaned, and the values saved by Stop recording) in the registry under `HKCU\Software\Bosun`. The only files it writes of its own are the logbook (when you turn it on), saved window layouts and schedules (when you save one), all in `%LOCALAPPDATA%\Bosun`, plus a task per schedule in Task Scheduler. It makes no network connections. It does not stay running: open it when you need it.
- Not tested with games in exclusive full screen.

## Build

```
build.cmd
```

It uses the C# compiler that comes with Windows (`%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe`), so there is nothing to install. It draws the icon from `src/Logo.cs` with `src/MakeIcon.cs`, then compiles the files in `src/` into `Bosun.exe`, referencing only assemblies and Windows Runtime metadata that are part of Windows. Last, it builds `BosunSetup.exe` from `src/Setup.cs`, with `Bosun.exe` and `LICENSE` inside it. The version for both is in `src/Version.cs`.

| File | Holds |
| --- | --- |
| `Bosun.cs` | Win32 calls, settings, theme, shared controls, the entry point |
| `Shell.cs` | The window frame and Home |
| `Display.cs` | Display, Identify and window layouts |
| `Hygiene.cs` | Hygiene: the safe file and registry cleaning, most cleaners, the page |
| `DeepScan.cs`, `ClaudeCode.cs`, `EventLogs.cs` | The Deep scan, Claude Code data and Event logs cleaners |
| `Folders.cs`, `Found.cs`, `Plans.cs` | The Folders and Found items windows, right-click menus, saved plans and the command line |
| `Elevation.cs` | The admin helper and its pipe |
| `Rigging.cs`, `Startup.cs`, `Glance.cs`, `Schedule.cs` | Rigging: switches, startup entries, the read-only lists, schedules |
| `Anchors.cs`, `Hull.cs`, `Logbook.cs` | Anchors, Hull and the logbook |

## License

[MIT](LICENSE)
