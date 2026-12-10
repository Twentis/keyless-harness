---
name: commit
title: Commit
icon: ⎇
description: Commit the current changes to git in clean, focused commits with clear messages, after checking what is being committed
triggers: коммит, закоммит, закомить, commit, git commit, сохрани в git, сохрани изменения в гит
---

# Git commit

Goal: commits a teammate can read later, containing exactly the intended changes.

## 1. Look before committing
1. `git status`, `git diff` and `git diff --staged` — see every change that would go in.
2. Leave out, and tell the user about: secrets, tokens, `.env` files, keys, build output (`dist/`, `bin/`, `obj/`, `node_modules/`), logs, large binaries, editor files, and edits that have nothing to do with the task. If such files should never be committed, suggest an entry for `.gitignore`.
3. If something staged looks unintended, ask before committing it.

## 2. Split by topic
- One commit per logical change: a bug fix, a feature, a refactor, a formatting pass — separately. Use `git add <files>` (or `git add -p` for parts of a file) and never `git add -A` blindly.
- The project should build after each commit whenever that is practical.

## 3. The message
1. Follow the style already used: look at `git log --oneline -15` (language, `feat:`/`fix:` prefixes, tense, ticket numbers). With no clear style use Conventional Commits: `fix: …`, `feat: …`, `refactor: …`, `docs: …`, `test: …`, `chore: …`.
2. Subject: at most 72 characters, imperative ("Add …", "Fix …"), says **what** changed; no full stop.
3. Body (when the reason is not obvious): a blank line, then **why** the change was needed and anything surprising, wrapped at about 72 characters. Describe the change, not how you made it.

## 4. Never on your own
Do not push, amend, rebase, reset, force-push, change git config or skip hooks (`--no-verify`) unless the user asked for exactly that. If a pre-commit hook fails, fix the reason or report it.

Answer format: for each commit its short hash and subject, the files it contains, and what you deliberately left uncommitted.
