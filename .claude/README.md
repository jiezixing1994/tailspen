# Brainmaxxing in this repository

Notes and skills for Claude, from [poteto/brainmaxxing](https://github.com/poteto/brainmaxxing) at commit `ec4d8e4` (MIT, see `BRAINMAXXING-LICENSE`). It is not part of the tailspen app and is not built or shipped with it.

## What is where

- `brain/`: the notes, as plain Markdown. Starts with 16 engineering principles.
- `.claude/skills/`: `/reflect` saves lessons from a session, `/meditate` tidies the notes, `/ruminate` searches past conversations, `/plan` splits up work, `/review` reviews it. `brain` holds the rules for writing notes.
- `.claude/hooks/inject-brain.sh`: shows Claude the list of notes when a session starts, is cleared or is compacted.
- `.claude/hooks/auto-index-brain.sh`: rebuilds `brain/index.md` when a note is added or removed.

The hooks only read and write inside `brain/`. Nothing here uses the network.

## Changed from the original, and why

- Skills are in `.claude/skills/`, not `.agents/skills/`, because that is where Claude Code loads project skills from. Paths inside the skills were updated to match.
- The index hook runs after `Edit`, `Write`, `Bash` and `PowerShell`. The original matcher was `brain/`, but matchers compare tool names, so it never ran.
- The index hook skips only `brain/index.md`. The original skipped every `index.md`, so its first run dropped the link to `plans/index`.
- The index hook lists each note once. The original listed `principles` twice, so it never saw the index as current and rewrote it on every run.
- The index hook works from inside `brain/`. The original used the project path as a search pattern, so a folder name with characters such as `[` emptied the index. It also stopped with an error when `brain/` had no subfolders.
- The start hook also runs after a clear or a compaction, when the list would otherwise be lost.
- `/plan` and `/review` no longer look for and install other skills. Z approves installs first.
- `/meditate` asks Z before touching `CLAUDE.md`, or Claude's own memory files (which git cannot restore).
- `/ruminate` reads and writes UTF-8, so it does not fail on Windows' default text encoding, and keeps extracted conversations outside the repository.
- Added: the "Which rules win" section in `CLAUDE.md`, `brain/.gitignore`, and `.claude/.gitattributes` (keeps Unix line endings in the scripts).

## Good to know

- On Windows the hooks need Git for Windows, because they are Bash scripts.
- Claude Code runs the hooks only in a folder you have trusted.
- `/plan` and `/review` share names with Claude Code's own commands and can replace them here. The built-in review is still `/code-review`.

To update, compare with the original and keep these changes.
