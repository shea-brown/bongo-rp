"""Generates a door knock: three raps of knuckles on a wooden door, as a WAV.

Each rap is a short click (the knuckle) plus the door panel's low, quickly damped resonances.
Original, no licence. Usage: python tools/audio/make_door_knock.py <out_dir>
"""
import math, random, struct, sys, wave

RATE = 44100
RAPS = [0.0, 0.20, 0.40]        # three knocks, evenly spaced
MODES = [(118, 1.0, 0.060), (231, 0.7, 0.040), (412, 0.45, 0.025), (790, 0.25, 0.012)]

def main(out_dir):
    random.seed(3)
    n = int((RAPS[-1] + 0.35) * RATE)
    buf = [0.0] * n
    for k, at in enumerate(RAPS):
        start = int(at * RATE)
        hit = 0.9 + 0.1 * random.random() - (0.08 if k == 1 else 0.0)
        for j in range(int(0.004 * RATE)):            # the knuckle click: a burst of filtered noise
            if start + j < n:
                buf[start + j] += hit * 0.6 * (random.random() * 2 - 1) * (1 - j / (0.004 * RATE))
        for freq, amp, tau in MODES:                  # the panel ringing down
            phase = random.random() * 0.3
            for j in range(int(tau * 6 * RATE)):
                i = start + j
                if i >= n: break
                t = j / RATE
                buf[i] += hit * amp * math.exp(-t / tau) * math.sin(2 * math.pi * freq * t + phase)
    lp = 0.0
    a = math.exp(-2 * math.pi * 3500 / RATE)          # soften the top like a closed room
    for i in range(n):
        lp = (1 - a) * buf[i] + a * lp
        buf[i] = lp
    peak = max(abs(x) for x in buf) or 1.0
    frames = bytearray()
    for x in buf:
        frames += struct.pack('<h', int(x / peak * 0.9 * 32000))
    with wave.open(f"{out_dir}/door_knock.wav", 'wb') as w:
        w.setnchannels(1); w.setsampwidth(2); w.setframerate(RATE); w.writeframes(bytes(frames))

if __name__ == "__main__":
    main(sys.argv[1] if len(sys.argv) > 1 else ".")
