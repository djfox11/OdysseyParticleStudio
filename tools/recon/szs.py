"""Minimal Yaz0 + SARC unpacker: szs.py <in.szs> <outdir>"""
import os, struct, sys

def yaz0(data):
    assert data[:4] == b'Yaz0'
    size = struct.unpack('>I', data[4:8])[0]
    out = bytearray(size); src = 16; dst = 0
    while dst < size:
        code = data[src]; src += 1
        for _ in range(8):
            if dst >= size: break
            if code & 0x80:
                out[dst] = data[src]; dst += 1; src += 1
            else:
                b1, b2 = data[src], data[src+1]; src += 2
                dist = ((b1 & 0xF) << 8 | b2) + 1
                n = b1 >> 4
                if n == 0: n = data[src] + 0x12; src += 1
                else: n += 2
                for _ in range(n):
                    out[dst] = out[dst - dist]; dst += 1
            code <<= 1
    return bytes(out)

def sarc(data):
    assert data[:4] == b'SARC'
    bom = data[6:8]; e = '<' if bom == b'\xff\xfe' else '>'
    data_off = struct.unpack(e+'I', data[0xC:0x10])[0]
    sfat = 0x14
    count = struct.unpack(e+'H', data[sfat+6:sfat+8])[0]
    nodes = sfat + 0xC
    sfnt = nodes + count*16
    names = sfnt + 8
    for i in range(count):
        h, attr, s, en = struct.unpack(e+'IIII', data[nodes+i*16:nodes+i*16+16])
        name = ''
        if attr & 0x01000000:
            no = names + (attr & 0xFFFF)*4
            name = data[no:data.index(b'\0', no)].decode('utf-8')
        yield name or f'{h:08x}.bin', data[data_off+s:data_off+en]

if __name__ == '__main__':
    d = open(sys.argv[1], 'rb').read()
    if d[:4] == b'Yaz0': d = yaz0(d)
    os.makedirs(sys.argv[2], exist_ok=True)
    for name, blob in sarc(d):
        p = os.path.join(sys.argv[2], name)
        os.makedirs(os.path.dirname(p), exist_ok=True)
        open(p, 'wb').write(blob)
        print(f'{len(blob):>10}  {blob[:4]!r}  {name}')
