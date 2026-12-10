---
name: feature
title: Build a feature
icon: ✦
description: Implement a new feature end to end in an existing project — understand the code, plan, build in small verified steps, test and report
triggers: фич, новую функци, добавь функци, добавь возможност, реализуй, внедри, сделай так чтобы, нужна возможность, feature, implement, add support for, add the ability, new endpoint, новый эндпоинт, новую страницу, новый экран
---

# Building a feature

Goal: the feature works as the user described, fits the existing code as if the same team wrote it, and is proven by a run or a test.

## 1. Understand before changing
1. Restate the request in one or two sentences, with what is **in** and **out** of scope (log_thought). If an essential detail is missing and guessing would waste work (which page, which data, which API), ask one short question via ask_user; otherwise pick the narrow, obvious reading and say so in the result.
2. Find the code it touches: search for the nearest similar feature (search_files, find_files) and read it end to end — routing, data model, UI, tests. That similar feature is your template.
3. Note the conventions: folder layout, naming, error handling, how config and secrets are read, how tests look, the formatter/linter.

## 2. Plan
Write a short plan with log_thought (plan + done): the files to create or change and the order, smallest working slice first (for example: model → API → UI → tests). Keep the plan updated as steps finish.

## 3. Build in small verified steps
- Make one step work before starting the next: run it, call the endpoint, run the related test, open the page.
- Reuse existing helpers and components; do not copy-paste big blocks or add a dependency when the project already has a way. Ask before adding a new dependency, a database table or a breaking change to a public API.
- Handle the unhappy paths the similar feature handles: invalid input, missing data, permissions, errors from outside services.
- No unrelated refactoring, renaming or formatting of code you are not changing — mention such things in the result instead.

## 4. Prove it
1. Add or extend tests in the project's style for the new behaviour (see the tests skill for how).
2. Run the project's checks that exist: tests, build, type check, linter.
3. Try the feature the way the user will: the command, the request, the page.

## 5. Finish
Remove debug code and temporary files. Update docs, config examples or the README only where the feature changes how something is used.

Answer format: what now works (one or two sentences), the files changed with one line each, how to try it (command, URL or steps), how you verified it, and any decisions or limitations the user should know about.
