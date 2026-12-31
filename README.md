# G80 Map Trimmer

Makes the navigation SD card of a Genesis G80 (2017 to 2020) smaller. You pick the area you drive in, the app keeps that part of the map and leaves out the rest. It also backs the card up and puts it back exactly as it was.

A full card holds about 27 GB. All of Illinois with 50 km around it, with search, is about 2.3 GB, or 1.4 GB without the driver assistance data.

![The window: Illinois is chosen on the map](docs/area.png)

*The pictures show a made-up card, not real map data.*

**Why?** The full map fills a 32 GB card. A small map leaves room on the same card for [G80 Apps](https://github.com/VladislavEkimtcov/g80-installer): CarPlay, other apps and your surround albums. Trim first, then add the apps. (Installer 0.8.1 and older says "This is not a map card" about a freshly trimmed card. That is wrong and harmless: go on, and check that CarPlay is ticked.)

## Download

| | |
|---|---|
| **Mac** (macOS 11 or later) | [G80MapTrimmer-macOS.zip](https://github.com/VladislavEkimtcov/G80MapTrimmer/releases/latest/download/G80MapTrimmer-macOS.zip) or the `.dmg` on the [release page](https://github.com/VladislavEkimtcov/G80MapTrimmer/releases/latest) |
| **Windows** (10 or 11) | [G80MapTrimmer.exe](https://github.com/VladislavEkimtcov/G80MapTrimmer/releases/latest/download/G80MapTrimmer.exe), one file, nothing to install |

The app has no paid certificate, so the first start needs one extra step:

- **Mac:** open it once, click **Done**, then **System Settings > Privacy & Security > Open Anyway**. Move it to *Applications* first, so that it can update itself.
- **Windows:** in the blue box click **More info**, then **Run anyway**. Keep the file in a folder of your own, not in *Program Files*, so that it can update itself.

After that it keeps itself up to date: it looks for a new version, downloads it, and starts with it the next time.

## How to use it

1. Take the navigation card out of the car and put it into the computer. The app shows what is on it.
2. Click **Back Up…** The whole card is copied to `G80 Map Backups` in your home folder, and the copy is checked. Keep it: it is your map.
3. On the map, click the states you want, or drag a box. The slider keeps some distance around it. Nothing chosen means the whole map stays.
4. Switch off what you do not need. The number at the bottom is the size of the new card (an estimate; the finished card can differ by about a tenth).
5. Click **Write Card…** The card is written, read back, checked and ejected. Put it into the car.

You can trim onto the original card (after the backup) or onto another one. A new card must be FAT32 with one MBR partition. **Restore…** makes the card exactly what it was when the backup was made.

## What can go

| | On a full card | Without it |
|---|---|---|
| Roads outside your area | up to 8 GB | The car knows only the main roads there. A route needs every road on its way. |
| Search outside your states | up to 6 GB | |
| Places (POIs) | | Categories are empty and names are not found. Signs on the map stay, and suggestions may still show names. |
| Addresses | | Streets and house numbers are not found. |
| Usual traffic | 3.5 GB | Arrival times get less exact. |
| Driver assistance data | 1 GB | Keep it if your car has Highway Driving Assist. |
| Places along the route | 0.8 GB | The "Along Route" list is empty. |
| Voice destinations | 0.7 GB | You cannot say an address. |
| Terrain and sky | 0.7 GB | No hills behind the map. |
| 3D buildings | 0.5 GB | No landmarks in 3D. |
| Junction pictures | 0.15 GB | No picture before a motorway exit. |
| Kia pictures | 0.15 GB | Nothing on a G80. |
| The car's system update | 5.3 GB | Always left out, see below. |

Speed limits come with the roads.

## What keeps the car safe

- **A trimmed card never holds the car's system update.** The files that start an update are the first to leave the card. On a restore they come back last, after everything else was read back and found right.
- A card is only written from a complete copy that is somewhere else. If this is your only copy, the app makes the backup first. Trimming without one takes a second button.
- A backup is checked file by file before the first byte of the card changes.
- If the work stops halfway, the card is marked as unfinished and the app says so.
- The app changes only the card you choose. It does not touch the car.

What was tested: cards made by the app run in an emulator of the car's head unit with the car's own navigation program (map, search, planning a route). A card cut in the same way was driven in one car, a 2017 to 2020 G80 with the North American map of November 2023. The official **November 2026 update** (map data of July 2026) was cut and run in the emulator on 2026-12-31: map, a 198-mile route and search work. It has not been driven yet. Other cars and other map versions are untested; a card with a layout the app does not know is refused. There is no warranty.

This is a private project, not connected with Genesis, Hyundai or the makers of the map. **It contains no map data** and downloads none: it works on the card you own. Do not share trimmed cards or backups, the map on them is licensed to you.

## For developers

Two native apps with the same core, written twice: `mac/` (Swift, AppKit) and `windows/` (C# 5, WPF on the .NET Framework 4.8 that Windows carries). `shared/` holds what both read: which files belong to what, and state borders and cities ([Natural Earth](https://www.naturalearthdata.com), public domain).

```
mac/build.sh              needs the Xcode command line tools
windows\build.cmd         needs nothing but Windows; the tests need Python 3
```

Both build scripts run the tests: `tests/make_card.py` makes a small card with invented content, both apps trim it, and both must write what `tests/expected/` says. See [AGENTS.md](AGENTS.md).

MIT licence.
