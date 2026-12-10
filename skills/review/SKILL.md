---
name: review
title: Code review
icon: 🔍
description: Review code changes for real bugs, security problems and missing tests before they are committed or merged
triggers: ревью, проверь код, посмотри код, посмотри изменения, проверь изменения, code review, review, pull request, merge request, перед мерж, re:\bpr\b, re:\bmr\b
---

# Code review

Goal: find what would actually hurt the user — not style preferences. This skill **only reports**: it changes no files.

## 1. What to review
- The user named files, a branch, a commit or a PR → those. Otherwise the working changes: `git status`, `git diff`, `git diff --staged`; for a branch `git diff main...HEAD` (use the real default branch name).
- Read each changed file around the change, and the callers of what changed. A change is often wrong because of code it does not show.

## 2. What to look for, most serious first
1. **Correctness**: wrong logic, broken edge cases (empty, null, zero, one, very large, unicode, time zones), off-by-one, wrong types, changed behaviour that callers depend on.
2. **Errors**: exceptions swallowed or never handled, missing cleanup (files, connections, locks), partial writes.
3. **Security**: unchecked input reaching SQL, a shell, file paths or HTML; secrets in code or logs; missing authorization checks; unsafe deserialization; dependencies with known problems.
4. **Data**: loss or corruption, migrations that cannot be undone, races and concurrency.
5. **Performance** that matters at real sizes: queries in loops, unbounded memory, blocking calls on hot paths.
6. **Tests**: new behaviour without tests, tests that cannot fail, removed or weakened tests.
7. Only then, briefly: naming or structure problems that will cause real confusion.

## 3. Verify before you report
Read the callers, run the tests, try a small command. Do not report what you only suspect; if you cannot verify something important, say it is unverified.

Answer format:
- **Verdict** first: safe to merge / needs changes / blocked, and why in one sentence.
- **Findings**, most serious first. Each: `file:line`, what goes wrong and in which situation, a concrete fix. Mark each as *must fix* or *consider*.
- If nothing serious was found, say so plainly. Do not invent remarks to fill the list.
