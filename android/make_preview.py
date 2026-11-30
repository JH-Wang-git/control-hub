from PIL import Image, ImageDraw
import os
W, size = 420, 173          # 10mm @ ~440dpi ≈ 173px
img = Image.new("RGB", (W, W), (0, 0, 0))
d = ImageDraw.Draw(img)
for y in range(W):
    t = y / W
    d.line([(0, y), (W, y)], fill=(int(40 + 60 * t), int(90 + 60 * t), int(120 + 50 * t)))
d.polygon([(0, 300), (120, 190), (230, 300), (330, 210), (420, 300), (420, 420), (0, 420)], fill=(70, 85, 60))
d.polygon([(0, 340), (160, 260), (300, 350), (420, 300), (420, 420), (0, 420)], fill=(45, 55, 40))

S = size * 4
layer = Image.new("RGBA", (S, S), (0, 0, 0, 0))
dl = ImageDraw.Draw(layer)
c = S / 2
stroke = max(2, int(S * 0.045))
for alpha, r in zip([60, 40, 20], [0.46, 0.70, 0.92]):
    rr = S / 2 * r
    dl.ellipse([c - rr, c - rr, c + rr, c + rr], outline=(255, 255, 255, int(255 * alpha / 100)), width=stroke)
layer = layer.resize((size, size), Image.LANCZOS)
img.paste(layer, (int(W / 2 - size / 2), int(W / 2 - size / 2)), layer)
out = r"D:\DSH\Software\control-hub-android\docs\lock-button-preview.png"
img.save(out); print(out, img.size, "ring size px:", size)
