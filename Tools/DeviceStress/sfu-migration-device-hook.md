# SFU migration device hook

Use this path on a development player of the UI Toolkit sample. It is QA tooling, not a customer API.
Build with **Tools → Stream → ADB Test**. That menu produces a development build with
`STREAM_VIDEO_ADB_TEST_HOOK`. Rebuild the player after any hook change.

Keep `STREAM_LOCAL_SFU` **off**. That define pins the SFU socket to localhost and cannot move to another SFU.

Use dedicated USB-connected test phones, not personal devices. Join a call against the normal Stream
environment. The local participant must be `Joined` before either command.

## Send a command

Android appends one line to `adbtest-cmd` under `Android/data/<package>/files/`:

```sh
# <id> is any unused positive integer
adb shell "echo '1 go-away' >> /sdcard/Android/data/<package>/files/adbtest-cmd"
adb shell "echo '2 drop-sfu' >> /sdcard/Android/data/<package>/files/adbtest-cmd"
```

iOS cannot append. Write one whole line, including the trailing newline, to `adbtest-action` in the
app `Documents/` directory:

```
1 go-away
```

or

```
1 drop-sfu
```

A later command needs a new id. Commands sent while the call is not `Joined`, or while recovery is
already running, write `ADBTEST event name=command-failed` with `not-joined` or `no-session` and do
not start a second recovery.

## Read the result

Read `adbtest-events` on the device (`Android/data/<package>/files/` or iOS `Documents/`).
Each `ADBTEST local` line includes:

- `state=` calling state, including `Migrating`
- `session=` aliased session id
- `sfu=` aliased SFU host

The hook writes that line immediately after `go-away`, `drop-sfu`, and `status`, and again on every
calling-state change. Do not wait for the 2-second heartbeat to catch `Migrating`. Compare aliases
only on the same device.

## `go-away`

`go-away` calls the same handler as a real SFU GoAway. The call becomes `Migrating`. Classify the
later `Joined` line from the aliases:

- **Successful-migration signature:** `Migrating`, then `Joined`, the **same** session alias, and
  usually a different `sfu=` alias.
- **Fallback signature:** `Migrating`, then about 7 seconds later REJOIN, then `Joined` with a
  **new** session alias.

A client-injected GoAway used to be assumed to take the fallback path, because the SFU had not been
asked to drain. On 2026-12-22 an Android development player on the normal Stream environment did
**not** fall back: `go-away` logged `Migrating` with session alias `AEB3F3BC3E70EA55` and SFU alias
`09C3596BE8588F0C`, then `Joined` about 1 second later with the same session alias and SFU alias
`DF986607C80458E1`. An earlier run on the same phone showed `participantMigrationComplete` from the
old SFU socket.
Record the aliases from the run in front of you. Do not score a fallback as a completed migration,
and do not score `Migrating` alone as a pass.

If completion never arrives, the client still waits about 7 seconds and falls back to REJOIN with a
new session id. That remains a fallback pass.

## `drop-sfu`

`drop-sfu` drops the current SFU socket without a leave request and without a clean close. Recovery
is FAST or REJOIN, never MIGRATE. Expect no `Migrating` line. FAST keeps the session alias. REJOIN
uses a new session alias.

On the same 2026-12-22 Android run, `drop-sfu` logged `Reconnecting` with no `Migrating`, then
recovered to `Joined`. FAST attempts failed `SetPublisher` while local tracks were unpublished, and
the client then rejoined with a new session alias (`02073F9D25F540BC` → `53789CEEB9CC6DD9`).
