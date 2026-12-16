"""Generates the Hobo's sounds as WAVs (docs/jobs-crime-and-trade.md, "Built: Hobo extras").

- poop_squelch: a wet splat: a dull low thump, a burst of band-passed noise whose centre drops fast (the slap),
  then a few small wet bubbles and pops settling.
- hobo_cough_1..3: a nasty coughing fit ("a really nasty like hacking cough"; re-made 2026-12-14 after "they're
  like drum beat sounds"). Each cough is a sharp glottal burst of noise shaped by vocal-tract formants ("uh", "heh",
  "hah"), a short voiced tail (a glottal pulse train at 110-150 Hz through the same formants) and breath; nothing
  under 180 Hz. A breath in, three coughs, a sharp gasp, two more, a ragged breath. The coughs start at
  COUGH_ONSETS in every take, which HoboFx's camera shake follows.
- hobo_hawk: hawking a loogie (2026-12-14): a rattly, gurgly throat-clear building over 0.6 s, then "ptoo"
  at HAWK_SPIT_AT, when CigaretteWeapon lets the glob fly.
- cig_drag: drawing on a cigarette: a soft airy inhale with the paper's tiny crackles.
- cig_exhale: blowing the smoke out: a breathy, low-passed rush that tails off.

Original, no licence. Usage: python tools/audio/make_hobo_sounds.py <out_dir>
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
    """Filters a buffer; with sweep_to the centre glides from freq to sweep_to over its length."""
    f = Biquad(kind, freq, q)
    out = [0.0] * len(buf)
    n = len(buf)
    for i in range(n):
        if sweep_to is not None and i % 64 == 0:
            f.set(freq + (sweep_to - freq) * i / max(1, n - 1))
        out[i] = f.run(buf[i])
    return out


def add(buf, part, at, gain=1.0):
    start = int(at * RATE)
    for j, x in enumerate(part):
        if 0 <= start + j < len(buf):
            buf[start + j] += x * gain


def thump(freq, seconds, tau, amp, drop=0.0):
    out, phase = [], 0.0
    for j in range(int(seconds * RATE)):
        t = j / RATE
        phase += 2 * math.pi * freq * (1 - drop * min(1.0, t / seconds)) / RATE
        out.append(amp * math.exp(-t / tau) * math.sin(phase))
    return out


def write(path, buf, peak_to, lowpass=7000):
    lp = Biquad("lp", lowpass, 0.707)
    buf = [lp.run(x) for x in buf]
    peak = max(abs(x) for x in buf) or 1.0
    fade = int(0.004 * RATE)
    for j in range(min(fade, len(buf))):
        buf[j] *= j / fade
        buf[-1 - j] *= j / fade
    frames = bytearray()
    for x in buf:
        frames += struct.pack('<h', int(max(-1.0, min(1.0, x / peak * peak_to)) * 32000))
    with wave.open(path, 'wb') as w:
        w.setnchannels(1); w.setsampwidth(2); w.setframerate(RATE); w.writeframes(bytes(frames))


# ---- poop ----

def squelch():
    buf = silence(0.75)
    # the slap: noise with a hard attack, its band dropping fast from bright to dull
    n = int(0.22 * RATE)
    slap = []
    for j in range(n):
        t = j / RATE
        env = min(1.0, t / 0.003) * math.exp(-t / 0.06)
        slap.append(env * noise())
    add(buf, filtered(slap, "bp", 2400, 1.3, sweep_to=320), 0.0, 1.0)
    add(buf, filtered(slap, "bp", 700, 2.0, sweep_to=220), 0.0, 0.8)
    add(buf, thump(78, 0.18, 0.045, 0.9, drop=0.3), 0.0)
    # wet bubbles settling: short ringing pops with rising pitch
    for k in range(7):
        at = 0.06 + random.random() * 0.45
        f0 = 380 + random.random() * 700
        m = int((0.018 + random.random() * 0.03) * RATE)
        pop = []
        for j in range(m):
            t = j / RATE
            pop.append(math.exp(-t / 0.012) * math.sin(2 * math.pi * f0 * (1 + 1.8 * t / (m / RATE)) * t))
        add(buf, pop, at, 0.22 * (1 - at / 0.6))
    # a little sticky drip of noise at the end
    tail = [noise() * math.exp(-(j / RATE) / 0.08) for j in range(int(0.25 * RATE))]
    add(buf, filtered(tail, "bp", 900, 3.0, sweep_to=500), 0.18, 0.18)
    return buf


def womp():
    """One sad trombone slide (2026-12-14: "not womp womp ... more like one womp"), played on a direct hit:
    a brassy tone gliding down about an octave through a plunger-mute "wah", a wobble at the bottom."""
    length = 1.05
    n = int(length * RATE)
    out, phase = [], 0.0
    lp = Biquad("lp", 400, 2.2)
    for j in range(n):
        t = j / RATE
        # pitch: a short hold on C3, then an easing glide down to about C2, with a wobble as it lands
        # (started on G3 until 2026-12-14: "it should be a lower pitch thing")
        if t < 0.10:
            f = 131.0
        else:
            u = min(1.0, (t - 0.10) / 0.62)
            f = 131.0 * (0.5 ** (u * u * (3 - 2 * u) * 0.95))
        if t > 0.62:
            f *= 1 + 0.025 * min(1.0, (t - 0.62) / 0.15) * math.sin(2 * math.pi * 5.5 * (t - 0.62))
        phase += 2 * math.pi * f / RATE
        # brass: band-limited sawtooth, brighter low harmonics
        x = 0.0
        for k in range(1, 21):
            if f * k > 6000 or k > 20: break
            x += math.sin(k * phase) / (k ** 0.85)
        # envelope: a blatty attack, held, then let go
        env = min(1.0, t / 0.035) * (1 + 0.35 * math.exp(-t / 0.05))
        if t > length - 0.28:
            env *= max(0.0, (length - t) / 0.28)
        x *= env
        x += noise() * 0.04 * env
        # the mute: closed, opens for the "wah", closes again as it falls ("wah-ooo")
        if j % 32 == 0:
            if t < 0.14:
                cut = 450 + 2300 * (t / 0.14)
            else:
                cut = 2750 * math.exp(-(t - 0.14) / 0.35) + 420
            lp.set(cut)
        out.append(lp.run(x))
    return out


# ---- cough ----
#
# Re-made 2026-12-14 ("They're not coughing sounds at all. They're like drum beat sounds"). The old hacks sat on
# a low sawtooth tone with a chest rattle under it, which is what made them thump. A cough is a voice: a sharp glottal
# burst of broadband noise coloured by the vocal tract's formants, then a short voiced "uh"/"heh" tail through the
# same formants, with breath over it. Nothing below about 180 Hz.

# when each cough of the fit starts, the same in every take (HoboFx.ShakeAsync jolts the view on these)
COUGH_ONSETS = [0.26, 0.52, 0.71, 1.36, 1.63]
COUGH_LENGTH = 2.05

# vowels as (F1, F2, F3) in Hz: the colour of each cough's tail
VOWEL_UH = (640, 1190, 2390)     # "uh"
VOWEL_HEH = (560, 1650, 2500)    # "heh"
VOWEL_HAH = (760, 1320, 2450)    # "hah", the hardest bark

# formant band widths as Q, and their levels (F1 loudest)
FORMANT_Q = (3.5, 5.0, 6.0)
FORMANT_GAIN = (1.0, 0.7, 0.32)

HIGH_PASS_HZ = 180          # under this a cough has nothing (the old thump lived there)
BURST_ATTACK = 0.004        # seconds to the burst's peak
BURST_DECAY = 0.032         # the burst's fall (time constant)
VOICE_ONSET = 0.022         # the voiced tail starts this long after the burst
VOICE_JITTER = 0.025        # pitch wobble of the voice, share of f0
VOICE_LEVEL = 0.7
TURBULENCE_LEVEL = 0.32     # the noisy "hhh" through the cough
BREATH_LEVEL = 0.10         # high, unfiltered air over it


def rosenberg(p, open_share=0.42, close_share=0.16):
    """One glottal pulse's flow at phase p (0..1): opens, snaps shut, stays closed."""
    if p < open_share:
        return 0.5 * (1 - math.cos(math.pi * p / open_share))
    if p < open_share + close_share:
        return math.cos(0.5 * math.pi * (p - open_share) / close_share)
    return 0.0


def formants(src, vowel, shift=1.0):
    """The source through the vocal tract: three parallel band-passes at the vowel's formants."""
    out = [0.0] * len(src)
    for f, q, g in zip(vowel, FORMANT_Q, FORMANT_GAIN):
        for i, y in enumerate(filtered(src, "bp", f * shift, q)):
            out[i] += y * g
    return out


def cough_one(loud, length, f0, vowel, seed, shift=1.0):
    """One cough: burst, the noisy rush and a voiced tail, all through the vowel's formants."""
    rnd = random.Random(seed)
    n = int(length * RATE)
    noise_src, voice_src, air = [0.0] * n, [0.0] * n, [0.0] * n
    phase, last_flow = 0.0, 0.0
    for j in range(n):
        t = j / RATE
        # the glottal burst: a few ms to the peak, then a fast fall into the turbulent rush, which fades out
        burst = (t / BURST_ATTACK) if t < BURST_ATTACK else math.exp(-(t - BURST_ATTACK) / BURST_DECAY)
        rush = TURBULENCE_LEVEL * min(1.0, t / 0.01) * max(0.0, 1 - t / length) ** 1.6
        noise_src[j] = (burst + rush) * (rnd.random() * 2 - 1)

        # the voice: comes in just after the burst, swells, then dies away with a falling, wobbly pitch
        if t >= VOICE_ONSET:
            tv = t - VOICE_ONSET
            span = max(0.01, length - VOICE_ONSET)
            env = min(1.0, tv / 0.025) * max(0.0, 1 - tv / span) ** 1.3
            f = f0 * (1 - 0.18 * tv / span) * (1 + VOICE_JITTER * (rnd.random() * 2 - 1))
            phase = (phase + f / RATE) % 1.0
            flow = rosenberg(phase) * (0.85 + 0.3 * rnd.random() if phase < 0.01 else 1.0)
            # the lips radiate the flow's rate of change (it also tilts the low end away)
            voice_src[j] = VOICE_LEVEL * env * (flow - last_flow) * 40.0
            last_flow = flow

        air[j] = BREATH_LEVEL * (burst + rush) * (rnd.random() * 2 - 1)

    body = formants([a + b for a, b in zip(noise_src, voice_src)], vowel, shift)
    hiss = filtered(air, "hp", 3200, 0.7)
    out = [loud * (b + h) for b, h in zip(body, hiss)]
    out = filtered(filtered(out, "hp", HIGH_PASS_HZ, 0.707), "hp", HIGH_PASS_HZ, 0.707)
    # a little grit, not a fuzz
    return [math.tanh(1.8 * x) / 1.8 for x in out]


def gasp(length, loud, seed):
    """A sharp, ragged in-breath between coughs: high airy noise through an "ih"-ish throat, catching as it goes."""
    rnd = random.Random(seed)
    n = int(length * RATE)
    src = []
    for j in range(n):
        t = j / RATE
        env = min(1.0, t / 0.025) * max(0.0, 1 - t / length) ** 0.6
        catch = 0.65 + 0.35 * math.sin(2 * math.pi * (11 + 4 * rnd.random()) * t) ** 2
        src.append(loud * env * catch * (rnd.random() * 2 - 1))
    throat = formants(src, (420, 2000, 2800), 1.0)
    wheeze = filtered(src, "bp", 1500, 9.0, sweep_to=2300)
    air = filtered(src, "hp", 3000, 0.7)
    out = [a * 0.8 + w * 0.6 + h * 0.6 for a, w, h in zip(throat, wheeze, air)]
    return filtered(out, "hp", HIGH_PASS_HZ * 2, 0.707)


# each take: per cough (loudness, length, f0, vowel), then the formant shift (a different throat)
COUGH_TAKES = {
    1: ([(1.00, 0.30, 138, VOWEL_HAH), (0.80, 0.22, 128, VOWEL_UH), (0.70, 0.19, 124, VOWEL_UH),
         (0.95, 0.27, 132, VOWEL_HEH), (0.72, 0.24, 118, VOWEL_UH)], 1.00),
    2: ([(0.95, 0.27, 152, VOWEL_HEH), (0.85, 0.23, 146, VOWEL_HEH), (0.65, 0.18, 140, VOWEL_UH),
         (1.00, 0.32, 150, VOWEL_HAH), (0.70, 0.21, 136, VOWEL_UH)], 1.06),
    3: ([(1.00, 0.33, 116, VOWEL_UH), (0.75, 0.21, 112, VOWEL_HAH), (0.80, 0.24, 110, VOWEL_UH),
         (0.90, 0.29, 120, VOWEL_HAH), (0.60, 0.20, 108, VOWEL_HEH)], 0.94),
}


def cough(take):
    random.seed(take)
    buf = silence(COUGH_LENGTH)
    shape, shift = COUGH_TAKES[take]
    add(buf, gasp(0.20, 0.12, take * 100), 0.03)                 # the breath in before the fit
    for k, (at, (loud, length, f0, vowel)) in enumerate(zip(COUGH_ONSETS, shape)):
        loud *= 0.92 + 0.16 * random.random()
        add(buf, cough_one(loud, length, f0 * (0.96 + 0.08 * random.random()), vowel, take * 10 + k, shift), at)
    add(buf, gasp(0.30, 0.17, take * 100 + 1), 1.00)             # the sharp gasp between the two bursts of coughing
    add(buf, gasp(0.22, 0.09, take * 100 + 2), 1.84)             # and a ragged breath after
    return buf


# ---- hawking a loogie ----
#
# 2026-12-14: "with the cigarette, I kind of want you to be able to hit middle mouse and ... hawk a loogie." A
# throat-clearing "khhhrr" that builds over about 0.6 s (noise at the back of the throat, rattled by the uvula, with
# gurgles of phlegm), a short hold, then a "ptoo". CigaretteWeapon releases the glob at HAWK_SPIT_AT.

HAWK_LENGTH = 1.05
HAWK_BUILD = 0.62           # the rattle builds for this long
HAWK_SPIT_AT = 0.72         # the "p" of the "ptoo" (CigaretteWeapon.SpitAt follows it)


def hawk():
    rnd = random.Random(31)
    buf = silence(HAWK_LENGTH)

    # the rasp: noise in a band that rises as it builds, chopped by the uvula's trill (speeding up a little)
    n = int(HAWK_BUILD * RATE)
    rasp, trill_phase = [], 0.0
    for j in range(n):
        t = j / RATE
        u = t / HAWK_BUILD
        env = (0.25 + 0.75 * u ** 1.4) * min(1.0, t / 0.05) * min(1.0, (HAWK_BUILD - t) / 0.03)
        trill_phase += (24 + 10 * u) / RATE
        trill = 0.35 + 0.65 * max(0.0, math.sin(2 * math.pi * trill_phase)) ** 0.7
        rasp.append(env * trill * (rnd.random() * 2 - 1))
    low = filtered(rasp, "bp", 900, 2.0, sweep_to=1400)
    mid = filtered(rasp, "bp", 1800, 2.5, sweep_to=2600)
    add(buf, [a * 0.9 + b * 0.6 for a, b in zip(low, mid)], 0.0)

    # phlegm: wet bubbles popping in the throat, more of them as it builds
    for k in range(26):
        u = math.sqrt(rnd.random())
        at = u * (HAWK_BUILD - 0.04)
        f0 = 380 + rnd.random() * 650
        m = int((0.012 + rnd.random() * 0.025) * RATE)
        pop = []
        for j in range(m):
            t = j / RATE
            pop.append(math.exp(-t / 0.008) * math.sin(2 * math.pi * f0 * (1 + 1.5 * t / (m / RATE)) * t))
        add(buf, pop, at, 0.18 + 0.3 * u)

    # "ptoo": the lips' "p" (a click of broad noise), the tongue's "t" just after (brighter), then an airy "oo" rush
    def burst(seconds, tau, centre, q, gain, seed):
        r = random.Random(seed)
        m = int(seconds * RATE)
        src = [min(1.0, (j / RATE) / 0.0015) * math.exp(-(j / RATE) / tau) * (r.random() * 2 - 1) for j in range(m)]
        return [x * gain for x in filtered(src, "bp", centre, q)]

    add(buf, burst(0.03, 0.006, 1400, 0.9, 1.6, 41), HAWK_SPIT_AT)
    add(buf, burst(0.03, 0.005, 4200, 1.2, 1.1, 42), HAWK_SPIT_AT + 0.035)
    m = int(0.16 * RATE)
    rush = []
    for j in range(m):
        t = j / RATE
        rush.append(min(1.0, t / 0.006) * math.exp(-t / 0.05) * (rnd.random() * 2 - 1))
    add(buf, [x * 0.9 for x in formants(rush, (320, 870, 2250))], HAWK_SPIT_AT + 0.045)
    add(buf, [x * 0.35 for x in filtered(rush, "hp", 3500, 0.7)], HAWK_SPIT_AT + 0.045)
    # the wet smack of it leaving the lips
    add(buf, burst(0.02, 0.004, 2600, 3.0, 0.5, 43), HAWK_SPIT_AT + 0.09)

    return filtered(filtered(buf, "hp", HIGH_PASS_HZ, 0.707), "hp", HIGH_PASS_HZ, 0.707)


# ---- cigarette ----

def drag():
    buf = silence(1.4)
    n = int(1.3 * RATE)
    breath = []
    for j in range(n):
        t = j / RATE
        env = min(1.0, t / 0.25) * min(1.0, (1.3 - t) / 0.2)
        breath.append(0.35 * env * noise())
    add(buf, filtered(breath, "bp", 1400, 1.2, sweep_to=2200), 0.03)
    for _ in range(70):                            # the paper and tobacco crackling as it burns
        at = 0.08 + random.random() * 1.15
        m = int((0.0005 + random.random() * 0.0015) * RATE)
        click = [noise() * math.exp(-j / (m * 0.3 + 1)) for j in range(m)]
        add(buf, filtered(click, "bp", 3500 + random.random() * 2500, 1.2), at, 0.25 + 0.5 * random.random())
    return buf


def exhale():
    buf = silence(1.3)
    n = int(1.2 * RATE)
    rush = []
    for j in range(n):
        t = j / RATE
        env = min(1.0, t / 0.05) * math.exp(-t / 0.45)
        rush.append(env * noise())
    add(buf, filtered(rush, "bp", 900, 0.9, sweep_to=500), 0.01)
    add(buf, filtered(rush, "hp", 3000, 0.7), 0.01, 0.15)
    return buf


def main(out_dir):
    random.seed(42)
    write(f"{out_dir}/poop_squelch.wav", squelch(), 0.92, lowpass=6500)
    write(f"{out_dir}/poop_womp.wav", womp(), 0.8, lowpass=6000)
    for take in sorted(COUGH_TAKES):
        write(f"{out_dir}/hobo_cough_{take}.wav", cough(take), 0.92, lowpass=7000)
    write(f"{out_dir}/hobo_hawk.wav", hawk(), 0.9, lowpass=8000)
    random.seed(7)
    write(f"{out_dir}/cig_drag.wav", drag(), 0.6, lowpass=8000)
    write(f"{out_dir}/cig_exhale.wav", exhale(), 0.55, lowpass=5000)


if __name__ == "__main__":
    main(sys.argv[1] if len(sys.argv) > 1 else ".")
