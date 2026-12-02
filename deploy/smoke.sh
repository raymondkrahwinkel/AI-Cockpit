#!/usr/bin/env bash
# AC-1356: the container smoke, run by CI before the push. Usage: deploy/smoke.sh <image:tag> (from the repo root).
# Proves: a start with its connect key answers on the node door; a restart keeps the fingerprint and a fresh volume does
# not; an encrypted state is refused; the server runs non-root with no docker and no Avalonia; an
# agent session runs as `agent` with the session's env and cannot read the state, the secrets or the server (AC-1464);
# brain-sync brings only its include list, writes back as agent, keeps both sides of a conflict and keeps the app
# password to itself (AC-1364); a plain `docker run` keeps its state over --volumes-from, and a bind-mount with the
# documented owners works while a wrong one stops the start (AC-1480); a managed CLI is the agent's to run, never the
# server's, and it and the agent's home outlive the container (AC-1649); no secret is in a layer or a log. Each check that could pass vacuously has a control.
set -euo pipefail

image=${1:?usage: deploy/smoke.sh <image:tag>}
export COCKPIT_IMAGE=${image%:*} COCKPIT_TAG=${image##*:}
project=cockpit-smoke
work=$(mktemp -d)
mkdir -p "$work/secrets" "$work/seed"
export COCKPIT_CONNECT_KEY_PATH=$work/secrets/connect-key
password=$(openssl rand -hex 16)
unlock=$password
key="ck_$(openssl rand -base64 48 | tr '+/' '-_' | tr -d '=\n')"
printf '%s' "$password" > "$work/seed/password"
printf '%s' "$key" > "$COCKPIT_CONNECT_KEY_PATH"
# What the sessions inherit; it must reach the server and stay out of the container's environment (AC-1464).
export COCKPIT_SESSION_ENV_FILE=$work/session.env
printf '# smoke\nSMOKE_SESSION_VAR=reached\nAI_OS_ROOT=/home/agent/Nextcloud/Notes/AI-OS\n' > "$COCKPIT_SESSION_ENV_FILE"
# Owner-only on the host: the entrypoint reads them as root and hands the server its own copies (AC-1464).
chmod 600 "$COCKPIT_CONNECT_KEY_PATH" "$COCKPIT_SESSION_ENV_FILE"
# AC-1364: brain-sync starts on an empty placeholder config, as a host without the app password would, and idles.
export COCKPIT_BRAIN_RCLONE_PATH=$work/secrets/brain-rclone.conf COCKPIT_BRAIN_INSTRUCTIONS_PATH=$work/brain-instructions.md
export COCKPIT_BRAIN_SYNC_INTERVAL=2
: > "$COCKPIT_BRAIN_RCLONE_PATH"
printf 'smoke brain instructions\n' > "$COCKPIT_BRAIN_INSTRUCTIONS_PATH"
: > "$work/logs.txt"

dc() { docker compose -p "$project" -f deploy/compose.yaml "$@"; }
fail() { echo "::error::smoke: $*"; exit 1; }
cleanup() {
  dc down -v --remove-orphans >/dev/null 2>&1 || true
  docker rm -fv "$project-holder" "$project-control-root" "$project-webdav" "$project-plain1" "$project-plain2"     "$project-plain3" "$project-bind" "$project-badbind" >/dev/null 2>&1 || true
  # The bind-mounts hold files of the container's users: hand them back, or the rm below fails.
  [ ! -d "$work/bind" ] || docker run --rm --user 0 -v "$work/bind:/b" --entrypoint chown "$image" -R "$(id -u):$(id -g)" /b >/dev/null 2>&1 || true
  docker rmi -f "$project-control-leak" >/dev/null 2>&1 || true
  rm -rf "$work"
}
trap cleanup EXIT

# The uid a container's server process runs as: the image starts as root and the entrypoint drops (AC-1464).
server_uid() { docker top "$1" -eo pid,uid,args | awk '$3 == "/app/Cockpit.Server" { print $2 }'; }
# One field of a probe's JSON line (deploy/smoke-probe.js).
field() { node -e 'process.stdout.write(String(JSON.parse(process.argv[1])[process.argv[2]]))' "$1" "$2"; }
# The probe, loaded into whatever node process `<command>` starts, as the server's user and under its umask (007,
# deploy/entrypoint.sh), which `exec` does not inherit. Usage: probe '<command>' [exec options].
probe() {
  local command=$1; shift
  dc exec -T -u app -e COCKPIT_PANE_ID=smoke-pane -e NODE_OPTIONS=--require=/work/smoke-probe.js "$@" cockpit \
    sh -c "umask 007 && exec $command" | sed -n 's/^PROBE //p'
}
# Refused when `<command>`, run as <user> in the container, exits non-zero. The exit code comes from a shell inside the
# container, not from `docker compose exec`, and what the command said is kept in $refusal. Usage: refused <user> '<command>'.
# Docker exec changes uid but keeps the image's HOME; match the wrapper's home for the selected user.
refused() { refusal=$(dc exec -T -u "$1" -e HOME="/home/$1" cockpit sh -c "$2 2>&1; echo \"exit=\$?\"" 2>&1); ! grep -qx 'exit=0' <<< "$refusal"; }
# Into a variable first: `grep -q` ends the pipe early, which `pipefail` reads as a failure.
history_leaks() { local layers; layers=$(docker history --no-trunc --format '{{.CreatedBy}}' "$1"); grep -qF -- "$2" <<< "$layers"; }
collect_logs() { dc logs --no-color cockpit >> "$work/logs.txt" 2>&1 || true; }
log_has() { local out; out=$(dc logs --no-color cockpit); grep -qF -- "$1" <<< "$out"; }
fingerprint_of_log() { dc logs --no-color cockpit | sed -n 's/.*presents certificate fingerprint \([0-9A-Fa-f]*\)\..*/\1/p' | tail -n 1; }
# Bounded at 60 s; ends early when the container is gone.
wait_running() {
  for _ in $(seq 60); do
    log_has 'Cockpit.Server running' && return 0
    [ -n "$(dc ps -q --status running cockpit)" ] || break
    sleep 1
  done
  dc logs --no-color cockpit | sed -e "s/$password/<password>/g" -e "s/$key/<key>/g" | tail -n 30
  fail "the server did not report running"
}
# The volume is created by compose; `seed` copies the encrypted state in, as a copied desktop state would arrive.
start() {
  dc create >/dev/null
  if [ "${1:-}" = seed ]; then
    docker run --rm --user 0 -v "${project}_state:/state" -v "$work/seed:/seed:ro" --entrypoint sh "$image" -c 'cp -a /seed/. /state/ && chown -R app:app /state'
  fi
  dc up -d >/dev/null
  wait_running
}
served_fingerprint() {
  echo | openssl s_client -connect localhost:20383 2>/dev/null | openssl x509 -noout -fingerprint -sha256 | sed 's/.*=//' | tr -d ':'
}

echo "== the image"
docker image inspect --format 'size: {{.Size}} bytes' "$image"
if docker run --rm --entrypoint sh "$image" -c 'command -v docker' >/dev/null; then fail "the image carries a docker binary"; fi
[ -z "$(docker run --rm --entrypoint find "$image" / -xdev -iname 'Avalonia*.dll')" ] || fail "the image carries an Avalonia assembly"
compose_config=$(dc config)
if grep -q 'docker.sock' <<< "$compose_config"; then fail "compose mounts the docker socket"; fi

echo "== controls: the checks above must be able to go red"
docker run -d --name "$project-control-root" --user 0 --entrypoint bash "$image" -c 'exec -a /app/Cockpit.Server sleep 60' >/dev/null
control_uid=
for _ in $(seq 10); do
  control_uid=$(server_uid "$project-control-root")
  [ "$control_uid" = 0 ] && break
  sleep .1
done
[ "$control_uid" = 0 ] || fail "control: the server-uid check did not see a server that runs as root"
docker rm -f "$project-control-root" >/dev/null
printf 'FROM %s\nARG S\nENV LEAK=$S\n' "$image" | docker build -q --build-arg S="$unlock" -t "$project-control-leak" - >/dev/null
history_leaks "$project-control-leak" "$unlock" || fail "control: the history check missed a secret baked into a layer"
if history_leaks "$image" "$unlock"; then fail "the unlock secret is in an image layer"; fi
if history_leaks "$image" "$key"; then fail "the connect key is in an image layer"; fi

echo "== a fresh volume with its connect key"
start
first=$(fingerprint_of_log)
[ -n "$first" ] || fail "the log names no certificate fingerprint"
[ "$(served_fingerprint)" = "$first" ] || fail "the served certificate is not the one the log names"
status=$(curl -sk -o /dev/null -w '%{http_code}' -H "Authorization: Bearer $key" https://localhost:20383/api/v1/whoami)
[ "$status" = 200 ] || fail "whoami with the connect key answered $status"
status=$(curl -sk -o /dev/null -w '%{http_code}' https://localhost:20383/api/v1/whoami)
[ "$status" != 200 ] || fail "whoami without a key answered 200"
log_has 'Worktree root set to /work/worktrees from COCKPIT_WORKTREE_ROOT.' || fail "the server did not take the worktree root from compose"
log_has 'Clone root set to /work/clones from COCKPIT_CLONE_ROOT.' || fail "the server did not take the clone root from compose"
container=$(dc ps -q cockpit)
uid=$(server_uid "$container")
[ -n "$uid" ] && [ "$uid" != 0 ] || fail "the server runs as uid '${uid:-none}'"
# The compose health check, run the way Docker runs it: as the container's user, root, with the container's env (AC-1466).
mapfile -t health < <(docker inspect -f '{{json .Config.Healthcheck.Test}}' "$container" | node -e 'JSON.parse(require("fs").readFileSync(0)).slice(1).forEach(a => console.log(a))')
dc exec -T cockpit "${health[@]}" || fail "the compose health check fails"
# AC-1464: everything before node drops to app with an empty env; the same prefix in front of `id -u` says who it is.
health_uid=$(dc exec -T cockpit "${health[@]:0:${#health[@]}-3}" /usr/bin/id -u)
[ "$health_uid" = "$(dc exec -T cockpit id -u app)" ] || fail "the health check runs as uid $health_uid"
# The session env reaches the server, and not the container's environment the health check and `docker exec` get.
if docker inspect -f '{{json .Config.Env}}' "$container" | grep -qF SMOKE_SESSION_VAR; then fail "session.env is in the container's environment"; fi
# Read as app: root in the container has no CAP_SYS_PTRACE, so it cannot read another uid's environ.
server_env=$(dc exec -T -u app cockpit sh -c 'for p in /proc/[0-9]*; do case "$(tr "\0" " " < $p/cmdline 2>/dev/null)" in "/app/Cockpit.Server"*) tr "\0" "\n" < $p/environ ;; esac; done 2>/dev/null; true')
grep -qx 'SMOKE_SESSION_VAR=reached' <<< "$server_env" || fail "session.env did not reach the server"
# AC-1364: Me.md asks for it; the sessions inherit it from the server through the wrapper's -E.
grep -qx 'AI_OS_ROOT=/home/agent/Nextcloud/Notes/AI-OS' <<< "$server_env" || fail "AI_OS_ROOT from session.env did not reach the server"
collect_logs

echo "== agent sessions run as agent (AC-1464)"
# codex's npm entry is a node launcher, so the probe runs inside the process the wrapper started. claude is a native
# binary: it gets a plain start through its wrapper, which is the same file as codex's.
dc exec -T -u app cockpit sh -c 'cat > /work/smoke-probe.js' < deploy/smoke-probe.js
agent_uid=$(dc exec -T cockpit id -u agent)
github_helper=$(dc exec -T -u app cockpit git config --system --get credential.https://github.com.helper)
[ "$github_helper" = '!gh auth git-credential' ] || fail "github.com has no gh credential helper"
dc exec -T -u app cockpit gh alias set --shell cockpit-smoke-uid 'id -u'
github_uid=$(dc exec -T -u app cockpit gh cockpit-smoke-uid)
[ "$github_uid" = "$agent_uid" ] || fail "gh through the wrapper runs as uid $github_uid"
dc exec -T -u app cockpit gh alias delete cockpit-smoke-uid
tree=/work/worktrees/smoke
git_as() { echo "-c user.name=$1 -c user.email=$1@smoke"; }
dc exec -T -u app cockpit sh -c "umask 007 && git init -q $tree && git -C $tree $(git_as cockpit) commit -q --allow-empty -m init \
  && touch $tree/agent.txt && git -C $tree add agent.txt"
agent=$(probe 'codex --version' -e SMOKE_WORKTREE=$tree)
echo "through the wrapper: $agent"
[ "$(field "$agent" uid)" = "$agent_uid" ] || fail "codex through the wrapper does not run as agent"
[ "$(field "$agent" pane)" = smoke-pane ] || fail "COCKPIT_PANE_ID did not reach the CLI through the wrapper"
[ "$(field "$agent" home)" = /home/agent ] || fail "the CLI's HOME is not the agent's"
for what in config certificate secret original environ apphome; do
  [ "$(field "$agent" $what)" = EACCES ] || fail "an agent session can reach $what ($(field "$agent" $what))"
done
[ "$(field "$agent" worktree)" = committed ] || fail "an agent session cannot commit in a worktree under /work ($(field "$agent" worktree))"
# A hook an agent plants in a shared repository runs as agent, because the server's git goes through the wrapper too.
dc exec -T -u agent cockpit sh -c "printf '#!/bin/sh\nid -u > /work/hook-uid\n' > $tree/.git/hooks/pre-commit && chmod 0770 $tree/.git/hooks/pre-commit"
dc exec -T -u app cockpit sh -c "umask 007 && echo cockpit >> $tree/agent.txt && git -C $tree $(git_as cockpit) commit -q -am cockpit" \
  || fail "the cockpit cannot commit in a worktree the agent wrote in"
hook_uid=$(dc exec -T cockpit cat /work/hook-uid)
[ "$hook_uid" = "$agent_uid" ] || fail "a hook the agent planted ran as uid $hook_uid on the cockpit's git"
# Control: the real git, run by whoever may still run it (root, since app no longer can), runs the hook as that user.
# Under the server's umask, so what root writes in .git stays group-writable and the removal below still measures app.
dc exec -T cockpit sh -c "umask 007 && /usr/bin/git -C $tree $(git_as cockpit) commit -q --allow-empty -m control"
hook_uid=$(dc exec -T cockpit cat /work/hook-uid)
[ "$hook_uid" = 0 ] || fail "control: the planted hook did not run on a git without the wrapper (uid $hook_uid)"
echo "a planted hook ran as uid $agent_uid through the wrapper and as uid $hook_uid on the real git"
dc exec -T -u app cockpit sh -c "rm -rf $tree /work/hook-uid" || fail "the cockpit cannot remove a worktree the agent wrote in"
dc exec -T -u app cockpit claude --version || fail "claude does not start through its wrapper"
# AC-1488: the AI-Hub prompts call their API with curl, so the agent must have it.
dc exec -T -u agent cockpit curl --version || fail "curl does not run as agent"
# A sign-in writes its file as agent, owner-only; the server's login check only asks whether it exists (AC-1357).
dc exec -T -u agent cockpit sh -c 'umask 077 && : > /home/agent/.claude/.smoke-login'
dc exec -T -u app cockpit test -e /home/app/.claude/.smoke-login || fail "the server cannot see a file the agent's CLI wrote"
dc exec -T -u agent cockpit rm /home/agent/.claude/.smoke-login

echo "== the boundaries the wrapper does not draw itself"
# The real binaries are agent-run's alone, so neither a profile pin nor a direct call from the server skips the wrapper.
for binary in /usr/local/bin/claude /usr/local/bin/codex /usr/bin/git /usr/lib/git-core/git /usr/bin/gh; do
  refused app "$binary --version" || fail "the server's user can run $binary itself: $refusal"
  echo "app runs $binary: $(tail -n 2 <<< "$refusal" | paste -sd ' ')"
  ! refused agent "$binary --version" || fail "control: agent cannot run $binary: $refusal"
done
refused agent '/usr/bin/sudo -n -u app /usr/bin/id' || fail "agent can use sudo: $refusal"
echo "agent sudo: $(tail -n 2 <<< "$refusal" | paste -sd ' ')"
# AC-1649: a managed CLI as the server installs one: staged by app, promoted by the helper as agent. The server can
# list it but never run it; agent runs it, and the wrapper prefers it to the image's copy until it is removed.
managed=/cli/claude/9.9.9/claude
dc exec -T -u app cockpit sh -c "umask 007 && mkdir -p /cli/.staging/claude/9.9.9 \
  && printf '#!/bin/sh\necho managed-as-\$(id -un)\n' > /cli/.staging/claude/9.9.9/claude && chmod 0755 /cli/.staging/claude/9.9.9/claude \
  && /usr/local/libexec/cockpit-cli-promote promote claude 9.9.9 && rm -rf /cli/.staging/claude" || fail "the server cannot promote a staged CLI"
[ "$(dc exec -T -u app cockpit ls /cli/claude)" = 9.9.9 ] || fail "the server cannot list the managed versions"
refused app "$managed" || fail "the server's user can run a managed CLI itself: $refusal"
echo "app runs $managed: $(tail -n 2 <<< "$refusal" | paste -sd ' ')"
[ "$(dc exec -T -u agent cockpit "$managed")" = managed-as-agent ] || fail "control: agent cannot run the managed CLI"
refused app '/usr/local/libexec/cockpit-cli-exec claude --version' || fail "the server's user can run cockpit-cli-exec itself: $refusal"
[ "$(dc exec -T -u app cockpit claude)" = managed-as-agent ] || fail "the wrapper does not prefer the managed claude"
# Neither user can swap the other's directory for a link: /cli is root's.
refused app 'mv /cli/claude /cli/moved' || fail "the server's user can replace agent's managed directory: $refusal"
refused agent 'mv /cli/.staging /cli/moved' || fail "agent can replace the server's staging directory: $refusal"
refused agent 'touch /cli/.staging/planted' || fail "agent can write in the server's staging directory: $refusal"
refused app '/usr/local/libexec/cockpit-cli-promote promote claude ../../state' || fail "the promote helper took a path as a version"
# A staging directory the server swapped for a link to somewhere agent can read: the helper copies nothing from there.
dc exec -T -u app cockpit sh -c 'mkdir -p /tmp/smoke-elsewhere/9.9.8 && echo x > /tmp/smoke-elsewhere/9.9.8/claude \
  && chmod -R 0755 /tmp/smoke-elsewhere && ln -s /tmp/smoke-elsewhere /cli/.staging/claude'
refused app '/usr/local/libexec/cockpit-cli-promote promote claude 9.9.8' || fail "the promote helper copied from outside the staging directory"
grep -qF 'is not in the staging directory' <<< "$refusal" || fail "the promote helper refused a linked staging directory for another reason: $refusal"
dc exec -T -u app cockpit sh -c 'rm /cli/.staging/claude && rm -rf /tmp/smoke-elsewhere'
dc exec -T -u app cockpit sh -c 'mkdir /state/smoke-control && rmdir /state/smoke-control' || fail "control: the server's user cannot write /state at all"

echo "== controls: without the wrapper the probe reads it all, and a bare sudo loses the session env"
direct=$(probe '/usr/local/bin/node -e 0')
echo "without the wrapper: $direct"
for what in certificate secret environ apphome; do
  [ "$(field "$direct" $what)" = read ] || fail "control: the server's own user cannot read $what ($(field "$direct" $what)), so the denial proves nothing"
done
bare=$(dc exec -T -u app -e COCKPIT_PANE_ID=smoke-pane cockpit \
  sudo -n -u agent NODE_OPTIONS=--require=/work/smoke-probe.js /usr/local/libexec/cockpit-cli-exec codex --version | sed -n 's/^PROBE //p')
echo "a bare sudo: $bare"
[ "$(field "$bare" uid)" = "$agent_uid" ] || fail "control: the bare sudo did not run as agent"
[ "$(field "$bare" pane)" = null ] || fail "control: a bare sudo kept COCKPIT_PANE_ID, so the env check proves nothing"
dc exec -T -u app cockpit rm /work/smoke-probe.js

echo "== the brain (AC-1364)"
brain=/home/agent/Nextcloud/Notes/AI-OS
# Into a variable first, here too: compose writes one line at a time, and docker turns its SIGPIPE into a silent exit 255.
images=$(dc config --images)
brain_image=$(grep -m1 '^rclone/' <<< "$images")
log_of() { dc logs --no-color "$1" 2>&1; }
brain_logged() { local out; out=$(log_of brain-sync); grep -qF -- "$1" <<< "$out"; }
brain_logged 'no remote nc in the rclone config yet: idle' || fail "brain-sync is not idle on a placeholder config"
# A fake Nextcloud: rclone's own WebDAV server on the compose network, with a login file beside the brain.
brain_pass=$(openssl rand -hex 16)
docker run -d --name "$project-webdav" --network "${project}_default" --network-alias nextcloud --entrypoint sh "$brain_image" -c \
  'mkdir -p /remote/Notes/AI-OS/Memory /remote/Notes/AI-OS/claude-credentials && cd /remote/Notes/AI-OS \
   && echo me > Me.md && echo a > Memory/a.md && echo leaked > claude-credentials/.credentials.json \
   && exec rclone serve webdav /remote --addr :8080 --dir-cache-time 0s --user smoke --pass "$0"' "$brain_pass" >/dev/null
remote() { docker exec "$project-webdav" sh -c "cd /remote/Notes/AI-OS && $1"; }
brain_obscured=$(docker run --rm "$brain_image" obscure "$brain_pass")
# The README's way: a fresh file, uid 1700's and owner-only, so only brain-sync reads it.
rm -f "$COCKPIT_BRAIN_RCLONE_PATH"
printf '[nc]\ntype = webdav\nurl = http://nextcloud:8080\nvendor = owncloud\nuser = smoke\npass = %s\n' "$brain_obscured" > "$COCKPIT_BRAIN_RCLONE_PATH"
docker run --rm --user 0 -v "$work/secrets:/s" --entrypoint sh "$image" -c 'chown 1700:1700 /s/brain-rclone.conf && chmod 0400 /s/brain-rclone.conf'
dc up -d --force-recreate brain-sync >/dev/null
brain_redact() { sed -e "s/$brain_pass/<brain>/g" -e "s/$brain_obscured/<brain>/g"; }
# Two more completed runs than now, so at least one began after whatever the caller just changed. Bounded at 60 s.
brain_cycle() {
  local before; before=$(log_of brain-sync | grep -c 'nc in sync' || true)
  for _ in $(seq 60); do
    [ "$(log_of brain-sync | grep -c 'nc in sync' || true)" -ge $((before + 2)) ] && return 0
    sleep 1
  done
  log_of brain-sync | brain_redact | tail -n 20
  fail "brain-sync did not complete two runs"
}
# Before a change: brain_mark '<log text>'. After it, brain_until waits for that text once more, or for two more
# completed runs, as happens when what should stop a run does not. Bounded at 60 s.
synced_count() { log_of brain-sync | grep -c 'nc in sync' || true; }
brain_mark() { mark_text=$1 mark_seen=$(log_of brain-sync | grep -cF -- "$1" || true) mark_synced=$(synced_count); }
brain_until() {
  for _ in $(seq 60); do
    [ "$(log_of brain-sync | grep -cF -- "$mark_text" || true)" -gt "$mark_seen" ] && return 0
    [ "$(synced_count)" -ge $((mark_synced + 2)) ] && return 0
    sleep 1
  done
  fail "brain-sync neither logged '$mark_text' nor completed two runs"
}
brain_cycle
[ "$(dc exec -T -u agent cockpit cat $brain/Me.md)" = me ] || fail "agent cannot read Me.md from the brain"
[ "$(dc exec -T -u agent cockpit cat $brain/Memory/a.md)" = a ] || fail "agent cannot read Memory/a.md from the brain"
if dc exec -T cockpit test -e $brain/claude-credentials; then fail "claude-credentials/ reached the container"; fi
if dc exec -T cockpit grep -rqF leaked /home/agent/Nextcloud; then fail "the login file's content reached the container"; fi
# The bisync listings are brain-sync's alone: a session can neither steer nor wipe them.
[ -z "$(dc exec -T cockpit find /home /work /tmp -name '*.lst*')" ] || fail "the bisync listings are visible in the cockpit container"
dc exec -T brain-sync sh -c 'ls /bisync/nc/*.lst' >/dev/null || fail "control: brain-sync keeps no listings in /bisync/nc"
# The server does not touch the brain: owner-only for agent, although app is in agent's group.
refused app "ls /home/agent/Nextcloud" || fail "the server's user can list the brain"
refused app "cat $brain/Me.md" || fail "the server's user can read Me.md"
! refused app "ls /home/agent" || fail "control: app cannot enter agent's home at all: $refusal"
[ "$(dc exec -T cockpit stat -c %a $brain/Me.md $brain/Memory | paste -sd ' ')" = '600 700' ] || fail "the brain is not owner-only"
# What a session writes goes back, and what it did not touch stays as it was.
dc exec -T -u agent cockpit sh -c "echo note > $brain/Memory/b.md" || fail "agent cannot write in the brain's Memory/"
brain_cycle
[ "$(remote 'cat Memory/b.md')" = note ] || fail "a note the agent wrote did not reach the remote"
[ "$(remote 'cat Memory/a.md')" = a ] || fail "Memory/a.md changed on the remote"
# A change on both sides between two runs: both versions must survive, under whatever names bisync gives them.
dc stop brain-sync >/dev/null
remote 'echo remote-edit > Memory/a.md'
dc exec -T -u agent cockpit sh -c "echo agent-edit > $brain/Memory/a.md"
dc start brain-sync >/dev/null
brain_cycle
remote_memory=$(remote 'cat Memory/*')
grep -qx remote-edit <<< "$remote_memory" || fail "the conflict lost the remote's version"
grep -qx agent-edit <<< "$remote_memory" || fail "the conflict lost the agent's version"
echo "after a conflict the remote holds: $(remote 'ls Memory' | paste -sd ' ')"
# A session deleting a quarter of the brain (1 of 4 files): over --max-delete, so the run stops and Nextcloud keeps it.
brain_mark 'too many deletes'
dc exec -T -u agent cockpit rm $brain/Memory/a.md.conflict2
brain_until
[ "$(remote 'cat Memory/a.md.conflict2')" = agent-edit ] || fail "a deletion over --max-delete reached the remote"
# The README's recovery for a deletion that was a mistake: copy back only what is missing.
dc run --rm --no-deps --entrypoint rclone brain-sync --config /run/secrets/cockpit_brain_rclone copy nc:Notes/AI-OS \
  /data/Nextcloud/Notes/AI-OS --filter-from /etc/brain-sync/nc.filter --ignore-existing >/dev/null
brain_cycle
[ "$(dc exec -T -u agent cockpit cat $brain/Memory/a.md.conflict2)" = agent-edit ] || fail "the README's recovery did not bring the file back"
# Lost bisync state on a volume with files: a resync would let the remote overwrite an unsynced edit, so it stops.
dc stop brain-sync >/dev/null
docker run --rm -v "${project}_brain-state:/b" --entrypoint rm "$brain_image" -rf /b/nc
dc exec -T -u agent cockpit sh -c "echo unsynced > $brain/Memory/b.md"
brain_mark 'nc stopped: files but no bisync state'
dc start brain-sync >/dev/null
brain_until
[ "$(dc exec -T -u agent cockpit cat $brain/Memory/b.md)" = unsynced ] || fail "an unsynced edit was overwritten after the bisync state was lost"
[ "$(remote 'cat Memory/b.md')" = note ] || fail "the remote changed after the bisync state was lost"
brain_logged 'nc stopped: files but no bisync state' || fail "brain-sync did not stop on files without bisync state"
# The app password is brain-sync's alone: not in the cockpit's environment, files, image or log.
for service in cockpit brain-sync; do
  if docker inspect -f '{{json .Config.Env}}' "$(dc ps -q $service)" | grep -qF -e "$brain_pass" -e "$brain_obscured"; then
    fail "the app password is in $service's environment"
  fi
done
if dc exec -T cockpit grep -rqsF -e "$brain_pass" -e "$brain_obscured" /home /work /state /run /tmp /etc /opt; then
  fail "the app password is in a file in the cockpit container"
fi
dc exec -T brain-sync grep -qF -- "$brain_obscured" /run/secrets/cockpit_brain_rclone || fail "control: the file check cannot find the secret where it is"
if history_leaks "$image" "$brain_pass"; then fail "the app password is in an image layer"; fi
# Which brain is which: read-only for the CLIs, claude and codex alike.
for file in .claude/CLAUDE.md .codex/AGENTS.md; do
  [ "$(dc exec -T -u agent cockpit cat /home/agent/$file)" = 'smoke brain instructions' ] || fail "agent cannot read ~/$file"
  refused agent "echo x >> /home/agent/$file" || fail "agent can write ~/$file"
done
dc exec -T -u agent cockpit sh -c ': > /home/agent/.claude/.smoke-write && rm /home/agent/.claude/.smoke-write' \
  || fail "control: agent cannot write in ~/.claude at all, so the read-only check proves nothing"
log_of brain-sync >> "$work/logs.txt"
docker rm -f "$project-webdav" >/dev/null

echo "== down and up on the same volume"
# AC-1649: what an agent keeps beside its logins (Claude's .claude.json) is on a volume too, not in the container.
dc exec -T -u agent cockpit sh -c 'echo kept > /home/agent/.claude.json'
dc down >/dev/null
# A claude volume from before AC-1464 is app's: the entrypoint hands it to agent past the read-only CLAUDE.md (AC-1364).
docker run --rm --user 0 -v "${project}_claude:/v" --entrypoint chown "$image" -R app:app /v
dc up -d >/dev/null
wait_running
[ "$(dc exec -T cockpit stat -c %U /home/agent/.claude/.)" = agent ] || fail "an app-owned claude volume was not handed to agent"
# A failed hand-over still heals on the restart that follows, so only a first start that held counts.
[ "$(docker inspect -f '{{.RestartCount}}' "$(dc ps -q cockpit)")" = 0 ] || fail "the cockpit restarted while taking over an app-owned claude volume"
[ "$(fingerprint_of_log)" = "$first" ] || fail "the fingerprint changed over a down and up with the same volume"
[ "$(dc exec -T -u agent cockpit cat /home/agent/.claude.json)" = kept ] || fail "the agent's .claude.json did not outlive the container"
[ "$(dc exec -T -u app cockpit claude)" = managed-as-agent ] || fail "the managed claude did not outlive the container"
# Remove, as the server does it: the wrapper falls back to the image's claude.
dc exec -T -u app cockpit /usr/local/libexec/cockpit-cli-promote remove claude || fail "the server cannot remove a managed CLI"
[ -z "$(dc exec -T -u app cockpit ls /cli/claude)" ] || fail "remove left a managed version behind"
[[ "$(dc exec -T -u app cockpit claude --version)" == *'Claude Code'* ]] || fail "after remove the wrapper does not run the image's claude"
collect_logs

echo "== a new volume"
dc down -v >/dev/null
start
[ "$(fingerprint_of_log)" != "$first" ] || fail "control: a new volume kept the fingerprint"
collect_logs

echo "== persistent data without compose (AC-1480)"
# A plain `docker run` with no -v: the image's VOLUME lines make anonymous volumes, so a new container started with
# --volumes-from keeps the state, and the certificate's fingerprint with it. Secrets are files, as in compose.
plain_run() {
  local name=$1; shift
  docker run -d --name "$name" -v "$work/secrets:/run/in:ro" -e COCKPIT_STATE_ROOT=/state -e COCKPIT_CONNECT_KEY_FILE=/run/in/connect-key "$@" "$image" >/dev/null
  for _ in $(seq 60); do
    plain_log=$(docker logs "$name" 2>&1)
    grep -qF 'Cockpit.Server running' <<< "$plain_log" && return 0
    [ "$(docker inspect -f '{{.State.Running}}' "$name")" = true ] || break
    sleep 1
  done
  docker logs "$name" 2>&1 | tail -n 15
  fail "the plain container $name did not report running"
}
plain_fingerprint() { docker logs "$1" 2>&1 | sed -n 's/.*presents certificate fingerprint \([0-9A-Fa-f]*\)\..*/\1/p' | tail -n 1; }
plain_run "$project-plain1"
plain_first=$(plain_fingerprint "$project-plain1")
[ -n "$plain_first" ] || fail "the plain container's log names no certificate fingerprint"
docker stop "$project-plain1" >/dev/null
plain_run "$project-plain2" --volumes-from "$project-plain1"
[ "$(plain_fingerprint "$project-plain2")" = "$plain_first" ] || fail "the fingerprint changed over a new container with --volumes-from"
# Control: without --volumes-from the same command gets new volumes, so a fingerprint that stays proves the VOLUME lines.
plain_run "$project-plain3"
[ "$(plain_fingerprint "$project-plain3")" != "$plain_first" ] || fail "control: a container without --volumes-from kept the fingerprint"
docker rm -fv "$project-plain1" "$project-plain2" "$project-plain3" >/dev/null

echo "== bind-mounts with the documented owners (AC-1480)"
# What deploy/README.md says to create. app is 1654:1654 and agent 1700:1700 in the image; read here, not assumed.
app_ids=$(docker run --rm --entrypoint sh "$image" -c 'echo $(id -u app):$(id -g app)')
[ "$app_ids" = 1654:1654 ] || fail "the README documents app as 1654:1654, the image has $app_ids"
agent_ids=$(docker run --rm --entrypoint sh "$image" -c 'echo $(id -u agent):$(id -g agent)')
[ "$agent_ids" = 1700:1700 ] || fail "the README documents agent as 1700:1700, the image has $agent_ids"
# A fresh volume takes the image's owners and modes, before the entrypoint runs (overridden here): /state is the
# server's alone, and nothing is open to other users.
want='/state app 700|/cli root 750|/cli/claude agent 750|/cli/.staging app 2750|/home/agent agent 750|/work app 2770|/home/agent/.claude agent 2770|/home/agent/.codex agent 2770|/home/app/.claude agent 2770|/home/app/.codex agent 2770|/home/app/.ssh app 700|/home/agent/.ssh agent 700|/home/agent/Nextcloud agent 700'
IFS='|' read -ra rows <<< "$want"
for row in "${rows[@]}"; do
  read -r path owner mode <<< "$row"
  [ "$(docker run --rm --entrypoint stat "$image" -c '%U %a' "$path")" = "$owner $mode" ] || fail "$path is not $owner $mode in the image"
done
mkdir -p "$work/bind"/{state,work,claude,codex,ssh,agent-ssh,brain}
bind_mounts=(-v "$work/bind/state:/state" -v "$work/bind/work:/work" -v "$work/bind/claude:/home/agent/.claude" -v "$work/bind/claude:/home/app/.claude"
  -v "$work/bind/codex:/home/agent/.codex" -v "$work/bind/codex:/home/app/.codex" -v "$work/bind/ssh:/home/app/.ssh" -v "$work/bind/agent-ssh:/home/agent/.ssh"
  -v "$work/bind/brain:/home/agent/Nextcloud")
bind_owners() {
  docker run --rm --user 0 -v "$work/bind:/b" --entrypoint sh "$image" -c '
    cd /b && chown 1654:1654 state ssh && chmod 0700 state ssh && chown 1654:1700 work && chmod 2770 work     && chown 1700:1700 claude codex agent-ssh brain && chmod 2770 claude codex && chmod 0700 agent-ssh brain'
}
bind_owners
plain_run "$project-bind" "${bind_mounts[@]}"
docker exec -u app "$project-bind" sh -c 'touch /state/w /work/app-file' || fail "the server cannot write a documented bind-mount"
docker exec -u agent "$project-bind" sh -c 'touch /work/agent-file /home/agent/.claude/w && rm /work/agent-file /home/agent/.claude/w' || fail "an agent session cannot write a documented bind-mount"
# The two claude mounts are one host path: what the server writes on its side, the agent reads on its own.
docker exec -u app "$project-bind" sh -c 'touch /home/app/.claude/shared' || fail "the server cannot write its side of the claude bind-mount"
docker exec -u agent "$project-bind" sh -c 'test -e /home/agent/.claude/shared && rm /home/agent/.claude/shared' || fail "the agent does not see the server's side of the claude bind-mount"
docker rm -fv "$project-bind" >/dev/null
# A wrong owner is refused with the documented message and exit 1, not a server that starts and fails later. Two cases:
# /state owned by root (the server cannot write) and /work owned by app alone (the agent cannot).
bad_bind() {
  local dir=$1 owner=$2 mode=$3 message=$4 code bad
  docker run --rm --user 0 -v "$work/bind:/b" --entrypoint sh "$image" -c "chown $owner /b/$dir && chmod $mode /b/$dir"
  docker run -d --name "$project-badbind" "${bind_mounts[@]}" -e COCKPIT_STATE_ROOT=/state -e COCKPIT_CONNECT_KEY_FILE=/run/in/connect-key     -v "$work/secrets:/run/in:ro" "$image" >/dev/null
  code=$(timeout 60 docker wait "$project-badbind") || fail "the server kept running on a bind-mount with the wrong owner ($dir)"
  bad=$(docker logs "$project-badbind" 2>&1)
  [ "$code" = 1 ] || fail "a wrong-owner bind-mount ($dir) ended with exit $code, not 1"
  grep -qF -- "$message" <<< "$bad" || fail "the wrong-owner refusal for $dir names no reason: $bad"
  if grep -qF 'Cockpit.Server running' <<< "$bad"; then fail "the server started on a bind-mount it cannot write ($dir)"; fi
  docker rm -fv "$project-badbind" >/dev/null
  bind_owners
}
bad_bind state root:root 0755 'entrypoint: /state is not writable by app (uid 1654)'
# Writable by all, so the owner is what is wrong: agent could read /state.
bad_bind state root:root 0777 'entrypoint: /state is owned by root, not app (uid 1654)'
bad_bind brain root:root 0777 'entrypoint: /home/agent/Nextcloud is owned by root, not agent (uid 1700)'
bad_bind work 1654:1654 0755 'entrypoint: /work is not writable by agent (uid 1700)'

# The right owner with a mode that is too wide is narrowed before the server starts, and the log says so.
docker run --rm --user 0 -v "$work/bind:/b" --entrypoint chmod "$image" 0755 /b/state
plain_run "$project-bind" "${bind_mounts[@]}"
bind_log=$(docker logs "$project-bind" 2>&1)
grep -qF 'entrypoint: /state had mode 755, now 700' <<< "$bind_log" || fail "a too-wide /state mode was not reported"
[ "$(docker exec "$project-bind" stat -c %a /state)" = 700 ] || fail "a too-wide /state mode was not narrowed"
! docker exec -u agent "$project-bind" test -r /state || fail "agent can read a /state that was too wide"
docker exec -u app "$project-bind" test -r /state || fail "control: app cannot read its own /state"
docker rm -fv "$project-bind" >/dev/null
bind_owners

echo "== a held node port stops the server"
dc down -v >/dev/null
docker run -d --name "$project-holder" --entrypoint node "$image" -e 'require("net").createServer().listen(20383); setInterval(() => {}, 1000)' >/dev/null
set +e
held=$(timeout 60 docker run --rm --network "container:$project-holder" -v "$COCKPIT_CONNECT_KEY_PATH:/run/secrets/key:ro" \
  -e COCKPIT_STATE_ROOT=/state -e COCKPIT_CONNECT_KEY_FILE=/run/secrets/key "$image" 2>&1)
code=$?
set -e
echo "$held" >> "$work/logs.txt"
docker rm -f "$project-holder" >/dev/null
[ "$code" != 0 ] && [ "$code" != 124 ] || fail "the server did not stop on a held node port (exit $code)"
if grep -qF 'Cockpit.Server running' <<< "$held"; then fail "the server reported running on a held node port"; fi
grep -qF 'the node door is not listening' <<< "$held" || fail "the held-port refusal names no reason"

echo "== encryption on: an encrypted state is refused"
dc down -v >/dev/null
dotnet run --project tests/Cockpit.ServerSeed --configuration Release -- "$work/seed" "$work/seed/password"
dc create >/dev/null
docker run --rm --user 0 -v "${project}_state:/state" -v "$work/seed:/seed:ro" --entrypoint sh "$image" -c 'cp -a /seed/. /state/ && chown -R app:app /state'
set +e
refused=$(dc run --rm --no-deps cockpit 2>&1)
code=$?
set -e
echo "$refused" >> "$work/logs.txt"
[ "$code" != 0 ] || fail "the server started with encrypted credentials"
grep -qF 'this state has encrypted credentials, and the server does not support encryption' <<< "$refused" || fail "the refusal names no reason"

echo "== no secret in a log"
if grep -qF -e "$unlock" -e "$key" -e "$brain_pass" -e "$brain_obscured" "$work/logs.txt"; then fail "a secret is in the container log"; fi
echo "smoke passed"
