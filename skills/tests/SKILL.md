---
name: tests
title: Tests
icon: 🧪
description: Write or run tests for code, using the project's own test framework, and make sure they really test the behaviour
triggers: тест, покрыти, юнит, unit test, test, tests, pytest, jest, vitest, mocha, xunit, nunit, junit, coverage, tdd, spec
files: *_test.go, *.test.js, *.test.ts, *.spec.ts, *.spec.js, test_*.py, *_test.py, *Tests.cs
---

# Tests

Goal: tests that would fail if the behaviour broke, written the way this project already writes tests, and a green run.

## 1. Find the project's way
1. Look for the existing tests and config: `tests/`, `test/`, `__tests__/`, `*_test.*`, `*.spec.*`, `pytest.ini`, `pyproject.toml`, `package.json` (scripts), `*.csproj` with xUnit/NUnit, `go.mod`.
2. Use that framework, that folder, that naming and those helpers and fixtures. Never add a second test framework.
3. Find the command that runs them (`npm test`, `pytest -q`, `dotnet test`, `go test ./...`, `cargo test`) and run it once **before** you change anything, so you know what already fails.
4. No tests at all? Use the standard for the language (pytest, Vitest/Jest, xUnit, `go test`, `cargo test`) with the least setup, and tell the user.

## 2. What to test
- The behaviour the user cares about, through the public interface — not private helpers or the exact implementation.
- For each function or feature: the normal case, the edges (empty, zero, one, many, very large, unicode, missing fields), and the error cases (bad input, a failing dependency).
- A bug fix gets a test that reproduces the bug: it must fail before the fix.
- Name every test as a sentence about behaviour: `returns_404_for_unknown_user`, `"rejects an empty password"`.

## 3. How to write them
- Arrange, act, assert; one behaviour per test; a clear assertion message where the framework allows it.
- Make them deterministic: fixed seeds, fixed clock, temporary folders, no real network, no dependence on test order. Mock only what is slow or outside the program (network, time, payment, email) — not the code under test.
- Keep them fast: a unit test runs in milliseconds.

## 4. Run and check
1. Run the new tests, then the whole suite.
2. Check that a new test can fail: break the code for a moment (or the assertion) and see it go red, then restore it.
3. Coverage numbers are a hint, not a goal; report them only if the project measures them.

Never weaken or delete an existing test to make the run green. If an old test fails for a reason unrelated to the task, report it instead of "fixing" it.

Answer format: which tests you added (file and what each checks), the command, and the result (passed / failed counts). Name any behaviour you could not test and why.
