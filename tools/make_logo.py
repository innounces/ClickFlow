"""Generate the ClickFlow application logo (PNG + multi-size ICO)."""
from pathlib import Path
import numpy as np
from PIL import Image, ImageDraw, ImageFilter

ROOT = Path(__file__).resolve().parents[1]
ASSETS = ROOT / "src" / "ClickFlow.App" / "Assets"
ASSETS.mkdir(parents=True, exist_ok=True)

S = 1024
# Diagonal gradient background
yy, xx = np.mgrid[0:S, 0:S].astype(np.float32)
t = np.clip((xx * 0.42 + yy * 0.58) / (S - 1), 0, 1)
c0 = np.array([92, 142, 255], dtype=np.float32)   # #5C8EFF
c1 = np.array([55, 68, 226], dtype=np.float32)    # #3744E2
grad = c0[None, None, :] * (1 - t[..., None]) + c1[None, None, :] * t[..., None]
# Soft highlight in upper-left
rad = np.sqrt((xx - 250) ** 2 + (yy - 180) ** 2) / 780.0
hl = np.clip(1 - rad, 0, 1) ** 2
grad = grad + hl[..., None] * np.array([35, 45, 55], dtype=np.float32)
grad = np.clip(grad, 0, 255).astype(np.uint8)
bg = Image.fromarray(grad, "RGB").convert("RGBA")

# Rounded-square mask with supersampling
mask_big = Image.new("L", (S * 2, S * 2), 0)
md = ImageDraw.Draw(mask_big)
md.rounded_rectangle([64, 64, S * 2 - 64, S * 2 - 64], radius=460, fill=255)
mask = mask_big.resize((S, S), Image.LANCZOS)
base = Image.new("RGBA", (S, S), (0, 0, 0, 0))
base.paste(bg, (0, 0), mask)

# Inner subtle border / top gloss
gloss = Image.new("RGBA", (S, S), (0, 0, 0, 0))
gd = ImageDraw.Draw(gloss)
gd.rounded_rectangle([48, 48, S - 48, S - 48], radius=470, outline=(255, 255, 255, 46), width=10)
base = Image.alpha_composite(base, gloss)

# Click target rings centered at the cursor tip
cx, cy = 500, 400
rings = Image.new("RGBA", (S, S), (0, 0, 0, 0))
rd = ImageDraw.Draw(rings)
rd.ellipse([cx - 76, cy - 76, cx + 76, cy + 76], fill=(255, 255, 255, 240))
rd.ellipse([cx - 160, cy - 160, cx + 160, cy + 160], outline=(255, 255, 255, 125), width=38)
rd.ellipse([cx - 246, cy - 246, cx + 246, cy + 246], outline=(255, 255, 255, 64), width=32)
# Composite rings behind cursor
base = Image.alpha_composite(base, rings)

# Cursor arrow (tip near ring center, pointing up-left)
scale = 23.0
ox, oy = 470, 370
raw = [(0, 0), (0, 19.5), (4.2, 15.3), (7.6, 22.2), (10.3, 20.9), (6.9, 14.1), (12.3, 14.1)]
pts = [(ox + x * scale, oy + y * scale) for x, y in raw]

# Drop shadow for cursor
shadow = Image.new("RGBA", (S, S), (0, 0, 0, 0))
sd = ImageDraw.Draw(shadow)
sp = [(x + 10, y + 22) for x, y in pts]
sd.polygon(sp, fill=(15, 23, 80, 120))
shadow = shadow.filter(ImageFilter.GaussianBlur(18))
base = Image.alpha_composite(base, shadow)

# Draw cursor with anti-aliasing via 2x supersampling
cursor = Image.new("RGBA", (S * 2, S * 2), (0, 0, 0, 0))
cd = ImageDraw.Draw(cursor)
cd.polygon([(x * 2, y * 2) for x, y in pts], fill=(255, 255, 255, 255))
cursor = cursor.resize((S, S), Image.LANCZOS)
# Slight inner shade on cursor for depth
shade = Image.new("RGBA", (S, S), (0, 0, 0, 0))
shd = ImageDraw.Draw(shade)
shd.polygon([(x, y) for x, y in pts], fill=(224, 234, 255, 70))
base = Image.alpha_composite(base, cursor)

# Clip final image to rounded square
final = Image.new("RGBA", (S, S), (0, 0, 0, 0))
final.paste(base, (0, 0), mask)

final.save(ASSETS / "logo-1024.png")
final.resize((256, 256), Image.LANCZOS).save(ASSETS / "logo.png")
# Multi-size ICO
sizes = [(256, 256), (128, 128), (64, 64), (48, 48), (32, 32), (24, 24), (16, 16)]
final.resize((256, 256), Image.LANCZOS).save(ASSETS / "logo.ico", format="ICO", sizes=sizes)
print("logo written:", ASSETS / "logo.ico")
