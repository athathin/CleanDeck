# Changelog

What changed in each version of CleanDeck. The newest version is always on the
[releases page](https://github.com/athathin/CleanDeck/releases/latest), and CleanDeck installs it by itself (Settings › System).

## 0.3.11 (30 Dec 2026)

Fixed:
- Clicking a column's header sorts the list on every page. Clean up and History only turned the arrow around, some columns of
  Services sorted by name instead, and "Several versions" ignored the click.
- Sorted by size, programs whose size is worked out later move to their place too.

New:
- Every column can be sorted: Version, Status, Command, Found, When and What as well. Rows with nothing in that column stay at the end.
- Sorting keeps the rows you had selected.

## 0.3.10 (30 Dec 2026)

Fixed:
- Clean up finds the memory dumps Windows writes when a driver hangs (LiveKernelReports, often several GB), the crash dumps of
  Windows' own services, and the services' temp folders.

## 0.3.9 (27 Dec 2026)

New:
- Folders and "Show in folder" open in the program you use for folders, if that isn't File Explorer.

Fixed:
- A settings or data file that another program holds open for a moment no longer makes CleanDeck start empty, and a damaged one is kept as a copy.
- When something is too big for the Recycle Bin, or its drive has none, Windows asks before it is deleted for good.

## 0.3.8 (24 Dec 2026)

Security:
- Updates are only installed when they carry the developer's signature. A file that somebody else puts on CleanDeck's GitHub page is never
  installed; Settings › System then says so.
- As administrator, CleanDeck keeps the files it unpacks in a folder that other programs can't change.

New:
- Settings › System › Administrator rights: a switch for starting CleanDeck as administrator, and a "Restart as administrator" button.

## 0.3.7 (23 Dec 2026)

New:
- Settings › System › Shortcuts: switches that put CleanDeck on the desktop and in the Start menu, or take it away again.

## 0.3.6 (22 Dec 2026)

Changed:
- Reading the list of installed programs lets go of the Windows registry right away, so CleanDeck holds on to less.

## 0.3.5 (22 Dec 2026)

Fixed:
- Removing a folder on another drive while one of its files is in use no longer loses the backup of the files already
  removed: it stays in History and can be put back.
- Put back can be tried again for whatever couldn't go back the first time.
- Clean up leaves files alone that arrived in the temp folder today, also when they carry an old date (an installer's
  unpacked files), and finds old installers in a Downloads folder that was moved.
- An update whose download stalls no longer keeps CleanDeck from opening: after 30 seconds without any data it gives up, CleanDeck starts
  as it is, and the update is tried again later.

## 0.3.4 (21 Dec 2026)

Fixed:
- Clean up found far less than other cleaners on the same PC. It now also looks in:
  - **Old copies of unpacked apps**: every new version of a .NET app (the Deck apps too) unpacks itself again into
    the temp folder, and the old copies stayed, often over 100 MB each. Copies no app is using go; each app's newest
    copy stays, and so does any copy an app is running from.
  - **Windows' SystemTemp folder**: newer Windows 11 keeps its own temporary files there (installers leave big
    leftovers in it). It's part of "Windows' temporary files", older than a day.
  - **Finished Windows update logs** (CBS "CbsPersist" logs) after a day, not a week.
- A file two places both cover is counted once.

## 0.3.3 (20 Dec 2026)

Fixed:
- After an uninstall, the leftover scan now also finds what Windows itself keeps about the program: crash dumps
  (AppData\Local\CrashDumps), Windows error reports, and Prefetch launch-cache files. They are matched by the
  program's own exe names, which are read before the uninstaller runs.
- An installer in Downloads that looks like the one the program came from is offered too (unticked, so it's only
  removed when you tick it).

## 0.3.2 (19 Dec 2026)

Fixed:
- The Settings window is now a normal window: it has its own taskbar button, other windows can go in front of it,
  and minimizing it sends it to the taskbar instead of a small bar at the bottom of the screen. It still opens
  over CleanDeck's window and closes with it.

## 0.3.1 (19 Dec 2026)

Bug fixes:
- The list no longer turns white while a program is being uninstalled (or anything else is running); it stays in the
  app's look.

Changed:
- A new theme shows at once, no restart needed: the windows, the lists and the title bars change as soon as you pick
  it, and Follow Windows follows Windows as it changes.

## 0.3.0 (13 Dec 2026)

New:
- A light theme. Settings › Appearance picks Dark, Light or Follow Windows; the new look comes with the next start
  (Restart now does it at once). The title bar and the tray menu follow it too.
- Settings are a window of their own, laid out like GameDeck's: sections on the left (General and Backups),
  then Appearance, System and Support, the same in every Deck app.
- Uninstall in Settings › System. With AppDeck installed it does it (and keeps its list right); without it, CleanDeck removes
  itself: its shortcuts and start-up entry go, and its folder (and, if you tick it, its data) go to the Recycle Bin.
- Settings › Support: Donate with PayPal, the GitHub page, and Report a problem.

## 0.2.1 (13 Dec 2026)

Bug fixes:
- Updates and release notes work even when GitHub's limit is reached. GitHub answers the Deck apps' questions only 60
  times an hour per PC, for all of them together; after that CleanDeck said "GitHub couldn't be reached" and the release notes
  couldn't be read. It now reads the newest version from GitHub's release page and the notes from the changelog, which
  have no such limit.

## 0.2.0 (13 Dec 2026)

New:
- **Clean up finds more**: the thumbnail cache, the old Internet cache and Store apps' web caches and temp files,
  Windows log files older than a week (as administrator), Firefox, Opera and Vivaldi caches, and an "App caches" row
  for Discord, Spotify, Teams, Slack and Steam's store pages (not ticked at first). Temporary files younger than a
  day are still left alone, as a program may be using them.

Bug fixes:
- Cleaning "Temporary files" no longer turns CleanDeck's window white. It also deleted the files .NET apps (CleanDeck
  and the other Deck apps among them) unpack into the temp folder when they start; those are now always left alone.
- Tick boxes are in the app's own look (rounded, dark, purple when ticked) instead of Windows' white squares.

## 0.1.1 (13 Dec 2026)

Bug fixes:
- The release notes window shows its ✕ (close) button properly again: it was cut down to a "›".

## 0.1.0 (13 Dec 2026)

The first release on GitHub. Version numbers start again from 0.1.0 here.

New:
- **Updates**: CleanDeck installs new versions from GitHub by itself, when it starts and once a day while it waits in
  the tray (Settings › Updates, on by default). Check now, any time, from the same card.
- **Release notes** after each update: what changed, as updates and bug fixes, with a link to report a bug, request a
  feature, or share a thought. Settings › Updates shows them again, or turns them off.
