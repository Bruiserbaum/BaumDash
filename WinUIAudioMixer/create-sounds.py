"""
Generates the starter clips for the Audio Fun soundboard.

Every clip is synthesised from scratch, so there are no third-party samples or
licences to track. Re-run after changing a recipe, then rebuild BaumDash (the
WAVs are embedded in the exe):

    pip install numpy scipy
    python create-sounds.py
"""
from pathlib import Path

import numpy as np
from scipy.io import wavfile
from scipy.signal import butter, fftconvolve, sosfilt

SR = 44100
OUT = Path(__file__).parent / "WinUIAudioMixer" / "Sounds"


# ── Building blocks ──────────────────────────────────────────────────────────

def t(seconds):
    return np.arange(int(seconds * SR)) / SR


def noise(rng, seconds):
    return rng.standard_normal(int(seconds * SR))


def band(x, lo, hi, order=2):
    return sosfilt(butter(order, [lo, hi], "bandpass", fs=SR, output="sos"), x)


def lowpass(x, hz, order=2):
    return sosfilt(butter(order, hz, "lowpass", fs=SR, output="sos"), x)


def highpass(x, hz, order=2):
    return sosfilt(butter(order, hz, "highpass", fs=SR, output="sos"), x)


def saw(freq, harmonics=30):
    """Band-limited sawtooth; freq is an array of instantaneous Hz."""
    phase = 2 * np.pi * np.cumsum(freq) / SR
    top = float(np.max(freq))
    out = np.zeros_like(phase)
    for k in range(1, harmonics + 1):
        if k * top > SR * 0.45:
            break
        out += np.sin(k * phase) / k
    return out


def envelope(n, attack, release):
    env = np.ones(n)
    a, r = max(1, int(attack * SR)), max(1, int(release * SR))
    env[:a] = np.linspace(0, 1, a)
    env[-r:] *= np.linspace(1, 0, r) ** 1.5
    return env


def add(buf, start, x, gain=1.0):
    i = int(start * SR)
    n = min(len(x), len(buf) - i)
    if n > 0:
        buf[i:i + n] += x[:n] * gain


def room(x, rng, seconds, wet, tone=5000):
    """Simple hall: convolve with decaying, darkened noise."""
    tt = t(seconds)
    ir = lowpass(rng.standard_normal(len(tt)) * np.exp(-6.9 * tt / seconds), tone)
    ir /= np.sqrt(np.sum(ir ** 2))
    return x + wet * fftconvolve(x, ir)[:len(x)]


# ── Drums ────────────────────────────────────────────────────────────────────

def snare(rng):
    tt = t(0.22)
    body = np.sin(2 * np.pi * (190 * tt + 4 * (1 - np.exp(-tt * 40)))) * np.exp(-tt * 28)
    wires = highpass(noise(rng, 0.22), 1500) * np.exp(-tt * 22)
    return 0.8 * body + 0.6 * wires


def tom(freq):
    tt = t(0.4)
    return np.sin(2 * np.pi * (freq * tt + 3 * (1 - np.exp(-tt * 30)))) * np.exp(-tt * 11)


def cymbal(rng, seconds):
    tt = t(seconds)
    x = highpass(noise(rng, seconds), 4500) * 0.7
    for f in (3170, 4210, 5430, 6790, 8210):
        x += 0.25 * np.sin(2 * np.pi * f * tt + rng.uniform(0, 6)) * rng.uniform(0.5, 1)
    return x * np.exp(-tt * 3.2) * envelope(len(tt), 0.0005, 0.4)


# ── Clips ────────────────────────────────────────────────────────────────────

def clap(rng, centre):
    """One hand clap: a short burst of noise shaped by the cupped-palm resonance."""
    tt = t(0.05)
    x = band(rng.standard_normal(len(tt)), centre * 0.65, centre * 1.5, 1)
    x += 0.35 * highpass(rng.standard_normal(len(tt)), 3000)
    return x * np.exp(-tt * rng.uniform(110, 190)) * np.minimum(1, tt * 2500)


def applause(rng):
    length = 5.0
    buf = np.zeros(int(length * SR))
    for _ in range(70):
        centre, period = rng.uniform(700, 2300), rng.uniform(0.19, 0.30)
        level = rng.uniform(0.15, 1.0)          # near and far clappers
        when = abs(rng.normal(0, 0.35))
        stop = length - 0.3 - abs(rng.normal(0, 0.9))
        while when < stop:
            add(buf, when, clap(rng, centre * rng.uniform(0.93, 1.07)), level * rng.uniform(0.6, 1))
            when += period * rng.normal(1, 0.07)
    return room(buf, rng, 0.9, 0.6) * envelope(len(buf), 0.05, 1.2)


def slow_clap(rng):
    buf = np.zeros(int(4.2 * SR))
    for when in (0.05, 0.85, 1.65, 2.42, 3.15):
        add(buf, when, clap(rng, 1050 * rng.uniform(0.95, 1.05)))
        add(buf, when + 0.004, clap(rng, 1500), 0.5)
    return room(buf, rng, 1.0, 0.35)


def air_horn(rng):
    buf = np.zeros(int(2.3 * SR))
    for when, dur in ((0.0, 0.16), (0.22, 0.16), (0.44, 0.16), (0.68, 1.4)):
        tt = t(dur)
        bend = 1 - 0.12 * np.exp(-tt * 35)
        if dur > 1:
            bend *= 1 - 0.05 * np.clip((tt - dur + 0.35) / 0.35, 0, 1)
        x = sum(saw(f * bend) for f in (466, 554, 698, 469))
        x = np.tanh(1.4 * x) + 0.08 * noise(rng, dur)
        add(buf, when, band(x, 350, 6500, 1) * envelope(len(tt), 0.008, 0.05))
    return room(buf, rng, 0.5, 0.2)


def rimshot(rng):
    buf = np.zeros(int(2.2 * SR))
    add(buf, 0.00, snare(rng), 0.9)
    add(buf, 0.17, tom(120), 1.0)
    add(buf, 0.52, cymbal(rng, 1.6), 0.8)
    add(buf, 0.52, tom(75), 0.9)
    return room(buf, rng, 0.5, 0.15)


def sad_trombone(rng):
    buf = np.zeros(int(4.0 * SR))
    for when, dur, f in ((0.0, 0.48, 293.7), (0.52, 0.48, 277.2), (1.04, 0.48, 261.6), (1.56, 2.2, 246.9)):
        tt = t(dur)
        last = dur > 1
        depth = 0.028 * np.clip((tt - 0.15) / 0.3, 0, 1) if last else 0.006
        freq = f * (1 + depth * np.sin(2 * np.pi * 5.2 * tt)) * (1 - 0.05 * np.exp(-tt * 18))
        if last:
            freq *= 1 - 0.10 * np.clip((tt - 1.1) / 1.1, 0, 1)
        raw = saw(freq, 24)
        # Plunger-mute "wah": crossfade from a dark to a bright version of the note
        wah = np.clip(tt / 0.16, 0, 1) * (0.65 + 0.35 * np.sin(2 * np.pi * 5.2 * tt) if last else 1)
        x = lowpass(raw, 450) * (1 - 0.6 * wah) + band(raw, 450, 2300, 1) * wah
        add(buf, when, x * envelope(len(tt), 0.03, 0.5 if last else 0.07))
    return room(buf, rng, 0.9, 0.25)


def drum_roll(rng):
    buf = np.zeros(int(4.4 * SR))
    when, end = 0.0, 2.9
    while when < end:
        add(buf, when, snare(rng), (0.25 + 0.6 * when / end) * rng.uniform(0.8, 1))
        when += rng.normal(0.043, 0.003)
    add(buf, 3.0, cymbal(rng, 1.4), 1.1)
    add(buf, 3.0, tom(70), 1.3)
    return room(buf, rng, 0.6, 0.2)


def crickets(rng):
    length = 4.5
    buf = np.zeros(int(length * SR))
    for freq, period, level, first in ((4300, 0.62, 1.0, 0.1), (4750, 0.71, 0.45, 0.35), (3950, 0.83, 0.3, 0.55)):
        when = first
        while when < length - 0.3:
            for pulse in range(3):
                tt = t(0.035)
                x = np.sin(2 * np.pi * freq * tt) * np.sin(np.pi * tt / 0.035) ** 2
                add(buf, when + pulse * 0.05, x, level)
            when += period * rng.normal(1, 0.03)
    night = band(noise(rng, length), 200, 1800, 1) * 0.012
    return (room(buf, rng, 0.7, 0.2) + night) * envelope(len(buf), 0.1, 0.5)


def buzzer(rng):
    tt = t(1.0)
    x = saw(np.full(len(tt), 110.0)) + saw(np.full(len(tt), 116.5))
    return lowpass(np.tanh(1.5 * x), 3200) * envelope(len(tt), 0.005, 0.06)


def correct(rng):
    buf = np.zeros(int(1.5 * SR))
    for when, f in ((0.0, 987.8), (0.13, 1318.5)):
        tt = t(1.3)
        x = sum(a * np.sin(2 * np.pi * f * m * tt) * np.exp(-tt * d)
                for m, a, d in ((1, 1, 4), (2, 0.35, 7), (3.01, 0.2, 11)))
        add(buf, when, x * envelope(len(tt), 0.001, 0.3))
    return buf * envelope(len(buf), 0.001, 0.2)


def brass(freqs, dur, attack=0.03, release=0.2):
    tt = t(dur)
    x = np.zeros(len(tt))
    for f in freqs:
        for detune in (0.997, 1.003):
            x += saw(f * detune * (1 + 0.004 * np.sin(2 * np.pi * 5.5 * tt)), 20)
    bright = np.clip(tt / 0.08, 0, 1)
    return (lowpass(x, 900) * (1 - bright) + lowpass(x, 3800) * bright) * envelope(len(tt), attack, release)


def ta_da(rng):
    buf = np.zeros(int(2.4 * SR))
    add(buf, 0.00, brass((261.6, 329.6, 392.0), 0.17, release=0.04), 0.8)
    add(buf, 0.22, brass((349.2, 440.0, 523.3, 698.5), 1.7, release=0.7))
    add(buf, 0.22, cymbal(rng, 1.8), 1.6)
    return room(buf, rng, 1.0, 0.3)


def dun_dun_dun(rng):
    buf = np.zeros(int(3.6 * SR))
    for when, dur, root in ((0.0, 0.32, 196.0), (0.42, 0.32, 185.0), (0.9, 2.3, 138.6)):
        # Diminished chord with a low octave — the classic plot-twist sting
        chord = [root * r for r in (0.5, 1, 2 ** (3 / 12), 2 ** (6 / 12), 2 ** (9 / 12))]
        add(buf, when, brass(chord, dur, attack=0.01, release=1.2 if dur > 1 else 0.08))
        add(buf, when, tom(60), 5)
    return room(buf, rng, 1.6, 0.45)


def boing(rng):
    tt = t(1.1)
    wobble = np.sin(2 * np.pi * (13 * tt - 3 * tt ** 2)) * np.exp(-tt * 2.2)
    freq = 190 * (1 + 0.55 * wobble) * (1 + 0.5 * tt)
    phase = 2 * np.pi * np.cumsum(freq) / SR
    x = np.sin(phase) + 0.5 * np.sin(2 * phase) + 0.3 * np.sin(3.02 * phase)
    return x * np.exp(-tt * 3.2) * envelope(len(tt), 0.003, 0.1)


CLIPS = {
    "applause": applause,
    "slow-clap": slow_clap,
    "air-horn": air_horn,
    "rimshot": rimshot,
    "sad-trombone": sad_trombone,
    "drum-roll": drum_roll,
    "crickets": crickets,
    "buzzer": buzzer,
    "correct": correct,
    "ta-da": ta_da,
    "dun-dun-dun": dun_dun_dun,
    "boing": boing,
}


# The ear is most sensitive around 4 kHz, so chirps need less level to sit with the rest
TRIM = {"crickets": 0.5, "correct": 0.8}


def loudness(x):
    """RMS of the loudest 400 ms, so short and long clips end up equally loud."""
    n = min(len(x), int(0.4 * SR))
    total = np.concatenate(([0.0], np.cumsum(x ** 2)))
    return np.sqrt(np.max(total[n:] - total[:-n]) / n)


def main():
    OUT.mkdir(exist_ok=True)
    for seed, (name, make) in enumerate(CLIPS.items(), start=1):
        x = make(np.random.default_rng(seed))
        x = highpass(x, 40)
        x *= 0.16 * TRIM.get(name, 1) / loudness(x)
        x = np.tanh(x)                       # round off peaks instead of clipping
        x *= min(1.0, 0.89 / np.max(np.abs(x)))
        fade = int(0.01 * SR)
        x[-fade:] *= np.linspace(1, 0, fade)
        wavfile.write(OUT / f"{name}.wav", SR, (x * 32767).astype(np.int16))
        print(f"{name:14} {len(x) / SR:4.1f}s  peak {np.max(np.abs(x)):.2f}  loudness {loudness(x):.3f}")


if __name__ == "__main__":
    main()
