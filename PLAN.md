# Odyssey Particle Studio — Plan

I wanted a tool like Cafe Shader Studio for Super Mario Odyssey's particle effects. The idea was to browse emitter sets, play them back with the game's shaders and see how they look on the actors that use them. Editing and saving effects were part of the original plan. The later milestones focus on the viewer and getting the lighting closer to the game.

## 1. What's in the dump (verified)

`romfs/EffectData/`

| File | Contents |
|---|---|
| `EffectPtcl.szs` (70 MB) | Yaz0+SARC → `EffectData.ptcl`, a **162 MB VFXB** file: 2264 emitter sets and 8656 emitters |
| `EffectPtclPatch.szs` (4 MB) | Second VFXB with 53 emitter sets / 244 emitters (patch/added content) |
| `EffectDataBase.szs` | ~850 **BYML** tables, one per actor, that bind actor effect names to emitter sets |

**VFXB header:** magic `VFXB`, graphics API ver 4, **VFX ver 22 (0x16)**, little-endian, first block at 0x40.

**Top-level sections (main file):**
- `ESTA` → `ESET` → `EMTR`: emitter sets and emitters. Each `EMTR` has an attribute chain of subsections.
- `GRTF`: textures. A `GTNT` name table, then an embedded **BNTX** (~55 MB).
- `PRMA` (62 legacy `PRIM`) and `G3PR`: primitives. `G3PR` has a `G3NT` name table and an embedded BFRES.
- `GRSN`: particle shaders, as an embedded **BNSH**.
- `GRSC`: compute shaders, also BNSH. These run GPU emitters.

**Emitter subsection frequency** (tells us what to implement first):

| Group | Counts |
|---|---|
| Custom data | `CSDP` 8557 (nearly every emitter), `CUDP` 2299, `CADP` 326 |
| Fields | `FCLN` 727, `FSPN` 233, `FRND` 132, `FCOL` 119, `FCSF` 103, `FCOV` 72, `FMAG` 20, `FRN1` 15, `FPAD` 7 |
| Emitter animations (`EA**`) | `EAA0` 157, `EASL` 126, `EATR` 153, `EASS` 103, `EAET` 67, `EAER` 57, `EAPL` 43, `EAC0` 41, `EAA1` 37, `EAOV` 32, `EADV` 30, `EAES` 11, `EAC1` 5, `EAGV` 2 |
| Emitter plugins | `EP03` 90, `EP01` 23, `EP02` 21, `EP04` 16. These are probably the stripe, super-stripe, connection-stripe and area-loop plugins; confirm the mapping during RE. |

**Actor bindings (`EffectDataBase/*.byml`).** Example from `KuriboMini`:
```
EffectName "Sink" → ResourceName "GrowFlowerSeedSandSink", JointName "SandSurface",
PosOffset (0,40,0), ActionList [{ActionName "Sink", StartFrame 0, KeepEmitter true}]
EffectName "Die"  → "CommonEnemyDie", Scale 0.6, HitReactionList [...]
```
Fields seen: `EmitTrans/EmitRotate/EmitBillboard`, `DeleteAtClipping`, `MatrixList`, `HitReactionList`. These give us actor + animation → effect playback.

**Runtime stack (from `exefs/main` symbols):** `al::EffectSystem / al::PtclSystem` wraps `sead::ptcl::PtclSystem`, which wraps **`nn::vfx`** (NintendoSDK VFX, the successor to NW `eft2`). Rendering goes through `nn::gfx` (NVN). `main` exports **~566 `nn::vfx` symbols** with readable names: `EmitterCalculator`, `StripeSystem`, `SuperStripeSystem`, `ConnectionStripeSystem`, `AreaLoopSystem`, `CurlNoiseTexture`, `ComputeShaderManager`, `G3dPrimitive`, `ShaderManager`. That makes RE of the simulation much easier. `sead::ptcl::PtclEditorInterface` also exists; this is the hook the official live-connection editor used.

## 2. Existing tooling

| Tool | Relevance |
|---|---|
| **[KillzXGaming/EffectLibrary](https://github.com/KillzXGaming/EffectLibrary)** (C#, MIT, last push Dec 2024) | **Core dependency.** Reads and writes VFXB/EFTB/Namco EFF. Version-gated `EmitterData` structs cover v<22 to v50+. Parses `ESTA/ESET/EMTR`, `EA**` animations, textures (via BNTX lib), primitives (via BfresLibrary) and shaders (via ShaderLibrary BNSH). Fields, plugins and custom data are kept as **raw** subsections. Also has a dump/rebuild CLI. No rendering. |
| **[KillzXGaming/Cafe-Shader-Studio](https://github.com/KillzXGaming/Cafe-Shader-Studio)** (C#, .NET 5, OpenTK + ImGui, last push Apr 2023) | **The host app to build on.** It provides the viewport, camera, timeline (`GLFrameworkEngine`, `CafeStudio.UI`), SMO romfs path handling, `RedStarLibrary` (SMO actors), AGL env/lighting (`AGraphicsLibrary`), and **BNSH → GLSL through Ryujinx's shader translator**. The same translation applies directly to `GRSN`. |
| [KillzXGaming/ShaderLibrary](https://github.com/KillzXGaming/ShaderLibrary), BntxLibrary, BfresLibrary, Toolbox.Core | Already used by EffectLibrary and CSS. |
| [Switch-Toolbox](https://github.com/KillzXGaming/Switch-Toolbox) | Has effect editors (PTCL Wii U/3DS colour panels, EFF/ESET). Useful as reference only; it doesn't simulate. |
| Ryujinx shader translator (`Ryujinx.Graphics.Shader`, MIT) | Maxwell bytecode → GLSL. The original repo was taken down in Oct 2024. Use the DLLs CSS bundles, or a maintained fork (Ryubing). |
| [MonsterDruide1/OdysseyDecomp](https://github.com/MonsterDruide1/OdysseyDecomp) | Decomp of the `al::` layer: `Library/Effect/EffectKeeper.h`, `EffectSystem.h`, `EffectSystemInfo.h`, `Library/Obj/EffectObj*.cpp`. This is the reference for EffectDataBase semantics (actions, joints, clipping, patch resolution). `nn::vfx` itself isn't decompiled. |
| [ultimate-research/eff_lib](https://github.com/ultimate-research/eff_lib) (Rust) | Smash Ultimate EFF wraps a newer VFXB. Use it to cross-check structs. |
| [ZeldaMods PTCL wiki](https://zeldamods.org/wiki/PTCL) | Header and section notes, some fields marked [check]. |
| Ryujinx fork / Eden + **RenderDoc** | Ground truth: capture SMO drawing an effect and read the vertex attributes, UBO contents and the shader actually bound. |
| Ghidra on `main` (NSO with dynsym) | Read the `nn::vfx::EmitterCalculator` logic to learn the emission, timing and animation semantics. |

**Gap:** nothing public **simulates and renders** nn::vfx emitters. Parsing is solved (EffectLibrary). The new work is the simulation, the game-shader binding and the SMO actor integration.

## 3. Architecture

The app is **C# / .NET 10** (the installed runtime; the SDK lives in `~/.dotnet`). It uses KillzXGaming's projects as **git submodules** and does not rewrite them.

```
OdysseyParticleStudio.sln
├─ external/Cafe-Shader-Studio   (ImGui controller today; GLFrameworkEngine/AGraphicsLibrary/RedStarLibrary/BfresEditor later)
├─ external/EffectLibrary        (VFXB I/O + prebuilt ShaderLibrary/BNTX/BFRES deps); used unmodified
├─ external/ShaderLibrary        (newer Ryujinx shader translator DLLs + reference code)
├─ src/OdysseyParticleStudio.Formats  – Yaz0, SARC, BYML, Tegra deswizzle (no deps)                      [done]
├─ src/OdysseyParticleStudio.Vfx      – resource model over EffectLibrary, texture decode, meshes, shader translation   [done]
├─ src/OdysseyParticleStudio.Smo      – romfs, EffectDataBase, base+patch resolution, cross-reference indices         [done]
├─ src/OdysseyParticleStudio          – the app: OpenTK 3 GameWindow + Dear ImGui, static panel layout             [done]
├─ src/OdysseyParticleStudio.Sim      – deterministic, analytic particle simulation (no GL)                     [done]
└─ src/OdysseyParticleStudio.Rendering – GL rendering library: particles, materials, game lighting; no UI   [done]
```

**Dependency versions (must resolve before milestone 6).** CSS's projects pull in older `BfresLibrary`,
`Syroot.NintenTools.NSW.Bntx` and `Syroot.Maths` builds than EffectLibrary ships, and these DLLs share assembly
names. CSS also bundles an older `Ryujinx.Graphics.Shader` API than ShaderLibrary's. For milestone 1 the app
compiles only CSS's ImGui controller sources from the submodule, so nothing clashes. Milestone 3 turned out not to need CSS's viewport: the particle renderer is self-contained. Before reusing
GLFrameworkEngine/BfresEditor for the actor preview (milestone 6), pick one version of each library: most likely retarget
CSS to EffectLibrary's newer BfresLibrary/BNTX and port `TegraShaderTranslator` to the new Ryujinx API, in a fork of CSS.

Design rules:
- **Keep the simulation pure.** `Sim.Step(dt)` must be deterministic with a seeded RNG, so timeline scrubbing can re-simulate from 0 or a snapshot. Sim can then be unit-tested without a GPU.
- **Load lazily.** 162 MB of ptcl and 55 MB of BNTX is too much to decode at startup. Use the GTNT/G3NT name tables and decode textures and primitives on first use. Translate shaders on demand and cache the GLSL to disk, keyed by variation index.
- **Fall back per emitter,** like CSS's "red material". If game-shader translation or binding fails, that emitter uses the generic shader, with a visible flag.

## 4. When the preview uses each renderer

1. **Generic renderer (first).** Hand-written GLSL that approximates the emitter's combiner settings: colour/alpha sources, texture slots 0–2, blend/depth state, billboard modes (billboard, Y-billboard, directional, polygon, primitive mesh), soft particles, tex pattern and UV scroll. This gets most effects to look roughly right early.
2. **Game-shader path (the "shader studio" part).** Each emitter's `ShaderRefInfo` points to a BNSH variation index in `GRSN`. That makes variant selection a direct index, which is easier than bfsha option matching. Translate it with Ryujinx, the same way CSS does. The real work is feeding the shader what it expects:
   - per-particle instanced attributes: pos/life, scale, random, colour, vector/rotation, plus emitter-matrix rows for some modes.
   - constant buffers: view/projection, **emitter static UBO** (likely close to the raw `EmitterStatic` block from the EMTR binary, since eft2-family runtimes upload it nearly verbatim), emitter dynamic UBO, `CSDP` custom shader params, and engine-provided depth/framebuffer textures.
   - **Confirm every layout with a RenderDoc capture** of a simple effect (e.g. `AirBubbleAppear`) before generalising.

   In this family, much of the per-particle animation (8-key colour/alpha/scale) is evaluated **in the vertex shader** from the static UBO. If that holds, the CPU sim only needs emission, kinematics and fields for game-shader emitters. Verify this early, because it decides how much the CPU has to compute.

## 5. Milestones

**Status (2026-10-19):** milestones 0–4 and 6 are done (milestone 4 without the RenderDoc comparison; milestone 6 with a preview renderer of its own instead of CSS, see §12). See §8–§12 for what they established.

| # | Milestone | Done when |
|---|---|---|
| **0** ✅ | **Spike / feasibility** (do first) | EffectLibrary loads both SMO ptcl files. Load → save is **byte-identical**, or the diffs are explained. All BNSH variations in `GRSN` translate to GLSL that compiles. BNTX textures decode. One RenderDoc capture of an SMO effect is annotated. |
| 1 ✅ | **Browser + inspector** | Searchable tree of 2264+53 sets, property grid for emitter data, texture/primitive/shader-source viewers, EffectDataBase browser cross-linked both ways (actor ↔ set). |
| 2 ✅ | **Sim core** | Emitter lifecycle (start/end frame, delay, loop, one-time), emission rate/interval, shapes (point, circle, sphere, cylinder, box, line, primitive surface), velocity (omni/dir/random/inherit), gravity/air resistance, rotation, 8-key anims, `EA**` emitter anims, tex patterns. Unit tests on curve evaluation. |
| 3 ✅ | **Generic rendering + timeline** | Play, pause, scrub, loop, emitter solo/mute, gravity/world-scale overrides, grid/background/env presets. |
| 4 ✅ | **Game-shader path** | Selected emitters render with translated BNSH and match RenderDoc captures side by side. Per-emitter fallback toggle. |
| 5 ◐ | **Advanced emitters** | Fields (`FCLN` first by frequency, then spin, random, colour, curl noise, convergence, magnet, pos-add), stripe plugins (`EP01–03`), area loop (`EP04`), child emitters, GPU/compute emitters (`GRSC`). *Done except running compute shaders and `FCSF`; layouts are inferred (§14).* |
| 6 ✅ | **SMO actor preview** | Load an actor model and animations through CSS. Attach effects from EffectDataBase to joints with offset and scale. Fire them on `ActionList` frames. Base/patch resolution matches `al::EffectSystem`. |
| 7 | **Editing + export** | Live property edits. Save through EffectLibrary, then Yaz0+SARC repack. Test as a LayeredFS mod (`atmosphere/contents/0100000000010000/romfs/EffectData/…`) in an emulator and on hardware. Optionally provide a workflow that targets only the small patch file. |
| (stretch) | Live in-game preview | exlaunch mod that hot-reloads a ptcl through `sead::ptcl` / `PtclEditorInterface`. |

## 6. Main risks

- **Simulation semantics are undocumented.** This is the dominant cost. To reduce it: use the named `nn::vfx` symbols in Ghidra, compare frame by frame with emulator captures, and build a regression set of about 20 representative effects.
- **UBO/attribute layouts for game shaders** must be reverse-engineered. Mitigation: RenderDoc, and the generic fallback keeps the tool useful in the meantime.
- **Version-22 struct coverage in EffectLibrary.** It is gated for 22, but has likely been tested mostly on BotW/TotK. The Milestone 0 round-trip catches problems.
- **Dependencies are ageing.** CSS targets .NET 5 with old OpenTK, and upstream Ryujinx is gone. Retarget to .NET 8 and vendor the shader DLLs.
- **Legal hygiene.** Never redistribute game data (users point at their own romfs, as CSS does). Use the decompiled code to understand behaviour; don't paste it in.

## 7. Open decisions

1. **Fork CSS vs a standalone app on CSS's libraries.** Recommended: standalone app with CSS as a submodule. It keeps upstream merges possible and avoids carrying the bfres-material UI.
2. **v1 scope:** viewer only (milestones 0–6) or editor (milestone 7). Recommended: viewer first. Editing comes cheaply later because EffectLibrary already writes VFXB.
3. **Desktop (C#) vs web (noclip-style TS).** Recommended: desktop. All the reusable pieces are C#.

## 8. Findings from milestones 0–1

- **EffectLibrary parses SMO (VFX v22) fully.**
  - All 8656 + 244 emitters are 2752 bytes and re-serialize byte-identically through its `EmitterData` struct.
  - All 16,900 sampler texture IDs resolve, and all shader indices are in range.
  - Re-saving the *whole file* is not byte-identical yet (alignment/ordering). That matters for milestone 7, not before.
- **One EffectLibrary quirk.** It seeks to `ChildrenOffset = 0xFFFFFFFF` even when an emitter has no children. FileStream tolerates this, but MemoryStream throws. `LenientMemoryStream` works around it, so the submodule stays unmodified.
- **Textures.** All 483 textures are plain 2D BC1/3/4/5/7, R8, RGBA8 and R5G6B5. All of them deswizzle, and the per-mip block heights match the BNTX mip offsets exactly.
- **Primitives.** There are 547 + 38 primitives: 485 BFRES models (G3PR) and 62 legacy PRIM. PRIM parsing is disabled in EffectLibrary, so we parse its payload ourselves. 4,763 emitters use a particle mesh such as `normalextendplane`, `crown00` or `halfring00`.
- **Shaders.** 10,427 + 258 graphics and 933 compute variations. Sampled translations all succeed (~5–130 ms each, cached per variation). The BNSH reflection confirms the game-shader inputs:
  - instanced attributes: `sysLocalPosAttr`, `sysLocalVecAttr`, `sysScaleAttr`, `sysRandomAttr`, `sysInitRotateAttr`, `sysEmtMat0..2Attr`;
  - uniform blocks: `sysViewUniformBlock`, `sysEmitterStaticUniformBlock`, `sysEmitterDynamicUniformBlock`, `sysCustomShaderUniformBlock*`;
  - samplers: `sysTextureSampler0..2` and `sysDepthBufferTexture`.
- **Enum names from EffectLibrary (older eft) only partly hold for v22.**
  - **Confirmed:** volume type 15 = "Primitive". Exactly the 116 emitters with that value have a volume primitive.
  - **Doesn't fit:** billboard type. ~97% of type-3 emitters use mesh particles, which doesn't match "DirectionalY".
  - The UI marks unverified labels with "?". Pin these down in RE, ideally against `EmitterCalculator`.
- **SMO data facts.**
  - 10 sets exist in both base and patch, e.g. `PlayerInvincible` and `TimeBalloonBreak`. Patch-first resolution is assumed; confirm it in `al::EmitterSetResourceInfoHolder`.
  - 91 resource names in EffectDataBase resolve to no set, e.g. `EffectObjBonfire`.
  - `ResourceList` entries can vary by floor `MaterialType`.
  - Flags are stored as the string `"o"`.
  - `DrawCategoryList.byml` is the one array-rooted file.

## 9. How the particle simulation works (M2)

**The game's shaders are the ground truth for per-particle maths.**
- **`sysEmitterStaticUniformBlock` is the raw `EmitterData` binary.**
  - `data[N]` reads byte offset N×16: Flag, seed and the 64-byte name come first, so `EmitterStatic` begins at `data[5]`. Every access in the translated GLSL lines up with EffectLibrary's struct.
  - The loop-rate fields are zero in the file, so the runtime fills them from `ParticleData`.
- **Vertex attributes:**
  - `sysLocalPosAttr` = position + integer life
  - `sysLocalVecAttr` = velocity + birth frame
  - `sysRandomAttr` = 4 randoms
  - `sysScaleAttr` = base scale, with `.w` as a motion multiplier
  - `sysInitRotateAttr` = initial rotation
  - `sysEmtMat0..2Attr` = emitter matrix rows
- **Emitter dynamic block (`EmitterDynamic`):** `data[2].x` is the current time and `data[0]`/`data[3]` are emitter colour/scale. A particle is visible while `0 ≤ age < life`.
- **Motion (GPU calc)**, with `a` = AirRes and `g` = gravity dir × scale:
  - `a == 1`: `pos0 + v·t + ½gt²`
  - otherwise: `pos0 + v·(1−aᵗ)/(1−a) + g·(t − (aᵗ−1)/ln a)/(1−a)`
- **Rotation:** `sign·init + (rand−0.5)·initRand + R(t)·sign·(add ± addRand)`, where `R` is the same decay sum using `RotateRegist` and flag bits 0x10000–0x40000 enable random sign flips.
- **Colour, alpha and scale over life** are piecewise-linear and clamped. Time is `age/life`, or with a loop `fract((age + rand.x·loopRandom·loopRate)/loopRate)`. Colour is also multiplied by `ColorScale` and the emitter colour.

**Data semantics confirmed by distribution analysis:**
- **CalcType:** 0 = CPU, 1 = GPU vertex, 2 = GPU compute. 905 type-2 emitters match 905 compute variations. Stripes are type 0 only; fields are on types 0 and 2, mostly 2 (§14).
- **Emission:**
  - `isOneTime` means finite emission over `[Start, Start+Duration)`; continuous emitters ignore Duration (it defaults to 1).
  - `Interval` is stored as period − 1.
  - `IntervalRandom` and `RateRandom` are ints that EffectLibrary declares as float.
- **Percentages:** Life, velocity and scale randoms are percentages. They never exceed 100, and `LifeRandom` is often larger than `Life`.
- **EA\*\* roles** come from matching key values against base fields. EATR = emission rate, EAET = translation, EAER = rotation in degrees, EASL = particle scale, EAOV/EADV = velocities, EAA*/EAC* = emitter colour. EAES/EASS (scale/shape scale) follow the E+T/R/S naming pattern but are unconfirmed.

**Architecture.** A particle is a pure function of (seed, emission event, index) and age. Only the per-emission schedule is sequential, so any frame can be evaluated directly: scrubbing is exact and there's no stepping or snapshotting. The whole catalog (8,709 top-level emitters) simulates without errors.

**Not yet simulated (flagged in the UI):**
- ~~fields, child emitters, stripe/area-loop plugins~~ (done in M5, §14; fields add a stepped offset to the closed form);
- distance-based emission;
- texture pattern and UV animation, which moved to M3 because it's computed in the vertex shader and only checkable with textures.

**Assumptions to verify against the game:**
- the meaning of the RateRandom, XZDiffusion and Diffusion XYZ terms;
- MomentumRandom as a ± motion multiplier;
- shape conventions (circle plane XZ, line along X, latitude axes, caliber as the filled fraction);
- the SphereDiv count table {2, 3, 4, 6, 8, 12, 20, 32} (SphereDiv64 stores its count directly) and the use of Fibonacci directions in place of the game's tables;
- ColorType 1 ("random") and the unnamed type 3.

## 10. Findings from milestone 3 (rendering)

These were read from the translated vertex and fragment shaders (`tools/Probe`: `features`, `shader`, `sample`, `where`).

**Billboard types.** Inferred from which basis each type's vertex shader builds the quad from. `sysViewUniformBlock` rows: 0–2 view, 8–11 view-projection, 12–14 camera billboard basis, 16 camera direction, 17 camera position.
- 0 = camera-facing billboard (view basis)
- 1 = billboard facing the camera *position*
- 2 = Y billboard towards the camera position
- 3 = polygon in the emitter's XY plane
- 4 = polygon in XZ
- 5 = velocity-aligned billboard
- 6 = velocity-aligned polygon
- 7 = Y billboard parallel to the view direction

**Mesh particles.** Any emitter with a particle primitive draws the mesh (`sysPosAttr`/`sysNormalAttr`), whatever its billboard type. The billboard type only orients it.

**Combiner (fragment shaders).**
- **Colour process:** 0 = colour 0, 1 = colour 0 × texture, 2 = mix(colour 1, colour 0, texture) (verified), 3 = colour 0 × texture + colour 1.
- **Alpha process:** 0 = alpha 0 × texture alpha (verified), 3 = saturate((texture alpha − alpha 0) × alpha 1) dissolve (verified); 1/2/4 follow eft's names.
- **Other details:** output is HDR (clamped to 2048); alpha is discarded at or below `EmitterStatic.AlphaThreshold`; `IsSquareRgb` squares the texture colour (cheap gamma).
- **ShaderType:** 1 = screen distortion (every example is named DistortionCB; hidden by default); 2 = custom shaders (e.g. cubemap-lit bubbles, normal-mapped flipbook smoke).

**UV animation.**
- `UVScale` is zero in all 8,900 emitters (filled at runtime), so the per-cell scale comes from the 1×1/2×1/1×2/2×2 `Repeat` setting divided by the UV divisions.
- Base scroll, scale and rotation apply even without their animation flags.
- Flipbook `Table` holds cell sequences (`Num`/`Frequency`/`NumRandom` are real floats).

**Generic renderer.** One instanced draw per emitter into an RGBA16F target, with exposure + ACES + gamma. It applies:
- blend modes 0/1 (the only ones SMO uses);
- depth test and write, face culling and alpha test;
- per-slot sampler objects (wrap and filter);
- signed BC5 normal maps in slots 1/2, used for simple key-light shading.

**Known approximations (milestone 4 replaces them with the game's shaders):**
- custom shaders' lighting, HDR translation and fog;
- soft particles, fresnel and near/far alpha;
- distortion;
- texture input types (`TexColor*InputType`) and the second UV set.

**Next:** milestone 4; see §11.

## 11. Getting the game's particle shaders running (M4)

Each emitter is drawn with its own BNSH program: translated by Ryujinx, then rewritten (`GameShaderSource`) to use fixed bindings, plus a single colour output. It is compiled on the render thread a few programs per frame (`GameShaderCache`), and the generic renderer is the fallback. `--shader-check 2500` compiles 2,500/2,500 variations (862 write the G-buffer).

**Translator fixes.**
- **Negation precedence.** The bundled Ryujinx build registers `Negate` as a "special" instruction printed as `0.0 - x`, and never parenthesises special instructions. `a * -b` therefore came out as `a * 0.0 - b` (about 38k lines across SMO's shaders), and `-(a + b)` as `0.0 - a + b`. That made the text ambiguous, so it can't be repaired with regexes. `TranslatorFixups` re-registers Negate at runtime as upstream's unary `-` (precedence 0), so the generator brackets it itself. The DLL is unmodified. Symptoms before the fix: mis-rotated quads, collapsed UVs, broken sign().
- **Constants.** `vp_c1`/`fp_c1` come from the NVN control section of each stage (u64 at 1776: program size, const-buffer size and offset into the bytecode).

**sysEmitterStaticUniformBlock** is the raw EmitterData binary: `data[N]` is byte offset N×16, and EmitterStatic starts at `data[5]`. Fields that are zero in every SMO file are filled at runtime (`GameUniforms.EmitterStatic`):
- **Loop fields:** loop rates and loop randoms copied from ParticleData.
- **UVScale:** from the Repeat setting.
- **Constant colours/alphas** (ParticleColor) go into key 0 of their tables. The shaders read key 0. Colour type 3 picks a random key.
- **Disabled rotation axes** have their rotation fields zeroed.
- **Unused keys.** Some shaders evaluate all 8 keys and divide by each key-time difference. Unused keys are stored as zeros at time 0, which gives 0 × ∞. That is 0 on Maxwell (FMZ) but NaN in GL. Pad them with the last key at increasing times.
- **Flags1** (`data[5].x`), worked out from how the shaders test it:

  | Bits | Meaning |
  |---|---|
  | 0–2 | fluctuation wave: cosine / sawtooth / rectangle (`IsWaveType` 8/16/32 >> 3). With none set, fluctuation multiplies alpha/scale by 0. |
  | 4–7 | texture 0 pattern mode, one-hot: fit-to-life, clamp, loop, random |
  | 8–11 | texture 1 pattern mode |
  | 12–15 | texture 2 pattern mode |
  | 16–18 | `RotRevRandX/Y/Z` |
  | 19–24 | `InvRandU/V` per texture |
  | 25–27 | loop-random pattern start per texture |
  | 29, 30 | switch off the depth / camera-direction offset (left clear) |

**Other blocks.**
- **sysViewUniformBlock rows:**

  | Rows | Contents |
  |---|---|
  | 0–3 | view |
  | 4–7 | projection |
  | 8–11 | view-projection (transposed Numerics) |
  | 12–14 | billboard basis (right, up, back as columns) |
  | 16 | eye vector |
  | 17 | eye position |
  | 18 | (near, far, near·far, far−near) |
  | 19 | viewport |

- **sysEmitterDynamicUniformBlock rows:** 0/1 emitter colours; 2 (frame, 0, 0, 1), where `.w` is a one-frame look-ahead; 3 particle scale/alpha multipliers; 4–6 and 8–10 the emitter matrix.
- **sysCustomShaderUniformBlock1** (SMO scene block): 0.x exposure, 1 light colour, 2 light direction, 3–5 environment rotation, 9.y fog flag. The preview uses neutral values.
- **sysCustomShaderReservedUniformBlockParam** is the CSDP section.
- **HDRTranslate** is (1, 1).
- **Translator support buffer** (std140): viewport at 144/160, render scales at 192.

**Attributes and textures.**
- **Per-vertex:** `sysPosAttr`/`sysNormalAttr`/`sysTexCoordAttr`, or a 4-vertex strip that uses `gl_VertexID` bits for quads.
- **Per-instance:**
  - `sysLocalPosAttr` (pos, life), `sysLocalVecAttr` (vel, birth), `sysScaleAttr`, `sysRandomAttr`, `sysInitRotateAttr`, `sysEmtMat0..2Attr`;
  - GPU-vertex emitters (CalcType 1) upload the birth state and the shader integrates the motion;
  - CPU (0) and compute (2) emitters upload the current state.
- **Depth texture:** normalized linear depth, 1×1 "far", used for soft particles and occlusion tests.
- **Frame-buffer texture:** a copy of the HDR target, used for distortion.
- **Environment cube:** a procedural sky.

**G-buffer shaders** (`oBaseColor`, `oLightBuf`, `oWorldNrm` octahedral, …) are composited forward: light buffer + albedo × key light.

**Shader cache.**
- **Cost.** Translating a variation takes about 7 ms (behind one lock, because the translator isn't thread-safe). A cold GL compile takes about 50–250 ms, and the driver's own cache is unreliable.
- **On-disk cache.** Linked program binaries (`glGetProgramBinary`, Brotli, about 10 KB each) are stored with the draw interface: vertex inputs and both constant buffers. A cached variation therefore loads in about 1 ms without translating.
- **Keys.** Entries are keyed by the vertex and fragment bytecode plus `ShaderTranslator.BuildStamp` (MVIDs of the Vfx assembly and the translator, which are deterministic builds). There is one folder per GL vendor/renderer/version. The 8,900 variations in use are about 4,000 distinct programs.
- **Requested programs** compile with KHR_parallel_shader_compile and are polled with `COMPLETION_STATUS`. Submitting a compile can still block for 15–20 ms inside the driver.
- **Warm-up** therefore runs entirely on a background thread with its own shared context. With it running, frame times stay at idle levels.

**Diagnostics.**
- `OPS_GAMESHADER_DEBUG=1` draws game-shader emitters as flat magenta coverage, which separates vertex problems from fragment problems.
- `--renderer game|generic` and `--solo <emitter>` make side-by-side captures.
- Probe commands: `set`, `static` (uploaded block rows), `textures`, `fluc`.

**Still approximate:**
- scene inputs (lighting, environment, fog, exposure texture) are stand-ins;
- no RenderDoc side-by-side has been done yet;
- emitter-plugin blocks (`EP**`) and child emitters are milestone 5.

## 12. Playing effects on actors (M6)

The Actor tab (on an EffectDataBase table) and the On actor tab (on one of its effects) play an actor's model and animations with the effects EffectDataBase binds to its actions.

**Rendering choice** (superseded by §13 for materials). The model is not drawn through Cafe Shader Studio. Its SMO path depends on CSS's global GL context, its own render pipeline and cubemaps cached as files. The game's particle shaders need the actor in our HDR target and depth buffer: for depth tests now, and for soft particles and distortion later. So `OdysseyParticleStudio.Models` loads BFRES with BfresLibrary (KillzXGaming), and `ModelRenderer` draws it with simple lighting (albedo, key light, sky/ground ambient, rim). The conventions follow CSS and RedStarLibrary.

**Actor archives** (`ObjectData/<name>.szs`, see `Smo/Actors/Actor.cs`):
- **Model:** one `.bfres`. Its textures come from the embedded `textures.bntx`, plus `InitModel.byml` `TextureArc`.
- **Animations:** from `InitModel.byml` `AnimArc` when set, otherwise the model's own. The animation archive wins over the model's own: MarioEye keeps a stale "Wait" visibility animation over bones it no longer has.
- **Mario** gets his archives in code, and so do his parts: `PlayerAnimation`, `PlayerAnimationHead`/`Face`/`Eye`/`HandL`/`HandR`. Of those 511 animations, 279 eye animations are bone visibility animations.
- **Effect table:** `InitEffect.byml` `Name` names the EffectDataBase table. 684 of 850 tables have a same-name archive; most of the rest are stage-only `EffectObj*`.
- **Parts:** `InitSubActor.byml` `CreatorList` entries of class `PartsModel` (`ModelName`, `FixFileSuffixName`). `InitPartsFixInfo<Suffix>.byml` gives `JointName` and `LocalRotate` (degrees, XYZ); `LocalScale` applies only with `UseLocalScale`. Mario's head (MarioHead, fix "Head") is created in code.
- **Actions** play the skeletal animation of the same name, and the bone-visibility animation of that name for the body and each part. `ActionAnimCtrl.byml` overrides (e.g. a different VisAnim) are not applied yet.
- **Visibility states:** 2,324 of ObjectData's 2,809 bone-visibility animations share a skeletal animation's name. The other 485 are states the game sets from code (`Off`, `HackOff`/`HackOn`, `CapOn`/`CapOff`, `DefaultHatOff`…; `Probe vissurvey`). Each model gets a state layer under the action's own visibility animation, defaulting to `Default`, `HackOffCapOn`, `HackOff`, `CapOn`, `HatOn`, `HelmetOn`, `On`, `Show`, `LightOn` or `WaitVis` (the first one present). Without it, CityMayor drew her hat-off hair under her hat (`HatOn` hides `HairHatOff`). Parts' states exclude the actor's action names.

**BFRES details.**
- **Skinning:** `_i0` indexes `Skeleton.MatrixToBoneList`.
  - Skin count 0: vertices are in the space of the shape's bone.
  - Skin count 1: rigid, in that bone's space.
  - Skin count 2 or more: model space with inverse bind.
  - The loader moves rigid and unskinned vertices to bind-pose model space, so every vertex skins as Σ w·(InverseBind·World).
- **Curves** store per-key segment coefficients: cubic `c0 + c1t + c2t² + c3t³`, linear `c0 + c1t`, with Scale applied to all coefficients and Offset to c0 only.
- **Bone animation curves** target byte offsets in `BoneAnimData`: scale 0x4, translate 0x10, rotate 0x20. Base values cover components without curves. Euler XYZ applies X, then Y, then Z.
- **Segment scale compensation** (Maya): S·R·S⁻¹(parent)·T.
- **Materials:** the albedo comes from the shader's `_a0` sampler assign; texture refs follow sampler order. `display_face` render info sets culling.

**Effect timing** (`ActionTimeline`). This is a pure function of the time, so it scrubs. al::ActionEffectCtrl isn't decompiled yet, so these are the data's evident rules:
- an effect starts when the animation passes `StartFrame`, on every loop;
- `-1` starts it once at the action start;
- `EndFrame` stops emission;
- a continuous effect still running isn't restarted.

Effects without actions (Die, Hit, …) are started in code; the panel fires them by hand.

**Effect placement.** The joint is the resource's or the effect's; scale, offset and floor-material variant (`MaterialType`) come from the effect entry. The flags work as follows:
- `EmitTrans`/`EmitRotate`/`EmitScale` take the joint's translation/rotation/scale at the start.
- `FollowTrans`/`FollowRotate`/`FollowScale` keep tracking them.
- `BindWorldAxisY` keeps only the joint's heading.
- `EmitBillboard` (240 effects) turns the effect to face the camera instead of taking the joint's rotation; `EmitYBillboard` (2) faces it about Y only. These effects are laid out in screen space: CityMayor's FavorabilityUp burst on her head joint (rotated about 90°) was seen nearly edge-on and looked squashed. The game takes the camera at emission; the preview uses the current camera, so the effect keeps facing you as you orbit.
- Not handled: `EmitCamera` (53, attached to the camera), `BindWorldAxisX`/`Z` (42), `FollowScaleByFovy` (7), `FollowMtx` (23).

Joints not in the skeleton (`SandSurface`, `SpinCap`) are matrices the game registers in code; those effects show at the actor root with a warning chip. `EmitterSimulation` takes the placement as a pure `TransformTrack(frame)`, and `StopEmissionFrame` ends emission.

**Fixed along the way.** EASL (emitter particle-scale animation) replaced only X/Y of the particle scale. Mesh particles kept their base Z (KuriboRun: 60 on a 120-unit mesh), so they rendered as huge shards. It now sets all three axes.

**Not yet:**
- material animations (texture pattern / shader parameters: blinking, pupils);
- `ActionAnimCtrl` overrides;
- action blending and sequences (and with them `KeepEmitter`);
- costumes;
- feeding the actor's depth to the game particle shaders (soft particles still see a far plane).

KuriboRun's dust (alpha process 4) is invisible in the effect preview too, which points at effect rendering rather than placement.

## 13. Matching actor materials to Cafe Shader Studio

Actor models render with SMO's own material shaders, fed as Cafe Shader Studio feeds them. Effects also share the same environment and the actor's depth. Game parity (stage environments, deferred lighting, shadows) is a later step.

**Shader archive.**
- `ShaderData/alRenderMaterial.szs` holds two archives:
  - `alRenderMaterial.bfsha`: 86 MB, 18,046 programs, one shader model;
  - `alRenderMaterialUber.bfsha`: a one-program fallback.
- ShaderLibrary reads the BFSHA, and `ShaderModel.BnshFile` is the same BNSH type the particle translator already takes.
- A material's program comes from its shader options plus the runtime options CSS sets: `cSkinWeightNum`, no footprint/capture/stain/parallax/motion-vector, LOD 0 (`MaterialShaderArchive`).
- Across the surveyed actors every material resolves to a program, and every program translates. `--shader-check` compiles the material programs of 20 actors; all 85 distinct programs compile.

**Interface.** The BNSH keeps its reflection names, so the translated GLSL is already named, and each name always corresponds to the same BFSHA symbol (`Probe bfshasurvey`). Bindings are therefore fixed by name (`MaterialShaderBindings`):

| Kind | Name (BFSHA symbol) | Contents |
|---|---|---|
| block | `MdlEnvView` (cMdlEnvView) | rows: view (0–2), inverse view (3–5), proj·view (6–9), inverse (10–12), inverse proj (13–16), inverse proj·view without translation (17–19); `20.x` = 1 (int), `20.y` = exposure; `21` = light (0.381, 0.509, 0.772), `.w` = HalfMap u |
| block | `Mat` (cMat) | material shader params, each at its uniform's offset − 1; TexSrt → 2×3 (or 3×4 for TexSrtEx) per mode (Maya/3dsMax/Softimage) |
| block | `MdlMtx` (skel) | 3×4 matrix per matrix-palette entry: smooth entries (the first `NumSmoothMatrices`) InverseBind·World, rigid ones World |
| block | `Shp` (shape) | the shape's bone matrix and skin count |
| block | `ModelAdditionalInfo`, `HDRTranslate`, `StaticDepthShadow` | (1, 1, 0.5, 0.5) + identities; (4, 1024) = a⁴·1024 HDR decode of the cube's alpha; zeros |
| sampler | `cTextureBaseColor` `cTextureNormal` `cTextureUniform0–4` | `_a0` `_n0` `_u0–4` → material sampler assign → texture ref at the same index |
| sampler | `cTextureMaterialLightCube` (`_m0`), `cDirectionalLightColor` (vertex) | CSS's `CubemapHDR2.dds` (128², RGBA8, 6 mips) and `HalfMap.dds` (2×1 R11G11B10F), copied from the CSS submodule at build time |
| sampler | `cTextureMaterialLightSphere`, `cShadowMap` | black and white, as CSS uses |
| inputs | `aPosition` `aNormal` `aColor` `aTangent0` `aTexCoord0/1` `aBlendWeight` `aBlendIndex` | the BFSHA attribute locations (`_p0`@0 … `_i0`@11), raw vertex buffers; blend indices are read as integer bits (`floatBitsToInt`) |

- **Outputs.** The fragment shader writes SMO's G-buffer: `oLightBuf` (already lit by the cube and directional light), `oWorldNrm`, `oNormalizedLinearDepth` and `oBaseColor`. CSS displays `oLightBuf`, and so does the preview. `cRenderType` 3 programs write only `oLightBuf` and are drawn blended after the opaque ones.
- **Display.** CSS shows the light buffer clamped and sRGB-encoded. The actor view defaults to that, with ACES available as "Filmic".

**Shared with effects.**
- The particle shaders sample the same CSS cube, with the matching HDR translation.
- After the actor draws, its depth is linearised (0 = near, 1 = far) into the texture the particle shaders read as `sysDepthBufferTexture`, so soft particles and occlusion tests see the model.
- The particle shaders compute screen UVs with a top-left origin (`uv.y = 0.5 − 0.5·y/w`, as on the Switch), so the linear depth and the frame copy for distortion are stored upside down. Before that, soft particles faded where a vertically mirrored copy of the model would be (BossForestSatelliteCoreGlow showed a dark mirrored silhouette).

**Not yet (game parity):**
- per-stage cubemaps and light environments;
- the deferred light pre-pass and `alDeferredShading`;
- shadows;
- material animations;
- `linear_depth`/colour-buffer inputs for translucent materials.

## 14. Findings from milestone 5 (advanced emitters)

None of the M5 structures are described by EffectLibrary or any public source (fields and plugins are raw subsections). Layouts come from value distributions across SMO (`Probe fields [magic]`) and from what the translated shaders read. Treat names marked *inferred* as best guesses.

**Child emitters.**
- 191 child emitters sit under 136 parents. None has children of its own, and none is a stripe.
- `Emission.Timing` is when emission starts, as a percentage of the parent particle's life (e.g. 95 for AirBubbleGet's pop, 100 for fireworks bursts). One-time children emit for `Duration` frames from there; the others emit until the parent particle dies.
- Each parent particle drives its own instance of the child emitter (`ChildEmitterSimulation`). The instance's emitter follows the parent particle's position, plus its rotation when `ChildInheritance.Rotate` is set.
- Inheritance flags:
  - velocity × `VelocityRate`, in emitter axes;
  - scale, as the parent's scale relative to its emitter's base scale × `ScaleRate`;
  - colour 0/1 and alpha 0/1, applied as a multiply (*inferred*).
- Instances run on their own clock. Particle births are shifted back to effect frames, because GPU shaders compute age as the effect frame minus birth.
- `EnableEmitterParticle` (86 of 191) and the pre-draw ordering flag are not used yet.

**Fields.** Fields appear on CPU (type 0) and compute (type 2) emitters, mostly on compute ones (`FCLN` 702 of 748). The preview already simulates compute emitters on the CPU, so it applies fields there too.
- The game's compute shaders read field parameters from storage buffers whose base addresses the Ryujinx translator can't resolve (`undef + 8`). Running them is not viable yet.
- **Model.** Closed-form motion is kept; fields add an offset stepped once per frame on top (`FieldIntegrator`), with the field velocity decaying by air resistance.
- **Caching.** Every stepped state is kept per particle, so playing forward costs one step per frame and earlier ages (scrubbing back, stripe history) are lookups.
- **Cost.** Jumping straight to frame 240 costs at most about 300 ms (one 1,000-particle set, Release build), and 2.5 ms on average.
- **Strength curve.** Most fields end in one: key count, a constant 100, then 8 × (value, -, -, time) over the particle's life. Every SMO field has a single key whose value is 0, so a curve only applies with 2+ keys.

| Magic | Uses | Meaning and layout |
|---|---|---|
| `FCLN` | 748 | **Curl noise** (*inferred*; was catalogued as collision): scroll speed vec3 @0x4, power vec3 @0x10 (units/frame), scale @0x1C. Noise frequency = 1/(10·scale) is a guess. |
| `FSPN` | 240 | **Spin:** radians/frame @0x0, axis @0x4 (0 X, 1 Y, 2 Z), outward speed @0x8; curves @0x18 and @0xAC. |
| `FRND` | 138 | **Smooth random** (*inferred*): amplitude vec3 @0x4, period in frames @0x10, four fixed relative frequencies (4, 3, 2, 1.5) and weights (0.6, 0.42, 0.23, 0.15) @0x1C; curve @0x48. Modelled as a sum of sines with per-particle phases. |
| `FCOL` | 119 | **Collision** (was "unknown"): type u16 @0x0 (0 bounce, 1 kill), world-space u16 @0x2, plane height @0x4, restitution @0x8, bounce count @0xC (−1 = unlimited); @0x10 (1–2.25) unknown. |
| `FCSF` | 107 | Unknown: flags (4/2) @0x0, then two floats (100–500, 3–100). Still listed as unsimulated. |
| `FCOV` | 72 | **Convergence:** type @0x0, target vec3 @0x4, ratio per frame @0x10; curve @0x20. |
| `FMAG` | 20 | **Magnet:** power @0x4, position vec3 @0x8, axis flags (all zero in SMO); curve @0x20. Velocity += (target − position − velocity) · power, as in eft. |
| `FRN1` | 15 | **Random:** velocity vec3 @0x0, interval in frames @0xC; curve @0x1C. Adds ±velocity every interval, as in eft. |
| `FPAD` | 7 | **Position add:** world flag @0x0, units/frame vec3 @0x4; curve @0x1C. |

**Area loop (`EP04`, 23 emitters, mostly GPU).**
- The vertex shaders wrap particles into a box using `sysEmitterPluginUniformBlock`, which the runtime builds (`GameUniforms.AreaLoopPlugin`):

  | Row | Contents |
  |---|---|
  | 0 | position offset |
  | 1 | edge-fade ratio, fade distance / half-size (0 = off) |
  | 2–4, 5 | area → world rows and translation |
  | 6–8, 9 | world → area rows and translation |
  | 10 | clip mode and height (1 culls above the height, 2 below) |
  | 11 | half-size |

- Before this, the block was bound as zeros, so these shaders divided by a zero half-size and drew nothing (e.g. EffectObjSnowSlowly).
- **EP04 layout:** fade distances vec3 @0x0, box size vec3 @0x10, centre offset vec3 @0x20.
- The game centres the box on the camera; the preview centres it on the emitter. The simulation also wraps world positions, for the generic renderer and framing.

**Stripes (`EP01`–`EP03`, 136 emitters, all CPU).**
- Stripe shaders take no particle attributes. They read per-vertex `sysEmitterPluginAttr0–3` and a 5-row plugin block:

  | Row | Contents |
  |---|---|
  | 0 | head particle's randoms |
  | 1 | alpha start/end, width start/end |
  | 2, 3 | colour 0/1, multiplied by the emitter colour in the shader |
  | 4 | head age, point count, direction mode |

- Vertex attributes:
  - `Attr0` = (position, ±half-width side).
  - **EP01/EP02:** `Attr1` = (tangent, U along the stripe); `Attr2.w` = point index (EP01's alpha ramp).
  - **EP03:** `Attr1` = (up axis for mode 1, point index); `Attr2` = tangent; `Attr3.yz` = texture U.
- **EP01** is a connection stripe: one ribbon through the emitter's particles in emission order. Mario's cap spiral rainbow renders as expected.
- **EP02/EP03** trail each particle. Since particles are pure functions of the frame, the history is the particle evaluated 1, 2, … frames earlier (up to the history length: EP02 @0x14, EP03 @0x18).
- **EP03 extras** (*inferred*): direction mode @0x0, width start/end @0x20/@0x24 (41 stripes taper to 0), alpha start/end @0x5C/@0x60.
- Stripes are drawn only through the game-shader path, one draw per ribbon, with culling off. The generic renderer still draws the particles.
- **Unverified:**
  - EP02's width and alpha ramps (the willow stripe is very thin);
  - how traces look when attached to moving actors.

**Remaining for M5:**
- running the game's compute shaders (`GRSC`); compute emitters are simulated on the CPU instead;
- `FCSF`;
- the child-emitter flags above;
- area-loop clipping;
- a generic-renderer ribbon fallback.

## 15. Getting the lighting closer to the game (M8)

Goal: light actors and effects as the game does in a chosen stage and area, rather than with CSS's fixed cube and
directional light. Editing and export (M7) are deprioritised; the tool stays a viewer.

**What the game ships** (all read at runtime from the user's romfs, never copied into the repo):
- `SystemData/GraphicsPreset.szs`: 317 area presets (`.byml`) plus their `.baglcc` / `.baglpreset` / `.baglshpp` / `.baglssao`
  companions. A preset has `DirectionalLight` (colour, `DirectionParam` in radians), `Fog`, `YFog`, `HdrCompose` (exposure,
  `ToneMapType` 0–8 and the S-curve/filmic parameters), `MaterialLight` (per category: light map, sphere map, forced roughness),
  `Sky` (sky model name), `DepthShadow`, `GodRay`, `LightStreak`, `Vignetting`, `Mirror`, `RainTexture`.
- `SystemData/LightMapList.szs`: 820 light maps. Entry 0 holds `BaseAngle` and the rim (sphere maps); entries 1–32 are lights
  (`LightAngle` longitude/latitude in degrees, `LightColor`, `LightIntencity`, `LightScale` in degrees, `LightDampPow`).
- `StageData/<Stage>Design.szs` `GraphicsArea.byml`: per area (`AreaName`) and scenario (`SuffixName`), the preset, cube-map
  unit and base angle. `CubeMapMgr.baglcube` places the stage's captured cube maps.
- `ObjectData/<Actor>.szs` `InitMaterialLight.byml`: the actor's material category (`Obj`, `Player`, …; 2,703 archives).
  `SystemData/MaterialCategory.szs` lists the 13 categories after `Default`.
- `ShaderData/al*.szs`: each holds an agl **source** archive (`.sharc`, AAHS) next to the compiled one (`.sharcb`, BAHS, raw
  NVN programs, no BNSH). The sources are the GLSL the binaries were built from, with `AGL_TARGET_GL` paths, so they compile on
  desktop GL with the right preamble and variation macros. Programs: `alLightMap` (light-map generation), `alComposeLightMap`,
  `alDeferredShading` (directional light, AO, fog), `alHdrCompose` (exposure, 9 tonemaps, colour correction), `alRenderFog`,
  `alPrepassLight` (point/spot/line lights), `alShadowMask`, `alStaticDepthShadow`, `alProgramShader` (dir-light colour, god
  rays, AO, …). `alRenderMaterial` stays BFSHA (no source) and goes through the Ryujinx path as now.

**CPU side, from the executable** (`tools/recon/nso_disasm.py`, capstone over `exefs/main`'s dynamic symbols):
- `al::calcDirFromLongitudeLatitude(lon°, lat°)`: `y = −sin lat`, `x = sin lon · (−cos lat)`, `z = cos lon · (−cos lat)` (the
  direction light travels; latitude 90° shines straight down). `DirectionParam` is the same in radians.
- `al::LightMap::calcGpu`: per enabled light, `dir = calcDir(LightAngle + BaseAngle)`, rotated by the area base angle (X, Y, Z
  degrees), normalised; `uLightColor = LightColor × LightIntencity` (all four channels); `uLightScale = LightScale` in radians;
  `uLightDampPow` raw. Six mips: light-map mip *m* renders with `uRoughness = 0.06 + 0.94·min((m/5)², 1)`; the compose pass for
  mip *m* uses `uRoughness = m/5` (it samples the stage cube at LOD `5r` and the light map at LOD `5√r`, then HDR-encodes).
- `al::HdrEncode`: `uHDRPower = 4`, `uDynamicRange = 1024` (the RGBA8 cube encoding).

**Errors in CSS's approach this fixes:** `cMdlEnvView` row 21 is `cDirLightViewDirFetchPos` (the light direction in *view*
space, `.w` = the U to fetch the directional-light colour map), not a world-space direction; row 20 is `cInvExposure`,
`uIrradianceScale`. The material cube is not one global texture: it is composed per material category from the area's light
map (+ the stage cube) and changes with the area.

**More from the executable:**
- `cMdlEnvView[21]` = normalize(view · −dirFrom), `.w` = 1 (`DirectionalLightKeeper::getTextureFetchPos`); `[20]` = (cInvExposure,
  1). The directional-light colour map is 2×1: texel 0 sky (black in SMO), texel 1 the light colour.
- `LightEnv` (ProjectGraphicsParam.baglprojparam, names matched by CRC32 against the executable's strings): MinRoughnessGGX 0.16,
  SpecularScale 1, SphereLightDiffuseAdd 0.5, LineLightAntiArtifact 12, LightUnitScale 1000 (uInvUnitScaleSqr = 1/1000²),
  LightColorScale 0.01, CubeMapIntensityPower/Range 4/8192 (stage cubes).
- Fog (`FogDirector::updateViewGpu`): slopes × 0.001, `cFogStart` = −Start, `cYFogStart` = view-space height of the fog plane.
- `HdrCompose::draw`: `uExposure` = max(Exposure, 0.001); the S-curve (tone map 8) is Mike Day's operator: k = (1−t)(c−b) /
  ((1−t)(c−b) + (1−s)(w−c)), toe (k(1−t), −t, −k(1−t)b, c−(1−t)b), shoulder (1−k+sk, s, ((1−s)w−c)k − c(1−k), (1−s)w−c).
  Only tone maps 1, 6 and 8 are compiled; all output linear values, so the final target is sRGB (the preview encodes after
  the compose pass).
- Sphere light maps (Player etc.): 2D, two mips (roughness 0.06 and 1), sampled raw by view-space normal, i.e. camera-relative
  matcaps. They're only re-rotated in photo mode (`StageSceneStateSnapShot` → `setSphereMapUpdateEveryFrame`).
- Materials sample the composed cube at LOD 5·roughness (specular) and 5 (irradiance), the sphere at √roughness and 1.

- Effects' scene block (`EffectShaderHolder::updateShaderParam`): 1/exposure (0.x), light colour (1), light travel direction in
  view space (2), inverse view rows (3–5), fog on (9.y), fog colour + slope × 0.001 (10), (−start, max, height fog on) (11),
  height-fog colour + slope (12), view-space height-fog start and max (13). The M4 stand-ins (exposure 1, identity "environment
  rotation") were wrong for rows 0 and 3–5.
- Colour correction (`.baglcc`, agl::pfx::ColorCorrection): an 8×8×8 RGBA8 LUT the compose samples at x·7/8 + 1/16. Per grid
  point (agl's CPU path `convRGB_`, `calcToyCamera_`, `calcRGB_`): toy camera (offset1, level1 as per-channel power
  1/(rgb·a), saturation1 about luma (0.298912, 0.586611, 0.114478), offset2, level2, saturation2, contrast/brightness,
  multiply colour), then HSV hue/saturation/brightness, the R/G/B level curves (sead Hermite 2D: (x, y, tangent) triples), and
  pow(1/gamma). 123 of 316 presets enable it. (The release CPU path never writes its result; the game bakes the LUT on the
  GPU with a shader that only exists compiled, so the curves' fourth channel and the toy-camera/HSB order flag are unused.)
- Sky models (`ObjectData/Sky*.szs`, 150) use `alRenderSky` (BFSHA): colour × (1 + a·uAlphaColor) × a⁴·1024, placed at
  0.99·far around the camera, light-buffer alpha 0. Material blocks start from the BFSHA's default buffer (as nn::g3d does).
- Stage cube filter (agl::env::CubeMapFilterImportanceGGX::calcGPU): 9 levels, level m with GGX α = (m/8)², Hammersley points
  added until 32 have N·L > 0, each sample's source level 0.5·log2(Ωs/Ωp) + 1 (Ωs = 1/(32·pdf), Ωp = 4π/(6·size²)), weight
  N·L. The preview captures the sky only (the game captures the stage too).

**Gotchas:** the sources' comments are Japanese; drivers read shader text as ANSI, where best-fit mapping turns full-width
`＊／＃` into ASCII, so non-ASCII is blanked. Full-screen agl passes must reset GL state first: ImGui leaves blending on, and the
normal map's alpha is 0, which once blended the whole light map to black. Work done lazily inside another pass (light maps,
sky captures) saves and restores the framebuffer and state. The translated particle shaders use a top-left screen origin
but agl's GL path doesn't, so the linear depth exists both ways. A sky capture must wait for its textures (else it bakes white).

**Phases:**
1. ✅ **Data:** presets, light maps, stage graphics areas, actor categories, colour corrections; the Lighting picker.
2. ✅ **agl shader runtime:** `.sharc` parsing, preprocessing, compiling; uniform blocks by name.
3. ✅ **Light maps:** per-category cubes (`alLightMap` + `alComposeLightMap` onto the stage cube) and sphere maps.
4. ✅ **Deferred pipeline:** G-buffer, directional-light colour map, `alDeferredShading`, `alRenderFog`, translucent after.
   Height fog is off by default (it depends on where the actor stands) with an elevation setting.
5. ✅ **HDR compose:** `alHdrCompose` (exposure, tone curves, cartoon), colour-correction LUT, sRGB output; the viewer backdrop
   and grid composite under the scene by its coverage.
6. ✅ **Effects:** the scene block from the preset.
7. ◐ **Sky and stage cube:** the preset's sky drawn behind the actor and captured into the stage cube (GGX-filtered); fog applies
   the sky. **Still to do:** shadows (`DepthShadow`, `InitDepthShadowMap`, shadow masks; the prepass is in the binary-only
   `agl_technique_shdw`), LPP point lights, bloom/god rays/other post effects, the auto-exposure texture, stage geometry in the
   stage cube.

## Recon scripts (`tools/recon/`)

- `szs.py <in.szs> <outdir>`: Yaz0 + SARC unpack.
- `vfxb_tree.py <ptcl> [depth] [n]`: walks the VFXB section tree and counts sections.
- `byml.py <file.byml>`: BYML v2/v3 → JSON.
- `nso_strings.py <nso> <regex>`: LZ4-decompresses NSO segments and greps strings/symbols.
- `nso_disasm.py <nso> <symbol regex> [n]`: disassembles functions by dynamic symbol (capstone), naming call targets and
  resolving ADRP constants; `nso_disasm.py <nso> @<hex address> [n]` dumps data.
- `sharc.py <in.sharc> <outdir>`: dumps an agl source archive's GLSL files (game data: keep the output local).

Run them with `python -I`.
