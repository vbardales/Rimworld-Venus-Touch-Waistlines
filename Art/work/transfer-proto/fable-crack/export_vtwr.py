"""Export MIT-safe VTW_REMAP_V1 (.vtwr) geometric UV displacement grids for C# GarmentRemap.

Contains ZERO pixels from WDI or vanilla textures: only quantized (du, dv) UV vectors and flags
matching Source/TailorMadeWaistlines/GarmentRemap.cs and Docs/ON-THE-FLY-REMAP-PIPELINE.md.

Usage:
  # Synthetic field (pure stdlib, no WDI assets needed — used for Python -> C# cross-tests):
  python export_vtwr.py --synthetic shift --profile Male --facing south --grid 64 --out Male_south.vtwr

  # Real reliefmap export (requires local WDI textures beside repo, never committed to Mod/ without review):
  uv run --with numpy --with pillow --with scipy python export_vtwr.py --body Male --facing south --out Male_south.vtwr
"""
import argparse
import os
import struct
import sys

MAGIC = b"VTWR"
FORMAT_VERSION = 1
UV_QUANT_SCALE = 16384.0

FLAG_INSIDE_BODY = 1
FLAG_EASE_BAND = 2
FLAG_VALID = 4

FACING_MAP = {"north": 0, "east": 1, "south": 2}

# Measured smallest clean grid size achieving p95 < 0.5 px at 512 px (Docs/ON-THE-FLY-REMAP-PIPELINE.md)
RECOMMENDED_GRIDS = {
    ("Male", "east"): 144,
    ("Female", "south"): 192,
    ("Female", "east"): 144,
    ("Female", "north"): 192,
    ("Thin_Female", "north"): 160,
}


def clamp_i16(val: float) -> int:
    q = int(round(val))
    if q < -32768:
        return -32768
    if q > 32767:
        return 32767
    return q


def encode_vtwr(profile_key: str, facing_name: str, grid_size: int, du_q, dv_q, flags) -> bytes:
    if facing_name not in FACING_MAP:
        raise ValueError(f"Unsupported facing: {facing_name}")
    if grid_size < 2 or grid_size > 512:
        raise ValueError(f"grid_size out of range: {grid_size}")
    key_bytes = profile_key.encode("utf-8")
    if not (1 <= len(key_bytes) <= 255):
        raise ValueError("profile_key UTF-8 length must be 1..255")
    count = grid_size * grid_size
    if len(du_q) != count or len(dv_q) != count or len(flags) != count:
        raise ValueError("Grid arrays length mismatch")

    parts = [
        MAGIC,
        struct.pack("<HHB", FORMAT_VERSION, grid_size, len(key_bytes)),
        key_bytes,
        struct.pack("<B", FACING_MAP[facing_name]),
    ]
    pack_cell = struct.Struct("<hhB").pack
    for i in range(count):
        parts.append(pack_cell(int(du_q[i]), int(dv_q[i]), int(flags[i])))
    return b"".join(parts)


def build_synthetic_grid(mode: str, grid_size: int):
    """Build a pure mathematical UV displacement grid with zero external assets."""
    du_q = []
    dv_q = []
    flags = []
    for iy in range(grid_size):
        v = iy / (grid_size - 1)
        for ix in range(grid_size):
            u = ix / (grid_size - 1)
            if mode == "identity":
                du, dv = 0.0, 0.0
                fl = FLAG_INSIDE_BODY | FLAG_VALID
            elif mode == "shift":
                # Backward shift du = -0.125 moves opaque garment pixels +0.125 right
                du, dv = -0.125, 0.0
                fl = FLAG_INSIDE_BODY | FLAG_VALID
            elif mode == "waist_taper":
                # Gentle synthetic hourglass pinch around v=0.55 (0 external data)
                pinch = 0.08 * max(0.0, 1.0 - abs(v - 0.55) / 0.25)
                du = (u - 0.5) * pinch
                dv = 0.0
                inside = abs(u - 0.5) <= 0.35 and 0.15 <= v <= 0.85
                fl = (FLAG_INSIDE_BODY | FLAG_VALID) if inside else (FLAG_EASE_BAND | FLAG_VALID)
            else:
                raise ValueError(f"Unknown synthetic mode: {mode}")
            du_q.append(clamp_i16(du * UV_QUANT_SCALE))
            dv_q.append(clamp_i16(dv * UV_QUANT_SCALE))
            flags.append(fl)
    return du_q, dv_q, flags


def build_from_reliefmap(body: str, facing_name: str, grid_size: int, ease: int):
    """Sample reliefmap.build(body, facing, ease) onto a GxG center-aligned UV grid (zero pixels kept)."""
    import numpy as np
    from scipy import ndimage as ndi
    import reliefmap as rm

    res = rm.build(body, facing_name, ease=ease)
    Xs, Ys, Dw, mw = res["Xs"], res["Ys"], res["D"], res["mw"]
    n = Xs.shape[0]
    coords_1d = np.linspace(0.0, 1.0, grid_size) * n - 0.5
    gy_c, gx_c = np.meshgrid(coords_1d, coords_1d, indexing="ij")
    sx_g = ndi.map_coordinates(np.nan_to_num(Xs), [gy_c, gx_c], order=1, mode="nearest")
    sy_g = ndi.map_coordinates(np.nan_to_num(Ys), [gy_c, gx_c], order=1, mode="nearest")
    dw_g = ndi.map_coordinates(Dw.astype(float), [gy_c, gx_c], order=0, mode="nearest") > 0.5
    mw_g = ndi.map_coordinates(mw.astype(float), [gy_c, gx_c], order=0, mode="nearest") > 0.5

    du_q = []
    dv_q = []
    flags = []
    for iy in range(grid_size):
        v = iy / (grid_size - 1)
        for ix in range(grid_size):
            u = ix / (grid_size - 1)
            if not bool(dw_g[iy, ix]):
                du_q.append(0)
                dv_q.append(0)
                flags.append(0)
            else:
                su = (float(sx_g[iy, ix]) + 0.5) / float(n)
                sv = (float(sy_g[iy, ix]) + 0.5) / float(n)
                du_q.append(clamp_i16((su - u) * UV_QUANT_SCALE))
                dv_q.append(clamp_i16((sv - v) * UV_QUANT_SCALE))
                fl = FLAG_VALID | (FLAG_INSIDE_BODY if bool(mw_g[iy, ix]) else FLAG_EASE_BAND)
                flags.append(fl)
    return du_q, dv_q, flags


def main():
    p = argparse.ArgumentParser(description="Export MIT-safe VTW_REMAP_V1 (.vtwr) geometric UV displacement grid.")
    p.add_argument("--synthetic", choices=("identity", "shift", "waist_taper"), help="Generate pure math grid (no WDI assets)")
    p.add_argument("--body", help="WDI body name for reliefmap export (e.g. Male)")
    p.add_argument("--profile", default="Male", help="Target profileKey stored in header (default: Male or --body)")
    p.add_argument("--facing", choices=("north", "east", "south"), default="south")
    p.add_argument("--grid", type=int, default=0, help="Grid size GxG (0 = use measured per-view optimum, default 128)")
    p.add_argument("--ease", type=int, default=28, help="Reliefmap ease px at 512 (default: 28)")
    p.add_argument("--out", required=True, help="Output .vtwr path")
    args = p.parse_args()

    if args.synthetic:
        profile = args.profile
        grid_size = args.grid if args.grid > 0 else 128
        du_q, dv_q, flags = build_synthetic_grid(args.synthetic, grid_size)
    elif args.body:
        profile = args.body
        grid_size = args.grid if args.grid > 0 else RECOMMENDED_GRIDS.get((args.body, args.facing), 128)
        du_q, dv_q, flags = build_from_reliefmap(args.body, args.facing, grid_size, args.ease)
    else:
        p.error("Specify either --synthetic or --body")

    blob = encode_vtwr(profile, args.facing, grid_size, du_q, dv_q, flags)
    out_dir = os.path.dirname(os.path.abspath(args.out))
    if out_dir:
        os.makedirs(out_dir, exist_ok=True)
    with open(args.out, "wb") as fh:
        fh.write(blob)
    print(f"Wrote {args.out} ({len(blob)} bytes, grid={grid_size}x{grid_size}, profile={profile}, facing={args.facing})")


if __name__ == "__main__":
    main()
