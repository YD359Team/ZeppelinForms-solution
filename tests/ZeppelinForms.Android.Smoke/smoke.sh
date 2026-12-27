#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")"
adb wait-for-device
for attempt in {1..150}; do
  if [[ "$(adb shell getprop sys.boot_completed | tr -d '\r')" == 1 ]]; then break; fi
  sleep 2
done
adb shell input keyevent KEYCODE_WAKEUP
adb shell wm dismiss-keyguard
adb install -r bin/Debug/net10.0-android/*-Signed.apk
adb logcat -c
adb shell am start -W -n com.yd359.zeppelinforms.smoke/.SmokeActivity
for attempt in {1..60}; do
  logs=$(adb logcat -d -v brief ZfSmoke:I AndroidRuntime:E '*:S')
  if grep -Eq 'FAIL|FATAL EXCEPTION' <<< "$logs"; then break; fi
  if grep -q 'ZfSmoke.*PASS' <<< "$logs"; then
    echo "$logs"
    exit 0
  fi
  sleep 1
done
adb logcat -d -v brief ZfSmoke:I AndroidRuntime:E monodroid:E DOTNET:E '*:S'
exit 1
