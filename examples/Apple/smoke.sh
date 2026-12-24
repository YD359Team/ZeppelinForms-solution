#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")"
target=$1
bundle=dev.zeppelinforms.appledemo

wait_for_frame() {
    for attempt in {1..60}; do
        if grep -qx ZF_APPLE_OK "$1" 2>/dev/null; then
            echo "ZF_APPLE_OK $target"
            return
        fi
        sleep 1
    done
    echo "No completed frame and close notification on $target" >&2
    return 1
}

case "$target" in
    macos)
        dotnet build AppleDemo.csproj -f net10.0-macos -r osx-arm64 -c Debug
        tmp=$(mktemp -d)
        TMPDIR="$tmp/" ZF_APPLE_SMOKE=1 bin/Debug/net10.0-macos/osx-arm64/AppleDemo.app/Contents/MacOS/AppleDemo &
        pid=$!
        trap 'kill "$pid" 2>/dev/null || true' EXIT
        wait_for_frame "$tmp/zf-apple-ok"
        ;;
    ios)
        dotnet build AppleDemo.csproj -f net10.0-ios -r iossimulator-arm64 -c Debug
        device=$(xcrun simctl list devices available -j | python3 -c '
import json, sys
devices = json.load(sys.stdin)["devices"]
print(next(d["udid"] for runtime in reversed(sorted(devices)) if ".iOS-" in runtime
           for d in devices[runtime] if d["name"].startswith("iPhone")))')
        xcrun simctl bootstatus "$device" -b
        xcrun simctl install "$device" bin/Debug/net10.0-ios/iossimulator-arm64/AppleDemo.app
        data=$(xcrun simctl get_app_container "$device" "$bundle" data)
        rm -f "$data/tmp/zf-apple-ok"
        SIMCTL_CHILD_ZF_APPLE_SMOKE=1 xcrun simctl launch --stdout="$data/tmp/demo.log" --stderr="$data/tmp/demo.err" "$device" "$bundle"
        trap 'xcrun simctl terminate "$device" "$bundle" || true' EXIT
        wait_for_frame "$data/tmp/zf-apple-ok" || { cat "$data/tmp/demo.log" "$data/tmp/demo.err"; exit 1; }
        ;;
    *) exit 2 ;;
esac
