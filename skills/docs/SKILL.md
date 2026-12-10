---
name: docs
title: Documentation
icon: 📄
description: Write or update a README, documentation, docstrings or a changelog that is accurate, short and useful to a newcomer
triggers: документац, readme, ридми, задокументир, опиши проект, опиши как, инструкци по установк, changelog, docstring, комментари к код, documentation, document this, write docs, docs, jsdoc, api docs
files: README*, CHANGELOG*, *.md
---

# Documentation

Goal: someone new can install, run and use the thing by reading it — and every statement in it is true.

## 1. Learn the facts first
- Read the code, the config, `package.json` / `pyproject.toml` / `*.csproj`, the scripts and the existing docs. Run the install and run commands yourself when it is cheap, so the steps you write are tested.
- Never document what you have not checked: versions, flags, environment variables, URLs, defaults. When something cannot be checked, mark it as such or leave it out.

## 2. Structure (README)
1. One sentence: what it is and who it is for.
2. Quick start: the shortest path from nothing to a working result, as copy-pasteable commands.
3. Usage: the common tasks with examples; real output where it helps.
4. Configuration: a table of options / environment variables with defaults.
5. Development: how to run tests, build, contribute — only if relevant.
6. Troubleshooting: the errors people actually hit, with the fix.
Skip sections that would be empty. Keep the existing structure when updating a document.

## 3. Style
- Short sentences, active voice, second person ("Run …"). One idea per paragraph.
- Commands and code in fenced blocks with the language; file names and identifiers in backticks.
- Tables for options and reference; lists for steps.
- Use the language the document is already written in (or the user's language for a new one).

## 4. Code documentation
- Docstrings/comments explain **why** and the contract (inputs, outputs, errors, side effects), not what the next line obviously does. Follow the project's format (JSDoc, Google/NumPy docstrings, XML doc comments).
- A changelog entry says what changed for the user, grouped as Added / Changed / Fixed / Removed, newest first.

Answer format: the files written or changed, what each section covers, and what you verified by running it. List any facts you could not verify.
