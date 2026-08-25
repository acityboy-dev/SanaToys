#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
decode_headers.py -- OFFLINE decode of US88 command headers from a pcap.

Passive analysis only. Reads a capture file, decrypts the 512-byte command
headers, and reports the protocol structure. Never touches hardware.

    python decode_headers.py ../captures/us88/us88_USBPcap3.pcap
    python decode_headers.py <pcap> --timeline --from 7 --to 12
    python decode_headers.py <pcap> --verify

Header format being decoded (see docs/US88_PROTOCOL.md):

    bulk write = [512-byte encrypted header][optional payload]

    header[0   .. 504)   DES-CBC(key=IV="slv3tuzx") over 500-byte plaintext
                         + PKCS7 -> 504 bytes ciphertext
    header[504 .. 510)   0x00
    header[510]          0xA1   sentinel, outside the ciphertext
    header[511]          0x1A   sentinel, outside the ciphertext

    plaintext[0]         opcode
    plaintext[1]         0x00
    plaintext[2]         0x1A   fixed
    plaintext[3]         0x6D   fixed
    plaintext[4 .. 8)    LE u32 monotonic millisecond timestamp
    plaintext[8 ..]      per-opcode parameters (sizes are BIG-endian)
"""
from __future__ import annotations

import argparse
import struct
import sys
from collections import Counter, defaultdict
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import analyze_capture as ac
import des

DES_KEY = b"slv3tuzx"
HEADER_LEN = 512
CIPHERTEXT_LEN = 504
SENTINEL = (0xA1, 0x1A)

# Opcode names. Sources are marked because some were only reported by the public
# implementation while others are now proven by our own capture.
OPCODES = {
    0x0A: "GetVer",
    0x0B: "Reboot",            # never sent by us
    0x0D: "Rotate",
    0x0E: "Brightness",
    0x0F: "FrameRate",
    0x11: "GetH264Block",
    0x2E: "WarnSwitch",
    0x33: "SyncClock",
    0x34: "StopClock",
    0x65: "PushJpg",
    0x66: "PushPng",
    0x67: "ClearPng",
    0x68: "HideShowFrames",
    0x79: "StartPlay",
    0x7A: "QueryBlock",
    0x7B: "StopPlay",
    0x80: "CheckNewLcd",
    0x96: "SwitchToDesktop",   # never sent by us
}


class Cmd:
    """One decoded host->device command."""

    __slots__ = ("t", "opcode", "ts_ms", "plain", "total", "payload_len", "resp")

    def __init__(self, t, opcode, ts_ms, plain, total, payload_len):
        self.t = t
        self.opcode = opcode
        self.ts_ms = ts_ms
        self.plain = plain
        self.total = total
        self.payload_len = payload_len
        self.resp: bytes | None = None

    @property
    def name(self) -> str:
        return OPCODES.get(self.opcode, f"0x{self.opcode:02X}?")

    @property
    def param_be32(self) -> int:
        return struct.unpack(">I", self.plain[8:12])[0]

    def param_hex(self, n: int = 12) -> str:
        return self.plain[8:8 + n].hex()


def decode(pcap: Path, vid: str, pid: str):
    """Return (commands, responses, t0). Responses are the 512-byte IN packets."""
    pkts = ac.read_pcap(pcap)
    if not pkts:
        return [], [], 0.0
    t0 = pkts[0].ts

    want = (int(vid, 16), int(pid, 16))
    addr = None
    for d in ac.extract_descriptors(pkts):
        for rec in d["descriptors"]:
            if rec.get("type") == "DEVICE" and \
               int(rec["idVendor"], 16) == want[0] and int(rec["idProduct"], 16) == want[1]:
                addr = d["device_address"]
    if addr is None:
        raise SystemExit("target device not present in capture descriptors")

    cmds: list[Cmd] = []
    resps: list[tuple[float, bytes]] = []
    for p in pkts:
        if p.device != addr or p.transfer != 3 or not p.data:
            continue
        if p.ep_in:
            resps.append((p.ts - t0, p.data))
            continue
        if len(p.data) < HEADER_LEN:
            continue
        ct = p.data[:CIPHERTEXT_LEN]
        plain = des.pkcs7_strip(des.cbc_decrypt(ct, DES_KEY, DES_KEY))
        ts_ms = struct.unpack("<I", plain[4:8])[0]
        # Use the length USBPcap reports for the transfer, not the number of
        # bytes that made it into the file. Large frames exceed the capture
        # snaplen (65535 - 27 bytes of USBPcap header = 65508 captured), so
        # len(p.data) understates the real transfer and would make the payload
        # look chunked when it is not.
        total = max(p.data_length, len(p.data))
        cmds.append(Cmd(p.ts - t0, plain[0], ts_ms, plain,
                        total, total - HEADER_LEN))

    # Pair each command with the next response that follows it in time. The
    # protocol is strictly request/response, so this pairing is unambiguous.
    ri = 0
    for c in cmds:
        while ri < len(resps) and resps[ri][0] < c.t:
            ri += 1
        if ri < len(resps):
            c.resp = resps[ri][1]
    return cmds, resps, t0


def cmd_line(c: Cmd) -> str:
    r = c.resp
    rtxt = ""
    if r:
        # resp[0] status/echo, resp[1] 0xC8 constant, resp[2:6] LE ms uptime,
        # resp[8] buffer level for flow control.
        up = struct.unpack("<I", r[2:6])[0]
        rtxt = f"  resp[0]=0x{r[0]:02X} up={up} lvl={r[8]}"
    pay = f" +{c.payload_len}B" if c.payload_len else ""
    return (f"{c.t:9.3f}  0x{c.opcode:02X} {c.name:<16}"
            f" ts={c.ts_ms:<11} param={c.param_hex(8)}{pay}{rtxt}")


def main(argv: list[str]) -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("path")
    ap.add_argument("--vid", default="1CBE")
    ap.add_argument("--pid", default="A088")
    ap.add_argument("--from", dest="t_from", type=float, default=None)
    ap.add_argument("--to", dest="t_to", type=float, default=None)
    ap.add_argument("--timeline", action="store_true", help="print every command")
    ap.add_argument("--max", type=int, default=200)
    ap.add_argument("--verify", action="store_true",
                    help="check the structural invariants we rely on")
    args = ap.parse_args(argv)

    cmds, resps, _ = decode(Path(args.path), args.vid, args.pid)
    sel = [c for c in cmds
           if (args.t_from is None or c.t >= args.t_from)
           and (args.t_to is None or c.t <= args.t_to)]

    print(f"commands: {len(cmds)}   responses: {len(resps)}")
    print(f"selected: {len(sel)}\n")

    print("-- opcode census --")
    cnt = Counter(c.opcode for c in sel)
    payloads = defaultdict(list)
    for c in sel:
        if c.payload_len:
            payloads[c.opcode].append(c.payload_len)
    for op, n in cnt.most_common():
        name = OPCODES.get(op, f"0x{op:02X}?")
        extra = ""
        if payloads[op]:
            v = payloads[op]
            extra = f"   payload {min(v)}..{max(v)}B  total {sum(v)/1048576:.2f} MiB"
        params = {c.param_hex(8) for c in sel if c.opcode == op}
        pv = f"   params {len(params)} distinct" if len(params) > 1 else \
             f"   param {next(iter(params))}" if params else ""
        print(f"  0x{op:02X} {name:<16} {n:6d}{pv}{extra}")

    if args.verify:
        print("\n-- structural verification --")
        bad_fixed = [c for c in cmds if not (c.plain[1] == 0x00 and c.plain[2] == 0x1A
                                             and c.plain[3] == 0x6D)]
        print(f"  plaintext[1:4] == 00 1A 6D          : "
              f"{len(cmds)-len(bad_fixed)}/{len(cmds)}")
        # Push/StartPlay carry a BE u32 size. Verify it equals the payload length.
        size_ops = {0x65, 0x66}
        checked = [c for c in cmds if c.opcode in size_ops and c.payload_len]
        good = [c for c in checked if c.param_be32 == c.payload_len]
        print(f"  BE u32 param == payload length      : {len(good)}/{len(checked)}"
              f"   (opcodes 0x65 PushJpg, 0x66 PushPng)")
        if len(good) != len(checked):
            for c in checked[:5]:
                if c.param_be32 != c.payload_len:
                    print(f"      mismatch t={c.t:.3f} op=0x{c.opcode:02X} "
                          f"param={c.param_be32} payload={c.payload_len}")
        # Timestamp must be strictly monotonic: the device rejects replays.
        mono = all(b.ts_ms >= a.ts_ms for a, b in zip(cmds, cmds[1:]))
        print(f"  header timestamp monotonic          : {mono}")
        # Does the timestamp track wall clock?
        if len(cmds) > 2:
            dt_ms = (cmds[-1].t - cmds[0].t) * 1000.0
            dts = cmds[-1].ts_ms - cmds[0].ts_ms
            print(f"  timestamp span vs capture span      : "
                  f"{dts} ms vs {dt_ms:.0f} ms  (ratio {dts/dt_ms:.4f})")
        # Response invariants.
        withr = [c for c in cmds if c.resp]
        c8 = sum(1 for c in withr if c.resp[1] == 0xC8)
        echo = sum(1 for c in withr if c.resp[0] == c.opcode)
        print(f"  response[1] == 0xC8                 : {c8}/{len(withr)}")
        print(f"  response[0] == request opcode       : {echo}/{len(withr)}")
        lvl = Counter(c.resp[8] for c in withr)
        print(f"  response[8] (buffer level) values   : "
              f"{dict(sorted(lvl.items()))}")

    if args.timeline:
        print("\n-- timeline --")
        for c in sel[:args.max]:
            print(cmd_line(c))
        if len(sel) > args.max:
            print(f"... {len(sel)-args.max} more")
    return 0


if __name__ == "__main__":
    raise SystemExit(main(sys.argv[1:]))
