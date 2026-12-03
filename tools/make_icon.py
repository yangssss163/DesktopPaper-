"""Generate app.ico (PNG-compressed ICO, no external deps)."""
import math, os, struct, zlib

SIZES = [16, 24, 32, 48, 64, 128, 256]
SS = 4  # supersampling

BG_TOP = (0x6E, 0x8E, 0xFF)
BG_BOT = (0x3B, 0x51, 0xC4)
FG = (0xFF, 0xFF, 0xFF)


def render(size):
    n = size * SS
    acc = [[[0.0, 0.0, 0.0, 0.0] for _ in range(size)] for _ in range(size)]

    pad = n * 0.03
    w = n - 2 * pad          # card box side
    rad = w * 0.26           # corner radius
    c = w / 2.0              # center in box space
    ring_r = w * 0.285
    ring_w = w * 0.078
    gap_a = math.radians(-52)
    gap_b = math.radians(-4)

    # arrow head at the open end of the ring, pointing clockwise (tangential)
    tip = (c + ring_r * math.cos(gap_b), c + ring_r * math.sin(gap_b))
    tang = (-math.sin(gap_b), math.cos(gap_b))
    nrm = (math.cos(gap_b), math.sin(gap_b))
    hl = w * 0.20
    hw = w * 0.118
    p1 = tip
    p2 = (tip[0] - tang[0] * hl + nrm[0] * hw, tip[1] - tang[1] * hl + nrm[1] * hw)
    p3 = (tip[0] - tang[0] * hl - nrm[0] * hw, tip[1] - tang[1] * hl - nrm[1] * hw)

    def in_tri(px, py):
        d1 = (px - p2[0]) * (p1[1] - p2[1]) - (p1[0] - p2[0]) * (py - p2[1])
        d2 = (px - p3[0]) * (p2[1] - p3[1]) - (p2[0] - p3[0]) * (py - p3[1])
        d3 = (px - p1[0]) * (p3[1] - p1[1]) - (p3[0] - p1[0]) * (py - p1[1])
        neg = (d1 < 0) or (d2 < 0) or (d3 < 0)
        pos = (d1 > 0) or (d2 > 0) or (d3 > 0)
        return not (neg and pos)

    def in_card(px, py):
        qx = min(max(px, rad), w - rad)
        qy = min(max(py, rad), w - rad)
        return (px - qx) ** 2 + (py - qy) ** 2 <= rad * rad

    for by in range(n):
        for bx in range(n):
            px = bx + 0.5 - pad
            py = by + 0.5 - pad
            ox, oy = bx // SS, by // SS
            if not in_card(px, py):
                continue
            t = py / w
            bg = [BG_TOP[i] + (BG_BOT[i] - BG_TOP[i]) * t for i in range(3)]

            dx, dy = px - c, py - c
            dist = math.hypot(dx, dy)
            ang = math.atan2(dy, dx)
            on_ring = abs(dist - ring_r) <= ring_w / 2 and not (gap_a < ang < gap_b)
            col = FG if (on_ring or in_tri(px, py)) else bg
            cell = acc[oy][ox]
            cell[0] += col[0]
            cell[1] += col[1]
            cell[2] += col[2]
            cell[3] += 255.0

    rows = []
    total = SS * SS
    for y in range(size):
        row = bytearray()
        for x in range(size):
            r_, g_, b_, a_ = acc[y][x]
            a = int(round(a_ / total))
            if a <= 0:
                row += b"\x00\x00\x00\x00"
            else:
                # un-premultiply nothing (we stored plain color sums over covered samples)
                k = a_ / 255.0
                row += bytes(
                    (
                        min(255, int(round(r_ / k))),
                        min(255, int(round(g_ / k))),
                        min(255, int(round(b_ / k))),
                        min(255, a),
                    )
                )
        rows.append(bytes(row))
    return rows


def to_png(size, rows):
    raw = b"".join(b"\x00" + r for r in rows)

    def chunk(tag, data):
        return (
            struct.pack(">I", len(data))
            + tag
            + data
            + struct.pack(">I", zlib.crc32(tag + data) & 0xFFFFFFFF)
        )

    ihdr = struct.pack(">IIBBBBB", size, size, 8, 6, 0, 0, 0)
    return (
        b"\x89PNG\r\n\x1a\n"
        + chunk(b"IHDR", ihdr)
        + chunk(b"IDAT", zlib.compress(raw, 9))
        + chunk(b"IEND", b"")
    )


def main():
    out = os.path.normpath(
        os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "src", "DesktopPaper", "app.ico")
    )
    pngs = [(s, to_png(s, render(s))) for s in SIZES]
    header = struct.pack("<HHH", 0, 1, len(pngs))
    offset = 6 + 16 * len(pngs)
    entries = b""
    body = b""
    for s, data in pngs:
        dim = 0 if s >= 256 else s
        entries += struct.pack("<BBBBHHII", dim, dim, 0, 0, 1, 32, len(data), offset)
        offset += len(data)
        body += data
    os.makedirs(os.path.dirname(out), exist_ok=True)
    with open(out, "wb") as f:
        f.write(header + entries + body)
    print("wrote", out, os.path.getsize(out), "bytes")


if __name__ == "__main__":
    main()
