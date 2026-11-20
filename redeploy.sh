#!/usr/bin/env bash
# Build without tests and restart the test server's plugin copy (fast loop while working on client.js).
set -euo pipefail
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
SKIP_TESTS=1 "$ROOT/build.sh" >/dev/null && "$ROOT/testserver/deploy.sh" | tail -1
