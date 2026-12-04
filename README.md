# Odyssey Particle Studio

I built Odyssey Particle Studio to see how Super Mario Odyssey's particle effects work and play them back outside the game. You can open an effect on its own, look through its emitters and shaders, or see it play alongside the animation that triggers it on an actor.

You'll need your own romfs dump. For details on the file formats, simulation and rendering, see [PLAN.md](PLAN.md).

## What you can do

- **Find an effect.** Search emitter sets or look up an actor to see which effects it uses. Patch overrides are marked in the browser, and the dashboard lists any effect bindings that point to missing sets.
- **See what's in it.** Inspect emission, lifetime, volume, colours, samplers and 8-key gradients and curves. The inspector decodes `EA**` animations and shows other subsections as hex or floats. Use the cross-links to see what uses each asset.
- **View the assets.** Check a texture's individual channels or mip levels, preview a primitive in 3D, or copy and save GLSL translated from BNSH through Ryujinx. The set and emitter views also show textures and how colour, alpha and scale change over time.
- **Play or scrub an effect.** The simulation is deterministic, so you can step through the same frames every time. It handles gravity, air resistance, emitter animations, children, fields, connection and trail ribbons, and area loops. You can solo an emitter with Alt+click, change the seed, or tweak gravity, scale, exposure and the background. If something looks off, check the raw simulation view and its warnings.
- **Switch renderers.** The preview feeds the translated game shaders with emitter data, particle attributes, depth and a copy of the frame. While a shader compiles or if it fails, that emitter uses the generic OpenGL preview. It supports mesh particles, all eight billboard types, flipbooks, UV scrolling and the game's combiner modes. The `game` and `generic` labels show which renderer each emitter is using.
- **Try it on an actor.** Open the **Actor** tab or click **On actor** from an effect. Pick an action to play the animation and trigger effects on their bound frames and joints. You can also fire effects like hits by hand, switch between floor materials like sand and snow, and show the joints and effect anchors. The actor uses its game material shaders, and its effects share the lighting and model depth for soft particles.

The app compiles game shaders in the background on first launch and caches them in `%LOCALAPPDATA%\OdysseyParticleStudio\ShaderCache` (about 50 MB). You can turn precompilation off under **View > Precompile game shaders**.

Use Alt+Left and Alt+Right to go back or forward, Esc to return to the dashboard and F5 to reload.

## Build and run

Requires the .NET 10 SDK on Windows.

```powershell
git clone --recursive https://github.com/djfox11/OdysseyParticleStudio.git
cd OdysseyParticleStudio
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
