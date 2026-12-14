# claudefm

## Git history

The history on `main` was rebuilt into topic commits.
From now on, add normal commits on top of `main`.
Do not rewrite history or force-push unless the user says "fixup".

When the user says "fixup", fold the named changes into the topic commits they belong to and force-push.
Put each doc or section into the commit that adds its topic.
Every commit must still build, and every link must resolve in that commit.

## Commits

- Commit messages follow the `commit` skill (Conventional Commits).
- Never stage recordings, dumps or anything from the clips folder.
- Scopes:
  - `scene`: scene characters (AsciiAnalyzer, GlyphNet, ScrollFollow, SceneRecall, SceneFill, FillHold, EdgeFill).
  - `crab`: finding and drawing the crab (CrabTracker, CrabSprite, CrabNet).
  - `title`: the now-playing title (NowPlaying, ticker templates).
  - `player`: stream, decoding, sound, terminal output and keys (StreamSource, MediaDecoder, AudioOutput, TerminalRenderer, Player).
  - `window`: keeping the window on top and removing its frame (WindowPin).
  - `zen`: zen mode and the `zen` command.
  - `stats`: `--stats`, the debug line, `tools/stats.py`, `tools/record-stats.ps1`.
  - `tools`: training and generator scripts in `tools/` and `docs/demo.py`.
  - `build`: `build.sh`, `build.ps1`, the project file, FFmpeg loading.
  - `icon`: the program icon and `tools/icon.py`.
  - `packaging`: `packaging/` (desktop entry, AUR package).
- `.githooks/pre-commit` formats the staged C#, project and XAML files with CSharpier and only checks those with unstaged changes. CI fails on unformatted files. Enable the hook once per clone with `git config core.hooksPath .githooks`.

## Releases

- Releases follow the `release` skill.
  The workflows take the version from the tag, so a release needs no commit.

## Docs

The docs follow the Diátaxis split: `README.md` (overview), `docs/usage.md` (reference), `docs/how-to.md` (how-to guides), `docs/design/` (explanation), `CONTRIBUTING.md` (building, testing, pull requests and repository layout) and the READMEs in `tools/` (how to retrain the networks and rebuild the generated files, next to their scripts).
