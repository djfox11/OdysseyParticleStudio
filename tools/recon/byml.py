"""Minimal BYML v2/v3 (LE) -> JSON: byml.py <file.byml>"""
import json, struct, sys

d = open(sys.argv[1], 'rb').read()
assert d[:2] == b'YB'
u32 = lambda o: struct.unpack_from('<I', d, o)[0]
keys_off, strs_off, root_off = u32(4), u32(8), u32(12)

def strtab(off):
    n = u32(off) >> 8
    return [d[off+u32(off+4+i*4):d.index(b'\0', off+u32(off+4+i*4))].decode('utf-8') for i in range(n)]

keys = strtab(keys_off) if keys_off else []
strs = strtab(strs_off) if strs_off else []

def val(t, raw):
    if t == 0xA0: return strs[raw]
    if t in (0xC0, 0xC1): return node(raw)
    if t == 0xD0: return bool(raw)
    if t == 0xD1: return struct.unpack('<i', struct.pack('<I', raw))[0]
    if t == 0xD2: return struct.unpack('<f', struct.pack('<I', raw))[0]
    if t == 0xD3: return raw
    if t == 0xFF: return None
    return f'<type {t:#x} raw {raw:#x}>'

def node(off):
    t = d[off]; n = u32(off) >> 8
    if t == 0xC0:
        types = d[off+4:off+4+n]
        base = off + 4 + ((n + 3) & ~3)
        return [val(types[i], u32(base+i*4)) for i in range(n)]
    if t == 0xC1:
        out = {}
        for i in range(n):
            e = off + 4 + i*8
            k = u32(e) & 0xFFFFFF; ty = d[e+3]
            out[keys[k]] = val(ty, u32(e+4))
        return out
    raise ValueError(hex(t))

sys.stdout.reconfigure(encoding="utf-8"); print(json.dumps(node(root_off), indent=1, ensure_ascii=False))
