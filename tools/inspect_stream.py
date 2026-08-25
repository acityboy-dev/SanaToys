#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
inspect_stream.py -- OFFLINE chronological transaction dump for one USB device.

Passive analysis of an existing pcap. Never touches hardware.

Prints the bulk traffic of a device in time order so the request/response
pairing and the init handshake can be read directly:

    python inspect_stream.py <pcap> --vid 1CBE --pid A088 --from 7 --to 45
"""
from __future__ import annotations

import argparse
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import analyze_capture as ac


def ascii_of(b: bytes) -> str:
    return "".join(chr(c) if 32 <= c < 127 else "." for c in b)


def main(argv: list[str]) -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("path")
    ap.add_argument("--vid", default="1CBE")
    ap.add_argument("--pid", default="A088")
    ap.add_argument("--from", dest="t_from", type=float, default=None)
    ap.add_argument("--to", dest="t_to", type=float, default=None)
    ap.add_argument("--bytes", type=int, default=32, help="payload bytes to show")
    ap.add_argument("--max", type=int, default=400, help="max transactions to print")
    ap.add_argument("--only-size", type=int, default=None,
                    help="only show transfers of exactly this size")
    ap.add_argument("--min-size", type=int, default=None)
    args = ap.parse_args(argv)

    pkts = ac.read_pcap(Path(args.path))
    if not pkts:
        print("no packets")
        return 1
    t0 = pkts[0].ts

    # Resolve the device address from the descriptors, same rule the main
    # analyser uses, so both tools always agree on which device is the target.
    want = (int(args.vid, 16), int(args.pid, 16))
    addr = None
    for d in ac.extract_descriptors(pkts):
        for rec in d["descriptors"]:
            if rec.get("type") == "DEVICE" and \
               int(rec["idVendor"], 16) == want[0] and int(rec["idProduct"], 16) == want[1]:
                addr = d["device_address"]
    if addr is None:
        print("target device not found in descriptors")
        return 1
    print(f"target address {addr}  ({args.vid}:{args.pid})")

    shown = 0
    for p in pkts:
        if p.device != addr:
            continue
        if p.transfer != 3:  # BULK only; control transfers are covered elsewhere
            continue
        if not p.data:
            continue
        rel = p.ts - t0
        if args.t_from is not None and rel < args.t_from:
            continue
        if args.t_to is not None and rel > args.t_to:
            continue
        n = len(p.data)
        if args.only_size is not None and n != args.only_size:
            continue
        if args.min_size is not None and n < args.min_size:
            continue
        head = p.data[: args.bytes]
        arrow = "IN <-" if p.ep_in else "OUT->"
        print(f"{rel:9.3f}  {arrow} {n:7d}  {head.hex()}  |{ascii_of(head)}|")
        shown += 1
        if shown >= args.max:
            print(f"... truncated at {args.max}")
            break
    print(f"\n{shown} transactions shown")
    return 0


if __name__ == "__main__":
    raise SystemExit(main(sys.argv[1:]))
