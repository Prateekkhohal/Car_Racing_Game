# Car_Racing_Game

## ▶ Play in your browser
**[prateekkhohal.github.io/Car_Racing_Game](https://prateekkhohal.github.io/Car_Racing_Game/)** (no install, desktop browser)

**Speed Racer**: a 3-lap race against three AI cars, built in **Unity 6** and exported to **WebGL**.
- **↑/W** throttle, **↓/S** brake/reverse, **←/→** steer, **Space** handbrake drift
- **C** switches camera (chase, bonnet, top-down), **R** resets you onto the track.

How it is built: a procedurally generated Catmull-Rom circuit (road, kerbs, tyre walls), an arcade vehicle model (throttle curve, speed-sensitive steering, lateral grip, handbrake drift, grass drag), AI that brakes for upcoming curvature, ordered checkpoints for laps, and live positions on a minimap. The Unity 6 project is at the repo root, and the WebGL build is served from [`docs/`](docs/). Rebuild with **Build → WebGL** in the editor, or headless:
```
Unity -batchmode -quit -projectPath . -buildTarget WebGL -executeMethod WebGLBuilder.Build -outDir docs
```

Car Racing Game
