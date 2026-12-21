#!/bin/bash
# usage: probe.sh file...   timing and structure of finished videos
for f in "$@"; do echo "== $(basename "$f") $(stat -c %s "$f")"; ffprobe -v error -show_entries stream=codec_name,profile,width,height,nb_frames,start_time,duration,bit_rate -of csv=p=0 "$f"
ffprobe -v error -select_streams v -show_entries packet=pts_time,flags -of csv=p=0 "$f" | awk -F, '/K/{printf "%s ",$1} END{print " <- keyframes"}'
ffmpeg -v error -i "$f" -f null - 2>&1 | head -3; done
