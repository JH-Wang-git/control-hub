# 生成 launcher 图标：深色圆角方块 + 三层白色圆环（内 90% / 中 60% / 外 35% 不透明度）
from PIL import Image, ImageDraw
import os

BASE = r"D:\DSH\Software\control-hub-android\res"
SIZES = {"mdpi": 48, "hdpi": 72, "xhdpi": 96, "xxhdpi": 144, "xxxhdpi": 192}
ALPHAS = [0.90, 0.60, 0.35]      # 内 → 外
RADII = [0.46, 0.70, 0.92]

for bucket, px in SIZES.items():
    scale = 8                                  # 先画大图再缩，边缘更干净
    n = px * scale
    img = Image.new("RGBA", (n, n), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    pad = int(n * 0.06)
    d.rounded_rectangle([pad, pad, n - pad, n - pad], radius=int(n * 0.22), fill=(20, 26, 34, 255))
    cx = cy = n / 2.0
    stroke = max(2, int(n * 0.030))
    for a, r in zip(ALPHAS, RADII):
        rr = n / 2.0 * r * 0.92
        d.ellipse([cx - rr, cy - rr, cx + rr, cy + rr],
                  outline=(255, 255, 255, int(255 * a)), width=stroke)
    out_dir = os.path.join(BASE, "mipmap-" + bucket)
    os.makedirs(out_dir, exist_ok=True)
    img.resize((px, px), Image.LANCZOS).save(os.path.join(out_dir, "ic_launcher.png"))
    print("wrote", bucket, px)
