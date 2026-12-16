"""Generates the Medic medkit's sounds as WAVs.

- medkit_bandage: a soft bandage pulled off the roll: a quick rip of tiny cloth clicks (band-passed noise, the
  clicks speeding up then thinning out, the band sliding up), with a breathy swish of fabric under it. Played when a
  heal starts and every so often while it goes on, so it's short and low-passed.
- medkit_chime: a tiny two-note chime (a fifth up, bell-ish partials, fast decay) when the patient reaches full
  health. Quiet and high, so it reads as "done" without being a UI blip.

Original, no licence. Usage: python tools/audio/make_medkit_sounds.py <out_dir>
"""
import math, random, struct, sys, wave

RATE = 44100


def noise():
    return random.random() * 2 - 1


class Biquad:
    """RBJ band-pass (0 dB peak) or low-pass; the centre can move between samples."""

    def __init__(self, kind, freq, q):
        self.kind, self.q = kind, q
        self.x1 = self.x2 = self.y1 = self.y2 = 0.0
        self.set(freq)

    def set(self, freq):
        w0 = 2 * math.pi * min(freq, RATE * 0.45) / RATE
        alpha = math.sin(w0) / (2 * self.q)
        cos = math.cos(w0)
        if self.kind == 'bp':
            b0, b1, b2 = alpha, 0.0, -alpha
        else:
            b0, b1, b2 = (1 - cos) / 2, 1 - cos, (1 - cos) / 2
        a0, a1, a2 = 1 + alpha, -2 * cos, 1 - alpha
        self.b0, self.b1, self.b2, self.a1, self.a2 = b0 / a0, b1 / a0, b2 / a0, a1 / a0, a2 / a0

    def run(self, x):
        y = self.b0 * x + self.b1 * self.x1 + self.b2 * self.x2 - self.a1 * self.y1 - self.a2 * self.y2
        self.x2, self.x1 = self.x1, x
        self.y2, self.y1 = self.y1, y
        return y


def bandage():
    length = 0.48
    n = int(length * RATE)
    buf = [0.0] * n

    # the rip: clicks whose rate rises from 60 to 260 a second over the first 40%, then falls away
    t, clicks = 0.02, []
    while t < length - 0.06:
        p = t / length
        rate = 60 + 200 * math.sin(math.pi * min(1.0, p / 0.8)) ** 0.7
        clicks.append(t)
        t += (1.0 / rate) * (0.7 + 0.6 * random.random())

    bp = Biquad('bp', 2200, 1.4)
    for at in clicks:
        start = int(at * RATE)
        p = at / length
        amp = (0.55 + 0.45 * random.random()) * math.sin(math.pi * min(1.0, p * 1.15)) ** 0.8
        width = int((0.0015 + 0.0015 * random.random()) * RATE)
        for j in range(width):
            if start + j < n:
                buf[start + j] += amp * noise() * (1 - j / width) ** 2

    out = [0.0] * n
    for i in range(n):
        p = i / n
        bp.set(1800 + 1600 * p)                      # the band slides up as the strip comes off
        out[i] = bp.run(buf[i]) * 1.6

    # the fabric swish under it: soft low-passed noise in a hump
    lp = Biquad('lp', 1400, 0.7)
    for i in range(n):
        p = i / n
        env = math.sin(math.pi * p) ** 1.5
        out[i] += lp.run(noise()) * 0.22 * env

    # soften the top so it never hisses
    soft = Biquad('lp', 6500, 0.7)
    out = [soft.run(x) for x in out]
    fade = int(0.03 * RATE)
    for j in range(fade):
        out[n - 1 - j] *= j / fade
    return out


def chime():
    length = 0.75
    n = int(length * RATE)
    out = [0.0] * n
    # two notes a fifth apart, the second a touch later and softer: E6, B6
    for at, freq, amp in [(0.0, 1318.5, 0.8), (0.085, 1975.5, 0.6)]:
        start = int(at * RATE)
        partials = [(1.0, 1.0, 0.28), (2.76, 0.32, 0.12), (5.40, 0.12, 0.06)]   # bell-ish, inharmonic
        for j in range(n - start):
            t = j / RATE
            attack = min(1.0, t / 0.004)
            s = 0.0
            for ratio, a, tau in partials:
                s += a * math.exp(-t / tau) * math.sin(2 * math.pi * freq * ratio * t)
            out[start + j] += amp * attack * s
    soft = Biquad('lp', 7000, 0.7)
    return [soft.run(x) for x in out]


def write(path, samples, peak_to=0.85):
    peak = max(abs(x) for x in samples) or 1.0
    frames = bytearray()
    for x in samples:
        frames += struct.pack('<h', int(max(-1.0, min(1.0, x / peak * peak_to)) * 32000))
    with wave.open(path, 'wb') as w:
        w.setnchannels(1)
        w.setsampwidth(2)
        w.setframerate(RATE)
        w.writeframes(bytes(frames))


def main(out_dir):
    random.seed(11)
    write(f"{out_dir}/medkit_bandage.wav", bandage(), 0.8)
    write(f"{out_dir}/medkit_chime.wav", chime(), 0.7)


if __name__ == "__main__":
    main(sys.argv[1] if len(sys.argv) > 1 else ".")
