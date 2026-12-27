#!/bin/sh
set -eu
exec python3 "$(dirname "$0")/verify_aspire.py" --showcase
