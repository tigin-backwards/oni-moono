#!/usr/bin/env bash
# A sound server for the Linux sandbox's checks (scripts/sandbox-check-linux.sh `sound`), whose
# runs have none: Ubuntu 24.04's PipeWire 1.0.5 (pipewire, wireplumber, pipewire-pulse) or
# PulseAudio 16, in a Docker container, as this user, its sockets in DIR (bind-mounted at the
# same path, so DIR/pulse/native is the PULSE_SERVER outside). No sound card: PipeWire's dummy
# sink, PulseAudio's null sink. The images are built on first use (Ubuntu's packages).
#   scripts/sandbox-sound-server.sh start DIR [pipewire|pulseaudio]   prints the container's id
#   scripts/sandbox-sound-server.sh pactl ID ARGS...                  pactl in the container
#   scripts/sandbox-sound-server.sh other ID NAME                     another program's client and
#                                                                     stream NAME, playing silence, and
#                                                                     NAME-recorder, recording
#   scripts/sandbox-sound-server.sh links ID                          PipeWire's links (pw-link -l)
#   scripts/sandbox-sound-server.sh stop ID
set -euo pipefail
runtime() { docker inspect -f '{{range .Config.Env}}{{println .}}{{end}}' "$1" | sed -n 's/^XDG_RUNTIME_DIR=//p'; }
image() {
    local kind=$1 packages
    case "$kind" in
        pipewire) packages="pipewire pipewire-pulse pipewire-bin wireplumber pulseaudio-utils dbus-daemon" ;;
        pulseaudio) packages="pulseaudio pulseaudio-utils" ;;
        *) echo "unknown sound server $kind" >&2; exit 2 ;;
    esac
    local tag="oni-moono-sound-$kind:24.04"
    if ! docker image inspect "$tag" > /dev/null 2>&1; then
        printf 'FROM ubuntu:24.04\nRUN apt-get update && DEBIAN_FRONTEND=noninteractive apt-get install -y --no-install-recommends %s && rm -rf /var/lib/apt/lists/*\n' "$packages" \
            | docker build -q -t "$tag" - 2>&1 | grep -Ev 'DEPRECATED|buildx|docs\.docker\.com|^sha256:|^ *$' >&2 || true
        docker image inspect "$tag" > /dev/null 2>&1 || { echo "the image $tag could not be built" >&2; exit 1; }
    fi
    echo "$tag"
}
case "${1:-}" in
    start)
        dir=$2 kind=${3:-pipewire}
        mkdir -p "$dir"; chmod 700 "$dir"
        tag=$(image "$kind")
        if [ "$kind" = pipewire ]; then
            run='dbus-daemon --session --fork --address=unix:path=/tmp/bus; export DBUS_SESSION_BUS_ADDRESS=unix:path=/tmp/bus
                 pipewire & sleep 1; wireplumber & pipewire-pulse & wait'
        else
            run='pulseaudio -n --daemonize=no --exit-idle-time=-1 --log-target=stderr -L "module-native-protocol-unix" -L "module-null-sink" -L "module-always-sink"'
        fi
        id=$(docker run -d --rm --user "$(id -u):$(id -g)" -e HOME=/tmp -e XDG_RUNTIME_DIR="$dir" -v "$dir:$dir" "$tag" bash -c "$run")
        for _ in $(seq 100); do [ -S "$dir/pulse/native" ] && break; sleep 0.1; done
        [ -S "$dir/pulse/native" ] || { docker logs "$id" >&2; docker kill "$id" > /dev/null; echo "the sound server did not start" >&2; exit 1; }
        # The server answers once its sinks are there.
        for _ in $(seq 50); do docker exec -e XDG_RUNTIME_DIR="$dir" "$id" pactl list sinks short 2> /dev/null | grep -q . && break; sleep 0.2; done
        echo "$id"
        ;;
    pactl)
        id=$2; shift 2
        docker exec -e XDG_RUNTIME_DIR="$(runtime "$id")" "$id" pactl "$@"
        ;;
    other)
        docker exec -d -e XDG_RUNTIME_DIR="$(runtime "$2")" "$2" sh -c "pacat --client-name='$3' --stream-name='$3 stream' < /dev/zero"
        docker exec -d -e XDG_RUNTIME_DIR="$(runtime "$2")" "$2" sh -c "parec --client-name='$3-recorder' --stream-name='$3 recording' > /dev/null"
        ;;
    links) docker exec -e XDG_RUNTIME_DIR="$(runtime "$2")" "$2" pw-link -l ;;
    stop) docker kill "$2" > /dev/null 2>&1 || true ;;
    *) sed -n '2,15p' "$0"; exit 2 ;;
esac
