"""Synthesises a loopable distant city traffic bed: low road rumble plus cars passing at different distances.

Original and licence-free. Usage: python tools/audio/make_city_ambience.py <out_dir> [seconds]
Stereo 44.1 kHz WAV, the loop seamless (passes wrap around the end).
"""
import math, random, struct, sys, wave

RATE = 44100

def onepole(alpha, x, state):
    state[0] = state[0] + alpha * (x - state[0])
    return state[0]

def main(out_dir, seconds=60):
    n = int(seconds * RATE)
    rnd = random.Random(1995)
    L = [0.0] * n
    R = [0.0] * n

    # 1. the city's constant rumble: brown noise, low-passed, slowly swelling
    s1 = [0.0]; s2 = [0.0]; b = 0.0
    a_lo = 1 - math.exp(-2 * math.pi * 180 / RATE)
    for i in range(n):
        b = max(-1.0, min(1.0, b + rnd.uniform(-1, 1) * 0.02))
        v = onepole(a_lo, onepole(a_lo, b, s1), s2)
        swell = 0.75 + 0.25 * math.sin(2 * math.pi * i / n * 3) * math.sin(2 * math.pi * i / n * 7 + 1)
        L[i] += v * 1.6 * swell
        R[i] += v * 1.6 * swell

    # 2. cars passing: tyre hiss (band-limited noise) + engine hum, with a rise-and-fall envelope,
    #    panned across, wrapping around the loop end so it stays seamless
    passes = int(seconds * 0.55)
    for _ in range(passes):
        start = rnd.uniform(0, seconds)
        dur = rnd.uniform(3.5, 8.0)
        dist = rnd.uniform(0.25, 1.0)          # 1 = close-ish
        gain = 0.06 + 0.22 * dist ** 2
        direction = rnd.choice((-1, 1))
        hum_f = rnd.uniform(55, 110)
        bright = 600 + 2400 * dist             # far cars sound duller
        a_hp = math.exp(-2 * math.pi * 250 / RATE)
        a_lp = 1 - math.exp(-2 * math.pi * bright / RATE)
        lp = [0.0]; hp_in = 0.0; hp_out = 0.0; phase = 0.0
        m = int(dur * RATE)
        s0 = int(start * RATE)
        for k in range(m):
            t = k / m
            env = math.sin(math.pi * t) ** 2.2
            doppler = 1.0 + 0.06 * dist * (0.5 - t) * 2
            noise = rnd.uniform(-1, 1)
            low = onepole(a_lp, noise, lp)
            hp_out = a_hp * (hp_out + low - hp_in); hp_in = low
            phase += hum_f * doppler / RATE
            hum = math.sin(2 * math.pi * phase) * 0.5 + math.sin(4 * math.pi * phase) * 0.2
            v = (hp_out * 1.4 + hum * 0.35 * dist) * env * gain
            pan = direction * (t * 2 - 1) * 0.8
            idx = (s0 + k) % n
            L[idx] += v * (1 - pan) * 0.5
            R[idx] += v * (1 + pan) * 0.5

    peak = max(max(abs(x) for x in L), max(abs(x) for x in R)) or 1.0
    scale = 0.85 / peak
    frames = bytearray()
    for i in range(n):
        frames += struct.pack('<hh', int(L[i] * scale * 32000), int(R[i] * scale * 32000))
    path = f"{out_dir}/city_traffic_loop.wav"
    with wave.open(path, 'wb') as w:
        w.setnchannels(2); w.setsampwidth(2); w.setframerate(RATE); w.writeframes(bytes(frames))
    print('wrote', path)

if __name__ == '__main__':
    main(sys.argv[1] if len(sys.argv) > 1 else '.', float(sys.argv[2]) if len(sys.argv) > 2 else 60)
