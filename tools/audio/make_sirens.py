"""Generates standard American electronic siren tones (wail, yelp, hi-lo) as loopable WAVs.

A real electronic siren is a swept tone driven through a horn speaker, so these are synthesised:
a square-ish wave (odd harmonics), soft-clipped like an overdriven driver, band-limited like a horn.
Original, no licence. Usage: python tools/audio/make_sirens.py <out_dir>
"""
import math, struct, sys, wave

RATE = 44100

def synth(freq_at, seconds, name, out_dir, gain=0.8):
    n = int(seconds * RATE)
    # integrate frequency to phase, then scale so the loop ends on a whole cycle (seamless loop)
    total = sum(freq_at(i / RATE) for i in range(n)) / RATE
    scale = round(total) / total
    phase = 0.0
    lp = hp_prev_in = hp_prev_out = 0.0
    a_lp = math.exp(-2 * math.pi * 4500 / RATE)   # horn rolls off the top
    a_hp = math.exp(-2 * math.pi * 350 / RATE)    # and the bottom
    frames = bytearray()
    for i in range(n):
        f = freq_at(i / RATE) * scale
        phase += f / RATE
        p = 2 * math.pi * phase
        s = math.sin(p) + math.sin(3 * p) / 3 + math.sin(5 * p) / 5 + math.sin(7 * p) / 7 + math.sin(9 * p) / 9
        s = math.tanh(1.8 * s)                    # overdriven speaker
        lp = (1 - a_lp) * s + a_lp * lp
        hp = a_hp * (hp_prev_out + lp - hp_prev_in)
        hp_prev_in, hp_prev_out = lp, hp
        v = max(-1.0, min(1.0, hp * gain))
        frames += struct.pack('<h', int(v * 32000))
    with wave.open(f"{out_dir}/{name}.wav", 'wb') as w:
        w.setnchannels(1); w.setsampwidth(2); w.setframerate(RATE); w.writeframes(bytes(frames))

LOW, HIGH = 650.0, 1500.0

def sweep(period, rise_share):
    """Up from LOW to HIGH in rise_share of the period, back down in the rest (eased)."""
    def f(t):
        x = (t % period) / period
        if x < rise_share:
            k = x / rise_share
            k = 1 - (1 - k) ** 2               # quick start, eases into the top
        else:
            k = 1 - (x - rise_share) / (1 - rise_share)
            k = k ** 1.6                         # slow fall, like a winding-down rotor
        return LOW + (HIGH - LOW) * k
    return f

def hilo(t):
    return 960.0 if (t % 1.0) < 0.5 else 770.0

if __name__ == '__main__':
    out = sys.argv[1] if len(sys.argv) > 1 else '.'
    synth(sweep(4.4, 0.45), 8.8, 'siren_wail', out)
    synth(sweep(0.32, 0.5), 4.48, 'siren_yelp', out)
    synth(hilo, 4.0, 'siren_hilo', out)
    print('wrote siren_wail, siren_yelp, siren_hilo to', out)
