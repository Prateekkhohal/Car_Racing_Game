# Apex Line: design

## Pillars
1. **Speed you can feel.** Camera FOV widens with speed, shake grows at top speed and on every impact, speed streaks rush past, and the engine pitch climbs through each gear.
2. **Skill rewards.** Drifting builds a charge that becomes a boost when you let go. Passing rivals close (a near miss) pays a bonus. Clean laps and the best lap are what you chase.
3. **Readable at a glance.** One accent colour per job: gold for the player and records, cyan for information, pink for danger and warnings.
4. **Finished in 10 seconds.** Title with an orbiting camera, a pulsing prompt, a countdown, and no text walls: the hint fades after the first 20 seconds.

## Core loop
Title -> countdown (3, 2, 1, GO) -> 3 laps against 3 rivals -> finish -> results (place, time, best lap, score, NEW BEST tags) -> Enter / tap to race again.
Pause at any time (Esc / P / touch II). Mute with M / touch SND.

## What was weak in the prototype
- No feedback at all: no start sequence, no impact or drift response, no sound, no effects.
- Camera had a fixed FOV and no shake, so top speed felt the same as a crawl.
- No goal beyond finishing; no score, no records, nothing saved between sessions.
- Start was instant, so the player could roll before the race started.
- Scene was flat: a grey-green ground, a plain sky and no lighting mood.
- Lap timer showed "--" most of the time and never recorded a best lap.
- The HUD was bare text and a single minimap.

## Changes made
- **Game feel:** FOV kick with speed and events, Perlin-noise camera shake (impacts decay; speed adds a rumble), hit-stop (50 ms freeze on heavy impacts), tail lights brighten under braking, smooth framerate-independent camera follow, tyre smoke, sparks on impact, drift tyre trails, speed streaks above 55% speed.
- **Goal and progression:** 3-lap race, ordered checkpoints for lap counting, positions P1 to P4, finish bonus by place (500 / 300 / 150 / 50), score from near misses, drift and boosts.
- **Drift boost:** drifting (handbrake while sliding faster than 3 m/s) builds charge. Releasing the handbrake after more than 0.8 s grants a boost (up to 1.6 s, +18% top speed) plus a forward push and a score bonus.
- **Near miss:** passing a rival at 2.6 to 3.8 m at more than 12 m/s relative speed pays 100 plus relative speed x4, with a whoosh and an FOV kick. Each rival has a 1.2 s cooldown.
- **Difficulty:** the AI keeps its skill spread (0.9 to 1.02). A countdown holds the grid until GO. The circuit has a real difficulty ramp: a fast straight, then a hairpin, a chicane and a sweeper, so the AI's corner speeds vary; the player's progression comes from the drift boost and the best-lap chase.
- **Saved data (PlayerPrefs):** best lap, best total time, best score. A NEW BEST tag appears on the results screen.
- **Fail / retry loop:** no fail state; results gives an immediate restart (Enter or tap, after 0.8 s to avoid accidents). R resets to the track after a spin-out.
- **Engine:** a 1 s harmonic loop with its pitch following a five-gear RPM sawtooth. Each gear revs from 25% to 100% and drops at the shift. The rev bar and GEAR readout on the HUD show the same value.
- **Art direction: sunset synth-wave over an alpine forest.** A dusk sky, a coral fog horizon and a low-poly peak ring. Fog fades distant objects into the horizon colour. A sun sprite tracks the camera direction.
- **Art rebuild (Kenney Racing Kit and Car Kit, CC0; see CREDITS.md):** the toy primitives are gone. Cars are Kenney open-wheel racers (gold player, blue / mint / red rivals) whose wheel nodes spin with speed and steer at the front; brake lights stay procedural. The track is dressed along the spline with red / white barrier segments in place of the black cylinders, a start / finish gantry with banner towers, three grandstands facing the straights, flags on poles, cones at the hairpin and chicane, and tall Kenney trees. Racing Kit materials are mapped to palette colours; Car Kit parts keep their colormap atlas on a cached Lit material. Static dressing is merged with StaticBatchingUtility (GPU instancing if the meshes are not readable); only the cars cast shadows (hard, 45 m). Page pixel ratio is capped at 1.
- **Rival AI:** each rival follows a racing line (wide on entry, clipping the apex, wide on exit) kept within HALF - 1.5 of the centre line, aimed at a speed-scaled look-ahead point, with a per-car lane bias, a sideways push away from any car within 18 m ahead, and a speed cap when stuck right behind one. Corner speed is v = sqrt(38 / curvature). A Python port of the physics and AI ran four AI cars for 150 s with zero wall hits (max offset 6.5 m of 10.7 m).
- **Circuit (level design pass):** a hand-designed 1.0 km loop, not the prototype spline. Sections, in lap order: a 210 m start/finish straight north for top speed; a tight 180 degree hairpin (r 13 m, the drift zone) at the north end; a 14 m east swing on the way back south (the S-bend chicane); and a fast 180 degree sweeper (r 39 m) at the south end, which closes the loop up the west side and into the start. The track is still 600 samples by arc length and 8 checkpoints, so lap and checkpoint timing are unchanged. AI corner speed now comes from curvature (v = sqrt(45 / k)) over three look-aheads, so each corner gets its own speed.
- **HUD:** three panels (lap / timer / best lap, position / score, speed / gear / rev bar), a minimap, countdown and GO, popups for laps, near misses and boosts.
- **Audio:** all procedural. Beep / GO / crash / whoosh / lap chime / finish fanfare / boost sweep, a looping drift squeal tied to lateral slip, and a 104 BPM Am-F-C-G arpeggio loop that starts on the first key or tap.

## Palette
| Role | Hex | Use |
|---|---|---|
| Sky / background | #2b1d52 | camera clear colour, UI panel tint base |
| Horizon / fog | #f2785c | fog colour, the coral sunset band |
| Sun | #ffb07a | sun sprite, loader fill end |
| Peaks | #3d2b66, #2a1f4f | horizon mountain ring |
| Ground | #1d4a4f | dark teal grass |
| Road | #2e2a45 | plum-grey asphalt |
| Kerb red / pink accent | #ff3d7f | kerbs, warnings, RPM bar high end |
| Kerb white | #f5efe6 | kerbs, posts |
| Gold (player, records) | #ffd166 | player car, best lap, title |
| Cyan (info) | #4cc9f0 | lap accent, KM/H, rival car |
| Tail lights | #7a1a2e / #ff3d5a | dim / braking |
| Rival cars | #4cc9f0, #b388ff, #06d6a0 | |
| Glass / dark trim | #1e2a4a / #1b1530 | cabin, spoiler, wheels |
| Tree foliage / trunk | #4d8f6e / #8a6a4a | Kenney trees |
| Barrier red / white | #e8554f / #f1f2f6 | barriers, flags |
| Cone | #f5a03a | cones |
