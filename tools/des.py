#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
des.py -- minimal pure-Python DES / DES-CBC, for OFFLINE capture analysis only.

Why this exists
    The US88 command header is DES-CBC encrypted. Neither pycryptodome nor
    cryptography is installed on this machine, and the analysis tools must run
    with a stock Python. DES is small enough to implement directly, so the
    analysis carries no external dependency.

    This is ANALYSIS code. The shipping application is .NET and uses the
    platform DES implementation, not this file.

Correctness
    self_test() checks the FIPS single-block test vector
        key 0123456789ABCDEF  plain 4E6F772069732074 -> cipher 3FA40E8A984D4815
    Run `python des.py` to execute it.
"""
from __future__ import annotations

# --- DES tables (FIPS 46-3) ------------------------------------------------- #

_PC1 = [57, 49, 41, 33, 25, 17, 9, 1, 58, 50, 42, 34, 26, 18,
        10, 2, 59, 51, 43, 35, 27, 19, 11, 3, 60, 52, 44, 36,
        63, 55, 47, 39, 31, 23, 15, 7, 62, 54, 46, 38, 30, 22,
        14, 6, 61, 53, 45, 37, 29, 21, 13, 5, 28, 20, 12, 4]

_PC2 = [14, 17, 11, 24, 1, 5, 3, 28, 15, 6, 21, 10,
        23, 19, 12, 4, 26, 8, 16, 7, 27, 20, 13, 2,
        41, 52, 31, 37, 47, 55, 30, 40, 51, 45, 33, 48,
        44, 49, 39, 56, 34, 53, 46, 42, 50, 36, 29, 32]

_SHIFTS = [1, 1, 2, 2, 2, 2, 2, 2, 1, 2, 2, 2, 2, 2, 2, 1]

_IP = [58, 50, 42, 34, 26, 18, 10, 2, 60, 52, 44, 36, 28, 20, 12, 4,
       62, 54, 46, 38, 30, 22, 14, 6, 64, 56, 48, 40, 32, 24, 16, 8,
       57, 49, 41, 33, 25, 17, 9, 1, 59, 51, 43, 35, 27, 19, 11, 3,
       61, 53, 45, 37, 29, 21, 13, 5, 63, 55, 47, 39, 31, 23, 15, 7]

_FP = [40, 8, 48, 16, 56, 24, 64, 32, 39, 7, 47, 15, 55, 23, 63, 31,
       38, 6, 46, 14, 54, 22, 62, 30, 37, 5, 45, 13, 53, 21, 61, 29,
       36, 4, 44, 12, 52, 20, 60, 28, 35, 3, 43, 11, 51, 19, 59, 27,
       34, 2, 42, 10, 50, 18, 58, 26, 33, 1, 41, 9, 49, 17, 57, 25]

_E = [32, 1, 2, 3, 4, 5, 4, 5, 6, 7, 8, 9,
      8, 9, 10, 11, 12, 13, 12, 13, 14, 15, 16, 17,
      16, 17, 18, 19, 20, 21, 20, 21, 22, 23, 24, 25,
      24, 25, 26, 27, 28, 29, 28, 29, 30, 31, 32, 1]

_P = [16, 7, 20, 21, 29, 12, 28, 17, 1, 15, 23, 26, 5, 18, 31, 10,
      2, 8, 24, 14, 32, 27, 3, 9, 19, 13, 30, 6, 22, 11, 4, 25]

_S = [
    [14, 4, 13, 1, 2, 15, 11, 8, 3, 10, 6, 12, 5, 9, 0, 7,
     0, 15, 7, 4, 14, 2, 13, 1, 10, 6, 12, 11, 9, 5, 3, 8,
     4, 1, 14, 8, 13, 6, 2, 11, 15, 12, 9, 7, 3, 10, 5, 0,
     15, 12, 8, 2, 4, 9, 1, 7, 5, 11, 3, 14, 10, 0, 6, 13],
    [15, 1, 8, 14, 6, 11, 3, 4, 9, 7, 2, 13, 12, 0, 5, 10,
     3, 13, 4, 7, 15, 2, 8, 14, 12, 0, 1, 10, 6, 9, 11, 5,
     0, 14, 7, 11, 10, 4, 13, 1, 5, 8, 12, 6, 9, 3, 2, 15,
     13, 8, 10, 1, 3, 15, 4, 2, 11, 6, 7, 12, 0, 5, 14, 9],
    [10, 0, 9, 14, 6, 3, 15, 5, 1, 13, 12, 7, 11, 4, 2, 8,
     13, 7, 0, 9, 3, 4, 6, 10, 2, 8, 5, 14, 12, 11, 15, 1,
     13, 6, 4, 9, 8, 15, 3, 0, 11, 1, 2, 12, 5, 10, 14, 7,
     1, 10, 13, 0, 6, 9, 8, 7, 4, 15, 14, 3, 11, 5, 2, 12],
    [7, 13, 14, 3, 0, 6, 9, 10, 1, 2, 8, 5, 11, 12, 4, 15,
     13, 8, 11, 5, 6, 15, 0, 3, 4, 7, 2, 12, 1, 10, 14, 9,
     10, 6, 9, 0, 12, 11, 7, 13, 15, 1, 3, 14, 5, 2, 8, 4,
     3, 15, 0, 6, 10, 1, 13, 8, 9, 4, 5, 11, 12, 7, 2, 14],
    [2, 12, 4, 1, 7, 10, 11, 6, 8, 5, 3, 15, 13, 0, 14, 9,
     14, 11, 2, 12, 4, 7, 13, 1, 5, 0, 15, 10, 3, 9, 8, 6,
     4, 2, 1, 11, 10, 13, 7, 8, 15, 9, 12, 5, 6, 3, 0, 14,
     11, 8, 12, 7, 1, 14, 2, 13, 6, 15, 0, 9, 10, 4, 5, 3],
    [12, 1, 10, 15, 9, 2, 6, 8, 0, 13, 3, 4, 14, 7, 5, 11,
     10, 15, 4, 2, 7, 12, 9, 5, 6, 1, 13, 14, 0, 11, 3, 8,
     9, 14, 15, 5, 2, 8, 12, 3, 7, 0, 4, 10, 1, 13, 11, 6,
     4, 3, 2, 12, 9, 5, 15, 10, 11, 14, 1, 7, 6, 0, 8, 13],
    [4, 11, 2, 14, 15, 0, 8, 13, 3, 12, 9, 7, 5, 10, 6, 1,
     13, 0, 11, 7, 4, 9, 1, 10, 14, 3, 5, 12, 2, 15, 8, 6,
     1, 4, 11, 13, 12, 3, 7, 14, 10, 15, 6, 8, 0, 5, 9, 2,
     6, 11, 13, 8, 1, 4, 10, 7, 9, 5, 0, 15, 14, 2, 3, 12],
    [13, 2, 8, 4, 6, 15, 11, 1, 10, 9, 3, 14, 5, 0, 12, 7,
     1, 15, 13, 8, 10, 3, 7, 4, 12, 5, 6, 11, 0, 14, 9, 2,
     7, 11, 4, 1, 9, 12, 14, 2, 0, 6, 10, 13, 15, 3, 5, 8,
     2, 1, 14, 7, 4, 10, 8, 13, 15, 12, 9, 0, 3, 5, 6, 11],
]


def _bits(data: bytes) -> list[int]:
    out = []
    for byte in data:
        for i in range(7, -1, -1):
            out.append((byte >> i) & 1)
    return out


def _to_bytes(bits: list[int]) -> bytes:
    out = bytearray()
    for i in range(0, len(bits), 8):
        v = 0
        for b in bits[i:i + 8]:
            v = (v << 1) | b
        out.append(v)
    return bytes(out)


def _permute(bits: list[int], table: list[int]) -> list[int]:
    return [bits[i - 1] for i in table]


def _subkeys(key: bytes) -> list[list[int]]:
    kb = _permute(_bits(key), _PC1)
    c, d = kb[:28], kb[28:]
    keys = []
    for shift in _SHIFTS:
        c = c[shift:] + c[:shift]
        d = d[shift:] + d[:shift]
        keys.append(_permute(c + d, _PC2))
    return keys


def _feistel(right: list[int], subkey: list[int]) -> list[int]:
    x = _permute(right, _E)
    x = [a ^ b for a, b in zip(x, subkey)]
    out = []
    for i in range(8):
        block = x[i * 6:(i + 1) * 6]
        row = (block[0] << 1) | block[5]
        col = (block[1] << 3) | (block[2] << 2) | (block[3] << 1) | block[4]
        val = _S[i][row * 16 + col]
        out += [(val >> 3) & 1, (val >> 2) & 1, (val >> 1) & 1, val & 1]
    return _permute(out, _P)


def _crypt_block(block: bytes, subkeys: list[list[int]]) -> bytes:
    bits = _permute(_bits(block), _IP)
    left, right = bits[:32], bits[32:]
    for sk in subkeys:
        left, right = right, [a ^ b for a, b in zip(left, _feistel(right, sk))]
    return _to_bytes(_permute(right + left, _FP))


def encrypt_block(block: bytes, key: bytes) -> bytes:
    return _crypt_block(block, _subkeys(key))


def decrypt_block(block: bytes, key: bytes) -> bytes:
    return _crypt_block(block, list(reversed(_subkeys(key))))


def cbc_decrypt(data: bytes, key: bytes, iv: bytes) -> bytes:
    """DES-CBC decrypt. Returns raw plaintext with any padding still attached."""
    if len(data) % 8:
        raise ValueError("ciphertext length must be a multiple of 8")
    sk = list(reversed(_subkeys(key)))
    out = bytearray()
    prev = iv
    for i in range(0, len(data), 8):
        block = data[i:i + 8]
        dec = _crypt_block(block, sk)
        out += bytes(a ^ b for a, b in zip(dec, prev))
        prev = block
    return bytes(out)


def cbc_encrypt(data: bytes, key: bytes, iv: bytes) -> bytes:
    """DES-CBC encrypt. Input must already be padded to a multiple of 8."""
    if len(data) % 8:
        raise ValueError("plaintext length must be a multiple of 8")
    sk = _subkeys(key)
    out = bytearray()
    prev = iv
    for i in range(0, len(data), 8):
        block = bytes(a ^ b for a, b in zip(data[i:i + 8], prev))
        enc = _crypt_block(block, sk)
        out += enc
        prev = enc
    return bytes(out)


def pkcs7_strip(data: bytes) -> bytes:
    if not data:
        return data
    n = data[-1]
    if 1 <= n <= 8 and data[-n:] == bytes([n]) * n:
        return data[:-n]
    return data


def self_test() -> bool:
    key = bytes.fromhex("0123456789ABCDEF")
    plain = bytes.fromhex("4E6F772069732074")
    want = bytes.fromhex("3FA40E8A984D4815")
    got = encrypt_block(plain, key)
    ok1 = got == want
    ok2 = decrypt_block(want, key) == plain
    print(f"FIPS vector encrypt: {got.hex().upper()}  expected {want.hex().upper()}  "
          f"{'OK' if ok1 else 'FAIL'}")
    print(f"FIPS vector decrypt: {'OK' if ok2 else 'FAIL'}")
    k = b"slv3tuzx"
    msg = bytes(range(64))
    ok3 = cbc_decrypt(cbc_encrypt(msg, k, k), k, k) == msg
    print(f"CBC round trip:      {'OK' if ok3 else 'FAIL'}")
    return ok1 and ok2 and ok3


if __name__ == "__main__":
    raise SystemExit(0 if self_test() else 1)
