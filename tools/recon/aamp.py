"""AAMP (agl parameter archive) dump: aamp.py <file> [names.txt]

Prints the parameter lists, objects and parameters. Names are CRC32 hashes; pass a file of candidate strings (one per
line, e.g. the executable's strings from nso_strings.py) to resolve them.
"""
import struct, sys, zlib

TYPES = ['bool', 'f32', 'int', 'vec2', 'vec3', 'vec4', 'color', 'str32', 'str64', 'curve1', 'curve2', 'curve3', 'curve4',
         'buf_int', 'buf_f32', 'str256', 'quat', 'u32', 'buf_u32', 'buf_binary', 'str_ref']

def load_names(path):
    names = {}
    if path:
        for line in open(path, encoding='utf-8', errors='replace'):
            s = line.rstrip('\n')
            names[zlib.crc32(s.encode('utf-8'))] = s
    for i in range(1000):
        for fmt in ('%d', '%02d', '%03d'):
            names.setdefault(zlib.crc32((fmt % i).encode()), fmt % i)
    return names

def main():
    d = open(sys.argv[1], 'rb').read()
    names = load_names(sys.argv[2] if len(sys.argv) > 2 else None)
    assert d[:4] == b'AAMP'
    root_offset = struct.unpack_from('<I', d, 0x14)[0]  # root list, relative to the end of the 0x30-byte header
    root = 0x30 + root_offset
    def name(h): return names.get(h, f'{h:#010x}')

    def value(off, t):
        tn = TYPES[t] if t < len(TYPES) else str(t)
        if tn == 'bool': return bool(struct.unpack_from('<I', d, off)[0])
        if tn == 'f32': return round(struct.unpack_from('<f', d, off)[0], 5)
        if tn in ('int',): return struct.unpack_from('<i', d, off)[0]
        if tn == 'u32': return struct.unpack_from('<I', d, off)[0]
        n = {'vec2': 2, 'vec3': 3, 'vec4': 4, 'color': 4, 'quat': 4}.get(tn)
        if n: return [round(x, 5) for x in struct.unpack_from('<%df' % n, d, off)]
        if tn.startswith('str'): return d[off:d.index(b'\0', off)].decode('utf-8', 'replace')
        if tn.startswith('curve'):
            return f'curve x{tn[-1]}'
        if tn.startswith('buf'):
            count = struct.unpack_from('<I', d, off - 4)[0]
            fmt = {'buf_int': 'i', 'buf_f32': 'f', 'buf_u32': 'I'}.get(tn)
            return list(struct.unpack_from('<%d%s' % (count, fmt), d, off)) if fmt else f'{count} bytes'
        return '?'

    def plist(off, depth):
        h, w = struct.unpack_from('<II', d, off)
        lists_off = off + (w & 0xffff) * 4
        nlists = w >> 16
        w2 = struct.unpack_from('<I', d, off + 8)[0]
        objs_off = off + (w2 & 0xffff) * 4
        nobjs = w2 >> 16
        print('  ' * depth + f'list {name(h)}')
        for i in range(nobjs):
            o = objs_off + i * 8
            oh, ow = struct.unpack_from('<II', d, o)
            p_off = o + (ow & 0xffff) * 4
            n = ow >> 16
            print('  ' * (depth + 1) + f'obj {name(oh)}')
            for j in range(n):
                p = p_off + j * 8
                ph, pw = struct.unpack_from('<II', d, p)
                print('  ' * (depth + 2) + f'{name(ph)} = {value(p + (pw & 0xffffff) * 4, pw >> 24)}')
        for i in range(nlists):
            plist(lists_off + i * 12, depth + 1)

    plist(root, 0)

main()
