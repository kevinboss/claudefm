---
name: commit
description: Create a conventional commit for staged and unstaged changes
user-invocable: true
---

# Commit skill

## 1. Gather context
Run these in parallel:
- `git status` (never use `-uall`)
- `git diff` and `git diff --cached` to see all changes
- `git log --oneline -10` to match existing commit style

## 2. Stage files
- Stage relevant files by name. Never use `git add -A` or `git add .`
- Never stage files that may contain secrets (`.env`, tokens, credentials)
- Never stage recordings, dumps or anything from the clips folder

## 3. Propose commits
- If changes span multiple logical units, propose splitting into separate commits
- Show the user a numbered list of proposed commits with: message, files, and rationale
- Wait for user approval before proceeding

## 4. Write a conventional commit message

Format: `<type>(<scope>): <short description>`

**Types:**
- `feat` — new feature or capability
- `fix` — bug fix
- `refactor` — code change that neither fixes a bug nor adds a feature
- `docs` — documentation only
- `style` — formatting, whitespace, no code change
- `test` — adding or updating tests
- `chore` — build config, dependencies, tooling
- `perf` — performance improvement
- `ci` — CI/CD pipeline changes

**Scopes (project-specific):**
- `scene` — scene characters: AsciiAnalyzer, GlyphNet, ScrollFollow, SceneFill, FillHold, EdgeFill
- `crab` — finding and drawing the crab: CrabTracker, CrabSprite, CrabNet
- `title` — the now-playing title: NowPlaying, ticker templates
- `player` — stream, decoding, sound, terminal output and keys: StreamSource, MediaDecoder, AudioOutput, TerminalRenderer, Player
- `window` — keeping the window on top and removing its frame: WindowPin
- `zen` — zen mode and the `zen` command
- `stats` — `--stats`, the debug line, `tools/stats.py`, `tools/record-stats.ps1`
- `tools` — training and generator scripts in `tools/` and `docs/demo.py`
- `build` — `build.sh`, `build.ps1`, the project file, FFmpeg loading
- `icon` — the program icon and `tools/icon.py`
- `packaging` — `packaging/` (desktop entry, AUR package)

Scope is optional. Omit it if the change spans many areas.

**Rules:**
- Subject line only, with nothing after it
- Subject line under 72 characters
- Imperative mood ("add", not "added" or "adds")
- No period at the end of the subject

## 5. Commit
```bash
git commit -m "type(scope): subject line here"
```

## 6. Verify
Run `git status` after committing to confirm success.

## Important
- NEVER amend unless explicitly asked. Always create new commits (a "fixup" from the user is the exception described in `CLAUDE.md`).
- NEVER push unless explicitly asked
- If a pre-commit hook fails, fix the issue and create a NEW commit (do not amend)
