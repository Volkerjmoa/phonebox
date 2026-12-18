#!/system/bin/sh
# PhoneBox: finds the computer again when it was switched on with the phone already plugged in (#1825).
#
# A computer that is starting does not answer on its USB port yet. After 5 seconds without an answer Android takes the
# port for a wall charger and stays with that: the phone only charges until the cable is plugged in again. There is no
# adb at that moment, so this runs on the phone. The agent starts it over adb (AdbReverse.UsbReconnect.cs); it keeps
# running while the computer is off and ends when the phone restarts.
#
# It acts only on a port that looked like a computer for a few seconds and then like a charger: a wall charger looks
# like one at once, and a computer that answered for longer was really there. Then it asks for the other role (power
# source and USB host). The computer refuses, the port lets go for about 8 seconds, and Android detects everything
# again, as after a replug. "svc usb resetUsbPort" is not enough: it does not repeat the charger detection.
#
# $1 names this version of the script, so the agent can tell which one is running.
DIR=${PHONEBOX_DIR:-/data/local/tmp}        # the two variables are for the tests
UPTIME=${PHONEBOX_UPTIME:-/proc/uptime}
SELF=$DIR/phonebox-usb.sh # the agent deletes it to stop this script: gone means stop
LOG=$DIR/phonebox-usb.log
PIDFILE=$DIR/phonebox-usb.pid
MAX=15   # replugs for one start of the computer, about 5 minutes
BRIEF=12 # seconds: a port that answered for this long is a computer

trim() { if [ -f "$LOG" ] && [ "$(wc -l < "$LOG")" -gt 300 ]; then tail -n 150 "$LOG" > "$LOG.tmp" && mv "$LOG.tmp" "$LOG"; fi; }
log() { echo "$(date '+%m-%d %H:%M:%S') $*" >> "$LOG"; }
seconds() { read -r up idle < "$UPTIME"; echo "${up%%.*}"; }
power() {
  case "$(dumpsys battery 2>/dev/null)" in
    *"USB powered: true"*) echo usb ;;
    *"AC powered: true"*) echo ac ;;
    *) echo none ;;
  esac
}
# the first power_role line is the port's own state, the others list what it could be
role() { dumpsys usb 2>/dev/null | sed -n 's/^ *power_role=//p' | head -n 1; }

# A phone that sleeps freezes this script. The processor is kept on while it decides or tries; the screen may go off.
# The PhoneBox app holds the wake lock (UsbWakeReceiver.kt) and answers result=1: it lets go by itself a minute after
# the last ask, so the script asks again every 30 seconds, and a script that was stopped cannot keep the phone awake.
# An app from before that receiver does not answer: then "cmd power set-wakelock", which some Android versions have
# (Android 17 does, older ones may not); that one stays until it is let go. With neither the script still works, but
# a phone that sleeps meanwhile may only find the computer once it wakes.
WAKE="am broadcast -f 32 -a net.oxog.phonebox.deskpanel.USB_RECONNECT_WAKE -n net.oxog.phonebox.deskpanel/.UsbWakeReceiver --ez hold"
want=0  # 1: deciding or trying, the processor should stay on
lock=   # who holds it: app, cmd, none (nobody could), empty (not asked)
asked=0
hold() {
  want=1
  case $lock in
    cmd) return ;;
    app | none) if [ $(($(seconds) - asked)) -lt 30 ]; then return; fi ;;
  esac
  asked=$(seconds)
  case "$($WAKE true 2>/dev/null)" in *"result=1"*) lock=app; return ;; esac
  case "$(cmd power set-wakelock acquire PARTIAL_WAKE_LOCK 2>/dev/null)" in *"held=true"*) lock=cmd; return ;; esac
  if [ "$lock" != none ]; then log "no wake lock: neither the app nor Android keeps the phone awake"; fi
  lock=none
}
release() {
  case $lock in
    app) $WAKE false >/dev/null 2>&1 ;;
    cmd) cmd power set-wakelock release PARTIAL_WAKE_LOCK >/dev/null 2>&1 ;;
  esac
  want=0
  lock=
}

swapped=0 # 1: this script asked the port for the other role and has not seen it come back yet
# Stopped (the agent, or a newer script): the port gets its role back and the lock goes. Deleted by the agent: no log
# or process id stays behind either.
quit() {
  if [ $swapped = 1 ]; then dumpsys usb set-port-roles "$port" sink device >/dev/null 2>&1; fi
  release
  if [ ! -f "$SELF" ]; then rm -f "$PIDFILE" "$LOG"; fi
  exit 0
}

replug() {
  swapped=1
  dumpsys usb set-port-roles "$port" source host >/dev/null 2>&1
  sleep 4
  n=0
  while [ "$(power)" = none ] && [ $n -lt 10 ]; do
    if [ "$(role)" = source ]; then
      # a laptop can accept the role: the phone would power it and run its battery down
      log "the other side took the role: giving it back, not trying again"
      dumpsys usb set-port-roles "$port" sink device >/dev/null 2>&1
      tries=$MAX
    fi
    n=$((n + 1))
    if [ $want = 1 ]; then hold; fi
    sleep 2
  done
  if [ "$(role)" != source ]; then swapped=0; fi # else given back below, round after round
  sleep 7 # powered again: without a computer it takes 5 seconds to look like a charger
}

old=$(cat "$PIDFILE" 2>/dev/null)
if [ -n "$old" ] && [ "$old" != $$ ] && grep -q phonebox-usb.sh "/proc/$old/cmdline" 2>/dev/null; then
  kill "$old"
  n=0
  while [ -d "/proc/$old" ] && [ $n -lt 10 ]; do sleep 1; n=$((n + 1)); done # it gives back what it took
  # a script from before 2026-12-18 gives back nothing: what is still held now is its own
  $WAKE false >/dev/null 2>&1
  if cmd power set-wakelock list 2>/dev/null | grep -q held=true; then cmd power set-wakelock release PARTIAL_WAKE_LOCK >/dev/null 2>&1; fi
fi
echo $$ > "$PIDFILE" # at once: the agent finds a script that is still starting
trap quit TERM INT
trim
port=$(dumpsys usb 2>/dev/null | sed -n '/usb_ports=/,$s/^ *id=\([A-Za-z0-9_-]*\)$/\1/p' | head -n 1)
if [ -z "$port" ]; then log "no USB-C port that can change its role"; rm -f "$PIDFILE"; exit 0; fi
log "started on $port, pid $$, version $1"

last=    # the state of the round before; empty when it says nothing about this one
since=0  # when the port began to look like a computer
taken=0  # 1: it looked like a computer, then like a charger
tries=0
before=$(seconds)
while :; do
  if [ ! -f "$SELF" ]; then quit; fi # deleted: the agent stopped it, even if it could not reach this process
  t=$(seconds)
  # The phone slept in between: what it saw before says nothing about now, as for a computer that started meanwhile.
  # The price: a wake that is not the computer's doing, in the 12 seconds before that computer shuts down, can cost one
  # useless round of replugs (CodeRabbit on #1969); keeping the old state instead would miss the computer that started.
  if [ $((t - before)) -gt 10 ]; then last=; fi
  before=$t
  now=$(power)
  if [ "$now" != "$last" ]; then log "power: $now"; fi
  if [ $want = 1 ]; then hold; fi # still deciding or trying: ask again before it lets go
  case $now in
    usb)
      if [ "$last" != usb ]; then since=$t; hold; fi
      if [ $want = 1 ] && [ $((t - since)) -ge $BRIEF ]; then
        if [ $tries -gt 0 ]; then log "computer found after $tries replug(s)"; fi
        tries=0
        taken=0
        release
      fi
      ;;
    ac)
      case $last in
        usb) if [ $((t - since)) -lt $BRIEF ]; then taken=1; fi ;;
        replug | ac) ;;
        *) taken=0 ;;
      esac
      if [ $taken = 0 ]; then
        release
      elif [ $tries -ge $MAX ]; then
        log "no computer answered: waiting for the next plug"
        taken=0
        release
      elif [ "$last" != usb ]; then # seen twice: an unplugged phone says ac for a second too
        tries=$((tries + 1))
        log "replug $tries of $MAX"
        replug
        last=replug
        before=$(seconds)
        continue
      fi
      ;;
    none)
      if [ "$last" != none ]; then trim; fi
      # the role it asked for stayed: give it back again (a phone that powers a USB stick of its own is left alone)
      if [ $swapped = 1 ]; then
        if [ "$(role)" = source ]; then dumpsys usb set-port-roles "$port" sink device >/dev/null 2>&1; else swapped=0; fi
      fi
      taken=0
      tries=0
      release
      ;;
  esac
  last=$now
  sleep 3
done
