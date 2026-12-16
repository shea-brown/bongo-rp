"""Generates the gang turf capture drums as a WAV (docs/jobs-crime-and-trade.md, "Built: gang turf").

2026-12-14: "I'm wanting a little bit more interactivity ... whenever you're doing the capture as a gangster
... almost like a drum beat, just a faint drum beat, like while it's happening."

- turf_drums (loop, 4 bars at 84 BPM, about 11.4 s): deep war drums (remade 2026-12-14 after the feedback: "not quite as
  intense as I had hoped ... maybe no maracas ... like a war drum, just very deep and visceral"): a big drum near
  48 Hz and a mid drum near 72 Hz, muffled skin slaps, a dark hall; no shaker. Earlier version: A floor tom (about 75 Hz) and a
  higher tom (about 105 Hz), each a sine whose pitch drops fast from the strike, with a little second partial for
  the shell and a short noisy slap of the stick on the head; soft ghost notes; a quiet shaker on the sixteenths,
  leaning on the off-beats; a small fill in the last bar. GangSystem.Drums.cs plays it for gang members standing in a
  zone while its capture bar runs, quietly, a little faster (higher pitch) when the zone is contested.

The hits wrap round the loop's end and the file is filtered as if it had been playing, so it repeats without a click;
the WAV carries a smpl loop over the whole file. Original, no licence.
Usage: python tools/audio/make_turf_sounds.py <out_dir>
"""
import math, random, struct, sys, wave

RATE = 44100
BPM = 84
BARS = 4
STEPS = 8  # eighths in a bar


def silence(seconds):
    return [0.0] * int(round(seconds * RATE))


def noise():
    return random.random() * 2 - 1


class Biquad:
    """RBJ band-pass (0 dB peak), low-pass or high-pass."""

    def __init__(self, kind, freq, q):
        w0 = 2 * math.pi * min(max(freq, 20.0), RATE * 0.45) / RATE
        alpha = math.sin(w0) / (2 * q)
        cos = math.cos(w0)
        if kind == "bp":
            b0, b1, b2 = alpha, 0.0, -alpha
        elif kind == "hp":
            b0 = b2 = (1 + cos) / 2
            b1 = -(1 + cos)
        else:
            b0 = b2 = (1 - cos) / 2
            b1 = 1 - cos
        a0 = 1 + alpha
        self.b0, self.b1, self.b2 = b0 / a0, b1 / a0, b2 / a0
        self.a1, self.a2 = -2 * cos / a0, (1 - alpha) / a0
        self.x1 = self.x2 = self.y1 = self.y2 = 0.0

    def run(self, x):
        y = self.b0 * x + self.b1 * self.x1 + self.b2 * self.x2 - self.a1 * self.y1 - self.a2 * self.y2
        self.x2, self.x1, self.y2, self.y1 = self.x1, x, self.y1, y
        return y


def filtered(buf, kind, freq, q):
    f = Biquad(kind, freq, q)
    return [f.run(x) for x in buf]


def add(buf, part, at, gain=1.0):
    """Mixes part into buf at a time; what runs past the end comes round to the start (it's a loop)."""
    start = int(round(at * RATE))
    n = len(buf)
    for j, x in enumerate(part):
        buf[(start + j) % n] += x * gain


def tom(freq, tau, slap=1.0):
    """One drum hit: a sine that starts 1.7x high and drops to its note in ~25 ms, then sags a little as it rings;
    a quicker second partial (the shell); a few ms of band-passed noise (the stick) and a dull low thud."""
    n = int(tau * 6 * RATE)
    out, phase, phase2 = [], 0.0, 0.0
    for j in range(n):
        t = j / RATE
        f = freq * (1 + 0.7 * math.exp(-t / 0.012)) * (1 - 0.08 * min(1.0, t / (tau * 3)))
        phase += 2 * math.pi * f / RATE
        phase2 += 2 * math.pi * f * 1.58 / RATE
        env = min(1.0, t / 0.0012) * math.exp(-t / tau)
        out.append(env * (math.sin(phase) + 0.22 * math.exp(-t / (tau * 0.35)) * math.sin(phase2)))

    m = int(0.02 * RATE)
    burst = [math.exp(-(j / RATE) / 0.004) * noise() for j in range(m)]
    stick = filtered(burst, "bp", 1400, 0.9)
    thud = filtered(burst, "lp", 260, 0.7)
    for j in range(m):
        out[j] += slap * (0.35 * stick[j] + 0.9 * thud[j])
    return out


def shake(amp):
    """A soft shaker: a short swell of bright noise."""
    n = int(0.07 * RATE)
    raw = []
    for j in range(n):
        t = j / RATE
        env = min(1.0, t / 0.012) * math.exp(-max(0.0, t - 0.012) / 0.018)
        raw.append(env * noise())
    return [amp * x for x in filtered(filtered(raw, "hp", 4500, 0.7), "lp", 9000, 0.7)]


def war_drum(freq, tau, skin=1.0):
    """A big war drum (2026-12-14, we: "almost like a war drum, just very deep and visceral", "no maracas"): a
    sine struck about 2.2x high that falls to a deep note in ~40 ms and keeps sinking a little as it booms, a weak
    inharmonic shell partial, a sub layer an octave down, and a muffled slap of the hand or mallet on the skin
    (low-passed noise, no bright stick)."""
    n = int(tau * 7 * RATE)
    out, p1, p2, p3 = [], 0.0, 0.0, 0.0
    for j in range(n):
        t = j / RATE
        f = freq * (1 + 1.2 * math.exp(-t / 0.018)) * (1 - 0.12 * min(1.0, t / (tau * 4)))
        p1 += 2 * math.pi * f / RATE
        p2 += 2 * math.pi * f * 1.47 / RATE
        p3 += 2 * math.pi * f * 0.5 / RATE
        env = min(1.0, t / 0.002) * math.exp(-t / tau)
        out.append(env * (math.sin(p1) + 0.16 * math.exp(-t / (tau * 0.3)) * math.sin(p2) + 0.45 * math.exp(-t / (tau * 1.3)) * math.sin(p3)))
    m = int(0.05 * RATE)
    burst = [math.exp(-(j / RATE) / 0.008) * noise() for j in range(m)]
    slap = filtered(filtered(burst, "lp", 700, 0.8), "hp", 90, 0.7)
    for j in range(m):
        out[j] += skin * 0.8 * slap[j]
    return out


# Each bar: eighth -> (drum, strength). B the big drum, M the mid drum.
GROOVE = {0: ("B", 1.0), 3: ("M", 0.55), 4: ("B", 0.9), 6: ("M", 0.5), 7: ("M", 0.6)}
ANSWER = {0: ("B", 1.0), 2: ("B", 0.7), 4: ("B", 0.95), 6: ("M", 0.6)}
FILL = {0: ("B", 1.0), 2: ("M", 0.6), 3: ("M", 0.65), 4: ("B", 0.9), 5: ("M", 0.6), 6: ("B", 0.85), 7: ("B", 1.0)}
PATTERN = [GROOVE, ANSWER, GROOVE, FILL]


def hall(buf, wet=0.28):
    """A short dark hall (Schroeder: four combs, two all-passes), run twice round so the loop's tail wraps."""
    def comb(x, delay, fb, damp):
        d = int(delay * RATE); line = [0.0] * d; out = []; i = 0; lp = 0.0
        for v in x:
            y = line[i]; lp = lp + damp * (y - lp); line[i] = v + fb * lp; i = (i + 1) % d; out.append(y)
        return out
    def allpass(x, delay, g):
        d = int(delay * RATE); line = [0.0] * d; out = []; i = 0
        for v in x:
            y = line[i]; z = v + g * y; line[i] = z; i = (i + 1) % d; out.append(y - g * z)
        return out
    two = buf + buf
    wetbuf = [0.0] * len(two)
    for delay, fb in ((0.0297, 0.80), (0.0371, 0.78), (0.0411, 0.77), (0.0437, 0.76)):
        c = comb(two, delay, fb, 0.35)
        for i, v in enumerate(c): wetbuf[i] += v * 0.25
    wetbuf = allpass(allpass(wetbuf, 0.005, 0.7), 0.0017, 0.7)
    n = len(buf)
    return [buf[i] + wet * wetbuf[n + i] for i in range(n)]


def drums():
    step = 60.0 / BPM / 2
    buf = silence(step * STEPS * BARS)
    big = war_drum(48, 0.45)
    mid = war_drum(72, 0.28, skin=0.8)
    voices = {"B": big, "M": mid}
    for bar, hits in enumerate(PATTERN):
        for s in range(STEPS):
            if s in hits:
                kind, strength = hits[s]
                at = (bar * STEPS + s) * step
                add(buf, voices[kind], at + random.uniform(-0.006, 0.006), strength * random.uniform(0.93, 1.04))
    return hall(buf)


def write(path, buf, peak_to, lowpass=9000):
    lp = Biquad("lp", lowpass, 0.707)
    # filter two passes round so the filter starts the file as it ends it (no click at the seam)
    doubled = [lp.run(x) for x in buf + buf]
    buf = doubled[len(buf):]
    peak = max(abs(x) for x in buf) or 1.0
    frames = bytearray()
    for x in buf:
        frames += struct.pack('<h', int(max(-1.0, min(1.0, x / peak * peak_to)) * 32000))
    with wave.open(path, 'wb') as w:
        w.setnchannels(1); w.setsampwidth(2); w.setframerate(RATE); w.writeframes(bytes(frames))

    # a smpl chunk looping the whole file, for players that read loop points from the WAV
    smpl = struct.pack('<9I', 0, 0, int(1e9 / RATE), 60, 0, 0, 0, 1, 0)
    smpl += struct.pack('<6I', 0, 0, 0, len(buf) - 1, 0, 0)
    with open(path, 'r+b') as f:
        f.seek(0, 2)
        f.write(b'smpl' + struct.pack('<I', len(smpl)) + smpl)
        size = f.tell()
        f.seek(4)
        f.write(struct.pack('<I', size - 8))


def main(out_dir):
    random.seed(7)
    write(f"{out_dir}/turf_drums.wav", drums(), 0.9, lowpass=2800)


if __name__ == "__main__":
    main(sys.argv[1] if len(sys.argv) > 1 else ".")
