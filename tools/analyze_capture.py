#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
analyze_capture.py  --  OFFLINE analysis of USBPcap captures.

    python analyze_capture.py ..\\captures\\us88 --vid 0416 --pid 8050
    python analyze_capture.py ..\\captures\\us88\\us88_USBPcap1.pcap --dump-frames

This program reads .pcap files. It NEVER touches a USB device. It is safe to run
with nothing connected, which is exactly how it is meant to be used: capture
first, unplug the device, then analyse.

What it extracts
    1. Which devices / endpoints / transfer types appear, with byte totals.
    2. USB descriptors (device, config, interface, endpoint, strings) so the
       real interface + endpoint layout is CONFIRMED rather than guessed.
    3. Every control transfer, with the decoded 8-byte setup packet.
    4. Bulk/interrupt OUT streams grouped into "bursts" (candidate frames) using
       inter-transfer timing gaps.
    5. Header analysis across bursts: which leading bytes are constant, which
       vary (candidate sequence numbers), and whether any little-endian field
       equals the burst payload length (candidate frame-size field).
    6. Image format sniffing (JPEG / PNG / plausible raw RGB565 or RGB888).

USBPcap pcap format notes (from usbpcap.h)
    LINKTYPE_USBPCAP = 249. Each packet payload begins with
    USBPCAP_BUFFER_PACKET_HEADER:
        uint16 headerLen      total length of this pseudo-header
        uint64 irpId          matches request with completion
        uint32 status
        uint16 function
        uint8  info           bit0 (PDO_TO_FDO) set => direction is device->host
        uint16 bus
        uint16 device         USB device address
        uint8  endpoint       bit7 set => IN endpoint
        uint8  transfer       0=ISOCH 1=INTERRUPT 2=CONTROL 3=BULK
                              0xFE=IRP_INFO 0xFF=UNKNOWN
        uint32 dataLength
      = 27 bytes, then transfer-specific fields. CONTROL adds one `stage` byte
      (0=SETUP 1=DATA 2=STATUS 3=COMPLETE) giving headerLen 28. Actual payload
      starts at `headerLen`, so we always slice by headerLen rather than by a
      hardcoded size.
"""

from __future__ import annotations

import argparse
import json
import struct
import sys
from collections import defaultdict
from dataclasses import dataclass, field
from pathlib import Path

# --------------------------------------------------------------------------- #
# pcap reading
# --------------------------------------------------------------------------- #

PCAP_MAGIC_US = 0xA1B2C3D4      # timestamps in microseconds
PCAP_MAGIC_NS = 0xA1B23C4D      # timestamps in nanoseconds
PCAPNG_MAGIC = 0x0A0D0D0A
LINKTYPE_USBPCAP = 249

TRANSFER_NAMES = {0: "ISOCH", 1: "INTERRUPT", 2: "CONTROL", 3: "BULK",
                  0xFE: "IRP_INFO", 0xFF: "UNKNOWN"}
CONTROL_STAGES = {0: "SETUP", 1: "DATA", 2: "STATUS", 3: "COMPLETE"}
USBPCAP_INFO_PDO_TO_FDO = 0x01  # set => packet travelled device -> host


@dataclass
class Pkt:
    ts: float
    bus: int
    device: int
    endpoint: int          # raw, bit7 = IN
    transfer: int
    from_device: bool
    status: int
    function: int
    irp_id: int
    stage: int | None      # control transfers only
    data: bytes
    data_length: int       # as reported by USBPcap (may exceed captured data)

    @property
    def ep_num(self) -> int:
        return self.endpoint & 0x0F

    @property
    def ep_in(self) -> bool:
        return bool(self.endpoint & 0x80)

    @property
    def ep_label(self) -> str:
        return f"0x{self.endpoint:02X}({'IN' if self.ep_in else 'OUT'})"

    @property
    def tname(self) -> str:
        return TRANSFER_NAMES.get(self.transfer, f"?{self.transfer}")


def read_pcap(path: Path) -> list[Pkt]:
    raw = path.read_bytes()
    if len(raw) < 24:
        raise ValueError(f"{path.name}: too short to be a pcap")
    magic = struct.unpack("<I", raw[:4])[0]
    if magic == PCAPNG_MAGIC or struct.unpack(">I", raw[:4])[0] == PCAPNG_MAGIC:
        raise ValueError(
            f"{path.name}: this is pcapng, not classic pcap. Convert first:\n"
            f'  "C:\\Program Files\\Wireshark\\editcap.exe" -F pcap "{path}" "{path.with_suffix(".pcap")}"'
        )
    if magic == PCAP_MAGIC_US:
        endian, ts_div = "<", 1_000_000.0
    elif magic == PCAP_MAGIC_NS:
        endian, ts_div = "<", 1_000_000_000.0
    elif struct.unpack(">I", raw[:4])[0] == PCAP_MAGIC_US:
        endian, ts_div = ">", 1_000_000.0
    elif struct.unpack(">I", raw[:4])[0] == PCAP_MAGIC_NS:
        endian, ts_div = ">", 1_000_000_000.0
    else:
        raise ValueError(f"{path.name}: unrecognised pcap magic 0x{magic:08X}")

    network = struct.unpack(endian + "I", raw[20:24])[0]
    if network != LINKTYPE_USBPCAP:
        raise ValueError(
            f"{path.name}: linktype {network}, expected {LINKTYPE_USBPCAP} (USBPcap). "
            "This file is not a USB capture."
        )

    pkts: list[Pkt] = []
    off = 24
    n = len(raw)
    truncated = 0
    while off + 16 <= n:
        ts_sec, ts_frac, incl, orig = struct.unpack(endian + "IIII", raw[off:off + 16])
        off += 16
        if incl == 0 or off + incl > n:
            truncated += 1
            break
        body = raw[off:off + incl]
        off += incl
        if len(body) < 27:
            continue
        (hlen, irp_id, status, function, info, bus, device, endpoint,
         transfer, dlen) = struct.unpack("<HQIHBHHBBI", body[:27])
        stage = None
        if transfer == 2 and hlen >= 28 and len(body) >= 28:
            stage = body[27]
        payload = body[hlen:] if hlen <= len(body) else b""
        pkts.append(Pkt(
            ts=ts_sec + ts_frac / ts_div,
            bus=bus, device=device, endpoint=endpoint, transfer=transfer,
            from_device=bool(info & USBPCAP_INFO_PDO_TO_FDO),
            status=status, function=function, irp_id=irp_id, stage=stage,
            data=payload, data_length=dlen,
        ))
    if truncated:
        print(f"  note: {path.name} ends with a truncated record "
              f"(capture was cut off); {len(pkts)} packets recovered")
    return pkts


# --------------------------------------------------------------------------- #
# Descriptor parsing  -- turns guesses into CONFIRMED facts
# --------------------------------------------------------------------------- #

DESC_TYPES = {1: "DEVICE", 2: "CONFIGURATION", 3: "STRING", 4: "INTERFACE",
              5: "ENDPOINT", 6: "DEVICE_QUALIFIER", 7: "OTHER_SPEED_CONFIG",
              0x0B: "INTERFACE_ASSOCIATION", 0x21: "HID", 0x22: "HID_REPORT"}
EP_XFER = {0: "CONTROL", 1: "ISOCHRONOUS", 2: "BULK", 3: "INTERRUPT"}


def parse_descriptor_blob(blob: bytes) -> list[dict]:
    """Walk a chain of USB descriptors (bLength, bDescriptorType, ...)."""
    out: list[dict] = []
    i = 0
    while i + 2 <= len(blob):
        blen = blob[i]
        btype = blob[i + 1]
        if blen < 2 or i + blen > len(blob):
            break
        d = blob[i:i + blen]
        rec: dict = {"bLength": blen, "bDescriptorType": btype,
                     "type": DESC_TYPES.get(btype, f"0x{btype:02X}"),
                     "raw": d.hex()}
        if btype == 1 and blen >= 18:
            (_, _, bcd, dclass, dsub, dprot, mps0, vid, pid, bcddev,
             imfg, iprod, iser, nconf) = struct.unpack("<BBHBBBBHHHBBBB", d[:18])
            rec.update(bcdUSB=f"{bcd >> 8:x}.{bcd & 0xFF:02x}",
                       bDeviceClass=dclass, bDeviceSubClass=dsub,
                       bDeviceProtocol=dprot, bMaxPacketSize0=mps0,
                       idVendor=f"0x{vid:04X}", idProduct=f"0x{pid:04X}",
                       bcdDevice=f"0x{bcddev:04X}", bNumConfigurations=nconf)
        elif btype == 2 and blen >= 9:
            (_, _, wtotal, nif, cval, iconf, attrs, maxpower) = struct.unpack("<BBHBBBBB", d[:9])
            rec.update(wTotalLength=wtotal, bNumInterfaces=nif,
                       bConfigurationValue=cval, bmAttributes=f"0x{attrs:02X}",
                       bMaxPower_mA=maxpower * 2)
        elif btype == 4 and blen >= 9:
            (_, _, inum, alt, neps, icls, isub, iprot, iiface) = struct.unpack("<BBBBBBBBB", d[:9])
            rec.update(bInterfaceNumber=inum, bAlternateSetting=alt,
                       bNumEndpoints=neps, bInterfaceClass=f"0x{icls:02X}",
                       bInterfaceSubClass=f"0x{isub:02X}",
                       bInterfaceProtocol=f"0x{iprot:02X}")
        elif btype == 5 and blen >= 7:
            (_, _, addr, attrs, mps, interval) = struct.unpack("<BBBBHB", d[:7])
            rec.update(bEndpointAddress=f"0x{addr:02X}",
                       direction="IN" if addr & 0x80 else "OUT",
                       ep_number=addr & 0x0F,
                       transfer_type=EP_XFER.get(attrs & 0x03, "?"),
                       wMaxPacketSize=mps, bInterval=interval)
        elif btype == 3 and blen > 2:
            try:
                rec["string"] = d[2:].decode("utf-16-le", "replace").rstrip("\x00")
            except Exception:
                pass
        out.append(rec)
        i += blen
    return out


def extract_descriptors(pkts: list[Pkt]) -> list[dict]:
    """
    Find GET_DESCRIPTOR responses. On control transfers USBPcap reports the
    setup packet at stage SETUP and the returned bytes on the device->host
    packet with the same irpId.
    """
    setups: dict[int, bytes] = {}
    found: list[dict] = []
    for p in pkts:
        if p.transfer != 2:
            continue
        if p.stage == 0 and len(p.data) >= 8:
            setups[p.irp_id] = p.data[:8]
            continue
        if not p.from_device or not p.data:
            continue
        setup = setups.get(p.irp_id)
        if not setup:
            continue
        bmreq, breq, wval, widx, wlen = struct.unpack("<BBHHH", setup)
        if breq != 0x06:  # GET_DESCRIPTOR
            continue
        descs = parse_descriptor_blob(p.data)
        if descs:
            found.append({
                "ts": p.ts, "device_address": p.device,
                "wValue": f"0x{wval:04X}",
                "descriptor_type_requested": DESC_TYPES.get(wval >> 8, f"0x{wval >> 8:02X}"),
                "descriptors": descs,
            })
    return found


# --------------------------------------------------------------------------- #
# Control transfer listing
# --------------------------------------------------------------------------- #

STD_REQ = {0x00: "GET_STATUS", 0x01: "CLEAR_FEATURE", 0x03: "SET_FEATURE",
           0x05: "SET_ADDRESS", 0x06: "GET_DESCRIPTOR", 0x07: "SET_DESCRIPTOR",
           0x08: "GET_CONFIGURATION", 0x09: "SET_CONFIGURATION",
           0x0A: "GET_INTERFACE", 0x0B: "SET_INTERFACE", 0x0C: "SYNCH_FRAME"}
REQ_TYPE = {0: "STANDARD", 1: "CLASS", 2: "VENDOR", 3: "RESERVED"}
RECIPIENT = {0: "DEVICE", 1: "INTERFACE", 2: "ENDPOINT", 3: "OTHER"}


def decode_setup(setup: bytes) -> dict:
    bmreq, breq, wval, widx, wlen = struct.unpack("<BBHHH", setup[:8])
    rtype = (bmreq >> 5) & 0x03
    return {
        "bmRequestType": f"0x{bmreq:02X}",
        "direction": "IN(device->host)" if bmreq & 0x80 else "OUT(host->device)",
        "type": REQ_TYPE[rtype],
        "recipient": RECIPIENT[bmreq & 0x03],
        "bRequest": f"0x{breq:02X}",
        "request_name": STD_REQ.get(breq, "VENDOR_SPECIFIC") if rtype == 0 else "VENDOR/CLASS",
        "wValue": f"0x{wval:04X}", "wIndex": f"0x{widx:04X}", "wLength": wlen,
    }


def control_transfers(pkts: list[Pkt], device: int | None) -> list[dict]:
    setups: dict[int, tuple[float, bytes, int]] = {}
    out: list[dict] = []
    for p in pkts:
        if p.transfer != 2:
            continue
        if device is not None and p.device != device:
            continue
        if p.stage == 0 and len(p.data) >= 8:
            setups[p.irp_id] = (p.ts, p.data[:8], p.device)
            continue
        if p.irp_id in setups and (p.data or p.stage in (2, 3)):
            ts, setup, dev = setups[p.irp_id]
            rec = decode_setup(setup)
            rec.update(ts=ts, device_address=dev, status=f"0x{p.status:08X}",
                       response_len=len(p.data),
                       response_hex=p.data[:64].hex() if p.data else "")
            out.append(rec)
            if p.stage == 3 or p.stage is None:
                setups.pop(p.irp_id, None)
    return out


# --------------------------------------------------------------------------- #
# Burst (candidate frame) analysis on data endpoints
# --------------------------------------------------------------------------- #

@dataclass
class Burst:
    start_ts: float
    end_ts: float
    transfers: int = 0
    total_bytes: int = 0
    chunk_sizes: list[int] = field(default_factory=list)
    head: bytes = b""       # first bytes of the burst -- candidate frame header
    payload_head: bytes = b""

    @property
    def duration(self) -> float:
        return self.end_ts - self.start_ts


def group_bursts(stream: list[Pkt], gap_factor: float, min_gap_ms: float) -> tuple[list[Burst], float]:
    """
    Split a directional endpoint stream into bursts.

    Rationale: an image push shows up as many back-to-back transfers followed by
    an idle period until the next frame. The idle period is orders of magnitude
    larger than the intra-frame spacing, so a threshold derived from the median
    inter-transfer gap separates frames reliably without assuming a frame size.
    """
    if not stream:
        return [], 0.0
    gaps = [stream[i].ts - stream[i - 1].ts for i in range(1, len(stream))]
    if not gaps:
        thr = min_gap_ms / 1000.0
    else:
        srt = sorted(gaps)
        median = srt[len(srt) // 2]
        thr = max(median * gap_factor, min_gap_ms / 1000.0)

    bursts: list[Burst] = []
    cur: Burst | None = None
    prev_ts = None
    for p in stream:
        if cur is None or (prev_ts is not None and p.ts - prev_ts > thr):
            cur = Burst(start_ts=p.ts, end_ts=p.ts)
            bursts.append(cur)
            cur.head = p.data[:64]
        cur.end_ts = p.ts
        cur.transfers += 1
        cur.total_bytes += len(p.data)
        cur.chunk_sizes.append(len(p.data))
        prev_ts = p.ts
    return bursts, thr


def analyse_header(bursts: list[Burst], nbytes: int = 32) -> dict:
    """
    Compare the leading bytes of every burst.

    Constant positions are structural (magic / command / format). Positions that
    change every burst are candidates for a sequence number or timestamp. This
    is how a frame header is identified without guessing.
    """
    heads = [b.head for b in bursts if len(b.head) >= nbytes]
    if len(heads) < 2:
        return {"note": "not enough bursts with a full head to compare"}
    n = min(nbytes, min(len(h) for h in heads))
    constant: dict[int, str] = {}
    varying: dict[int, list[str]] = {}
    for i in range(n):
        vals = {h[i] for h in heads}
        if len(vals) == 1:
            constant[i] = f"0x{heads[0][i]:02X}"
        else:
            sample = [f"0x{h[i]:02X}" for h in heads[:8]]
            varying[i] = sample
    return {
        "bursts_compared": len(heads),
        "bytes_compared": n,
        "constant_offsets": constant,
        "varying_offsets": varying,
        "first_head_hex": heads[0][:n].hex(),
        "second_head_hex": heads[1][:n].hex(),
    }


MAX_PLAUSIBLE_HEADER = 64  # a frame header larger than this is unlikely


def find_length_fields(bursts: list[Burst], max_off: int = 24) -> list[dict]:
    """
    Look for a little-/big-endian integer near the start of each burst that
    equals the burst's byte count minus a constant. A field that matches with
    the *same* constant across every burst is almost certainly the frame-size
    field, and that constant is the header size.

    Misaligned reads across a magic/length boundary also produce a consistent
    constant, so candidates are ranked: a delta that looks like a real header
    size (0..64 bytes) is meaningful; anything else is coincidental alignment
    and is reported separately so it cannot be mistaken for a finding.
    """
    cands: list[dict] = []
    usable = [b for b in bursts if len(b.head) >= max_off + 4]
    if len(usable) < 3:
        return cands
    for off in range(0, max_off):
        for width, fmt_le, fmt_be in ((2, "<H", ">H"), (4, "<I", ">I")):
            if off + width > len(usable[0].head):
                continue
            for name, fmt in (("LE", fmt_le), ("BE", fmt_be)):
                deltas = set()
                ok = True
                for b in usable:
                    try:
                        v = struct.unpack(fmt, b.head[off:off + width])[0]
                    except struct.error:
                        ok = False
                        break
                    if v == 0 or v > b.total_bytes:
                        ok = False
                        break
                    deltas.add(b.total_bytes - v)
                if ok and len(deltas) == 1:
                    delta = deltas.pop()
                    plausible = 0 <= delta <= MAX_PLAUSIBLE_HEADER
                    cands.append({
                        "offset": off, "width": width, "endian": name,
                        "implied_header_bytes": delta,
                        "value_equals": f"burst_total_bytes - {delta}",
                        "plausible": plausible,
                        "confidence": ("strong: consistent across all bursts and the"
                                       " implied header size is realistic")
                        if plausible else
                        ("weak: consistent but the implied header size is"
                         " unrealistic, likely a misaligned read"),
                    })
    # Most plausible first: realistic header size, then wider field, then LE,
    # then earliest offset.
    cands.sort(key=lambda c: (not c["plausible"], -c["width"],
                              c["endian"] != "LE", c["offset"]))
    return cands


IMAGE_MAGIC = [
    (b"\xff\xd8\xff", "JPEG (SOI)"),
    (b"\x89PNG\r\n\x1a\n", "PNG"),
    (b"BM", "BMP"),
    (b"RIFF", "RIFF container (webp/avi)"),
    (b"GIF8", "GIF"),
    (b"\x00\x00\x00\x01", "possible H.264 Annex-B start code"),
    (b"\x00\x00\x01", "possible MPEG/H.264 start code"),
]


def sniff_image_format(blob: bytes, sample: int = 4096) -> list[str]:
    hits = []
    head = blob[:sample]
    for magic, name in IMAGE_MAGIC:
        idx = head.find(magic)
        if idx != -1:
            hits.append(f"{name} at offset {idx}")
    return hits


BPP_LABELS = ((2, "16bpp RGB565"), (3, "24bpp RGB888"), (4, "32bpp RGBA"))

# Resolutions actually used by bar-type / AIO LCD panels. Checked first because a
# match here is far more meaningful than an arbitrary factorisation.
KNOWN_PANEL_RES = [
    (1920, 480), (1920, 515), (1920, 360), (1280, 400), (1280, 480),
    (800, 480), (854, 480), (960, 376), (480, 1920), (320, 240),
    (640, 480), (1024, 600), (1280, 720), (1920, 720), (1920, 1080),
    (240, 240), (320, 320), (480, 480), (640, 640),
]


def _divisor_pairs(n: int) -> list[tuple[int, int]]:
    pairs = []
    i = 1
    while i * i <= n:
        if n % i == 0:
            pairs.append((n // i, i))   # (wider, narrower)
        i += 1
    return pairs


def guess_raw_dimensions(nbytes: int, limit: int = 12) -> list[str]:
    """
    If a frame is an uncompressed framebuffer, its size is header + w*h*bpp.

    Rather than only testing a fixed resolution list, factorise the pixel count
    for each plausible header size and bytes-per-pixel, and report dimension
    pairs that look like a real panel. This finds the resolution even when it is
    not one we anticipated.
    """
    known_hits: list[str] = []
    factored: list[tuple[float, str]] = []
    seen: set[tuple[int, int, int, int]] = set()

    for header in range(0, MAX_PLAUSIBLE_HEADER + 1):
        payload = nbytes - header
        if payload <= 0:
            continue
        for bpp, label in BPP_LABELS:
            if payload % bpp:
                continue
            px = payload // bpp
            if px < 1000:
                continue
            suffix = "" if header == 0 else f" + {header}B header"

            for w, h in KNOWN_PANEL_RES:
                if w * h == px and (w, h, bpp, header) not in seen:
                    seen.add((w, h, bpp, header))
                    known_hits.append(f"KNOWN PANEL {w}x{h} @ {label}{suffix}")

            # Only factorise for header sizes that are typical, or the search
            # space explodes with meaningless pairs.
            if header not in (0, 4, 8, 12, 16, 20, 24, 32, 40, 48, 64):
                continue
            for w, h in _divisor_pairs(px):
                if not (64 <= h <= 4096 and 64 <= w <= 8192):
                    continue
                aspect = w / h
                if not (1.0 <= aspect <= 10.0):
                    continue
                if (w, h, bpp, header) not in seen:
                    seen.add((w, h, bpp, header))
                    # Rank: both dimensions multiple of 8 and a bar-ish aspect
                    # ratio are what real panels look like.
                    score = 0.0
                    if w % 8 == 0:
                        score -= 2
                    if h % 8 == 0:
                        score -= 2
                    if 2.0 <= aspect <= 6.0:
                        score -= 2
                    if header == 0:
                        score -= 1
                    score += abs(aspect - 4.0) * 0.1
                    factored.append(
                        (score, f"{w}x{h} @ {label}{suffix} (aspect {aspect:.2f})"))

    factored.sort(key=lambda t: t[0])
    out = known_hits + [s for _, s in factored[:limit]]
    return out


# --------------------------------------------------------------------------- #
# Reporting
# --------------------------------------------------------------------------- #

def hexdump(b: bytes, limit: int = 128, indent: str = "      ") -> str:
    b = b[:limit]
    lines = []
    for i in range(0, len(b), 16):
        chunk = b[i:i + 16]
        hexs = " ".join(f"{c:02x}" for c in chunk)
        text = "".join(chr(c) if 32 <= c < 127 else "." for c in chunk)
        lines.append(f"{indent}{i:04x}  {hexs:<47}  {text}")
    return "\n".join(lines)


def report(pkts: list[Pkt], args, label: str, markers: list[dict] | None) -> dict:
    print()
    print("=" * 78)
    print(f"CAPTURE: {label}")
    print("=" * 78)
    if not pkts:
        print("  packets: 0 -- nothing to analyse")
        return {}

    span = pkts[-1].ts - pkts[0].ts
    print(f"  packets: {len(pkts)}   duration: {span:.2f}s")

    # ---- device inventory ------------------------------------------------- #
    by_dev: dict[tuple[int, int], int] = defaultdict(int)
    for p in pkts:
        by_dev[(p.bus, p.device)] += len(p.data)
    print()
    print("  -- devices in this capture (bus.address -> payload bytes) --")
    for (bus, dev), nb in sorted(by_dev.items(), key=lambda kv: -kv[1]):
        print(f"     bus {bus} addr {dev:3d}   {nb/1048576:9.3f} MiB")

    # ---- descriptors ------------------------------------------------------ #
    descs = extract_descriptors(pkts)
    target_addr: int | None = None
    target_vid = f"0x{args.vid.upper()}" if args.vid else None
    target_pid = f"0x{args.pid.upper()}" if args.pid else None
    device_info: dict = {}
    endpoints_from_desc: list[dict] = []

    print()
    print("  -- USB descriptors observed (CONFIRMED facts) --")
    if not descs:
        print("     none found. The device was probably already enumerated before")
        print("     the capture started, so re-capture with the device unplugged first.")
    for d in descs:
        for rec in d["descriptors"]:
            if rec["type"] == "DEVICE":
                if target_vid and rec.get("idVendor") == target_vid and \
                   rec.get("idProduct") == target_pid:
                    target_addr = d["device_address"]
                    device_info = rec
                print(f"     [addr {d['device_address']}] DEVICE  "
                      f"VID {rec.get('idVendor')} PID {rec.get('idProduct')}  "
                      f"class 0x{rec.get('bDeviceClass', 0):02X}  "
                      f"USB {rec.get('bcdUSB')}  mps0 {rec.get('bMaxPacketSize0')}")
            elif rec["type"] == "INTERFACE":
                print(f"     [addr {d['device_address']}] INTERFACE "
                      f"#{rec.get('bInterfaceNumber')} alt {rec.get('bAlternateSetting')}  "
                      f"class {rec.get('bInterfaceClass')}/"
                      f"{rec.get('bInterfaceSubClass')}/{rec.get('bInterfaceProtocol')}  "
                      f"endpoints {rec.get('bNumEndpoints')}")
                if target_addr == d["device_address"]:
                    endpoints_from_desc.append(rec)
            elif rec["type"] == "ENDPOINT":
                print(f"     [addr {d['device_address']}] ENDPOINT "
                      f"{rec.get('bEndpointAddress')} {rec.get('direction'):3s} "
                      f"{rec.get('transfer_type'):11s} mps {rec.get('wMaxPacketSize')} "
                      f"interval {rec.get('bInterval')}")
                if target_addr == d["device_address"]:
                    endpoints_from_desc.append(rec)
            elif rec["type"] == "STRING" and rec.get("string"):
                print(f"     [addr {d['device_address']}] STRING  \"{rec['string']}\"")

    if target_addr is None and args.device is not None:
        target_addr = args.device
    if target_addr is None and target_vid:
        print()
        print(f"     WARNING: could not tie VID {target_vid}/PID {target_pid} to a device")
        print(f"     address. Falling back to the busiest device address.")
        target_addr = max(by_dev.items(), key=lambda kv: kv[1])[0][1]
    print()
    print(f"  target device address: {target_addr}")

    tp = [p for p in pkts if p.device == target_addr]
    print(f"  packets for target: {len(tp)}")

    # ---- endpoint / transfer inventory ----------------------------------- #
    combos: dict[tuple[str, str], list[Pkt]] = defaultdict(list)
    for p in tp:
        if p.transfer in (0xFE, 0xFF):
            continue
        combos[(p.tname, p.ep_label)].append(p)
    print()
    print("  -- target endpoints --")
    print(f"     {'transfer':<10} {'endpoint':<12} {'packets':>8} {'bytes':>12} {'dir':>4}")
    for (tname, ep), plist in sorted(combos.items(), key=lambda kv: -sum(len(p.data) for p in kv[1])):
        nb = sum(len(p.data) for p in plist)
        d2h = sum(1 for p in plist if p.from_device)
        direction = "IN" if d2h > len(plist) / 2 else "OUT"
        print(f"     {tname:<10} {ep:<12} {len(plist):>8} {nb:>12} {direction:>4}")

    # ---- control transfers ------------------------------------------------ #
    ctrl = control_transfers(tp, target_addr)
    vendor_ctrl = [c for c in ctrl if c["type"] in ("VENDOR", "RESERVED")
                   or c["request_name"] == "VENDOR/CLASS"]
    print()
    print(f"  -- control transfers: {len(ctrl)} total, "
          f"{len(vendor_ctrl)} vendor/class --")
    print("     (vendor control transfers are the init sequence we must reproduce)")
    t0 = tp[0].ts if tp else 0
    for c in ctrl[: args.max_control]:
        print(f"     +{c['ts'] - t0:7.3f}s  bmReq {c['bmRequestType']} "
              f"bReq {c['bRequest']} wVal {c['wValue']} wIdx {c['wIndex']} "
              f"wLen {c['wLength']:5d}  {c['type']:<8} {c['recipient']:<9} "
              f"{c['request_name']}")
        if c["response_hex"]:
            print(f"                  resp[{c['response_len']}] {c['response_hex'][:96]}")
    if len(ctrl) > args.max_control:
        print(f"     ... {len(ctrl) - args.max_control} more (raise --max-control)")

    # ---- bulk / interrupt OUT streams (the image data) ------------------- #
    result: dict = {
        "file": label,
        "packets": len(pkts),
        "duration_s": round(span, 3),
        "target_device_address": target_addr,
        "device_descriptor": device_info,
        "endpoint_descriptors": endpoints_from_desc,
        "control_transfer_count": len(ctrl),
        "vendor_control_transfers": vendor_ctrl[: args.max_control],
        "streams": [],
    }

    for (tname, ep), plist in sorted(combos.items(),
                                     key=lambda kv: -sum(len(p.data) for p in kv[1])):
        if tname not in ("BULK", "INTERRUPT", "ISOCH"):
            continue
        data_pkts = [p for p in plist if p.data]
        if len(data_pkts) < 4:
            continue
        nb = sum(len(p.data) for p in data_pkts)
        if nb < args.min_stream_bytes:
            continue
        is_out = sum(1 for p in data_pkts if p.from_device) < len(data_pkts) / 2

        print()
        print("  " + "-" * 74)
        print(f"  STREAM  {tname} {ep} {'OUT (host->device)' if is_out else 'IN (device->host)'}"
              f"   {len(data_pkts)} transfers  {nb/1048576:.3f} MiB")
        print("  " + "-" * 74)

        sizes = defaultdict(int)
        for p in data_pkts:
            sizes[len(p.data)] += 1
        top = sorted(sizes.items(), key=lambda kv: -kv[1])[:8]
        print("     transfer sizes (size x count): " +
              ", ".join(f"{s}x{c}" for s, c in top))

        bursts, thr = group_bursts(data_pkts, args.gap_factor, args.min_gap_ms)
        print(f"     burst split threshold: {thr*1000:.2f} ms -> {len(bursts)} bursts")

        stream_rec: dict = {
            "transfer": tname, "endpoint": ep,
            "direction": "OUT" if is_out else "IN",
            "transfers": len(data_pkts), "total_bytes": nb,
            "transfer_size_histogram": {str(s): c for s, c in top},
            "burst_threshold_ms": round(thr * 1000, 3),
            "burst_count": len(bursts),
        }

        if len(bursts) >= 2:
            bsizes = [b.total_bytes for b in bursts]
            periods = [bursts[i].start_ts - bursts[i - 1].start_ts
                       for i in range(1, len(bursts))]
            uniq = sorted(set(bsizes))
            print(f"     burst byte sizes: min {min(bsizes)} max {max(bsizes)} "
                  f"distinct {len(uniq)}")
            if len(uniq) <= 6:
                print(f"       -> sizes: {uniq}   (constant frame size is a strong signal)")
            if periods:
                periods_sorted = sorted(periods)
                med = periods_sorted[len(periods_sorted) // 2]
                print(f"     burst period: median {med*1000:.1f} ms "
                      f"=> {1/med if med > 0 else 0:.2f} frames/s   "
                      f"(min {min(periods)*1000:.1f} max {max(periods)*1000:.1f} ms)")
                stream_rec["median_period_ms"] = round(med * 1000, 3)
                stream_rec["implied_fps"] = round(1 / med, 3) if med > 0 else None
            stream_rec.update(burst_size_min=min(bsizes), burst_size_max=max(bsizes),
                              burst_size_distinct=len(uniq),
                              burst_sizes_sample=bsizes[:20])

            print()
            print("     first burst head:")
            print(hexdump(bursts[0].head, 64))
            if len(bursts) > 1:
                print("     second burst head:")
                print(hexdump(bursts[1].head, 64))

            ha = analyse_header(bursts, args.header_bytes)
            stream_rec["header_analysis"] = ha
            if "constant_offsets" in ha:
                const = ha["constant_offsets"]
                vary = ha["varying_offsets"]
                print()
                print(f"     header comparison over {ha['bursts_compared']} bursts, "
                      f"{ha['bytes_compared']} bytes:")
                print(f"       constant offsets: " +
                      (", ".join(f"[{k}]={v}" for k, v in sorted(const.items())) or "none"))
                print(f"       varying offsets : " +
                      (", ".join(f"[{k}]" for k in sorted(vary.keys())) or "none"))
                if vary:
                    print("       -> varying bytes are candidates for sequence number,")
                    print("          timestamp, frame length, or payload that shifted.")

            lf = find_length_fields(bursts, args.header_bytes)
            stream_rec["length_field_candidates"] = lf
            strong = [c for c in lf if c["plausible"]]
            weak = [c for c in lf if not c["plausible"]]
            print()
            if strong:
                print("     candidate frame-length fields (implied header size is realistic):")
                for c in strong[:8]:
                    print(f"       offset {c['offset']:2d} {c['width']}B {c['endian']}  "
                          f"= payload, implies a {c['implied_header_bytes']}B header")
            else:
                print("     no plausible length field found in the burst head.")
                print("     (frame size may be implicit/fixed, or carried in a separate")
                print("      control transfer, or the frame is compressed.)")
            if weak:
                print(f"     ({len(weak)} further consistent-but-implausible matches "
                      f"suppressed as misaligned reads)")

            # Reconstruct one burst and sniff its format.
            if is_out:
                blob = reconstruct_burst(data_pkts, bursts, 1 if len(bursts) > 1 else 0)
                fmt = sniff_image_format(blob)
                dims = guess_raw_dimensions(len(blob))
                print()
                print(f"     reconstructed burst #{1 if len(bursts) > 1 else 0}: "
                      f"{len(blob)} bytes")
                print(f"       image magic hits : {fmt if fmt else 'none (likely raw pixels)'}")
                print(f"       raw size matches : {dims if dims else 'none of the tested resolutions'}")
                stream_rec["reconstructed_burst_bytes"] = len(blob)
                stream_rec["image_magic_hits"] = fmt
                stream_rec["raw_dimension_matches"] = dims

                if args.dump_frames:
                    outdir = Path(args.dump_dir) if args.dump_dir else Path(label).parent / "frames"
                    outdir.mkdir(parents=True, exist_ok=True)
                    safe_ep = ep.replace("(", "_").replace(")", "")
                    for bi in range(min(args.dump_count, len(bursts))):
                        blob_i = reconstruct_burst(data_pkts, bursts, bi)
                        fp = outdir / f"{Path(label).stem}_{safe_ep}_burst{bi:03d}.bin"
                        fp.write_bytes(blob_i)
                    print(f"       dumped {min(args.dump_count, len(bursts))} bursts to {outdir}")

        result["streams"].append(stream_rec)

    # ---- phase markers ---------------------------------------------------- #
    if markers:
        print()
        print("  -- capture phases (from capture_metadata.json) --")
        # The marker file counts seconds from when CaptureAssistant started, but
        # every offset printed elsewhere in this report counts from the first
        # captured packet. USBPcap needs a moment to spin up, so those two zeros
        # are several seconds apart. Re-base the markers onto the packet clock
        # using their absolute wall_clock, otherwise --from/--to would select
        # the wrong phase.
        base = pkts[0].ts
        rebased = []
        for m in markers:
            wc = m.get("wall_clock")
            rel = (wc - base) if wc else m.get("seconds_since_start", 0)
            rebased.append({**m, "seconds_since_first_packet": round(rel, 3)})
            print(f"     {rel:+8.1f}s  {m.get('label')}")
        skew = markers[0].get("wall_clock", 0) - markers[0].get("seconds_since_start", 0) - base
        print(f"     (marker clock re-based onto packet clock; skew {skew:+.2f}s)")
        print("     Use these offsets with --from/--to to analyse one phase in isolation.")
        result["markers"] = rebased

    return result


def reconstruct_burst(stream: list[Pkt], bursts: list[Burst], index: int) -> bytes:
    """Concatenate the payloads belonging to burst `index`."""
    if index >= len(bursts):
        return b""
    b = bursts[index]
    parts = [p.data for p in stream if b.start_ts <= p.ts <= b.end_ts]
    return b"".join(parts)


# --------------------------------------------------------------------------- #
# main
# --------------------------------------------------------------------------- #

def main(argv: list[str]) -> int:
    ap = argparse.ArgumentParser(
        prog="analyze_capture.py",
        description="OFFLINE analysis of USBPcap captures. Never touches hardware.",
    )
    ap.add_argument("path", help="a .pcap file, or a directory containing .pcap files")
    ap.add_argument("--vid", default="0416", help="target VID hex (default 0416)")
    ap.add_argument("--pid", default="8050", help="target PID hex (default 8050)")
    ap.add_argument("--device", type=int, default=None,
                    help="force target USB device address instead of matching VID/PID")
    ap.add_argument("--from", dest="t_from", type=float, default=None,
                    help="only packets at/after this offset in seconds")
    ap.add_argument("--to", dest="t_to", type=float, default=None,
                    help="only packets at/before this offset in seconds")
    ap.add_argument("--gap-factor", type=float, default=8.0,
                    help="burst split threshold = median gap * this (default 8)")
    ap.add_argument("--min-gap-ms", type=float, default=3.0,
                    help="floor for the burst split threshold (default 3 ms)")
    ap.add_argument("--header-bytes", type=int, default=32,
                    help="how many leading bytes to compare across bursts")
    ap.add_argument("--min-stream-bytes", type=int, default=4096,
                    help="ignore data streams smaller than this")
    ap.add_argument("--max-control", type=int, default=60,
                    help="max control transfers to print")
    ap.add_argument("--dump-frames", action="store_true",
                    help="write reconstructed bursts to .bin files for inspection")
    ap.add_argument("--dump-count", type=int, default=3)
    ap.add_argument("--dump-dir", default=None)
    ap.add_argument("--json", default=None, help="write the full report to this JSON file")
    args = ap.parse_args(argv)

    p = Path(args.path)
    if p.is_dir():
        files = sorted(p.glob("*.pcap")) + sorted(p.glob("*.pcapng"))
        meta_path = p / "capture_metadata.json"
    else:
        files = [p]
        meta_path = p.parent / "capture_metadata.json"
    if not files:
        print(f"no .pcap files found in {p}")
        return 1

    markers = None
    if meta_path.is_file():
        try:
            markers = json.loads(meta_path.read_text(encoding="utf-8")).get("markers")
        except Exception:
            pass

    reports = []
    for f in files:
        try:
            pkts = read_pcap(f)
        except ValueError as e:
            print()
            print(f"SKIP {f.name}: {e}")
            continue
        if pkts and (args.t_from is not None or args.t_to is not None):
            base = pkts[0].ts
            lo = base + (args.t_from or 0)
            hi = base + args.t_to if args.t_to is not None else float("inf")
            pkts = [q for q in pkts if lo <= q.ts <= hi]
            print(f"  time filter applied: {len(pkts)} packets remain")
        reports.append(report(pkts, args, str(f), markers))

    if args.json:
        Path(args.json).write_text(
            json.dumps(reports, indent=2, ensure_ascii=False, default=str),
            encoding="utf-8")
        print()
        print(f"JSON report written to {args.json}")

    print()
    print("Reminder: everything above is derived from a passive capture.")
    print("Mark each finding CONFIRMED / LIKELY / UNKNOWN in docs/US88_PROTOCOL.md.")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
