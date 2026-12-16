"""Generates the meth lab's sounds as WAVs (docs/crime-launch-plan.md, "Built: C", the fuller process).

2026-12-14: "there should be sounds to this, like ... chemicals bubbling and ... steam".

- meth_bubble (loop, 3 s): a simmering flask: a low liquid rumble with bubbles popping all through it, each a short
  blip whose pitch rises as it bursts. MethLabVisual raises its volume and pitch as the batch heats.
- meth_steam (loop, 2 s): a steady steam hiss with a slow flutter: overheating, and hot trays cooling.
- meth_sizzle (one-shot): a hot tray set down on the rack: a sharp crackling sizzle that dies into a hiss.
- meth_pour (loop, 1.5 s): liquid pouring into a tray: a wet band-passed stream with small gurgles. Also played once
  for each supply added to the lab.
- meth_crack_1, meth_crack_2 (one-shot): a hammer tap cracking a brittle glassy sheet: a dull knock, a sharp snap
  and a few glassy tinkles.
- meth_shatter (one-shot): the sheet's last hit: a harder snap and a shower of small shards settling.
- meth_shake (loop, 1.2 s, added 2026-12-14 for the shake step): a flask shaken side to side: liquid sloshing back and
  forth six times a second (a swelling wet swoosh each way, ending in a slap), with loose grains rattling against the
  glass and a faint glassy clink at each turn. MethLabVisual raises its volume and pitch the harder it's shaken.

Loops are crossfaded end into start, and filtered as if they had been playing, so they repeat without a click.
Original, no licence. Usage: python tools/audio/make_meth_sounds.py <out_dir>
"""
import math, random, struct, sys, wave

RATE = 44100


def silence(seconds):
    return [0.0] * int(seconds * RATE)


def noise():
    return random.random() * 2 - 1


class Biquad:
    """RBJ band-pass (0 dB peak), low-pass or high-pass; the centre can move between blocks."""

    def __init__(self, kind, freq, q):
        self.kind, self.q = kind, q
        self.x1 = self.x2 = self.y1 = self.y2 = 0.0
        self.set(freq)

    def set(self, freq):
        w0 = 2 * math.pi * min(max(freq, 20.0), RATE * 0.45) / RATE
        alpha = math.sin(w0) / (2 * self.q)
        cos = math.cos(w0)
        if self.kind == "bp":
            b0, b1, b2 = alpha, 0.0, -alpha
        elif self.kind == "hp":
            b0 = b2 = (1 + cos) / 2
            b1 = -(1 + cos)
        else:
            b0 = b2 = (1 - cos) / 2
            b1 = 1 - cos
        a0 = 1 + alpha
        self.b0, self.b1, self.b2 = b0 / a0, b1 / a0, b2 / a0
        self.a1, self.a2 = -2 * cos / a0, (1 - alpha) / a0

    def run(self, x):
        y = self.b0 * x + self.b1 * self.x1 + self.b2 * self.x2 - self.a1 * self.y1 - self.a2 * self.y2
        self.x2, self.x1, self.y2, self.y1 = self.x1, x, self.y1, y
        return y


def filtered(buf, kind, freq, q, sweep_to=None):
    f = Biquad(kind, freq, q)
    out = [0.0] * len(buf)
    n = len(buf)
    for i in range(n):
        if sweep_to is not None and i % 64 == 0:
            f.set(freq + (sweep_to - freq) * i / max(1, n - 1))
        out[i] = f.run(buf[i])
    return out


def add(buf, part, at, gain=1.0, wrap=False):
    """Mixes part into buf at a time; with wrap, what runs past the end comes round to the start (for loops)."""
    start = int(at * RATE)
    n = len(buf)
    for j, x in enumerate(part):
        k = start + j
        if wrap:
            buf[k % n] += x * gain
        elif 0 <= k < n:
            buf[k] += x * gain


def thump(freq, seconds, tau, amp, drop=0.0):
    out, phase = [], 0.0
    for j in range(int(seconds * RATE)):
        t = j / RATE
        phase += 2 * math.pi * freq * (1 - drop * min(1.0, t / seconds)) / RATE
        out.append(amp * math.exp(-t / tau) * math.sin(phase))
    return out


def bubble(f0, length, rise=1.6, tau=None):
    """One bubble: a sine blip whose pitch climbs as it bursts (the Minnaert resonance shrinking)."""
    n = int(length * RATE)
    tau = tau or length * 0.35
    out, phase = [], 0.0
    for j in range(n):
        t = j / RATE
        f = f0 * (1 + rise * t / length)
        phase += 2 * math.pi * f / RATE
        env = min(1.0, t / 0.0015) * math.exp(-t / tau)
        out.append(env * math.sin(phase))
    return out


def tinkle(f0, tau, amp):
    """A small glassy ring: two inharmonic partials decaying fast."""
    n = int(tau * 6 * RATE)
    out = []
    for j in range(n):
        t = j / RATE
        env = math.exp(-t / tau)
        out.append(amp * env * (math.sin(2 * math.pi * f0 * t) + 0.45 * math.sin(2 * math.pi * f0 * 2.76 * t + 0.7)))
    return out


def snap(length, amp, centre=4500):
    """A sharp broadband snap: a few ms of noise, bright."""
    n = int(length * RATE)
    burst = [amp * math.exp(-(j / RATE) / (length * 0.25)) * noise() for j in range(n)]
    return [a * 0.7 + b for a, b in zip(filtered(burst, "hp", 1800, 0.7), filtered(burst, "bp", centre, 1.2))]


def loop_finish(buf, xfade):
    """buf is the loop plus xfade extra seconds: the extra is crossfaded over the start, so the end runs into it."""
    m = int(xfade * RATE)
    n = len(buf) - m
    out = buf[:n]
    for i in range(m):
        w = i / m
        out[i] = out[i] * w + buf[n + i] * (1 - w)
    return out


def write(path, buf, peak_to, lowpass=7000, loop=False):
    lp = Biquad("lp", lowpass, 0.707)
    if loop:
        # filter two passes round so the filter starts the file as it ends it (no click at the seam)
        doubled = [lp.run(x) for x in buf + buf]
        buf = doubled[len(buf):]
    else:
        buf = [lp.run(x) for x in buf]
    peak = max(abs(x) for x in buf) or 1.0
    if not loop:
        fade = int(0.004 * RATE)
        for j in range(min(fade, len(buf))):
            buf[j] *= j / fade
            buf[-1 - j] *= j / fade
    frames = bytearray()
    for x in buf:
        frames += struct.pack('<h', int(max(-1.0, min(1.0, x / peak * peak_to)) * 32000))
    with wave.open(path, 'wb') as w:
        w.setnchannels(1); w.setsampwidth(2); w.setframerate(RATE); w.writeframes(bytes(frames))


# ---- loops ----

def bubbling(seconds=3.0):
    buf = silence(seconds)
    # the simmer: low rumbling noise, gently pulsing
    n = len(buf)
    rumble = [noise() for _ in range(n)]
    rumble = filtered(filtered(rumble, "lp", 260, 0.9), "lp", 260, 0.9)
    for i in range(n):
        t = i / RATE
        buf[i] += rumble[i] * 2.2 * (0.8 + 0.2 * math.sin(2 * math.pi * t / seconds * 3))
    # bubbles: lots of small ones, some bigger and lower; wrapped so the loop has no gap
    for _ in range(int(seconds * 34)):
        at = random.random() * seconds
        big = random.random() < 0.2
        f0 = random.uniform(180, 380) if big else random.uniform(420, 1300)
        length = random.uniform(0.03, 0.07) if big else random.uniform(0.012, 0.035)
        add(buf, bubble(f0, length, rise=random.uniform(1.0, 2.4)), at, (0.55 if big else 0.28) * random.uniform(0.5, 1.0), wrap=True)
    # a soft wet "blop" of noise now and then
    for _ in range(int(seconds * 4)):
        at = random.random() * seconds
        m = int(0.05 * RATE)
        blop = [math.exp(-(j / RATE) / 0.012) * noise() for j in range(m)]
        add(buf, filtered(blop, "bp", random.uniform(500, 900), 4.0), at, 0.5, wrap=True)
    return buf


def steam(seconds=2.0, xfade=0.25):
    n = int((seconds + xfade) * RATE)
    raw = [noise() for _ in range(n)]
    hiss = filtered(raw, "hp", 2600, 0.7)
    body = filtered(raw, "bp", 5200, 0.9)
    out = []
    for i in range(n):
        t = i / RATE
        flutter = 0.82 + 0.1 * math.sin(2 * math.pi * 3.1 * t) + 0.08 * math.sin(2 * math.pi * 7.3 * t + 1.1)
        out.append((hiss[i] * 0.6 + body[i]) * flutter)
    return loop_finish(out, xfade)


def pouring(seconds=1.5, xfade=0.2):
    total = seconds + xfade
    n = int(total * RATE)
    raw = [noise() for _ in range(n)]
    out = [0.0] * n
    # the stream: band-passed noise whose centre wanders, plus a little splash high up
    f = Biquad("bp", 900, 1.4)
    splash = filtered(raw, "hp", 3500, 0.7)
    for i in range(n):
        t = i / RATE
        if i % 64 == 0:
            f.set(850 + 250 * math.sin(2 * math.pi * 2.3 * t) + 120 * math.sin(2 * math.pi * 5.9 * t + 0.4))
        wob = 0.75 + 0.25 * math.sin(2 * math.pi * 11 * t + math.sin(2 * math.pi * 1.7 * t))
        out[i] = f.run(raw[i]) * 1.6 * wob + splash[i] * 0.12
    # gurgles: bubbles in the tray
    for _ in range(int(total * 22)):
        at = random.random() * total
        add(out, bubble(random.uniform(300, 900), random.uniform(0.015, 0.04), rise=random.uniform(0.8, 1.8)), at, 0.25 * random.uniform(0.4, 1.0))
    return loop_finish(out, xfade)


def shaking(seconds=1.2, xfade=0.15):
    total = seconds + xfade
    n = int(total * RATE)
    out = [0.0] * n
    strokes = 6  # per loop second: three each way
    period = 1.0 / strokes
    raw = [noise() for _ in range(n)]
    slosh = Biquad("bp", 600, 1.1)
    grit = filtered(raw, "hp", 3800, 0.8)
    for i in range(n):
        t = i / RATE
        phase = (t % period) / period
        # each stroke: the liquid swells as the flask swings, then slaps the far wall
        swell = math.sin(math.pi * phase) ** 2
        if i % 64 == 0:
            slosh.set(450 + 500 * swell)
        out[i] = slosh.run(raw[i]) * (0.25 + 1.4 * swell)
        # grains rattling, loudest just after the turn
        out[i] += grit[i] * 0.22 * math.exp(-phase / 0.25)
    k = 0
    t = 0.0
    while t < total:
        add(out, thump(random.uniform(120, 170), 0.06, 0.012, 0.35), t + period * 0.85)          # the slap at the end
        add(out, tinkle(random.uniform(2600, 3600), 0.02, 0.1 + 0.05 * (k % 2)), t + period * 0.9)  # glass at the turn
        for _ in range(4):
            add(out, bubble(random.uniform(500, 1100), random.uniform(0.01, 0.025), rise=1.2), t + random.uniform(0.1, 0.9) * period, 0.12)
        t += period
        k += 1
    return loop_finish(out, xfade)


# ---- one-shots ----

def sizzle():
    length = 1.7
    buf = silence(length)
    n = len(buf)
    raw = [noise() for _ in range(n)]
    hiss = filtered(raw, "hp", 2800, 0.7)
    mid = filtered(raw, "bp", 1600, 1.0)
    for i in range(n):
        t = i / RATE
        env = min(1.0, t / 0.008) * (0.75 * math.exp(-t / 0.35) + 0.25 * math.exp(-t / 0.9))
        buf[i] += env * (hiss[i] * 0.9 + mid[i] * 0.5)
    # crackle: dense spits early, thinning out
    for _ in range(260):
        at = (random.random() ** 2.2) * (length - 0.1)
        m = int(random.uniform(0.0006, 0.0025) * RATE)
        click = [noise() * math.exp(-j / (m * 0.3 + 1)) for j in range(m)]
        add(buf, filtered(click, "bp", random.uniform(2500, 7000), 1.3), at, random.uniform(0.3, 1.0) * math.exp(-at / 0.6))
    # the clank of the tray on the rack
    add(buf, tinkle(820, 0.05, 0.25), 0.0)
    add(buf, thump(140, 0.12, 0.03, 0.5), 0.0)
    return buf


def crack(seed):
    random.seed(seed)
    buf = silence(0.55)
    add(buf, thump(random.uniform(150, 190), 0.12, 0.025, 0.9, drop=0.3), 0.0)       # the hammer's knock
    add(buf, snap(0.012, 1.0, centre=random.uniform(3500, 5500)), 0.002)              # the sheet snapping
    add(buf, snap(0.008, 0.6, centre=random.uniform(4000, 6500)), random.uniform(0.02, 0.04))  # a second, smaller split
    for _ in range(random.randint(3, 5)):                                             # glassy ringing chips
        add(buf, tinkle(random.uniform(2300, 4800), random.uniform(0.015, 0.04), random.uniform(0.12, 0.3)), random.uniform(0.0, 0.12))
    return buf


def shatter():
    random.seed(99)
    length = 1.3
    buf = silence(length)
    add(buf, thump(165, 0.15, 0.03, 1.0, drop=0.35), 0.0)
    add(buf, snap(0.025, 1.3, centre=4200), 0.001)
    add(buf, snap(0.015, 0.8, centre=6000), 0.03)
    # a burst of breaking noise
    n = int(0.25 * RATE)
    burst = [math.exp(-(j / RATE) / 0.06) * noise() for j in range(n)]
    add(buf, filtered(burst, "hp", 2200, 0.7), 0.005, 0.6)
    # shards falling and settling: tinkles, dense at first then sparse, getting quieter
    for _ in range(60):
        at = 0.02 + (random.random() ** 1.8) * (length - 0.3)
        add(buf, tinkle(random.uniform(2000, 6000), random.uniform(0.01, 0.035), random.uniform(0.08, 0.3) * math.exp(-at / 0.45)), at)
    return buf


def main(out_dir):
    random.seed(1)
    write(f"{out_dir}/meth_bubble.wav", loop_finish(bubbling(3.3), 0.3), 0.8, lowpass=5000, loop=True)
    random.seed(2)
    write(f"{out_dir}/meth_steam.wav", steam(), 0.55, lowpass=9000, loop=True)
    random.seed(3)
    write(f"{out_dir}/meth_pour.wav", pouring(), 0.7, lowpass=6500, loop=True)
    random.seed(4)
    write(f"{out_dir}/meth_sizzle.wav", sizzle(), 0.8, lowpass=9000)
    write(f"{out_dir}/meth_crack_1.wav", crack(11), 0.9, lowpass=9000)
    write(f"{out_dir}/meth_crack_2.wav", crack(12), 0.9, lowpass=9000)
    write(f"{out_dir}/meth_shatter.wav", shatter(), 0.92, lowpass=10000)
    random.seed(5)
    write(f"{out_dir}/meth_shake.wav", shaking(), 0.75, lowpass=8000, loop=True)


if __name__ == "__main__":
    main(sys.argv[1] if len(sys.argv) > 1 else ".")
