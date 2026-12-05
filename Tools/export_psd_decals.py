#!/usr/bin/env python3
"""Export a PSD's base layer composited with each pixel layer above it as RGBA PNGs.

Designed for batch-generating decal textures directly into Unity's
Assets/Materials/Decal/Textures folder (where the Unity Editor script
automatically creates URP Decal materials and DecalProjector prefabs).

Requires only Pillow and NumPy (no psd-tools dependency).
"""

from __future__ import annotations

import argparse
import os
import re
import struct
import sys
import zlib
from dataclasses import dataclass
from pathlib import Path
from typing import BinaryIO

import numpy as np
from PIL import Image

DEFAULT_PSD = Path(r"c:\Users\TimPIERRE\Downloads\Illustration_sans_titre 1.psd")
DEFAULT_OUT = Path(__file__).resolve().parent.parent / "Assets" / "Materials" / "Decal" / "Textures"

BACKGROUND_NAMES = {"background", "arrière-plan", "arriere-plan"}
WINDOWS_RESERVED = {
    "CON", "PRN", "AUX", "NUL",
    *(f"COM{i}" for i in range(1, 10)),
    *(f"LPT{i}" for i in range(1, 10)),
}
# Additional layer info tags that use an 8-byte length field in PSB (version 2).
PSB_LONG_TAGS = {
    b"LMsk", b"Lr16", b"Lr32", b"Layr", b"Mt16", b"Mt32", b"Mtrn",
    b"Alph", b"FMsk", b"lnk2", b"FEid", b"FXid", b"PxSD", b"cinf",
    b"artd", b"pths", b"extn", b"cin2",
}


@dataclass
class PsdLayer:
    index: int
    name: str
    top: int
    left: int
    bottom: int
    right: int
    visible: bool
    opacity: int
    clipping: int
    blend_mode: str
    section_type: int  # 0=normal layer, 1/2=open/closed folder, 3=folder end
    channels: list[tuple[int, int]]  # (channel_id, byte_length)
    data_offset: int = 0

    @property
    def width(self) -> int:
        return max(0, self.right - self.left)

    @property
    def height(self) -> int:
        return max(0, self.bottom - self.top)

    @property
    def is_folder_marker(self) -> bool:
        return self.section_type in (1, 2, 3)

    @property
    def is_pixel_layer(self) -> bool:
        return not self.is_folder_marker and self.width > 0 and self.height > 0


@dataclass
class PsdDocument:
    path: Path
    version: int
    width: int
    height: int
    depth: int
    color_mode: int
    layers: list[PsdLayer]


def _read_u(f: BinaryIO, size: int) -> int:
    fmt = {1: ">B", 2: ">H", 4: ">I", 8: ">Q"}[size]
    raw = f.read(size)
    if len(raw) != size:
        raise EOFError("Unexpected end of PSD file.")
    return struct.unpack(fmt, raw)[0]


def _decode_packbits(data: bytes, expected_len: int) -> bytes:
    out = bytearray()
    i = 0
    n = len(data)
    while i < n and len(out) < expected_len:
        header = data[i]
        i += 1
        if header < 128:
            count = header + 1
            out.extend(data[i : i + count])
            i += count
        elif header > 128:
            if i >= n:
                break
            count = 257 - header
            out.extend(bytes((data[i],)) * count)
            i += 1
        # header == 128 is a PackBits no-op
    if len(out) < expected_len:
        out.extend(b"\x00" * (expected_len - len(out)))
    return bytes(out[:expected_len])


def read_psd_metadata(path: Path) -> PsdDocument:
    with path.open("rb") as f:
        header = f.read(26)
        if len(header) < 26:
            raise ValueError(f"File too small to be a PSD: {path}")
        sig, version, _res, _ch, height, width, depth, color_mode = struct.unpack(
            ">4sH6sHIIHH", header
        )
        if sig != b"8BPS" or version not in (1, 2):
            raise ValueError(f"Not a valid PSD/PSB file: {path}")
        if color_mode != 3 or depth != 8:
            raise ValueError(
                f"Only 8-bit RGB PSDs are supported (got color_mode={color_mode}, depth={depth})."
            )

        len_size = 8 if version == 2 else 4

        # Color Mode Data section
        f.seek(_read_u(f, 4), os.SEEK_CUR)
        # Image Resources section
        f.seek(_read_u(f, 4), os.SEEK_CUR)
        # Layer and Mask Information section
        lm_len = _read_u(f, len_size)
        if lm_len == 0:
            return PsdDocument(path, version, width, height, depth, color_mode, [])

        layer_info_len = _read_u(f, len_size)
        if layer_info_len == 0:
            return PsdDocument(path, version, width, height, depth, color_mode, [])

        raw_count = struct.unpack(">h", f.read(2))[0]
        layer_count = abs(raw_count)

        layers: list[PsdLayer] = []
        for idx in range(layer_count):
            top, left, bottom, right, num_ch = struct.unpack(">iiiiH", f.read(18))
            channels: list[tuple[int, int]] = []
            for _ in range(num_ch):
                cid = struct.unpack(">h", f.read(2))[0]
                clen = _read_u(f, len_size)
                channels.append((cid, clen))

            bsig, bkey, opacity, clipping, flags, _filler, extra_len = struct.unpack(
                ">4s4sBBBBI", f.read(16)
            )
            if bsig != b"8BIM":
                raise ValueError(f"Corrupt layer blend signature at layer {idx}: {bsig!r}")

            extra_end = f.tell() + extra_len
            # Layer mask data
            f.seek(_read_u(f, 4), os.SEEK_CUR)
            # Layer blending ranges
            f.seek(_read_u(f, 4), os.SEEK_CUR)
            # Pascal layer name (padded to multiple of 4 bytes)
            name_len = _read_u(f, 1)
            name = f.read(name_len).decode("latin-1", errors="replace")
            pad = (4 - ((1 + name_len) % 4)) % 4
            f.seek(pad, os.SEEK_CUR)

            section_type = 0
            while f.tell() + 12 <= extra_end:
                tsig, tkey = struct.unpack(">4s4s", f.read(8))
                if tsig not in (b"8BIM", b"8B64"):
                    break
                tlen_size = 8 if (version == 2 and tkey in PSB_LONG_TAGS) else 4
                tlen = _read_u(f, tlen_size)
                tpos = f.tell()
                if tkey == b"luni" and tlen >= 4:
                    char_count = _read_u(f, 4)
                    raw_uni = f.read(char_count * 2)
                    name = raw_uni.decode("utf-16-be", errors="replace").rstrip("\x00")
                elif tkey in (b"lsct", b"lsdk") and tlen >= 4:
                    section_type = _read_u(f, 4)
                # Padded to even byte boundary
                f.seek(tpos + tlen + (tlen % 2))

            f.seek(extra_end)
            visible = not bool(flags & 2)
            layers.append(
                PsdLayer(
                    index=idx,
                    name=name,
                    top=top,
                    left=left,
                    bottom=bottom,
                    right=right,
                    visible=visible,
                    opacity=opacity,
                    clipping=clipping,
                    blend_mode=bkey.decode("ascii", errors="replace"),
                    section_type=section_type,
                    channels=channels,
                )
            )

        # Record byte offset of each layer's channel payload
        cursor = f.tell()
        for layer in layers:
            layer.data_offset = cursor
            cursor += sum(clen for _, clen in layer.channels)

    return PsdDocument(path, version, width, height, depth, color_mode, layers)


def decode_layer_rgba(doc: PsdDocument, layer: PsdLayer) -> Image.Image:
    """Decode a single PSD layer onto a full-canvas RGBA straight-alpha PIL Image."""
    canvas = np.zeros((doc.height, doc.width, 4), dtype=np.uint8)
    if not layer.is_pixel_layer:
        return Image.fromarray(canvas, "RGBA")

    lh, lw = layer.height, layer.width
    expected_bytes = lw * lh
    row_len_size = 4 if doc.version == 2 else 2
    row_len_fmt = f">{lh}{'I' if doc.version == 2 else 'H'}"

    chan_arrays: dict[int, np.ndarray] = {}
    with doc.path.open("rb") as f:
        f.seek(layer.data_offset)
        for cid, clen in layer.channels:
            if cid not in (0, 1, 2, -1) or clen < 2:
                f.seek(clen, os.SEEK_CUR)
                continue
            raw = f.read(clen)
            comp = struct.unpack(">H", raw[:2])[0]
            if comp == 0:
                buf = raw[2 : 2 + expected_bytes]
                arr = np.frombuffer(buf, dtype=np.uint8).reshape(lh, lw)
            elif comp == 1:
                header_end = 2 + lh * row_len_size
                row_lens = struct.unpack(row_len_fmt, raw[2:header_end])
                pos = header_end
                rows = []
                for rl in row_lens:
                    rows.append(_decode_packbits(raw[pos : pos + rl], lw))
                    pos += rl
                arr = np.frombuffer(b"".join(rows), dtype=np.uint8).reshape(lh, lw)
            elif comp == 2:
                buf = zlib.decompress(raw[2:])
                arr = np.frombuffer(buf[:expected_bytes], dtype=np.uint8).reshape(lh, lw)
            elif comp == 3:
                buf = zlib.decompress(raw[2:])
                diff = np.frombuffer(buf[:expected_bytes], dtype=np.uint8).reshape(lh, lw)
                arr = np.cumsum(diff, axis=1, dtype=np.uint8)
            else:
                raise ValueError(
                    f"Unsupported PSD compression mode {comp} in layer {layer.index} ({layer.name!r})."
                )
            chan_arrays[cid] = arr

    r = chan_arrays.get(0, np.zeros((lh, lw), dtype=np.uint8))
    g = chan_arrays.get(1, np.zeros((lh, lw), dtype=np.uint8))
    b = chan_arrays.get(2, np.zeros((lh, lw), dtype=np.uint8))
    a = chan_arrays.get(-1, np.full((lh, lw), 255, dtype=np.uint8))

    if layer.opacity < 255:
        a = ((a.astype(np.uint16) * layer.opacity + 127) // 255).astype(np.uint8)

    rgba = np.stack([r, g, b, a], axis=-1)

    # Clip layer rectangle against canvas bounds
    dst_x0 = max(0, layer.left)
    dst_y0 = max(0, layer.top)
    dst_x1 = min(doc.width, layer.right)
    dst_y1 = min(doc.height, layer.bottom)
    if dst_x1 > dst_x0 and dst_y1 > dst_y0:
        src_x0 = dst_x0 - layer.left
        src_y0 = dst_y0 - layer.top
        src_x1 = src_x0 + (dst_x1 - dst_x0)
        src_y1 = src_y0 + (dst_y1 - dst_y0)
        canvas[dst_y0:dst_y1, dst_x0:dst_x1] = rgba[src_y0:src_y1, src_x0:src_x1]

    return Image.fromarray(canvas, "RGBA")


def is_hidden_background(doc: PsdDocument, layer: PsdLayer) -> bool:
    if layer.index != 0 or layer.visible:
        return False
    if layer.name.strip().lower() in BACKGROUND_NAMES:
        return True
    if layer.width == doc.width and layer.height == doc.height:
        img = decode_layer_rgba(doc, layer)
        alpha = np.asarray(img)[:, :, 3]
        return bool(alpha.min() == 255)
    return False


def resolve_base_layer(doc: PsdDocument, selector: str | None) -> PsdLayer:
    pixel_layers = [l for l in doc.layers if l.is_pixel_layer]
    if not pixel_layers:
        raise ValueError("PSD contains no pixel layers.")

    if selector is not None:
        if selector.isdigit():
            idx = int(selector)
            for layer in doc.layers:
                if layer.index == idx:
                    if not layer.is_pixel_layer:
                        raise ValueError(f"Layer [{idx}] ({layer.name!r}) is not a pixel layer.")
                    return layer
            raise ValueError(f"Layer index {idx} out of range.")
        for layer in pixel_layers:
            if layer.name == selector:
                return layer
        for layer in pixel_layers:
            if layer.name.lower() == selector.lower():
                return layer
        raise ValueError(f"Base layer named {selector!r} not found.")

    # Auto-detect: skip hidden solid background layer at index 0
    for layer in pixel_layers:
        if is_hidden_background(doc, layer):
            continue
        return layer
    return pixel_layers[0]


def sanitize_filename(name: str, fallback: str) -> str:
    # Remove illegal Windows/Unity filename characters and control chars
    cleaned = re.sub(r'[<>:"/\\|?*\x00-\x1f]', "", name)
    # Collapse runs of whitespace and standalone hyphens into single underscores
    cleaned = re.sub(r"\s*-\s*", "_", cleaned)
    cleaned = re.sub(r"\s+", "_", cleaned)
    # Trim leading/trailing dots, spaces, underscores
    cleaned = cleaned.strip(". _")
    # Collapse repeated underscores
    cleaned = re.sub(r"_+", "_", cleaned)
    if not cleaned or cleaned.upper() in WINDOWS_RESERVED:
        return fallback
    return cleaned


def composite_straight_alpha(base: Image.Image, overlay: Image.Image, clip_to_base: bool) -> Image.Image:
    if clip_to_base:
        base_a = np.asarray(base, dtype=np.uint16)[:, :, 3]
        ov_arr = np.asarray(overlay, dtype=np.uint8).copy()
        ov_arr[:, :, 3] = ((ov_arr[:, :, 3].astype(np.uint16) * base_a + 127) // 255).astype(np.uint8)
        overlay = Image.fromarray(ov_arr, "RGBA")
    return Image.alpha_composite(base, overlay)


def export_decals(
    psd_path: Path,
    out_dir: Path,
    base_selector: str | None = None,
    prefix: str = "T_Decal_",
    include_base_only: bool = False,
    trim: bool = False,
    trim_pad: int = 8,
    dry_run: bool = False,
) -> list[Path]:
    doc = read_psd_metadata(psd_path)
    base_layer = resolve_base_layer(doc, base_selector)
    upper_layers = [l for l in doc.layers if l.index > base_layer.index and l.is_pixel_layer]

    print(f"PSD: {psd_path.name} ({doc.width}x{doc.height}, {len(doc.layers)} layers)")
    print(f"Base layer: [{base_layer.index}] {base_layer.name!r}")
    print(f"Layers above base to composite: {len(upper_layers)}")

    base_img = decode_layer_rgba(doc, base_layer)

    used_names: dict[str, int] = {}
    planned: list[tuple[str, Image.Image, str]] = []

    def unique_stem(raw_name: str, fallback: str) -> str:
        stem = sanitize_filename(raw_name, fallback)
        key = stem.lower()
        count = used_names.get(key, 0) + 1
        used_names[key] = count
        return stem if count == 1 else f"{stem}_{count}"

    if include_base_only:
        stem = unique_stem(base_layer.name, f"Layer_{base_layer.index:02d}")
        planned.append((f"{prefix}{stem}.png", base_img, f"[{base_layer.index}] {base_layer.name} (base only)"))

    for layer in upper_layers:
        stem = unique_stem(layer.name, f"Layer_{layer.index:02d}")
        overlay_img = decode_layer_rgba(doc, layer)
        if layer.blend_mode != "norm":
            print(
                f"  [warn] Layer [{layer.index}] {layer.name!r} uses blend mode '{layer.blend_mode}'; compositing as normal.",
                file=sys.stderr,
            )
        composited = composite_straight_alpha(base_img, overlay_img, clip_to_base=bool(layer.clipping))
        planned.append((f"{prefix}{stem}.png", composited, f"[{base_layer.index}] + [{layer.index}] {layer.name}"))

    crop_box: tuple[int, int, int, int] | None = None
    if trim and planned:
        x0, y0, x1, y1 = doc.width, doc.height, 0, 0
        for _, img, _ in planned:
            bb = img.getbbox()
            if bb:
                x0 = min(x0, bb[0])
                y0 = min(y0, bb[1])
                x1 = max(x1, bb[2])
                y1 = max(y1, bb[3])
        if x1 > x0 and y1 > y0:
            crop_box = (
                max(0, x0 - trim_pad),
                max(0, y0 - trim_pad),
                min(doc.width, x1 + trim_pad),
                min(doc.height, y1 + trim_pad),
            )
            print(f"Shared trim box: {crop_box} ({crop_box[2]-crop_box[0]}x{crop_box[3]-crop_box[1]})")

    if not dry_run:
        out_dir.mkdir(parents=True, exist_ok=True)

    written: list[Path] = []
    for filename, img, desc in planned:
        dest = out_dir / filename
        if crop_box is not None:
            img = img.crop(crop_box)
        if dry_run:
            print(f"  [dry-run] {dest.name} <- {desc} ({img.width}x{img.height})")
        else:
            img.save(dest, format="PNG", optimize=True)
            print(f"  [ok] {dest.name} <- {desc} ({img.width}x{img.height})")
        written.append(dest)

    return written


def main() -> int:
    parser = argparse.ArgumentParser(
        description="Export a PSD base layer combined with each layer above it as transparent PNG decals."
    )
    parser.add_argument("--psd", type=Path, default=DEFAULT_PSD, help="Path to source .psd/.psb file.")
    parser.add_argument("--out", type=Path, default=DEFAULT_OUT, help="Output folder for exported PNGs.")
    parser.add_argument(
        "--base-layer",
        default=None,
        help="Base layer index or name (default: auto-detect first non-background pixel layer).",
    )
    parser.add_argument("--prefix", default="T_Decal_", help="Filename prefix (default: T_Decal_).")
    parser.add_argument(
        "--include-base-only",
        action="store_true",
        help="Also export the base layer alone without any overlay.",
    )
    parser.add_argument(
        "--trim",
        action="store_true",
        help="Crop all exports to a shared tight bounding box around non-transparent pixels.",
    )
    parser.add_argument("--trim-pad", type=int, default=8, help="Padding in pixels when --trim is set.")
    parser.add_argument("--list", action="store_true", help="List PSD layers and exit.")
    parser.add_argument("--dry-run", action="store_true", help="Preview outputs without writing files.")
    args = parser.parse_args()

    if not args.psd.is_file():
        print(f"Error: PSD file not found: {args.psd}", file=sys.stderr)
        return 1

    if args.list:
        doc = read_psd_metadata(args.psd)
        auto_base = resolve_base_layer(doc, args.base_layer)
        print(f"PSD: {doc.path} ({doc.width}x{doc.height}, v{doc.version})")
        for layer in doc.layers:
            role = " [BASE]" if layer.index == auto_base.index else ""
            if layer.is_folder_marker:
                role = " [FOLDER]"
            elif is_hidden_background(doc, layer):
                role = " [SKIP-BG]"
            vis = "vis" if layer.visible else "hid"
            print(
                f"  [{layer.index:2d}] {layer.name!r:20s} {vis} op={layer.opacity:3d} "
                f"blend={layer.blend_mode} {layer.width}x{layer.height}{role}"
            )
        return 0

    export_decals(
        psd_path=args.psd,
        out_dir=args.out,
        base_selector=args.base_layer,
        prefix=args.prefix,
        include_base_only=args.include_base_only,
        trim=args.trim,
        trim_pad=args.trim_pad,
        dry_run=args.dry_run,
    )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
