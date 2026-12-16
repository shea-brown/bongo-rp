"""Generates a store burglar-alarm bell (an electric bell: a clapper hitting a gong ~18 times a second) as a loopable WAV.

Each strike excites the gong's inharmonic partials, which ring down fast; strikes overlap into the classic rattling
ring. Original, no licence. Usage: python tools/audio/make_store_alarm.py <out_dir>
"""
import math, random, struct, sys, wave

RATE = 44100
SECONDS = 2.0          # loop length
STRIKES = 36           # 18 a second, a whole number per loop so it loops seamlessly
PARTIALS = [(2350, 1.0, 0.060), (2930, 0.6, 0.045), (4180, 0.45, 0.030), (5620, 0.25, 0.022), (1240, 0.35, 0.080)]

def main(out_dir):
    random.seed(7)
    n = int(SECONDS * RATE)
    buf = [0.0] * n
    period = n / STRIKES
    for k in range(STRIKES):
        start = int(k * period)
        hit = 0.85 + 0.15 * random.random()          # the clapper never hits quite the same
        for freq, amp, tau in PARTIALS:
            phase = random.random() * 2 * math.pi
            for j in range(int(tau * 6 * RATE)):
                i = (start + j) % n                   # wrap: the tail of the last strike rings into the first
                t = j / RATE
                buf[i] += hit * amp * math.exp(-t / tau) * math.sin(2 * math.pi * freq * t + phase)
    peak = max(abs(x) for x in buf) or 1.0
    frames = bytearray()
    for x in buf:
        v = math.tanh(1.4 * x / peak) / math.tanh(1.4)   # a little grit, like a cheap bell
        frames += struct.pack('<h', int(v * 0.85 * 32000))
    with wave.open(f"{out_dir}/store_alarm.wav", 'wb') as w:
        w.setnchannels(1); w.setsampwidth(2); w.setframerate(RATE); w.writeframes(bytes(frames))

if __name__ == "__main__":
    main(sys.argv[1] if len(sys.argv) > 1 else ".")
