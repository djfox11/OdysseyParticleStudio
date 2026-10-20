# Odyssey Particle Studio

A Cafe Shader Studio–style tool for **Super Mario Odyssey particle effects** (nn::vfx, `EffectData/EffectPtcl.szs`).
It browses and inspects every emitter set, emitter, texture, primitive and shader, cross-referenced with the
actor effect bindings in `EffectDataBase.szs`. It also plays and renders effects with a deterministic particle simulation, drawing each emitter with the
game's own shader (translated from BNSH) or a generic GL renderer.
See [PLAN.md](PLAN.md) for the roadmap and the reverse-engineering notes.

No game data is included. Point the app at your own romfs dump.

## Features (milestones 1–6)

- **Browser:** searchable emitter sets (base + patch, with override badges), actors → effects, a texture gallery and primitives.
- **Inspector:**
  - emitter summary (emission, life, volume, colours);
  - samplers with thumbnails;
  - sub-sections (EA\*\* animations decoded, others as hex plus a float view);
  - a raw, version-aware property grid with 8-key gradients and curves;
  - "used by" cross-links.
- **Workspace:**
  - set and emitter overviews (lifecycle timeline, colour/alpha/scale over life, texture strips);
  - texture viewer (channel solo, mips, zoom/pan);
  - shader viewer (BNSH → GLSL via Ryujinx, reflection names, syntax highlighting, copy/save);
  - 3D primitive preview.
- **Preview:**
  - plays emitter sets with a deterministic simulation built from the game's own shader maths (closed-form motion with air resistance and gravity, rotation, colour/alpha/scale over life, emitter animations);
  - simulates child emitters (one instance per parent particle, with inherited velocity, scale and colour), fields (spin, curl noise, random, collision, convergence, magnet, position add), stripes (connection and history ribbons drawn with the game's stripe shaders) and area loops;
  - renders each emitter with **the game's own shader**: the BNSH program translated to GLSL, then fed with the emitter's data, per-particle attributes, depth, frame copy and a stand-in environment. G-buffer shaders are composited forward;
  - falls back per emitter to a generic GL renderer (textures, flipbooks and UV scroll, the game's combiner modes, all 8 billboard types, mesh particles) while a shader compiles or if it fails. A **Game shaders** toggle switches the whole preview, and each emitter shows a `game` / `generic` chip;
  - compiled shaders are cached on disk (`%LOCALAPPDATA%\OdysseyParticleStudio\ShaderCache`, about 50 MB). On first launch, every shader is compiled in the background on a second GL context, so effects then open without a compile pause. This can be turned off under View → Precompile game shaders;
  - HDR with exposure and tonemapping;
  - timeline with play/pause/step/scrub/loop/speed;
  - per-emitter show/hide and Alt+click solo;
  - effect-scale and gravity overrides, background presets, grid, seed re-roll;
  - a debug view of the raw simulation, and warnings for features not simulated yet.
- **Actor preview** (the Actor tab on an actor; "On actor" on one of its effects):
  - loads the actor's model from ObjectData with its parts (e.g. Mario's head, face, eyes and hands) and its animations (including Mario's `PlayerAnimation*` archives);
  - draws it with SMO's own material shaders (`ShaderData/alRenderMaterial`), lit like Cafe Shader Studio with its environment cube and directional light; effects share that environment and the model's depth (soft particles);
  - pick an action: its animation plays and the effects EffectDataBase binds to it start on their frames and joints, following the joint or not per the effect's flags;
  - fire code-triggered effects (hits, deaths, …) by hand, pick floor-material variants (sand, water, snow…), show joints and effect anchors;
  - timeline with play/pause/step/scrub/loop/speed; effects render with the game shaders as in the effect preview.
- **Dashboard:** counts, patch overrides, and EffectDataBase references that resolve to no emitter set.
- **Navigation:** back/forward (Alt+←/→), Esc returns to the dashboard, F5 reloads.

## Building

Requires the .NET 10 SDK on Windows.

```powershell
git clone --recursive <this repo>
dotnet build OdysseyParticleStudio.sln
dotnet run --project src/OdysseyParticleStudio -- "D:\Dumps\Super Mario Odyssey\romfs"
```

The romfs path can also be chosen in the app, and it is remembered in `%APPDATA%\OdysseyParticleStudio\config.json`.

### Tests

```powershell
dotnet test
```

Unit tests cover Yaz0, SARC, BYML, Tegra swizzling, curve and texturing maths, fields, stripes and area loops, uniform-block preparation, the shader cache, BFRES animation maths and action → effect timing. Integration tests run against a real dump: set `OPS_ROMFS`
to your romfs (or dump) folder, otherwise they are skipped. They check that every emitter parses, every texture
deswizzles, every primitive yields a valid mesh, and that shaders translate with reflection names.

### Scripted screenshots

```powershell
OdysseyParticleStudio.exe --romfs <path> --select emitter:AirBubbleGet/BubbleBig --tab Shader --size 1600x960 --capture out.png
```

- `--select` accepts `set:`, `emitter:Set/Emitter[/Child]`, `texture:`, `primitive:`, `actor:` or `effect:Actor/Effect`.
- `--browser-tab` takes `Sets|Actors|Textures|Primitives`, and `--search` sets the filter text.
- `--frame N` pauses the simulation preview at frame N.
- `--renderer game|generic` picks the preview renderer, and `--solo <emitter>` shows a single emitter of the set.
- In the Actor tab, `--action <name>` plays an action, `--fire <effect>` starts an effect at frame 0, and `--frame N` pauses at frame N (e.g. `--select actor:Mario --tab Actor --action FireRun --frame 20`). `--no-grid` hides the floor grid.
- `--capture-info <file.json>` also writes the last drawn viewport's rectangle (window pixels) and camera (view and projection matrices, position, near/far), so other renderers can be compared against the capture.
- `--shader-check N` compiles N random particle shader variations and the material shaders of 20 actors, prints a summary and exits.
- `OPS_GAMESHADER_DEBUG=1` draws game-shader emitters as flat coverage, for debugging.
- `OPS_ACTOR_SKIP=deferred,fog,compose` leaves those game-lighting passes out of the actor view (with all three, it shows the stage-lit light buffer clamped to sRGB), for comparisons with other renderers.
- Environment variables `OPS_EXPAND_ALL=1` and `OPS_INSPECTOR_SCROLL=<px>` help capture collapsed or long content.

## Layout

| Path | Contents |
|---|---|
| `src/OdysseyParticleStudio.Formats` | Yaz0, SARC, BYML readers; Tegra X1 block-linear deswizzle (no dependencies) |
| `src/OdysseyParticleStudio.Vfx` | VFXB model on EffectLibrary: emitter tree, textures + decoding, primitives + meshes, shader translation, section and enum catalogs |
| `src/OdysseyParticleStudio.Sim` | Deterministic particle simulation: emission schedule, volume sampling, spawn records, closed-form evaluation |
| `src/OdysseyParticleStudio.Models` | BFRES actor models: skeletons, skinned meshes, materials, skeletal/visibility animation and posing (no GL) |
| `src/OdysseyParticleStudio.Smo` | romfs layout, EffectDataBase, base/patch resolution and cross-reference indices; actor archives (parts, animation archives) and the action → effect timeline |
| `src/OdysseyParticleStudio.Rendering` | OpenGL rendering without UI: particles and materials with the game's shaders, and the game's lighting (light maps, sky capture, deferred shading, fog, HDR compose), so tools can bake headlessly |
| `src/OdysseyParticleStudio` | The app: OpenTK 3 + Dear ImGui (Cafe Shader Studio's controller), static panel layout |
| `tests/` | xUnit tests |
| `external/` | Submodules: Cafe-Shader-Studio, EffectLibrary, ShaderLibrary (KillzXGaming) |
| `tools/Probe/` | Reverse-engineering probe: dumps translated shaders and data distributions (`dotnet run --project tools/Probe -- <romfs> <command>`) |
| `tools/recon/` | Python scripts used for the initial format reconnaissance |

## Credits

- [EffectLibrary](https://github.com/KillzXGaming/EffectLibrary), [ShaderLibrary](https://github.com/KillzXGaming/ShaderLibrary) and [Cafe Shader Studio](https://github.com/KillzXGaming/Cafe-Shader-Studio) by KillzXGaming.
- Ryujinx.Graphics.Shader by the Ryujinx team (MIT), as vendored in ShaderLibrary.
- Dear ImGui / ImGui.NET and OpenTK.
