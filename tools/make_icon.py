"""FileDock のアプリアイコン（Assets/FileDock.ico）を生成する。

青いタイル + 2 ペインに分かれたフォルダ（ドッキング）+ 赤いタグの点。
各サイズを個別に 8 倍で描いて縮小する（小さいサイズで線が潰れないよう、20px 以下は仕切り線を省く）。
"""
from pathlib import Path
from PIL import Image, ImageDraw

SIZES = [16, 20, 24, 32, 40, 48, 64, 96, 128, 256]
SS = 8  # スーパーサンプリング倍率


def lerp(a, b, t):
    return tuple(round(a[i] + (b[i] - a[i]) * t) for i in range(len(a)))


def render(size: int) -> Image.Image:
    n = size * SS
    u = n / 256  # 256 基準の座標をスケール
    img = Image.new("RGBA", (n, n), (0, 0, 0, 0))

    # タイル（縦グラデーション）
    tile = Image.new("RGBA", (n, n))
    td = ImageDraw.Draw(tile)
    top, bottom = (66, 133, 244, 255), (25, 86, 210, 255)
    for y in range(n):
        td.line([(0, y), (n, y)], fill=lerp(top, bottom, y / n))
    mask = Image.new("L", (n, n), 0)
    ImageDraw.Draw(mask).rounded_rectangle([12 * u, 12 * u, 244 * u, 244 * u], radius=52 * u, fill=255)
    img.paste(tile, (0, 0), mask)

    d = ImageDraw.Draw(img)
    # フォルダの背面（タブ付き）
    d.rounded_rectangle([46 * u, 70 * u, 118 * u, 104 * u], radius=12 * u, fill=(240, 165, 0, 255))
    d.rounded_rectangle([46 * u, 86 * u, 210 * u, 196 * u], radius=14 * u, fill=(240, 165, 0, 255))
    # フォルダの前面
    d.rounded_rectangle([46 * u, 104 * u, 210 * u, 200 * u], radius=14 * u, fill=(255, 205, 77, 255))
    # 2 ペインの仕切り（ドッキングの意味）
    if size > 20:
        d.rectangle([108 * u, 104 * u, 118 * u, 200 * u], fill=(240, 165, 0, 255))
    # タグの点（白い縁取り）
    cx, cy, r = 190 * u, 188 * u, 28 * u
    ring = 9 * u if size > 20 else 6 * u
    d.ellipse([cx - r - ring, cy - r - ring, cx + r + ring, cy + r + ring], fill=(255, 255, 255, 255))
    d.ellipse([cx - r, cy - r, cx + r, cy + r], fill=(255, 95, 87, 255))
    return img.resize((size, size), Image.LANCZOS)


def main():
    root = Path(__file__).resolve().parent.parent
    out = root / "src" / "FileDock.App" / "Assets" / "FileDock.ico"
    images = [render(s) for s in SIZES]
    images[-1].save(out, format="ICO", sizes=[(s, s) for s in SIZES], append_images=images[:-1])
    print(f"wrote {out}")


if __name__ == "__main__":
    main()
