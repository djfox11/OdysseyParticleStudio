"""Walk VFXB section tree: vfxb_tree.py <ptcl> [maxdepth] [max_children_shown]"""
import struct, sys
from collections import Counter

d = open(sys.argv[1], 'rb').read()
maxdepth = int(sys.argv[2]) if len(sys.argv) > 2 else 3
maxshow = int(sys.argv[3]) if len(sys.argv) > 3 else 3
NONE = 0xFFFFFFFF
counts = Counter()
first_attr = {}

def sec(off):
    magic = d[off:off+4].decode('latin1')
    size, child, nxt, attr, binoff, _pad, nchild = struct.unpack('<IIIIIIH', d[off+4:off+0x1E])
    return magic, size, child, nxt, attr, binoff, nchild

def name_at(off, binoff):
    # emitter set / emitter names live near the start of the binary payload; just grab first printable run
    b = d[off+binoff:off+binoff+0x80]
    return b

def walk(off, depth, idx_in_parent):
    while True:
        magic, size, child, nxt, attr, binoff, nchild = sec(off)
        counts[magic] += 1
        show = idx_in_parent < maxshow
        if show and depth <= maxdepth:
            print('  '*depth + f'{magic} @0x{off:x} size=0x{size:x} children={nchild} attr={"-" if attr==NONE else hex(attr)} bin=0x{binoff:x}')
        if not magic.isalnum(): return
        if attr not in (NONE, 0):
            a = off + attr
            walk(a, depth+1, 0)
        if child not in (NONE, 0):
            walk(off+child, depth+1, 0)
        if nxt in (NONE, 0): return
        off += nxt; idx_in_parent += 1

walk(0x40, 0, 0)
print('\nsection counts:', dict(counts))
