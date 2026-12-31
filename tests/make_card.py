#!/usr/bin/env python3
"""Makes a small made-up navigation card for the tests and the pictures in the README:  make_card.py <folder>
The file formats are the car's, the content is invented: roads are lines between the cities of shared/geo.json, places have names like
"Cafe 12 of Illinois". Nothing on it comes from a real card. Needs only Python 3.8 or later. Map tiles are packed without compression, so that
every Python makes the same bytes; search blocks are compressed, and the tests compare those unpacked."""
import json, math, os, random, shutil, struct, sys, zlib
HERE = os.path.dirname(os.path.abspath(__file__)); U = 360000
geo = json.load(open(os.path.join(HERE, '..', 'shared', 'geo.json'), encoding='utf-8'))
AREA = (-61920000, 2280000, -15840000, 33000000)
le32, le16 = (lambda v: struct.pack('<I', v & 0xffffffff)), (lambda v: struct.pack('<H', v))
rnd = random.Random(80)


def stored(d):
    """a zlib stream of plain blocks"""
    o = b'\x78\x01'
    for i in range(0, len(d), 65535): p = d[i:i + 65535]; o += bytes([i + 65535 >= len(d)]) + struct.pack('<HH', len(p), len(p) ^ 0xffff) + p
    return o + struct.pack('>I', zlib.adler32(d))


def write(root, name, data):
    p = os.path.join(root, *name.split('/')); os.makedirs(os.path.dirname(p), exist_ok=True)
    with open(p, 'wb') as f: f.write(data)
    os.utime(p, (1700000000, 1700000000))


# --- roads: every city to its nearest neighbours, a little bent
def roads():
    c = [(r[0], r[1], r[2], r[3]) for r in geo['cities']]; out = set()
    for i, a in enumerate(c):
        d = sorted((math.hypot((a[1] - b[1]) * 1.3, a[2] - b[2]), j) for j, b in enumerate(c) if j != i)
        for k, (dist, j) in enumerate(d[:4]):
            if dist < 9: out.add((min(i, j), max(i, j), k > 1))
    res = []
    for i, j, small in sorted(out):
        a, b = c[i], c[j]; n = 60; w = ((i * 7 + j * 13) % 11 - 5) / 60
        pts = []
        for s in range(n + 1):
            t = s / n; bend = math.sin(t * math.pi) * w + math.sin(t * 9 + i) * 0.012 * math.sin(t * math.pi); dx, dy = b[2] - a[2], b[1] - a[1]
            pts.append(((a[2] + dx * t - dy * bend) * U, (a[1] + dy * t + dx * bend) * U))
        res.append((5 if small else 0, pts))
    return res


LEVELS = {0: (1, 1, 1, 1, 2, 2), 1: (1, 1, 1, 1, 4, 4), 2: (1, 1, 1, 1, 8, 8), 3: (1, 1, 2, 2, 8, 8), 4: (1, 1, 4, 2, 8, 8), 5: (2, 1, 4, 4, 8, 8), 6: (2, 2, 4, 4, 16, 8), 7: (4, 2, 8, 8, 8, 8)}
NORM = 4000
BLANK = '1200000078da63600083ff0c50c0c804000b0b0103'      # a tile with nothing on it


def tile_bytes(parts):
    """one tile: head, then the roads in one class list"""
    body = b''; ms = []
    for cls, pts in parts:
        p = b''.join(le16(x) + le16(y) for x, y in pts); size = 10 + 6 + len(p)
        ms.append(le32(size // 2 << 14 | 1 << 6 | 5) + le16(0x8000) + le16(0) + le16(cls << 12) + le32(len(pts)) + le16(6) + p)
    r = 16; head = le32(0) + bytes(3) + bytes([r // 2]) + bytes(8)
    sec = le16(0x8000 | 0x4000 | 1 << 10); cls = le32((2 + 6) // 2) + le16(len(ms))
    d = head + sec + cls + le16(7) + b''.join(ms)      # 7: no node, no length, no direction fields
    d += bytes(rnd.randrange(256) for _ in range(80))      # what else a tile holds; the app never reads it
    return le32(len(d)) + stored(d)


def road_map(root, all_roads):
    blank = bytes.fromhex(BLANK)
    files = [bytearray(), bytearray(blank + bytes(27)), bytearray(blank + bytes(27)), bytearray(blank + bytes(27))]
    tab = bytearray(12 + 20 * 8); tables = []; bsw, bw = 12, 8
    struct.pack_into('<3H', tab, 4, bsw // 2, bw // 2, len(LEVELS))
    for l, n in LEVELS.items():
        nx, ny = n[0] * n[2] * n[4], n[1] * n[3] * n[5]; w = (AREA[2] - AREA[0]) // nx; h = (AREA[3] - AREA[1]) // ny; cells = {}
        for cls, pts in all_roads:
            if l < 3 and cls: continue
            run, cell = [], None
            for (ax, ay), (bx, by) in zip(pts, pts[1:]):
                k = max(1, int(max(abs(bx - ax) / w, abs(by - ay) / h) * 4))
                for s in range(k + 1):
                    x, y = ax + (bx - ax) * s / k, ay + (by - ay) * s / k; c = (int((x - AREA[0]) // w), int((y - AREA[1]) // h))
                    if c != cell:
                        if cell and len(run) > 1: cells.setdefault(cell, []).append((cls, run))
                        run = run[-1:] if cell and run else []; cell = c
                        if run:      # the last point of the neighbour, moved to the edge of this tile
                            px, py = run[0][2], run[0][3]; run = [(px, py, px, py)]
                    run.append((x, y, x, y))
            if cell and len(run) > 1: cells.setdefault(cell, []).append((cls, run))
        fil = 1 if l < 6 else l - 4; off_level = len(tab); tab += bytes(bsw * n[0] * n[1])
        struct.pack_into('<H6B6H', tab, 12 + 20 * l, l << 11, *[v - 1 for v in n], 0, NORM, NORM, 0, 0, off_level // 2)
        for bs in range(n[0] * n[1]):
            at = len(tab); tab += bytes(bw * n[2] * n[3])
            struct.pack_into('<HHIH', tab, off_level + bs * bsw, 0, fil, at // 2, bw * n[2] * n[3] // 2)
            for b in range(n[2] * n[3]):
                X, Y = bs % n[0] * n[2] + b % n[2], bs // n[0] * n[3] + b // n[2]; t = le32(0); some = False
                for i in range(n[4] * n[5]):
                    x, y = X * n[4] + i % n[4], Y * n[5] + i // n[4]; c = cells.get((x, y))
                    if not c: t += le32(0) + le32(21 | 1 << 24); continue
                    some = True; f = files[fil]; f += bytes(-len(f) % 4); q = len(f)
                    x0, y0 = AREA[0] + x * w, AREA[1] + y * h; fx = lambda v, o, z: max(0, min(NORM, round((v - o) * NORM / z)))
                    d = tile_bytes([(cls, [(fx(p[0], x0, w), fx(p[1], y0, h)) for p in run]) for cls, run in c]); f += d
                    t += le32(q // 2) + le32(len(d) | 1 << 24)
                if some: tables.append((at + b * bw, t))
                else: struct.pack_into('<IH', tab, at + b * bw, 0xffffffff, 2)
    head = bytearray(0x240); head[:20] = b'FORMAT_VERSION_1.2.3'; s = b'DATA_VERSION_2020.02.03.1'; head[0x40:0x40 + len(s)] = s
    struct.pack_into('<4i', head, 0x80, *AREA); struct.pack_into('<H', head, 0xa2, 3)
    struct.pack_into('<IH', head, 0x200, 0x240 // 4, len(tab) // 2)
    pos = 0x240 + len(tab); out = bytearray()
    for q, t in tables:
        out += bytes(-(pos + len(out)) % 4); struct.pack_into('<IH', tab, q, (pos + len(out)) // 2, len(t) // 2); out += t
    files[0] = head + tab + out
    for i, f in enumerate(files): write(root, 'Data/Nation/NA/Map/VIT_NA.hafp' + ('%02d' % i if i else ''), bytes(f))


# --- search
STATES = ['IL', 'IN', 'IA', 'WI', 'MO']; MB = 1 << 20


class SFile:
    """a search file as blocks; what is never written is zeros"""
    def __init__(self, size): self.size = size; self.b = {}
    def put(self, at, d):
        while d:
            k, o = divmod(at, 4096); n = min(len(d), 4096 - o); b = self.b.setdefault(k, bytearray(4096)); b[o:o + n] = d[:n]; at += n; d = d[n:]
    def head(self, names_at, names_size, tables):
        """the frame: names, then tables [(kind, [entry of 20 numbers in bytes])]"""
        self.put(0, b'HAFS'); self.put(0xc4, le32(0x400 // 2)); self.put(0x400, bytes(28) + b'STRG' + le32(names_size // 2) + le32((names_at - 4 - 0x400) // 2))
        self.put(0xc8, le32(len(tables)) + le32(64 // 2) + le32(0x800 // 2) + (le32(0xffffffff) + le32(0) + le32(0)) * 5)
        for i, (kind, ents) in enumerate(tables):
            q = 0x1000 + i * 0x400; self.put(0x800 + 64 * i, kind + bytes(4) + b'OFST' + bytes(36) + le32(q // 2))
            self.put(q, le32(0) + le32(len(ents)) + le32(84 // 2) + le32(16 // 2))
            for k, e in enumerate(ents): self.put(q + 16 + 84 * k, b'E%03d' % k + b''.join(le32(v // 2) for v in e))
    def plain(self):
        n = (self.size + 4095) // 4096; return b''.join(bytes(self.b.get(i, bytes(4096))) for i in range(n))[:self.size]
    def packed(self):
        n = (self.size + 4095) // 4096; start = (32 + 6 * n + 2 + 3) // 4 * 4; out = bytearray(); tab = b''; seen = {}
        for i in range(n):
            d = bytes(self.b.get(i, bytes(4096)))[:self.size - i * 4096]
            if d not in seen: out += bytes(-len(out) % 4); z = zlib.compress(d, 9); seen[d] = (start + len(out), len(z)); out += z
            tab += le32(seen[d][0] // 4) + le16(seen[d][1])
        h = b'HAFZ' + le32(10100) + struct.pack('<Q', self.size) + le16(n & 0xffff) + le16(2048) + le16(1) + le16(n >> 16) + bytes(8)
        return (h + tab + le16(self.size - (n - 1) * 4096)).ljust(start, b'\0') + bytes(out)


def entry(**k):
    v = [0] * 20
    for a, x in k.items(): v[int(a[1:])] = x
    return v


def search(root):
    S = 'Data/Nation/NA/Search/'; N0, N1 = 0x10000, 24 * MB; R0, R1, R2, END = 26 * MB, 30 * MB, 34 * MB, 48 * MB + 1000
    F = {k: SFile(END) for k in ('CommonPOI', 'AddressPOI', 'InterPOI', 'CityPOI', 'PostalCodePOI')}; place = {k: N0 + 16 for k in F}
    num = {s['code']: s['num'] for s in geo['states']}; full = {s['code']: s['name'] for s in geo['states']}

    def name(f, si, text):      # names of a state lie together, 4 MB for each
        a = max(place[f], N0 + si * 4 * MB + 1 * MB) if place[f] < N0 + si * 4 * MB else place[f]; d = text.encode()[:250]; d = bytes([len(d), 1]) + d; d += bytes(len(d) % 2)
        F[f].put(a, d); place[f] = a + len(d) + 900; return (a - N0) // 2
    rec = {k: R0 for k in F}; sub = {k: R1 for k in F}; zips = b''
    for si, c in enumerate(STATES):
        rows = {k: b'' for k in ('DSRC', 'DSTL', 'DSRT', 'DSIT', 'DSCT')}; full_name = full[c]
        for f in F: rec[f] = max(rec[f], R0 + si * MB // 2); sub[f] = max(sub[f], R1 + si * MB // 2)
        for i in range(150):
            nm = name('CommonPOI', si, 'Cafe %d of %s' % (i, full_name)); st = name('CommonPOI', si, '%d Main Street' % i); ph = name('CommonPOI', si, '555%07d' % (si * 1000 + i))
            key = le32(900000 + i) + le32(si); a = rec['CommonPOI']; r = (a - R0) // 2
            F['CommonPOI'].put(a, key + le32(0) + le16(1 << 0 | 1 << 1 | 1 << 2 | 1 << 4 | 1 << 7 | 1 << 9) + b'\x03abc' + le32(st) + le32(ph) + le16(i % 9) + b'\x01' + le32(nm)); rec['CommonPOI'] += 1200
            rows['DSRC'] += le32(r) + le32(nm) + key + bytes(6); rows['DSTL'] += le32(r) + le32(ph) + key + bytes(6)
            nm = name('AddressPOI', si, '%dth Avenue, %s' % (i, full_name)); g = i % 3; a = rec['AddressPOI']; r = (a - R0) // 2; b = le32(7) + le32(8) + le32(num[c] * 1000000 + i) + le32(nm) + le16(g)
            for j in range(g):
                q = sub['AddressPOI']; F['AddressPOI'].put(q, bytes([i % 250 + 1]) * 40); sub['AddressPOI'] += 700
                b += le32(name('AddressPOI', si, 'Part %d' % j)) + le32((q - R1) // 2 if j else 0xffffffff) + le16(20) + le16(0)
            F['AddressPOI'].put(a, b); rec['AddressPOI'] += 1300; rows['DSRT'] += le32(r) + le32(nm)
            nm = name('InterPOI', si, 'Road %d, %s' % (i, full_name)); a = rec['InterPOI']; r = (a - R0) // 2; ct = i % 2 + 1; q = sub['InterPOI']; sub['InterPOI'] += 900
            F['InterPOI'].put(q, b''.join(le32(i) + le32(j) + le32(name('InterPOI', si, 'Crossing %d' % j)) for j in range(ct)))
            F['InterPOI'].put(a, le32(nm) + le32((q - R1) // 2) + le16(ct * 6) + le16(ct)); rec['InterPOI'] += 1100; rows['DSIT'] += le32(r) + le32(nm)
            if i < 40:
                nm = name('CityPOI', si, 'Town %d, %s' % (i, full_name)); a = rec['CityPOI']; F['CityPOI'].put(a, le32(i) * 3 + le32(nm)); rec['CityPOI'] += 1000; rows['DSCT'] += le32((a - R0) // 2) + le32(nm)
                zips += le32(i) * 3 + le32(name('PostalCodePOI', si, '%05d' % (si * 1000 + i)))
        ix = SFile(2 * MB); at = 0x10000; tabs = []
        for k, (kind, d) in enumerate(rows.items()):
            tree = bytes(rnd.randrange(256) for _ in range(20000)); ix.put(at, tree); t = at; at += 32768; ix.put(at, d)
            tabs.append((kind.encode(), [entry(_3=t, _4=len(tree), _5=t, _9=2, _10=4, _14=t, _15=len(d), _16=at, _17=len(d) // (len(d) // (22 if k < 2 else 8)), _18=2)])); at += (len(d) + 8191) // 4096 * 4096
        ix.head(1 * MB, 1000, tabs); write(root, S + 'NA_%s_LE.ihafsz' % c, ix.packed())
        for e in ('hafscr', 'hafsgt'): write(root, S + 'NA_%s_LE.%s' % (c, e), (c + e).encode() * 700)
    for f, kinds in (('CommonPOI', [(b'PINR', 1)]), ('AddressPOI', [(b'PIST', 2)]), ('InterPOI', [(b'PIIT', 2)]), ('CityPOI', [(b'PICT', 1)]), ('PostalCodePOI', [])):
        tabs = [(k, [entry(_3=0x1000, _5=(R0, R1)[i]) for i in range(n)]) for k, n in kinds]
        if f == 'CommonPOI':
            for i, k in enumerate((b'DSAR', b'DSHW')): d = b'near you ' * 9000; F[f].put(N1 + 0x10000 + i * 0x40000, d); tabs.append((k, [entry(_3=0x1000, _4=40960, _5=N1 + 0x10000 + i * 0x40000, _9=2, _10=2, _14=0x1000, _15=len(d) - 40960, _16=N1 + 0x10000 + i * 0x40000 + 40960, _17=16, _18=2)]))
        if f == 'PostalCodePOI': F[f].put(R0, zips); tabs = [(b'DSZP', [entry(_3=0x1000, _5=R0, _14=0x1000, _15=len(zips), _16=R0, _17=16)])]
        F[f].head(N0, N1 - N0, tabs); write(root, S + f + ('.ihafs' if f in ('CommonPOI', 'CityPOI') else '.ihafsz'), F[f].plain() if f in ('CommonPOI', 'CityPOI') else F[f].packed())
    al = SFile(12 * MB); al.head(1 * MB, 1000, []); [al.put(i * 100000, b'everything at once' * 50) for i in range(20, 120)]; write(root, S + 'NA_ALL_LE.ihafsz', al.packed())
    rows = ['#num|code'] + ['%d|%s|NA_%s_LE.ihafsz|1|2|%s' % (num[c], c, c, full[c]) for c in STATES] + ['999999999|~|NA_ALL_LE.ihafsz|1|2|United States', '1|2|CommonPOI.ihafs|x', '']
    write(root, S + 'ihafs.info', b'\xef\xbb\xbf' + '\r\n'.join(rows).encode()); write(root, S + 'ihafs_FUEL.info', b'\xef\xbb\xbf' + '\r\n'.join(rows[:6] + ['']).encode())
    write(root, S + 'VIT_NA.hafpor', b'along the route ' * 20000); write(root, S + 'NA.hafird', b'ird' * 9000)


def main(root):
    if os.path.isdir(root): shutil.rmtree(root)
    noise = lambda n: bytes(rnd.randrange(256) for _ in range(n))
    road_map(root, roads()); search(root); M = 'Data/Nation/NA/'
    for n, k in {'Bin/AppNavi': 90000, 'Bin/AppNavi.sign': 256, 'Bin/localization/AppNavi_en.qm': 5000, 'Lib/libiEngine2.so': 70000, 'Lib/libHafAuth3.so': 9000, 'Text.Info': 40, M + 'Map/VIT_NA.hafr': 30000, M + 'Map/VIT_NA.haftlt': 20000,
                 M + 'Map/VIT_NA_3D_MODEL_SYM.hafmma': 8000, M + 'Map/MAPMODULE.bin': 700, M + 'Map/VIT_NA_3D_Landmark.hafmma': 250000, M + 'Map/VIT_NA.haftpt': 300000, M + 'Map/VIT_NA.haftpt01': 300000, M + 'Map/VIT_NA.hafaip': 200000,
                 M + 'RES20/SKIN/DEM.bin/dem1': 150000, M + 'RES20/SKIN/arrow.png': 3000, M + 'PRM20H/VIT_NA_JunctionView.hafmma': 160000, M + 'PRM20H/other.bin': 5000, M + 'PRM20K/pictures.bin': 90000, 'ASR/en/words.bin': 220000,
                 'HU/rootfs/part1.bin': 400000, 'HU/rootfs/part2.bin': 300000, 'essentials/tool': 5000, 'IBOX.tar': 100000, 'AppUpgrade': 9000, 'DH.ver': 20, '.lge.upgrade_enc.xml': 900, 'g80apps/hello/app.bin': 12000, 'Documents/note.txt': 10}.items(): write(root, n, noise(k))
    write(root, '.lge.upgrade.xml', b'<?xml version="1.0"?><update><version>TEST.USA.SOP.00.001</version></update>')


if __name__ == '__main__': main(sys.argv[1])
