#!/bin/sh
set -eu
if ! command -v ffmpeg >/dev/null 2>&1 || ! command -v ffprobe >/dev/null 2>&1; then
  echo 'SKIP: ffmpeg and ffprobe are required for this local test'
  exit 0
fi
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT HUP INT TERM
ffmpeg -hide_banner -loglevel error -f lavfi -i 'sine=frequency=440:duration=1' -c:a libmp3lame "$work/input.mp3"
ffmpeg -hide_banner -loglevel error -nostdin -n -i "$work/input.mp3" -map 0:a:0 -c:a copy -metadata 'title=Test' -metadata 'artist=Test Artist' -metadata 'album=Test Album' -metadata 'track=1' -id3v2_version 3 "$work/tagged.mp3"
ffprobe -v error -select_streams a:0 -show_entries stream=codec_name:format_tags=title,artist,album,track -of default=noprint_wrappers=1 "$work/tagged.mp3" > "$work/probe.txt"
grep -q 'codec_name=mp3' "$work/probe.txt"
grep -q 'TAG:title=Test' "$work/probe.txt"
grep -q 'TAG:artist=Test Artist' "$work/probe.txt"
grep -q 'TAG:album=Test Album' "$work/probe.txt"
grep -q 'TAG:track=1' "$work/probe.txt"
echo 'PASS: MP3 encoding, ID3 tagging and ffprobe verification'
