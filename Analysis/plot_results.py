"""
Plot the newest experiment from SimulationResults/.

    python Analysis/plot_results.py                 # newest trials_*.csv
    python Analysis/plot_results.py path/to/file.csv

Makes two graphs (one line per terrain, fixed gears only):
  1. average speed of finished runs vs gear ratio (error bars = SD)
  2. completion rate vs gear ratio
"""
import csv
import glob
import os
import sys
from collections import defaultdict

import numpy as np
import matplotlib.pyplot as plt

here = os.path.dirname(os.path.abspath(__file__))
if len(sys.argv) > 1:
    path = sys.argv[1]
else:
    files = sorted(glob.glob(os.path.join(here, "..", "SimulationResults", "trials_*.csv")))
    if not files:
        sys.exit("No trials_*.csv found in SimulationResults/. Run an experiment in Unity first.")
    path = files[-1]
print("Reading", path)

rows = list(csv.DictReader(open(path, newline="", encoding="utf-8")))
fixed = [r for r in rows if r["adaptive"] == "0"]

speeds = defaultdict(list)      # (terrain, gear) -> speeds of finished runs
finished = defaultdict(list)    # (terrain, gear) -> 1/0
for r in fixed:
    key = (r["terrain"], float(r["gear_ratio"]))
    finished[key].append(int(r["completed"]))
    if r["completed"] == "1":
        speeds[key].append(float(r["avg_speed_mps"]))

terrains = sorted({k[0] for k in finished}, key=["Flat", "Slope", "Steps", "Rough"].index)
gears = sorted({k[1] for k in finished})

fig, (ax1, ax2) = plt.subplots(1, 2, figsize=(11, 4.2))
for t in terrains:
    g_ok = [g for g in gears if speeds[(t, g)]]
    mean = [np.mean(speeds[(t, g)]) for g in g_ok]
    sd = [np.std(speeds[(t, g)], ddof=1) if len(speeds[(t, g)]) > 1 else 0 for g in g_ok]
    ax1.errorbar(g_ok, mean, yerr=sd, marker="o", capsize=3, label=t)
    rate = [100 * np.mean(finished[(t, g)]) for g in gears]
    ax2.plot(gears, rate, marker="o", label=t)

ax1.set(xlabel="Gear ratio n (1:n)", ylabel="Average speed of finished runs (m/s)", title="Speed vs gear ratio")
ax2.set(xlabel="Gear ratio n (1:n)", ylabel="Completion rate (%)", title="Completion vs gear ratio", ylim=(-5, 105))
for ax in (ax1, ax2):
    ax.grid(alpha=0.3)
    ax.legend()
fig.tight_layout()
out = os.path.splitext(path)[0] + ".png"
fig.savefig(out, dpi=150)
print("Saved", out)
plt.show()
