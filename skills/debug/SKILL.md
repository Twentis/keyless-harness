---
name: debug
title: Debug
icon: 🐞
description: Find the root cause of a bug, an error or a failing command step by step, then fix exactly that
triggers: ошибк, баг, не работает, не запуска, падает, упал, вылета, крашит, сломал, почини, исправь ошибку, traceback, exception, stack trace, bug, error, crash, fails, failing, broken, doesn't work, not working, fix the bug, segfault, re:\b(500|404|exit code [1-9])\b
---

# Debugging

Goal: understand **why** it fails, fix that cause and nothing else, and prove the fix.

## 1. Reproduce
1. Run the failing command, test or request yourself and keep the exact error text and exit code. Note the versions that matter (`python --version`, `node -v`, the package version).
2. If it does not fail for you, find out what differs from the user's run (input, environment variables, working folder, OS, data). Ask only if you cannot find out yourself.
3. Make the smallest reproduction you can: one command or one test that fails in seconds.

## 2. Locate
- Read the stack trace from the bottom up to the first frame in this project's code, open that file around the line, and read the callers.
- No stack trace? Bisect: add one log line in the middle of the path, see which half is wrong, repeat. In a git repository `git log -p` / `git bisect` on the failing command finds the change that broke it.
- Read the real data at the failing point (print it) instead of assuming what it is.

## 3. Hypotheses, one at a time
1. Write the hypothesis down in one sentence (log_thought).
2. Test it with the cheapest check: a print, a smaller input, one focused test. Change one thing at a time.
3. Wrong? Undo the experiment and note what it ruled out. Never stack fixes on top of each other.

Typical causes worth checking early: wrong working folder or path, an environment variable that is missing, a version mismatch, `None`/`null`/empty input, off-by-one and time zones, a cached or stale build, two copies of a dependency, encoding (UTF-8), file permissions, a port already in use.

## 4. Fix and verify
1. Make the smallest change that removes the cause. Do not rewrite or "clean up" the surrounding code.
2. Run the original failing command again, then the nearby tests (or the whole suite if it is fast).
3. If it was a real bug in logic, add a test that fails without the fix and passes with it.
4. Remove temporary logs, prints and experiment files.

## Stop rule
After three hypotheses that did not pan out, stop and report: what you tried, what each attempt ruled out, and what you would check next.

Answer format: **cause** in one or two sentences, **fix** (file and what changed), **proof** (the command you ran and its result). Mention anything that still looks fragile.
