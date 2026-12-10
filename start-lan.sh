#!/usr/bin/env sh
# Same as start.sh, plus access to the web UI from devices on the same Wi-Fi (--lan)
DIR="$(cd "$(dirname "$0")" && pwd)"
exec dotnet run --project "$DIR/src/KeylessHarness" -- --lan "$@"
