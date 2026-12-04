# Car_Racing_Game

## ▶ Play in your browser
**[prateekkhohal.github.io/Car_Racing_Game](https://prateekkhohal.github.io/Car_Racing_Game/)** (no install, desktop browser)

**Speed Racer**: a 3-lap race against three rival cars, built in **Unity 6** and exported to **WebGL**.

**Controls**
- **Keyboard:** W / ↑ gas, S / ↓ brake and reverse, A/D or ←/→ steer, Space handbrake drift, C camera (chase, bonnet, top-down), R reset to track, Enter or Space to start and race again, P / Esc pause, M mute
- **Mouse:** not used
- **Touch:** < and > steer, GAS, BRAKE, DRIFT and CAM buttons, II (pause) and SND (mute)

**Features**
- Speed you can feel: FOV widens with speed, camera shake, speed streaks and five-gear engine sound
- Drift to build a charge and release it as a boost; near-miss passes on rivals score bonus points
- Countdown start, ordered checkpoints, live positions P1 to P4 and a minimap
- Results screen with lap time, best lap, score and NEW BEST tags, saved between sessions
- Sunset synthwave art over an alpine forest, with fog into the horizon
- Procedural sound: engine loop, drift squeal, beep, GO, lap chime and arpeggio loop

How it is built: a Catmull-Rom spline circuit sampled into 600 points, an arcade vehicle model (throttle curve, speed-sensitive steering, lateral grip, drift), rival speeds set from track curvature, Perlin-noise camera shake, PlayerPrefs records, and models loaded through glTFast.

Credits: 3D models from Sketchfab under CC BY / CC0, see [CREDITS.md](CREDITS.md).

The Unity 6 project is at the repo root, and the WebGL build is served from [`docs/`](docs/). Rebuild with **Build → WebGL** in the editor, or headless:
```
Unity -batchmode -quit -projectPath . -buildTarget WebGL -executeMethod WebGLBuilder.Build -outDir docs
```

Car Racing Game
