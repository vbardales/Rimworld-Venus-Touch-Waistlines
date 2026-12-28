# On-the-Fly Garment Remapping Pipeline (WDI3 → C# Runtime)

Prepared by **Coda** (2026-12-28) as the technical bridge between the Python 3D/surface modeling work (`Art/work/transfer-proto/fable-crack/`, latest WDI3 commits `28f702c`..`46b83ca`) and the in-game C# assembly (`Source/TailorMadeWaistlines/`).

- **Goal (Virginie, 2026-12-28):** remap vanilla and modded garments on the fly so they match WDI / VenusTouch bodies as closely as possible, without shipping any third-party textures.
- **License boundary (MIT-safe):** `Mod/` must never contain pixels copied or derived from WDI (`3527486510`) or General Textures Collection (`3789119336`). The exported artifacts are **pure geometric UV displacement fields** (mathematical correspondence grids), containing zero texture pixels.

---

## 1. Architecture Overview

```text
[Offline Python — Art/work/transfer-proto/fable-crack/]
  WDI3 surface / wdi_cage / reliefmap + named Vanilla↔WDI landmarks
        │  (once per WDI body × facing: 8 adult bodies × 3 facings = 24 views)
        ▼
  Compact UV displacement grid (VTW_REMAP_V1, 64×64 quantized backward map)
        │  (pure math vectors, ~20 KB/view, MIT-safe)
        ▼
[In-game C# — Source/TailorMadeWaistlines/]
  ApparelGraphicRecordGetter.TryGetGraphicApparel (Postfix)
    1. WdiVisualProfiles.ForPawn(pawn, bodyType)  → null skips non-WDI pawns
    2. Cache hit? (sourcePath, color, profile.TextureKey) → return cached Graphic
    3. TrouserArt.Read(sourceTex) → pure byte[] RGBA (128/256/512 px)
    4. Optional outline peel (along vanilla silhouette edge only, preserves LabCoat)
    5. GarmentRemap.Warp(sourceRgba, field) → premultiplied bilinear backward sample
    6. TrouserArt.Build(warpedRgba) → DirectGraphic + cache
```

This plugs directly into the pure-byte pattern already established and tested in `TopFit.cs` (`TrouserArt.Read` → pure `byte[]` → `TrouserArt.Build` → `DirectGraphic`).

---

## 2. Compact Export Contract (`VTW_REMAP_V1`)

Running a thin-plate spline or 3D surface solver inside RimWorld on startup would be slow and fragile. Instead, Python bakes the dense backward correspondence `(u_wdi, v_wdi) -> (u_vanilla, v_vanilla)` onto a normalized `G × G` grid (recommended `G = 64`):

| Field | Type | Notes |
| --- | --- | --- |
| `magic` | `4 B` ASCII `"VTWR"` | Format identifier |
| `version` | `uint16` (`1`) | Schema version |
| `gridSize` | `uint16` (`64`) | Width & height of the UV grid (resolution-independent) |
| `profileKey` | length-prefixed UTF-8 | Matches `WdiVisualProfile.TextureKey` (`Male`, `Female`, `Thin`, `Thin_Female`, `Fat`, `Fat_Female`, `Hulk`, `Hulk_Female`) |
| `facing` | `uint8` | `0 = north`, `1 = east` (mirrored for `west`), `2 = south` |
| `cells[G*G]` | `int16 du_q`, `int16 dv_q`, `uint8 flags` | `du = du_q / 16384.0`, `dv = dv_q / 16384.0` (sub-pixel precision `< 0.03 px` at 512 px). `flags`: bit 0 = inside WDI body, bit 1 = ease band (`EASE`), bit 2 = valid sample |

- **Footprint:** `64 × 64 × 5 B ≈ 20.5 KB` per view → `24 views ≈ 490 KB` uncompressed (~150 KB compressed).
- **Resolution independence:** works identically on `128 px` vanilla, `256 px` modded, and `512 px` high-res apparel textures because coordinates are normalized `[0, 1]`.
- **No pixel leakage:** zero RGB/alpha values from WDI sprites are stored; only smooth geometric displacement vectors.

---

## 3. Pure-Byte C# Runtime Warp (`GarmentRemap.Warp`)

1. **Non-WDI safety:** `WdiVisualProfiles.ForPawn(pawn, bodyType.defName)` returns `null` for `BiB_BodyVanilla` or non-WDI body paths → garment is left untouched.
2. **Garment eligibility:** skip TailorMade's own already-fitted graphics and custom WDI-native textures; apply to vanilla/modded torso garments behind an explicit mod setting (default off until Virginie validates visually).
3. **Backward sampling (no holes, no invented fabric):**
   - For each output pixel `(x, y)`, compute `(u, v) = ((x + 0.5) / W, (y + 0.5) / H)`.
   - Bilinearly interpolate `(du, dv)` and validity from the `G × G` grid. If invalid (outside body + ease band), output alpha = `0`.
   - Sample `sourceRgba` at `(u + du, v + dv)` using **alpha-premultiplied bilinear interpolation** (avoids dark halos around transparent edges).
   - Because transparent source pixels stay transparent, open-front garments (`LabCoat`), straps (`FlakVest`), and asymmetrical cuts (`TribalA`) keep their real shape without turning into a generic T-shirt.
4. **West facing:** mirror `east` horizontally (`u -> 1 - u`, `du -> -du`) — matching RimWorld's `Graphic_Multi` convention (`fitted[3] = fitted[1]` or mirrored material when asymmetric).
5. **Caching:** cache per `(sourceTextureKey, profile.TextureKey)` so each garment is warped **once per session** and reused across all pawns sharing that profile.

---

## 4. Verification Plan (Before Any In-Game Rollout)

- **Python side (Lot A):**
  - Export `Male` (`south`, `east`, `north`) first from the active surface/relief model into `VTW_REMAP_V1`.
  - Round-trip check: warp a synthetic grid + `ShirtBasic` + `LabCoat` through the quantized `64 × 64` grid and verify max error vs the full `512 × 512` float map (`< 0.5 px` p95).
- **C# / Tests side (Lot B):**
  - Implement pure-byte `GarmentRemap.Decode` and `GarmentRemap.Warp` in `Source/TailorMadeWaistlines/`.
  - Add pure-byte unit tests in `Tests/` (identity field leaves texture byte-identical; known translation/scale shifts pixels accurately; transparent regions stay transparent; invalid/truncated field files fail safely without throwing in-game).
  - Visual verification via Pickle boards on `Male` first, then the other 7 WDI bodies, before Virginie's verdict.
