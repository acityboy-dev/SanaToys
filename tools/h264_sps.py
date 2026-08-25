#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
h264_sps.py -- OFFLINE: read the resolution of the H.264 video the host pushes.

Why this exists
    The panel has a rotation command (0x0D). The question it answers is whether the
    DEVICE rotates content the host pushes, or only its own firmware UI.

    An earlier attempt to settle this looked at the dimensions of PushJpg/PushPng
    payloads across rotation changes and found them constant at 480x1920. That was
    not actually evidence: in those capture phases the JPEGs were the blank black
    frame sent right after a rotation, and the PNGs were a fully transparent
    overlay. The moving picture went out as H.264 via StartPlay (0x79), and its
    resolution was never examined.

    If the H.264 resolution changes with the rotation setting, the HOST is
    pre-rotating and the device leaves pushed pixels alone. If it stays the same
    while the panel visibly rotates, the DEVICE is rotating pushed content.

Passive analysis of an existing capture. Never touches hardware.

    python h264_sps.py ../captures/us88_settings/us88_settings_USBPcap3.pcap
"""
from __future__ import annotations

import argparse
import json
import struct
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import analyze_capture as ac
import des

DES_KEY = b"slv3tuzx"


class BitReader:
    """MSB-first bit reader with the exp-Golomb codes H.264 headers use."""

    def __init__(self, data: bytes):
        self.data = data
        self.pos = 0

    def u(self, n: int) -> int:
        v = 0
        for _ in range(n):
            byte = self.data[self.pos >> 3]
            bit = (byte >> (7 - (self.pos & 7))) & 1
            v = (v << 1) | bit
            self.pos += 1
        return v

    def ue(self) -> int:
        """Unsigned exp-Golomb."""
        zeros = 0
        while self.u(1) == 0:
            zeros += 1
            if zeros > 32:
                raise ValueError("exp-Golomb run too long")
        return (1 << zeros) - 1 + (self.u(zeros) if zeros else 0)

    def se(self) -> int:
        """Signed exp-Golomb."""
        k = self.ue()
        return (k + 1) // 2 if k % 2 else -(k // 2)


def strip_emulation_prevention(rbsp: bytes) -> bytes:
    """Remove the 0x03 inserted after any 0x0000 pair inside a NAL payload."""
    out = bytearray()
    i = 0
    while i < len(rbsp):
        if i + 2 < len(rbsp) and rbsp[i] == 0 and rbsp[i + 1] == 0 and rbsp[i + 2] == 3:
            out += b"\x00\x00"
            i += 3
        else:
            out.append(rbsp[i])
            i += 1
    return bytes(out)


# Profiles that carry the extra chroma/scaling fields before the geometry fields.
_HIGH_PROFILES = {100, 110, 122, 244, 44, 83, 86, 118, 128, 138, 139, 134, 135}


def parse_sps(nal: bytes) -> tuple[int, int] | None:
    """Return (width, height) from an SPS NAL payload (without the 1-byte header)."""
    try:
        r = BitReader(strip_emulation_prevention(nal))
        profile_idc = r.u(8)
        r.u(8)                      # constraint flags + reserved
        r.u(8)                      # level_idc
        r.ue()                      # seq_parameter_set_id

        chroma_format_idc = 1       # 4:2:0 unless stated
        if profile_idc in _HIGH_PROFILES:
            chroma_format_idc = r.ue()
            if chroma_format_idc == 3:
                r.u(1)              # separate_colour_plane_flag
            r.ue()                  # bit_depth_luma_minus8
            r.ue()                  # bit_depth_chroma_minus8
            r.u(1)                  # qpprime_y_zero_transform_bypass_flag
            if r.u(1):              # seq_scaling_matrix_present_flag
                count = 8 if chroma_format_idc != 3 else 12
                for i in range(count):
                    if r.u(1):      # seq_scaling_list_present_flag[i]
                        size = 16 if i < 6 else 64
                        last = next_scale = 8
                        for _ in range(size):
                            if next_scale != 0:
                                delta = r.se()
                                next_scale = (last + delta + 256) % 256
                            if next_scale != 0:
                                last = next_scale

        r.ue()                      # log2_max_frame_num_minus4
        poc_type = r.ue()
        if poc_type == 0:
            r.ue()                  # log2_max_pic_order_cnt_lsb_minus4
        elif poc_type == 1:
            r.u(1)                  # delta_pic_order_always_zero_flag
            r.se()                  # offset_for_non_ref_pic
            r.se()                  # offset_for_top_to_bottom_field
            for _ in range(r.ue()):
                r.se()
        r.ue()                      # max_num_ref_frames
        r.u(1)                      # gaps_in_frame_num_value_allowed_flag

        width_mbs = r.ue() + 1
        height_map_units = r.ue() + 1
        frame_mbs_only = r.u(1)
        if not frame_mbs_only:
            r.u(1)                  # mb_adaptive_frame_field_flag
        r.u(1)                      # direct_8x8_inference_flag

        crop_l = crop_r = crop_t = crop_b = 0
        if r.u(1):                  # frame_cropping_flag
            crop_l, crop_r, crop_t, crop_b = r.ue(), r.ue(), r.ue(), r.ue()

        # Crop units depend on chroma subsampling and frame/field coding.
        sub_w = 2 if chroma_format_idc in (1, 2) else 1
        sub_h = 2 if chroma_format_idc == 1 else 1
        unit_x = 1 if chroma_format_idc == 0 else sub_w
        unit_y = (2 - frame_mbs_only) * (1 if chroma_format_idc == 0 else sub_h)

        width = width_mbs * 16 - (crop_l + crop_r) * unit_x
        height = (2 - frame_mbs_only) * height_map_units * 16 - (crop_t + crop_b) * unit_y
        return width, height
    except Exception:
        return None


def find_sps(payload: bytes) -> list[tuple[int, int]]:
    """Scan an Annex-B byte stream for SPS NALs and parse each one."""
    results = []
    i = 0
    n = len(payload)
    while i < n - 4:
        # Annex-B start code, 3 or 4 bytes.
        if payload[i] == 0 and payload[i + 1] == 0:
            if payload[i + 2] == 1:
                start = i + 3
            elif payload[i + 2] == 0 and i + 3 < n and payload[i + 3] == 1:
                start = i + 4
            else:
                i += 1
                continue
            if start >= n:
                break
            nal_type = payload[start] & 0x1F
            if nal_type == 7:       # SPS
                end = payload.find(b"\x00\x00\x01", start)
                nal = payload[start + 1:end if end > 0 else n]
                dims = parse_sps(nal)
                if dims:
                    results.append(dims)
            i = start
        else:
            i += 1
    return results


def main(argv: list[str]) -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("path")
    ap.add_argument("--vid", default="1CBE")
    ap.add_argument("--pid", default="A088")
    ap.add_argument("--metadata", default=None,
                    help="capture_metadata.json for phase labels (default: alongside pcap)")
    args = ap.parse_args(argv)

    pcap = Path(args.path)
    pkts = ac.read_pcap(pcap)
    if not pkts:
        print("no packets")
        return 1
    base = pkts[0].ts

    want = (int(args.vid, 16), int(args.pid, 16))
    addr = None
    for d in ac.extract_descriptors(pkts):
        for rec in d["descriptors"]:
            if rec.get("type") == "DEVICE" and \
               int(rec["idVendor"], 16) == want[0] and int(rec["idProduct"], 16) == want[1]:
                addr = d["device_address"]
    if addr is None:
        print("target device not found")
        return 1

    meta_path = Path(args.metadata) if args.metadata else pcap.parent / "capture_metadata.json"
    markers = []
    if meta_path.is_file():
        meta = json.loads(meta_path.read_text(encoding="utf-8"))
        markers = sorted(((m["wall_clock"] - base, m["label"]) for m in meta.get("markers", [])))

    def phase_at(t: float) -> str:
        label = "-"
        for mt, ml in markers:
            if mt <= t:
                label = ml
            else:
                break
        return label

    print(f"target address {addr}   markers: {len(markers)}")
    print("\n=== H.264 SPS resolutions in StartPlay (0x79) payloads ===")
    found = 0
    seen: dict[tuple[int, int], list[str]] = {}
    for p in pkts:
        if p.device != addr or p.transfer != 3 or p.ep_in or len(p.data) < 512:
            continue
        plain = des.pkcs7_strip(des.cbc_decrypt(p.data[:504], DES_KEY, DES_KEY))
        if plain[0] != 0x79:
            continue
        payload = p.data[512:]
        for dims in find_sps(payload):
            t = p.ts - base
            ph = phase_at(t)
            print(f"  {t:8.2f}s  {dims[0]} x {dims[1]}   [{ph}]")
            seen.setdefault(dims, []).append(ph)
            found += 1

    print(f"\n{found} SPS found, {len(seen)} distinct resolution(s)")
    for dims, phases in seen.items():
        uniq = sorted(set(phases))
        print(f"  {dims[0]} x {dims[1]}   phases: {', '.join(uniq)}")

    if len(seen) == 1:
        print("\n해석: 회전 설정이 바뀌어도 호스트가 보내는 영상 해상도가 하나뿐이다.")
        print("      실제 패널이 회전해 보였다면, 회전은 장치가 수행한다.")
    elif len(seen) > 1:
        print("\n해석: 회전에 따라 호스트가 보내는 해상도가 바뀐다.")
        print("      즉 호스트가 미리 회전하며, 장치는 밀어넣은 픽셀을 건드리지 않는다.")
    return 0


if __name__ == "__main__":
    raise SystemExit(main(sys.argv[1:]))
