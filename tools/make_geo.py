#!/usr/bin/env python3
"""Makes shared/geo.json: outlines of states, provinces and a few cities for the picker map. Input: Natural Earth 1:10m (public domain).

  make_geo.py <folder with ne_10m_admin_1_states_provinces.* and ne_10m_populated_places_simple.*>
Only run when the outlines should change; the result is committed. "code" and "num" are what the navigation card calls a state.
"""
import json, math, os, struct, sys
CODES = [l.split('|') for l in '''1|AL|US-AL|2|AK|US-AK|4|AZ|US-AZ|5|AR|US-AR|6|CA|US-CA|8|CO|US-CO|9|CT|US-CT|10|DE|US-DE|11|DC|US-DC|12|FL|US-FL|13|GA|US-GA|15|HI|US-HI|16|ID|US-ID|17|IL|US-IL|18|IN|US-IN|19|IA|US-IA
20|KS|US-KS|21|KY|US-KY|22|LA|US-LA|23|ME|US-ME|24|MD|US-MD|25|MA|US-MA|26|MI|US-MI|27|MN|US-MN|28|MS|US-MS|29|MO|US-MO|30|MT|US-MT|31|NE|US-NE|32|NV|US-NV|33|NH|US-NH|34|NJ|US-NJ|35|NM|US-NM|36|NY|US-NY
37|NC|US-NC|38|ND|US-ND|39|OH|US-OH|40|OK|US-OK|41|OR|US-OR|42|PA|US-PA|44|RI|US-RI|45|SC|US-SC|46|SD|US-SD|47|TN|US-TN|48|TX|US-TX|49|UT|US-UT|50|VT|US-VT|51|VA|US-VA|53|WA|US-WA|54|WV|US-WV|55|WI|US-WI|56|WY|US-WY
72|PR|US-PR|80|AB|CA-AB|81|BC(CAN)|CA-BC|82|MB|CA-MB|83|NB|CA-NB|84|NL(CAN)|CA-NL|85|NS|CA-NS|86|NT|CA-NT|87|NU|CA-NU|88|ON|CA-ON|89|PE|CA-PE|90|QC|CA-QC|91|SK|CA-SK|92|YT|CA-YT
101|Ags|MX-AGU|102|BC(MEX)|MX-BCN|103|BCS|MX-BCS|104|Camp|MX-CAM|105|Chis|MX-CHP|106|Chih|MX-CHH|107|Coah|MX-COA|108|Col|MX-COL|109|CDMX|MX-DIF|110|Dgo|MX-DUR|111|Gto|MX-GUA|112|Gro|MX-GRO|113|Hgo|MX-HID|114|Jal|MX-JAL
115|Edomex|MX-MEX|116|Mich|MX-MIC|117|Mor|MX-MOR|118|Nay|MX-NAY|119|NL(MEX)|MX-NLE|120|Oax|MX-OAX|121|Pue|MX-PUE|122|Qro|MX-QUE|123|QRoo|MX-ROO|124|SLP|MX-SLP|125|Sin|MX-SIN|126|Son|MX-SON|127|Tab|MX-TAB
128|Tamps|MX-TAM|129|Tlax|MX-TLA|130|Ver|MX-VER|131|Yuc|MX-YUC|132|Zac|MX-ZAC'''.splitlines()]
CODES = {r[i + 2]: (int(r[i]), r[i + 1]) for r in CODES for i in range(0, len(r), 3)}
NAMES = {'MX-DIF': 'Ciudad de México', 'MX-MEX': 'Estado de México', 'US-DC': 'District of Columbia'}


def dbf(p):
    d = open(p, 'rb').read(); n, h, r = struct.unpack_from('<IHH', d, 4); F = []; o = 32; at = 1
    while d[o] != 13: F.append((d[o:o + 11].split(b'\0')[0].decode().lower(), at, d[o + 16])); at += d[o + 16]; o += 32
    return [{f: d[h + i * r + a:h + i * r + a + l].decode('utf-8', 'replace').strip(' \0') for f, a, l in F} for i in range(n)]


def shp(p):
    d = open(p, 'rb').read(); o = 100; out = []
    while o < len(d):
        l = struct.unpack_from('>I', d, o + 4)[0] * 2; q = o + 8; t = struct.unpack_from('<i', d, q)[0]; o = q + l
        if t == 1: out.append(struct.unpack_from('<2d', d, q + 4)); continue
        if t != 5: out.append([]); continue
        np, n = struct.unpack_from('<2i', d, q + 36); parts = list(struct.unpack_from('<%di' % np, d, q + 44)) + [n]; v = struct.unpack_from('<%dd' % (2 * n), d, q + 44 + 4 * np)
        out.append([[(v[2 * i], v[2 * i + 1]) for i in range(a, b)] for a, b in zip(parts, parts[1:])])
    return out


def simplify(p, tol):
    keep = {0, len(p) - 1}; mid = max(range(len(p)), key=lambda i: math.dist(p[i], p[0])); keep.add(mid); st = [(0, mid), (mid, len(p) - 1)]; k = math.cos(math.radians(p[0][1]))
    while st:
        i, j = st.pop(); (ax, ay), (bx, by) = p[i], p[j]; dx, dy = (bx - ax) * k, by - ay; n = dx * dx + dy * dy; best, at = tol, None
        for x in range(i + 1, j):
            qx, qy = (p[x][0] - ax) * k, p[x][1] - ay; t = max(0, min(1, (qx * dx + qy * dy) / n)) if n else 0; e = math.hypot(qx - t * dx, qy - t * dy)
            if e > best: best, at = e, x
        if at: keep.add(at); st += [(i, at), (at, j)]
    return [p[i] for i in sorted(keep)]


area = lambda r: abs(sum(a[0] * b[1] - b[0] * a[1] for a, b in zip(r, r[1:]))) / 2


def main(d):
    states = []
    for r, g in zip(dbf(d + '/ne_10m_admin_1_states_provinces.dbf'), shp(d + '/ne_10m_admin_1_states_provinces.shp')):
        iso = r['iso_3166_2'].rstrip('~') if r['admin'] != 'Puerto Rico' else 'US-PR'
        if iso not in CODES: continue
        num, code = CODES[iso]; big = max(area(x) for x in g); north = iso in ('CA-NU', 'CA-NT', 'US-AK', 'CA-YT')
        out = []
        for x in g:
            x = [p for p in x if p[0] < 0] if iso == 'US-AK' else x                       # the Aleutians beyond 180 are not on the card
            if len(x) < 4 or area(x) < (0.3 if north else 0.02 if iso[:2] == 'CA' else 0.003) and area(x) < big: continue
            x = simplify(x, 0.06 if north else 0.02); out.append([round(c * 1000) for p in x for c in p])
        old = next((s for s in states if s['code'] == code), None)
        if old: old['rings'] += out
        else: states.append(dict(num=num, code=code, name=NAMES.get(iso, r['name']), country=iso[:2], rings=out))
    miss = {c for _, c in CODES.values()} - {s['code'] for s in states}
    if miss: sys.exit('missing: %s' % miss)
    cities = []
    for r, g in zip(dbf(d + '/ne_10m_populated_places_simple.dbf'), shp(d + '/ne_10m_populated_places_simple.shp')):
        if r['adm0_a3'] not in ('USA', 'CAN', 'MEX', 'PRI') or int(float(r['pop_max'] or 0)) < 50000: continue
        cities.append([r['name'], round(g[1], 3), round(g[0], 3), int(float(r['pop_max'])) // 1000])
    cities.sort(key=lambda c: -c[3]); states.sort(key=lambda s: s['num'])
    p = os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', 'shared', 'geo.json')
    with open(p, 'w', encoding='utf-8') as f: json.dump(dict(source='Natural Earth 1:10m, public domain', states=states, cities=cities), f, ensure_ascii=False, separators=(',', ':'))
    print(len(states), 'states', sum(len(r) // 2 for s in states for r in s['rings']), 'points', len(cities), 'cities', os.path.getsize(p), 'bytes')


main(sys.argv[1])
