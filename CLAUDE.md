# claudefm

## Git history

The history on `main` was rebuilt into topic commits.
From now on, add normal commits on top of `main`.
Do not rewrite history or force-push unless the user says "fixup".

When the user says "fixup", fold the named changes into the topic commits they belong to and force-push.
Put each doc or section into the commit that adds its topic.
Every commit must still build, and every link must resolve in that commit.

Commit messages follow the `commit` skill (Conventional Commits, subject only), and releases follow the `release` skill.

## Docs

The docs follow the Diátaxis split: `README.md` (overview), `docs/usage.md` (reference), `docs/how-to.md` (how-to guides), `docs/design/` (explanation) and `CONTRIBUTING.md` (contributor how-to and repository layout).
