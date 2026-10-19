"""agl shader source archive (AAHS .sharc) dump: sharc.py <in.sharc> <outdir>

Writes each embedded GLSL source as <outdir>/<name>, and programs.txt listing each program's macros and uniform
blocks. Sources are game data: keep the output local.
"""
import os, re, struct, sys

def sources(data):
    # Each source record: u32 record size, u32 name length, u32 text length, u32 (larger) length, name\0, text.
    for m in re.finditer(rb'[A-Za-z0-9_]+\.glsl\x00', data):
        start = m.start()
        size, name_len, text_len, _ = struct.unpack('<IIII', data[start - 16:start])
        name = data[start:start + name_len - 1].decode()
        if name_len != len(m.group()) or size < name_len + text_len:
            continue
        text = data[start + name_len:start + name_len + text_len]
        yield name, text

def strings(data, lo, hi):
    return [s.decode() for s in re.findall(rb'[A-Za-z_][A-Za-z0-9_\[\]]{2,}', data[lo:hi])]

if __name__ == '__main__':
    data = open(sys.argv[1], 'rb').read()
    assert data[:4] == b'AAHS'
    out = sys.argv[2]
    os.makedirs(out, exist_ok=True)
    first = None
    for name, text in sources(data):
        first = first or data.find(name.encode()) - 16
        with open(os.path.join(out, name), 'wb') as f:
            f.write(text.replace(b'\r\n', b'\n'))
        print(f'{len(text):>8}  {name}')
    # The program table precedes the sources; its strings show program names, macros and uniforms.
    with open(os.path.join(out, 'programs.txt'), 'w', encoding='utf-8') as f:
        f.write('\n'.join(strings(data, 0, first or len(data))))
