#!/bin/sh
# Load phases only: a prepared real MP4 instead of repeated YouTube traffic.
while [ $# -gt 0 ]; do [ "$1" = "--output" ] && out="$2"; shift; done
sleep 0.4
cp /config/personal-tools/sample.mp4 "$(echo "$out" | sed 's/%(ext)s/mp4/')"
