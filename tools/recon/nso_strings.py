"""Decompress NSO segments and grep printable strings: nso_strings.py <nso> <regex>"""
import re, struct, sys

def lz4(src, size):
    out = bytearray(); i = 0
    while i < len(src):
        tok = src[i]; i += 1
        n = tok >> 4
        if n == 15:
            while True:
                b = src[i]; i += 1; n += b
                if b != 255: break
        out += src[i:i+n]; i += n
        if i >= len(src): break
        off = src[i] | src[i+1] << 8; i += 2
        m = tok & 15
        if m == 15:
            while True:
                b = src[i]; i += 1; m += b
                if b != 255: break
        m += 4
        for _ in range(m): out.append(out[-off])
    return bytes(out)

d = open(sys.argv[1], 'rb').read()
assert d[:4] == b'NSO0'
flags = struct.unpack_from('<I', d, 0xC)[0]
blob = b''
for s in range(3):
    foff, moff, dsize = struct.unpack_from('<III', d, 0x10 + s*0x10)
    csize = struct.unpack_from('<I', d, 0x60 + s*4)[0]
    seg = d[foff:foff+csize]
    blob += lz4(seg, dsize) if flags & (1 << s) else seg
pat = re.compile(sys.argv[2].encode(), re.I)
seen = set()
for m in re.finditer(rb'[\x20-\x7e]{6,}', blob):
    s = m.group()
    if pat.search(s) and s not in seen:
        seen.add(s); print(s.decode())
