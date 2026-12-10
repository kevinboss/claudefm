---
name: release
description: Tag and publish a new GitHub release, triggering the publish workflow (builds the Linux and Windows executables, then updates claudefm-bin on the AUR and kevinboss.claudefm on winget)
user-invocable: true
---

# Release skill

Bumps the version, tags it and publishes a GitHub release. This triggers:
- `publish.yaml` — builds the linux-x64 and win-x64 self-contained executables with `build.sh` and `build.ps1`, uploads the tarball, the zip, `claudefm.exe` and `SHA256SUMS`
- `aur.yml` — updates the AUR `claudefm-bin` package
- `winget.yml` — submits an update PR to `microsoft/winget-pkgs` for `kevinboss.claudefm`

`aur.yml` and `winget.yml` run only for full releases, not for pre-releases.

## 1. Validate preconditions
Run these in parallel:
- `git status` — working tree must be clean
- `git rev-parse --abbrev-ref HEAD` — must be on `main`
- `git fetch origin && git status -sb` — must be up to date with `origin/main`
- `gh secret list --repo kevinboss/claudefm` — confirm `AUR_SSH_PRIVATE_KEY` and `WINGET_TOKEN` are present
- `git tag --list 'v*' --sort=-v:refname | head -5` — show recent versions to help pick next

If any check fails, stop and report. Do not create the tag.

The repository is public: tag, push and publish only outside working hours (Monday to Friday, 08:00 to 18:00 Europe/Zurich), and never push a commit dated later than now.

## 2. Determine the version
- If the user passed a version as an argument (e.g. `/release v0.2.0` or `/release 0.2.0`), use it
- Otherwise, propose the next version based on the latest tag and the nature of commits since then (patch vs minor vs major)
- Tag format must be `vMAJOR.MINOR.PATCH` (SemVer with `v` prefix)
- Refuse to reuse an existing tag

To test the workflow without touching the AUR or winget, publish a pre-release such as `v0.2.0-rc1` with `gh release create ... --prerelease`, check its assets, then delete the release and its tag.

## 3. Bump the version
Set `<Version>` in `src/ClaudeFm.csproj` to the new version, so local builds print it too, and commit it with the `commit` skill as `chore: release v<version>`.

## 4. Create and push the tag
```bash
git push origin main
git tag v<version>
git push origin v<version>
```

Do NOT amend or move an existing tag. Always create a new version.

## 5. Create the GitHub release
```bash
gh release create v<version> --title "v<version>" --generate-notes
```

This marks the release as `published`, which triggers the publish workflow.

## 6. Monitor the workflow
```bash
gh run watch --repo kevinboss/claudefm
```
Or poll with `gh run list --workflow publish.yaml --limit 1`.

Report back:
- Release URL: `https://github.com/kevinboss/claudefm/releases/tag/v<version>`
- Expected tarball asset name: `claudefm-v<version>-linux-x64.tar.gz`
- AUR package URL: `https://aur.archlinux.org/packages/claudefm-bin`
- The winget PR in `microsoft/winget-pkgs`, which waits for moderation

## Important
- Never force-push a tag
- If the workflow fails, diagnose and either re-run the failed job or, if the tag is wrong, delete and recreate rather than amend
- Deleting a published release on GitHub is recoverable. Deleting a pushed git tag requires `git push origin --delete v<version>`, so only do this if explicitly asked.
- AUR pushes are not reversible without pkgrel bumps. A failed AUR publish is safe to re-run once the underlying issue is fixed.
