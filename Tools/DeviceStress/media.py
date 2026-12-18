"""Verdict for a dedicated two-participant call. No device I/O or raw log parsing."""

from collections import deque


def counters(sample, outbound, kind):
    """Keep layers separate: encoding on one RID and sending on another isn't progress."""
    names = ("packets", "bytes") if kind == "audio" else (
        ("encoded", "sent") if outbound else ("decoded",))
    result = {}
    for stream in sample["streams"]:
        if stream["outbound"] != outbound or stream["kind"] != kind or not stream["key"]:
            continue
        values = tuple(stream.get(name, -1) for name in names)
        available = any if kind == "audio" else all
        if available(v >= 0 for v in values):
            result[stream["key"]] = values
    return result


def advanced(previous, current, audio):
    comparable = False
    for key in previous.keys() & current.keys():
        changes = [b - a for a, b in zip(previous[key], current[key]) if min(a, b) >= 0]
        if changes and min(changes) >= 0:
            comparable = True
            if (max(changes) if audio else min(changes)) > 0:
                return True
    return False if comparable else None


class Window:
    """Three or more fresh paired samples; allow intermittent audio due to DTX."""

    def __init__(self, wanted, stimulated=False):
        self.wanted = wanted
        self.stimulated = stimulated
        self.history = deque(maxlen=6)
        self.identity = None
        self.last = None
        self.verdict = "inconclusive"
        self.reason = "no fresh samples"

    def reset(self, reason, verdict="inconclusive"):
        self.history.clear()
        self.verdict, self.reason = verdict, reason
        return False

    def observe(self, pair):
        sequence = tuple(s["sequence"] for s in pair)
        identity = tuple((s["session"], s["remote"], s["epoch"], s["subscribeAudio"],
                          s["subscribeVideo"]) for s in pair)
        if identity != self.identity:
            self.reset("new peer, session or subscription")
            self.identity = identity
        elif self.last:
            if any(a < b for a, b in zip(sequence, self.last)):
                return self.reset("out-of-order samples")
            if any(a == b for a, b in zip(sequence, self.last)):
                return False
        self.last = sequence

        required = {}
        for i, device in enumerate(("Android", "iOS")):
            local, other = pair[i], pair[1 - i]
            if local["paused"] or local["state"] != "Joined":
                return self.reset(f"{device}: not joined in foreground")
            if not local["session"] or local["session"] != other["remote"]:
                return self.reset("waiting for matching participant sessions")

            for j, kind in enumerate(("audio", "video")):
                enabled = self.wanted[i][j]
                if local["want" + kind.title()] != enabled or local[kind] != enabled:
                    return self.reset(f"{device}: {kind} publication mismatch", "fail")
                if enabled and local["publisher"] != "Connected":
                    return self.reset(f"{device}: publisher not Connected", "fail")
                if enabled:
                    # Turning off a remote subscription does not mute the publisher.
                    sending = counters(local, True, kind)
                    if not sending:
                        return self.reset(f"{device} path: missing {kind} send stats")
                    required[device, kind, "send"] = sending
                subscribed = other["subscribe" + kind.title()]
                if subscribed not in (0, 1):
                    return self.reset("subscription unavailable")
                if not subscribed:
                    continue
                if enabled and other[kind + "Paused"]:
                    return self.reset(f"{device}: remote {kind} server-paused")
                if other["remote" + kind.title()] != enabled:
                    return self.reset(f"{device}: remote {kind} track mismatch", "fail")
                if not enabled:
                    continue
                if other["subscriber"] != "Connected":
                    return self.reset(f"{device}: opposite subscriber not Connected", "fail")
                receiving = counters(other, False, kind)
                if not receiving:
                    return self.reset(f"{device} path: missing {kind} receive stats")
                required[device, kind, "receive"] = receiving

        if not any(direction == "receive" for _, _, direction in required):
            return self.reset("no subscribed media paths")
        if self.history and any(advanced(self.history[-1][key], values, key[1] == "audio") is None
                                for key, values in required.items()):
            self.reset("stream or counter reset")
        self.history.append(required)
        if len(self.history) < 3:
            return False

        samples = list(self.history)
        for device, kind, direction in sorted(required, key=lambda k: k[1] == "audio"):
            key = device, kind, direction
            audio = kind == "audio"
            rows = samples if audio else samples[-3:]
            if sum(advanced(a[key], b[key], audio) for a, b in zip(rows, rows[1:])) < 2:
                self.reason = f"{device} path: {kind} {direction} stalled"
                self.verdict = "fail"
                if audio and not self.stimulated:
                    self.verdict = "inconclusive"
                    self.reason += " (possible DTX; repeat with --stimulus)"
                return False
        self.verdict, self.reason = "pass", "both devices progressing"
        return True
