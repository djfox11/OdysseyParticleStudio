"""Disassemble NSO functions by symbol: nso_disasm.py <nso> <symbol regex> [max functions]

Loads the segments at their memory offsets, reads the dynamic symbol table, and prints AArch64 disassembly (capstone)
of each matching function. ADRP-based addresses are resolved and annotated with the symbol or the float/u32 found there;
branch targets are named.
"""
import re, struct, sys
import capstone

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

def load(path):
    d = open(path, 'rb').read()
    assert d[:4] == b'NSO0'
    flags = struct.unpack_from('<I', d, 0xC)[0]
    segments = []
    for s in range(3):
        foff, moff, dsize = struct.unpack_from('<III', d, 0x10 + s*0x10)
        csize = struct.unpack_from('<I', d, 0x60 + s*4)[0]
        seg = d[foff:foff+csize]
        segments.append((moff, lz4(seg, dsize) if flags & (1 << s) else seg))
    bss = struct.unpack_from('<I', d, 0x3C)[0]
    end = max(m + len(b) for m, b in segments) + bss
    image = bytearray(end)
    for moff, blob in segments:
        image[moff:moff+len(blob)] = blob
    return bytes(image), segments

def symbols(image):
    mod0 = struct.unpack_from('<I', image, 4)[0]
    assert image[mod0:mod0+4] == b'MOD0'
    dyn = mod0 + struct.unpack_from('<i', image, mod0 + 4)[0]
    tags = {}
    i = dyn
    while True:
        tag, val = struct.unpack_from('<qQ', image, i); i += 16
        if tag == 0: break
        tags.setdefault(tag, val)
    strtab, symtab = tags[5], tags[6]
    syms = []
    p = symtab
    while p < strtab:
        name, info, other, shndx, value, size = struct.unpack_from('<IBBHQQ', image, p); p += 24
        if value and name:
            n = image[strtab+name:image.index(b'\0', strtab+name)].decode('ascii', 'replace')
            syms.append((value, size, n))
    return syms

def main():
    image, segments = load(sys.argv[1])
    if sys.argv[2].startswith('@'):
        # nso_disasm.py <nso> @<address> [count]: dump data as u32/float, and doubles.
        addr = int(sys.argv[2][1:], 16)
        for i in range(int(sys.argv[3]) if len(sys.argv) > 3 else 8):
            a = addr + i * 8
            lo, hi = struct.unpack_from('<II', image, a)
            print(f'{a:#x}: {lo:#010x} {hi:#010x}  f=({struct.unpack_from("<f", image, a)[0]:g}, {struct.unpack_from("<f", image, a + 4)[0]:g})  d={struct.unpack_from("<d", image, a)[0]:g}')
        return
    syms = symbols(image)
    if sys.argv[2].startswith('xref:'):
        # nso_disasm.py <nso> xref:<symbol regex>: functions containing a BL/B to the matching symbols.
        pat = re.compile(sys.argv[2][5:])
        targets = {v: n for v, s, n in syms if pat.search(n)}
        funcs = sorted((v, s, n) for v, s, n in syms if s)
        import bisect
        starts = [f[0] for f in funcs]
        text_end = segments[0][0] + len(segments[0][1])
        for pc in range(0, text_end, 4):
            w = struct.unpack_from('<I', image, pc)[0]
            if w >> 26 not in (0b100101, 0b000101):
                continue
            imm = w & 0x3FFFFFF
            if imm & 0x2000000: imm -= 0x4000000
            t = pc + imm * 4
            if t in targets:
                i = bisect.bisect_right(starts, pc) - 1
                caller = funcs[i][2] if i >= 0 and pc < funcs[i][0] + funcs[i][1] else '?'
                print(f'{pc:#x} -> {targets[t]}  in {caller}')
        return
    by_addr = {}
    for v, s, n in syms: by_addr.setdefault(v, n)
    text_end = segments[0][0] + len(segments[0][1])
    pat = re.compile(sys.argv[2])
    limit = int(sys.argv[3]) if len(sys.argv) > 3 else 5
    md = capstone.Cs(capstone.CS_ARCH_ARM64, capstone.CS_MODE_ARM)
    shown = 0
    for value, size, name in sorted(syms):
        if not pat.search(name) or value >= text_end or not size: continue
        shown += 1
        if shown > limit: break
        print(f'\n==== {name} @ {value:#x} ({size} bytes)')
        pages = {}
        for ins in md.disasm(image[value:value+size], value):
            note = ''
            ops = ins.op_str
            if ins.mnemonic == 'adrp':
                reg, imm = ops.split(', #')
                pages[reg] = int(imm, 16)
            elif ins.mnemonic in ('ldr', 'add', 'ldrsw', 'ldp', 'ldur') and ':' not in ops:
                m = re.match(r'(\w+), \[?(\w+)(?:, #(-?0x[0-9a-f]+|-?\d+))?', ops)
                if m and m.group(2) in pages:
                    addr = pages[m.group(2)] + (int(m.group(3), 0) if m.group(3) else 0)
                    if addr in by_addr:
                        note = by_addr[addr]
                    elif addr + 8 <= len(image):
                        f = struct.unpack_from('<f', image, addr)[0]
                        u = struct.unpack_from('<I', image, addr)[0]
                        s = image[addr:addr+40].split(b'\0')[0]
                        note = f'[{addr:#x}] f={f:g} u={u:#x}'
                        if len(s) > 3 and all(32 <= c < 127 for c in s): note += f' "{s.decode()}"'
                        if ins.mnemonic in ('ldp',) or m.group(1).startswith('q'):
                            note += ' next=' + ' '.join(f'{x:g}' for x in struct.unpack_from('<4f', image, addr))
            elif ins.mnemonic in ('bl', 'b') and ops.startswith('#'):
                t = int(ops[1:], 16)
                note = by_addr.get(t, '')
            print(f'  {ins.address:#x}: {ins.mnemonic:8} {ops}' + (f'   ; {note}' if note else ''))

main()
