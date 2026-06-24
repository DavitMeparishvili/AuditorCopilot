# Malformed skill

This file has no YAML frontmatter fences, so the parser must reject it cleanly
and the registry must log-and-skip without crashing the watcher.

Steps:
1. Do a thing.
2. Do another thing.
