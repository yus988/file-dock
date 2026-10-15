"""FileDock のアプリアイコン（Assets/FileDock.ico）を生成する。

背景なしのフォルダだけ（2026-10-10 ユーザー指示: タイル背景と赤い点をやめる）。
色はエクスプローラーと同じ黄色系（2026-10-15 ユーザー指示: 青だと分かりにくい）。
前面に区切り線を入れてドッキング（分割したペイン）を表す（同日: エクスプローラーと区別したい）。
各サイズを個別に 8 倍で描いて縮小する。
"""
from pathlib import Path
from PIL import Image, ImageDraw

SIZES = [16, 20, 24, 32, 40, 48, 64, 96, 128, 256]
SS = 8  # スーパーサンプリング倍率

BACK = (232, 165, 22, 255)   # 背面（タブ付き）
FRONT = (255, 205, 77, 255)  # 前面
EDGE = (255, 228, 150, 255)  # 前面の上端のハイライト


def render(size: int) -> Image.Image:
    n = size * SS
    u = n / 256  # 256 基準の座標をスケール
    img = Image.new("RGBA", (n, n), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)

    # 背面（タブ + 本体）
    d.rounded_rectangle([12 * u, 34 * u, 112 * u, 92 * u], radius=16 * u, fill=BACK)
    d.rounded_rectangle([12 * u, 62 * u, 244 * u, 222 * u], radius=20 * u, fill=BACK)
    # 前面（上端に細いハイライト）
    d.rounded_rectangle([12 * u, 92 * u, 244 * u, 226 * u], radius=20 * u, fill=EDGE)
    d.rounded_rectangle([12 * u, 100 * u, 244 * u, 226 * u], radius=20 * u, fill=FRONT)
    # ドッキングの区切り（前面を左 1 : 右 2 に分け、右を上下に分ける。ただのフォルダーと見分けるため）。小さいサイズでは潰れるので省く
    if size > 20:
        w = max(8 * u, SS * 1.0)
        d.rectangle([92 * u - w / 2, 100 * u, 92 * u + w / 2, 226 * u], fill=BACK)
        d.rectangle([92 * u + w / 2, 163 * u - w / 2, 244 * u, 163 * u + w / 2], fill=BACK)
    return img.resize((size, size), Image.LANCZOS)


def main():
    root = Path(__file__).resolve().parent.parent
    out = root / "src" / "FileDock.App" / "Assets" / "FileDock.ico"
    images = [render(s) for s in SIZES]
    images[-1].save(out, format="ICO", sizes=[(s, s) for s in SIZES], append_images=images[:-1])
    print(f"wrote {out}")


if __name__ == "__main__":
    main()
