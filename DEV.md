# Developing NetDaemon 

Thank you for considering contributing to NetDaemon. You will find a good starting point in the [documentation for developers](https://netdaemon.xyz/docs/developer)

Good luck

## Agent skills

Repository skills for AI coding agents live in `.codex/skills`, which Codex reads. Claude Code only reads `.claude/skills`, so that folder is a copy rather than a symbolic link, because Git on Windows checks out links as plain files unless symlinks are enabled.

Edit skills in `.codex/skills` only, then update the copy:

```sh
python .github/scripts/sync_agent_skills.py
```

CI runs the same script with `--check` and fails when the two folders differ.
