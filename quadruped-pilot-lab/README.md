# Quadruped Pilot Lab

A browser-based quadruped piloting prototype for observing foot contact, chassis movement, and the speed–leg power trade-off on a snowy test range with a barracks trench, civilian settlement, and mining tunnel. This demonstration uses procedural kinematics alongside the repository's Unity experiment.

## Run locally

From the repository root, serve the demo with Python 3:

```sh
python3 -m http.server 8000 --bind 127.0.0.1 --directory quadruped-pilot-lab/dist
```

Open [localhost:8000](http://127.0.0.1:8000) in a WebGL 2 browser and select **Begin Piloting**. Use the departure selector to start at the snowfield, trench, settlement, or mine entrance. No package installation or build step is required.

| Controls | Action |
| --- | --- |
| WASD and mouse | Move and look |
| V and T | Switch camera and toggle lights |
| O / L | Increase / decrease speed setting |
| I / K | Increase / decrease leg power |
| Space | Jump |

Higher leg power lowers the top speed and raises the jump height. Landing restores minimum leg power and maximum speed setting.
