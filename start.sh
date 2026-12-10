#!/usr/bin/env sh
DIR="$(cd "$(dirname "$0")" && pwd)"
exec dotnet run --project "$DIR/src/KeylessHarness" -- "$@"
