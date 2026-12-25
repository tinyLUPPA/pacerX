# C:\Users\yusuf\.gemini\antigravity\scratch\pacerX\tools\generate_logo.py
"""Generate high-resolution app logo PNGs and multi-size Windows ICO for pacerX."""

from __future__ import annotations

import math
import os
from pathlib import Path
from PIL import Image, ImageDraw, ImageFilter


def lerp(a: float, b: float, t: float) -> float:
    return a + (b - a) * t


def lerp_color(c1: tuple[int, int, int, int], c2: tuple[int, int, int, int], t: float) -> tuple[int, int, int, int]:
    t = max(0.0, min(1.0, t))
    return (
        int(lerp(c1[0], c2[0], t)),
        int(lerp(c1[1], c2[1], t)),
        int(lerp(c1[2], c2[2], t)),
        int(lerp(c1[3], c2[3], t)),
    )


def draw_rounded_rect_mask(size: int, margin: int, radius: int) -> Image.Image:
    mask = Image.new("L", (size, size), 0)
    d = ImageDraw.Draw(mask)
    d.rounded_rectangle(
        [margin, margin, size - margin - 1, size - margin - 1],
        radius=radius,
        fill=255,
    )
    return mask


def render_pacerx_logo(size: int = 1024) -> Image.Image:
    img = Image.new("RGBA", (size, size), (0, 0, 0, 0))

    margin = int(size * 0.055)
    radius = int(size * 0.22)
    mask = draw_rounded_rect_mask(size, margin, radius)

    # Background radial/diagonal dark obsidian-indigo gradient
    bg = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    px = bg.load()
    c_tl = (13, 19, 33, 255)
    c_mid = (16, 25, 44, 255)
    c_br = (8, 12, 22, 255)
    cx, cy = size * 0.42, size * 0.35
    max_d = size * 0.78

    for y in range(margin, size - margin):
        for x in range(margin, size - margin):
            dx = (x - cx) / max_d
            dy = (y - cy) / max_d
            d = min(1.0, math.sqrt(dx * dx + dy * dy))
            if d < 0.55:
                px[x, y] = lerp_color(c_mid, c_tl, d / 0.55)
            else:
                px[x, y] = lerp_color(c_tl, c_br, (d - 0.55) / 0.45)

    img.paste(bg, (0, 0), mask)

    # Subtle outer metallic rim & inner cyan specular edge
    rim = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    rd = ImageDraw.Draw(rim)
    rd.rounded_rectangle(
        [margin, margin, size - margin - 1, size - margin - 1],
        radius=radius,
        outline=(56, 189, 248, 85),
        width=max(2, int(size * 0.012)),
    )
    rd.rounded_rectangle(
        [margin + int(size * 0.014), margin + int(size * 0.014), size - margin - 1 - int(size * 0.014), size - margin - 1 - int(size * 0.014)],
        radius=max(4, radius - int(size * 0.014)),
        outline=(255, 255, 255, 22),
        width=max(1, int(size * 0.005)),
    )
    img = Image.alpha_composite(img, rim)

    # Subtle precision timing ticks along top/bottom inner arc
    grid = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    gd = ImageDraw.Draw(grid)
    tick_y_top = int(size * 0.165)
    tick_y_bot = int(size * 0.835)
    num_ticks = 17
    x_start = int(size * 0.21)
    x_end = int(size * 0.79)
    for i in range(num_ticks):
        t = i / (num_ticks - 1)
        tx = int(lerp(x_start, x_end, t))
        is_major = (i % 4 == 0)
        th = int(size * (0.028 if is_major else 0.015))
        alpha = 70 if is_major else 34
        color = (0, 229, 255, alpha) if i == num_ticks // 2 else (148, 163, 184, alpha)
        gd.line([(tx, tick_y_top), (tx, tick_y_top + th)], fill=color, width=max(2, int(size * 0.005)))
        gd.line([(tx, tick_y_bot - th), (tx, tick_y_bot)], fill=color, width=max(2, int(size * 0.005)))

    # Horizontal baseline (flat frametime rail)
    rail_y = int(size * 0.5)
    gd.line(
        [(int(size * 0.13), rail_y), (int(size * 0.87), rail_y)],
        fill=(0, 229, 255, 36),
        width=max(2, int(size * 0.006)),
    )
    img = Image.alpha_composite(img, grid)

    # Glow layer for the stylized "X" + precision pulse line
    glow = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    gdraw = ImageDraw.Draw(glow)

    # Primary diagonal slash (top-left to bottom-right) — deep cyan
    pad = size * 0.255
    stroke = int(size * 0.095)
    p1 = (pad, pad)
    p2 = (size - pad, size - pad)
    gdraw.line([p1, p2], fill=(0, 229, 255, 130), width=int(stroke * 1.45))

    # Secondary diagonal slash (bottom-left to top-right) — emerald/mint accent
    q1 = (pad, size - pad)
    q2 = (size - pad, pad)
    gdraw.line([q1, q2], fill=(0, 245, 160, 120), width=int(stroke * 1.45))

    glow = glow.filter(ImageFilter.GaussianBlur(radius=size * 0.038))
    img = Image.alpha_composite(img, glow)

    # Crisp vector-style foreground geometry
    fg = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    fd = ImageDraw.Draw(fg)

    def draw_capsule(p_start: tuple[float, float], p_end: tuple[float, float], width: float, c_a: tuple[int, int, int, int], c_b: tuple[int, int, int, int]) -> None:
        steps = 64
        r = width / 2.0
        for i in range(steps + 1):
            t = i / steps
            cx_i = lerp(p_start[0], p_end[0], t)
            cy_i = lerp(p_start[1], p_end[1], t)
            col = lerp_color(c_a, c_b, t)
            fd.ellipse([cx_i - r, cy_i - r, cx_i + r, cy_i + r], fill=col)

    # Back slash: slate-cyan to electric cyan
    draw_capsule(p1, p2, stroke, (56, 189, 248, 255), (0, 229, 255, 255))

    # Subtle dark separation shadow under the front slash for depth
    shadow = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    sd = ImageDraw.Draw(shadow)
    sd.line([q1, q2], fill=(6, 10, 18, 175), width=int(stroke * 1.32))
    shadow = shadow.filter(ImageFilter.GaussianBlur(radius=size * 0.012))
    fg = Image.alpha_composite(fg, shadow)

    # Front slash: bright cyan to vivid mint-emerald
    fd = ImageDraw.Draw(fg)
    def draw_capsule_fg(p_start: tuple[float, float], p_end: tuple[float, float], width: float, c_a: tuple[int, int, int, int], c_b: tuple[int, int, int, int]) -> None:
        steps = 64
        r = width / 2.0
        for i in range(steps + 1):
            t = i / steps
            cx_i = lerp(p_start[0], p_end[0], t)
            cy_i = lerp(p_start[1], p_end[1], t)
            col = lerp_color(c_a, c_b, t)
            fd.ellipse([cx_i - r, cy_i - r, cx_i + r, cy_i + r], fill=col)

    draw_capsule_fg(q1, q2, stroke, (0, 212, 255, 255), (0, 255, 170, 255))

    # Center frametime "flat-line" precision pulse bar cutting cleanly across the X center
    bar_w = size * 0.62
    bar_x0 = (size - bar_w) / 2.0
    bar_x1 = bar_x0 + bar_w
    bar_h = int(size * 0.030)
    # Dark knockout halo around pulse line
    fd.line([(bar_x0 - size * 0.015, rail_y), (bar_x1 + size * 0.015, rail_y)], fill=(10, 15, 26, 235), width=int(bar_h * 2.2))
    # Crisp white-cyan pulse beam
    fd.line([(bar_x0, rail_y), (bar_x1, rail_y)], fill=(235, 253, 255, 255), width=bar_h)

    # Center precision node diamond/circle
    node_r = int(size * 0.044)
    fd.ellipse(
        [size / 2 - node_r - int(size * 0.012), rail_y - node_r - int(size * 0.012),
         size / 2 + node_r + int(size * 0.012), rail_y + node_r + int(size * 0.012)],
        fill=(10, 15, 26, 255),
    )
    fd.ellipse(
        [size / 2 - node_r, rail_y - node_r, size / 2 + node_r, rail_y + node_r],
        fill=(0, 245, 185, 255),
        outline=(255, 255, 255, 235),
        width=max(2, int(size * 0.008)),
    )

    img = Image.alpha_composite(img, fg)

    # Clip cleanly to rounded rect mask
    final = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    final.paste(img, (0, 0), mask)
    return final


def main() -> None:
    root = Path(__file__).resolve().parent.parent
    assets = root / "src" / "pacerX.App" / "Assets"
    assets.mkdir(parents=True, exist_ok=True)

    logo_512 = render_pacerx_logo(512)
    logo_256 = logo_512.resize((256, 256), Image.Resampling.LANCZOS)
    logo_512.save(assets / "pacerX_512.png", format="PNG")
    logo_256.save(assets / "pacerX_256.png", format="PNG")

    ico_sizes = [(16, 16), (24, 24), (32, 32), (48, 48), (64, 64), (128, 128), (256, 256)]
    logo_512.save(assets / "pacerX.ico", format="ICO", sizes=ico_sizes)
    print(f"Generated logo assets in {assets}")


if __name__ == "__main__":
    main()
