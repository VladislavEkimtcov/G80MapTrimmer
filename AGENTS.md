# G80 Map Trimmer: rules for anyone who changes it

- **Never commit map data**, pictures of real map data, files from a card, or anything about a person's car or trips. Pictures come from the made-up card (`tests/make_card.py`), taken with `--fake-drives <dir> --config-dir <dir> --screenshot-tour <dir>`.
- **The two apps do the same.** A change in `mac/Core` or `mac/App` goes into the file of the same name in `windows/`, in the same commit. `tests/expected/*.txt` is what both must write; make it new with `build/mac/tests --repo . --write-expected`, then run the Windows tests against it.
- **Safety rules, do not weaken them** (`Work.swift`, `Work.cs`):
  1. files that start a system update (`trigger` in `shared/catalog.json`) leave a card first and return last;
  2. a trimmed card never holds a file of the part `update`;
  3. the source is never the card that is written;
  4. a backup is checked completely before a restore changes the card;
  5. the marker says `writing` until everything was read back.
- **What a card holds** is decided only by `shared/catalog.json`. The last pattern takes everything, so no file is ever without a place.
- Map: `RoadMap`. Levels 0 to 4 stay whole, 5 to 7 are cut tile by tile; a tile that goes becomes the empty tile the map itself uses. Search: `Search`. The files keep their size and addresses; blocks nobody points to any more become zeros, which pack to almost nothing.
- Windows: C# 5, only what .NET Framework 4.8 carries, no packages, no administrator rights. Mac: `swiftc` only, macOS 11.
- Before a commit: `mac/build.sh --disk-image` and `windows\build.cmd`.
- Release: raise `VERSION`, push, then push the tag `v<VERSION>`; the workflow builds both and adds the files. **The names `G80MapTrimmer-macOS.zip` and `G80MapTrimmer.exe` never change:** installed copies ask for them.
- Agents of the owner push to `main`. Guests: pull requests.
