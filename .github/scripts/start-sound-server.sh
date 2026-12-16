#!/usr/bin/env bash
# A sound server for LinuxDesktopCheck on a CI runner, which has none: PulseAudio, as a desktop's PipeWire stands in for
# it (both answer pactl, and ALSA's pulse plugin reaches either), with a made-up speaker and microphone of its own.
set -euo pipefail
# ⚠️ -n: none of the default configuration, which looks for sound cards and a session bus the runner hasn't got and
# fails ("Module initialization failed"). Only the socket pactl talks to; the devices are loaded below.
pulseaudio -n --daemonize=yes --exit-idle-time=-1 --log-target=stderr -L module-native-protocol-unix
for i in $(seq 1 50); do pactl info > /dev/null 2>&1 && break; sleep 0.2; done
pactl load-module module-null-sink sink_name=ci_speaker sink_properties=device.description=CI-Speaker > /dev/null
pactl load-module module-null-source source_name=ci_mic description=CI-Microphone > /dev/null
pactl set-default-sink ci_speaker
pactl set-default-source ci_mic
pactl list short sources
