"""Generates bongo.game's food sounds as WAVs: eating chips, eating anything else, a sip of a drink, and the cook
kitchen's squeeze bottle and salt shaker.

- eat_crunch: four bites of a crisp: each a cluster of tiny clicks (the chip breaking) through a band-pass, the first
  bite the crispest, with a soft low thump of the jaw under each.
- eat_chew: three soft, wet chews: a squelch of band-passed noise whose centre rises a little, a low thump, a couple
  of faint wet clicks.
- drink_sip: a short slurp (band-passed noise, the centre wandering up, bubbling a little), then a small gulp (a
  low tone falling in pitch).
- cook_squeeze: a squeeze bottle squirting: sputtering band-passed noise.
- cook_shake: a salt shaker: a few shakes of tiny high grains.

Everything is low-passed and kept short so it isn't grating. Original, no licence.
Usage: python tools/audio/make_food_sounds.py <out_dir>
"""
import math, random, struct, sys, wave

RATE = 44100


def silence(seconds):
    return [0.0] * int(seconds * RATE)


def noise():
    return random.random() * 2 - 1


class Biquad:
    """RBJ band-pass (0 dB peak) or low-pass; the centre can move between blocks."""

    def __init__(self, kind, freq, q):
        self.kind, self.q = kind, q
        self.x1 = self.x2 = self.y1 = self.y2 = 0.0
        self.set(freq)

    def set(self, freq):
        w0 = 2 * math.pi * min(freq, RATE * 0.45) / RATE
        alpha = math.sin(w0) / (2 * self.q)
        cos = math.cos(w0)
        if self.kind == "bp":
            b0, b1, b2 = alpha, 0.0, -alpha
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
    """Filters a buffer; with sweep_to the centre glides from freq to sweep_to over its length."""
    f = Biquad(kind, freq, q)
    out = [0.0] * len(buf)
    n = len(buf)
    for i in range(n):
        if sweep_to is not None and i % 64 == 0:
            f.set(freq + (sweep_to - freq) * i / max(1, n - 1))
        out[i] = f.run(buf[i])
    return out


def add(buf, part, at):
    start = int(at * RATE)
    for j, x in enumerate(part):
        if 0 <= start + j < len(buf):
            buf[start + j] += x


def thump(freq, seconds, tau, amp):
    return [amp * math.exp(-(j / RATE) / tau) * math.sin(2 * math.pi * freq * j / RATE) for j in range(int(seconds * RATE))]


def write(path, buf, peak_to):
    lp = Biquad("lp", 7000, 0.707)
    buf = [lp.run(x) for x in buf]
    peak = max(abs(x) for x in buf) or 1.0
    # short fades so nothing clicks at the ends
    fade = int(0.004 * RATE)
    for j in range(min(fade, len(buf))):
        buf[j] *= j / fade
        buf[-1 - j] *= j / fade
    frames = bytearray()
    for x in buf:
        frames += struct.pack('<h', int(max(-1.0, min(1.0, x / peak * peak_to)) * 32000))
    with wave.open(path, 'wb') as w:
        w.setnchannels(1); w.setsampwidth(2); w.setframerate(RATE); w.writeframes(bytes(frames))


def crunch():
    """Chips: bites at a munching pace (about three a second), the first the loudest and crispest."""
    bites = [(0.02, 1.00, 0.095, 38, 2900), (0.32, 0.72, 0.080, 26, 2500), (0.60, 0.55, 0.070, 20, 2200), (0.90, 0.42, 0.065, 15, 2000)]
    buf = silence(1.15)
    for at, loud, length, clicks, centre in bites:
        grains = silence(length + 0.01)
        for _ in range(clicks):
            t = random.random() ** 1.6 * length          # most of the breaking is early in the bite
            g = loud * (0.35 + 0.65 * random.random()) * (1 - t / length * 0.6)
            dur = int((0.0006 + random.random() * 0.0025) * RATE)
            start = int(t * RATE)
            for j in range(dur):
                if start + j < len(grains):
                    grains[start + j] += g * noise() * math.exp(-j / (dur * 0.35 + 1))
        crisp = filtered(grains, "bp", centre, 0.8)
        body = filtered(grains, "bp", 750, 1.2)
        add(buf, [c + 0.45 * b for c, b in zip(crisp, body)], at)
        add(buf, thump(95, 0.08, 0.025, 0.12 * loud), at)
    return buf


def chew():
    """Anything else: soft, wet chews, nothing sharp."""
    buf = silence(1.15)
    for k, at in enumerate([0.02, 0.38, 0.74]):
        loud = 1.0 - 0.18 * k
        length = 0.15
        n = int(length * RATE)
        squelch = []
        for j in range(n):
            t = j / n
            env = min(1.0, t / 0.12) * (1 - t) ** 1.5
            squelch.append(loud * env * noise())
        add(buf, filtered(squelch, "bp", 480, 2.6, sweep_to=1050), at)
        add(buf, thump(140, 0.09, 0.03, 0.35 * loud), at + 0.01)
        for _ in range(2):                                  # a faint wet click or two
            click = [0.18 * loud * noise() * math.exp(-j / 30) for j in range(150)]
            add(buf, filtered(click, "bp", 3200, 1.5), at + 0.03 + random.random() * 0.09)
    return buf


def sip():
    """A drink: a short slurp, then a gulp."""
    buf = silence(0.82)
    length = 0.42
    n = int(length * RATE)
    bubbles = [random.random() * length for _ in range(11)]
    slurp = []
    for j in range(n):
        t = j / RATE
        env = min(1.0, t / 0.06) * min(1.0, (length - t) / 0.09)
        bub = sum(math.exp(-((t - b) / 0.006) ** 2) for b in bubbles)   # the drink bubbling at the lip
        slurp.append(env * (0.55 + 0.45 * min(1.0, bub)) * noise())
    add(buf, filtered(slurp, "bp", 750, 4.0, sweep_to=1450), 0.01)
    # the gulp: a low tone that drops, with a soft click on top
    g = int(0.11 * RATE)
    phase = 0.0
    gulp = []
    for j in range(g):
        t = j / g
        freq = 230 - 120 * t
        phase += 2 * math.pi * freq / RATE
        gulp.append(0.55 * math.sin(phase) * math.exp(-t * 3.2) * min(1.0, j / 120))
    add(buf, gulp, 0.53)
    add(buf, filtered([0.25 * noise() * math.exp(-j / 60) for j in range(400)], "bp", 900, 2.0), 0.53)
    return buf


def squeeze():
    """A squeeze bottle: a sputtering squirt of sauce."""
    length = 0.38
    n = int(length * RATE)
    raw = []
    for j in range(n):
        t = j / RATE
        env = min(1.0, t / 0.02) * min(1.0, (length - t) / 0.08)
        sputter = 0.55 + 0.45 * (1 if math.sin(2 * math.pi * 38 * t + 0.6 * math.sin(2 * math.pi * 7 * t)) > 0 else -0.4)
        raw.append(env * sputter * noise())
    wet = filtered(raw, "bp", 650, 1.6, sweep_to=1100)
    low = filtered(raw, "bp", 260, 1.0)
    return [w + 0.5 * l for w, l in zip(wet, low)] + silence(0.03)


def shake():
    """A salt shaker: four shakes of tiny grains."""
    buf = silence(0.5)
    for k in range(4):
        at = k * 0.105
        grains = silence(0.05)
        for _ in range(40):
            start = int(random.random() * 0.035 * RATE)
            for j in range(40):
                if start + j < len(grains):
                    grains[start + j] += (0.3 + 0.7 * random.random()) * noise() * math.exp(-j / 8)
        add(buf, filtered(grains, "bp", 5200, 1.1), at)
        add(buf, thump(330, 0.03, 0.008, 0.25), at)        # the shaker's knock in the hand
    return buf


def main(out_dir):
    random.seed(14)
    write(f"{out_dir}/eat_crunch.wav", crunch(), 0.8)
    write(f"{out_dir}/eat_chew.wav", chew(), 0.75)
    write(f"{out_dir}/drink_sip.wav", sip(), 0.75)
    write(f"{out_dir}/cook_squeeze.wav", squeeze(), 0.6)
    write(f"{out_dir}/cook_shake.wav", shake(), 0.55)


if __name__ == "__main__":
    main(sys.argv[1] if len(sys.argv) > 1 else ".")
