---
name: refactor
title: Refactor
icon: ♻
description: Restructure code to make it simpler or clearer without changing what it does, in small safe steps backed by tests
triggers: рефактор, отрефактор, перепиши код, почисти код, упрости код, разбей на, дублирован, повторяющ код, технический долг, refactor, clean up the code, cleanup, simplify, extract, deduplicate, tech debt
---

# Refactoring

Goal: the same behaviour, clearer code. Every step keeps the program working.

## 1. Pin the behaviour
1. Find the tests that cover the code. Run them and the build first; note what already fails.
2. Thin or no coverage? Add characterization tests first: tests that record what the code does now (including odd behaviour) for the paths you will touch.

## 2. Agree on the target
State the problem in one sentence (duplication, a 300-line function, tangled responsibilities, unclear names) and the intended shape. For a large refactor, show the plan to the user before starting.

## 3. Small steps
- One kind of change per step: rename, extract function, move, inline, replace a conditional with a lookup, remove dead code. Run the tests after each step.
- Use precise edits (edit_file / multi_edit) and the IDE-free equivalents of safe refactorings: find every usage with search_files before renaming or moving, including strings, configs, templates and docs.
- Keep public interfaces (APIs, exported functions, CLI flags, file formats) the same unless the user asked to change them; if one must change, keep a compatible shim and say so.
- Do not mix a refactor with behaviour changes or bug fixes. If you find a bug, note it and ask, or fix it in a separate, clearly reported step.
- Do not reformat whole files or reorder code you are not otherwise changing.

## 4. Finish
Run the full test suite and the build/type check/linter. Compare: same behaviour, less or clearer code.

Answer format: what was wrong and what the code looks like now, the steps you took (files touched), the test results before and after, and anything you noticed but deliberately left alone.
