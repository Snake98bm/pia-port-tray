"""Draws app.ico: a green disc with a white P, the same look as the tray icon."""
import sys
from PIL import Image, ImageDraw, ImageFont

def draw(size):
    big = size * 4
    img = Image.new("RGBA", (big, big), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    m = big // 32
    d.ellipse((m, m, big - m - 1, big - m - 1), fill=(46, 160, 67, 255))
    font = ImageFont.truetype("/usr/share/fonts/truetype/dejavu/DejaVuSans-Bold.ttf", int(big * 0.62))
    box = d.textbbox((0, 0), "P", font=font)
    x = (big - (box[2] - box[0])) / 2 - box[0] + big * 0.02
    y = (big - (box[3] - box[1])) / 2 - box[1]
    d.text((x, y), "P", font=font, fill=(255, 255, 255, 255))
    return img.resize((size, size), Image.LANCZOS)

sizes = [16, 20, 24, 32, 48, 64, 256]
imgs = [draw(s) for s in sizes]
imgs[-1].save(sys.argv[1], format="ICO", append_images=imgs[:-1], sizes=[(s, s) for s in sizes])
draw(256).save("/tmp/icon-preview.png")
