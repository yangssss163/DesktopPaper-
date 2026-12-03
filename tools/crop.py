"""Crop a region out of a 32bpp BMP screenshot and save as PNG (scaled up)."""
import struct
import sys
import zlib


def read_bmp(path):
    data = open(path, "rb").read()
    assert data[:2] == b"BM"
    offset = struct.unpack("<I", data[10:14])[0]
    hdr = data[14:54]
    w, h = struct.unpack("<ii", hdr[4:12])
    bpp = struct.unpack("<H", hdr[14:16])[0]
    return data, offset, w, h, bpp


def crop(src, dst, x, y, w, h, scale=2):
    data, offset, W, H, bpp = read_bmp(src)
    stride = ((W * bpp + 31) // 32) * 4
    top_down = h_neg = False
    if H < 0:
        H = -H
        top_down = True
    rows = []
    for j in range(h):
        sy = y + j
        if sy < 0 or sy >= H:
            rows.append(b"\x00\x00\x00")
        row = data[offset + sy * stride: offset + sy * stride + stride]
        out = bytearray()
        for i in range(w):
            sx = x + i
            px = row[sx * (bpp // 8): sx * (bpp // 8) + 4]
            if len(px) < 4:
                px = b"\x00\x00\x00\x00"
            b, g, r = px[0], px[1], px[2]
            for _ in range(scale):
                out += bytes((r, g, b))
        for _ in range(scale):
            rows.append(bytes(out))

    W2, H2 = w * scale, h * scale
    raw = b"".join(b"\x00" + r for r in rows)

    def chunk(tag, payload):
        return (struct.pack(">I", len(payload)) + tag + payload
                + struct.pack(">I", zlib.crc32(tag + payload) & 0xFFFFFFFF))

    ihdr = struct.pack(">IIBBBBB", W2, H2, 8, 2, 0, 0, 0)
    png = (b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", ihdr)
           + chunk(b"IDAT", zlib.compress(raw, 6)) + chunk(b"IEND", b""))
    open(dst, "wb").write(png)
    print("cropped", dst, W2, H2)


if __name__ == "__main__":
    a = sys.argv
    crop(a[1], a[2], int(a[3]), int(a[4]), int(a[5]), int(a[6]), int(a[7]) if len(a) > 7 else 2)
