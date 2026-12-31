#!/bin/bash
# auto-index-brain.sh — PostToolUse hook
# Regenerates brain/index.md when brain/ files are added or removed.
# Emits bare wikilinks — no LLM-generated descriptions.

# Consume hook input
cat > /dev/null

set -euo pipefail

# Work from inside brain/ so the project path is never used as a pattern.
cd "${CLAUDE_PROJECT_DIR}/brain" 2>/dev/null || exit 0
INDEX="index.md"
[ -f "$INDEX" ] || exit 0

# All .md files except the root index.md — relative paths without .md extension
disk=$(find . -name "*.md" ! -path "./index.md" -type f \
    | sed 's|^\./||; s|\.md$||' \
    | sort)

# Wikilinks in current index
indexed=$(sed -n 's/.*\[\[\([^]]*\)\]\].*/\1/p' "$INDEX" | sort)

# Exit fast if nothing changed (no new/removed files)
[ "$disk" = "$indexed" ] && exit 0

# --- Drift detected, rebuild ---

# Emit a list of bare wikilinks
emit_files() {
    while IFS= read -r f; do
        [ -z "$f" ] && continue
        echo "- [[$f]]"
    done
}

# Collect all top-level directories
dirs=$(echo "$disk" | sed -n 's|/.*||p' | sort -u)

# Rebuild index
{
    echo "# Brain"
    for section in $dirs; do
        files=$(echo "$disk" | grep "^${section}\(/\|$\)" || true)
        [ -z "$files" ] && continue
        # Capitalize first letter for header
        header="$(echo "$section" | sed 's/./\U&/')"
        printf '\n## %s\n' "$header"
        echo "$files" | emit_files
    done

    # Standalone files: not in any subdirectory, and
    # that is not already listed above as a section's own entry page.
    standalone=$(echo "$disk" | grep -v '/' | grep -vxF "$dirs" || true)
    if [ -n "$standalone" ]; then
        printf '\n## Other\n'
        echo "$standalone" | emit_files
    fi
} > "$INDEX"
