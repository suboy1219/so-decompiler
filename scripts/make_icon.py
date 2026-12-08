from pathlib import Path

from PIL import Image, ImageDraw, ImageFont


ROOT = Path(__file__).resolve().parents[1]
OUTPUT = ROOT / "src" / "SoDecompiler" / "Assets" / "app.ico"
SCALE = 4
SIZE = 256


def load_font(name: str, size: int) -> ImageFont.FreeTypeFont:
    candidates = [
        Path(r"C:\Windows\Fonts") / name,
        Path(r"C:\Windows\Fonts\seguisb.ttf"),
        Path(r"C:\Windows\Fonts\arialbd.ttf"),
    ]
    for candidate in candidates:
        if candidate.exists():
            return ImageFont.truetype(str(candidate), size)
    return ImageFont.load_default()


def draw_icon() -> Image.Image:
    canvas_size = SIZE * SCALE
    image = Image.new("RGBA", (canvas_size, canvas_size), (0, 0, 0, 0))
    draw = ImageDraw.Draw(image)

    margin = 10 * SCALE
    radius = 54 * SCALE
    background = Image.new("RGBA", (canvas_size, canvas_size), (0, 0, 0, 0))
    gradient = ImageDraw.Draw(background)
    for y in range(canvas_size):
        ratio = y / max(canvas_size - 1, 1)
        red = int(24 + (8 - 24) * ratio)
        green = int(39 + (16 - 39) * ratio)
        blue = int(66 + (28 - 66) * ratio)
        gradient.line((0, y, canvas_size, y), fill=(red, green, blue, 255))

    mask = Image.new("L", (canvas_size, canvas_size), 0)
    ImageDraw.Draw(mask).rounded_rectangle(
        (margin, margin, canvas_size - margin, canvas_size - margin),
        radius=radius,
        fill=255,
    )
    image.alpha_composite(Image.composite(background, Image.new("RGBA", image.size), mask))

    draw = ImageDraw.Draw(image)
    draw.rounded_rectangle(
        (margin, margin, canvas_size - margin, canvas_size - margin),
        radius=radius,
        outline=(65, 104, 158, 255),
        width=2 * SCALE,
    )

    accent = Image.new("RGBA", image.size, (0, 0, 0, 0))
    accent_draw = ImageDraw.Draw(accent)
    accent_draw.rounded_rectangle(
        (margin + 18 * SCALE, margin + 18 * SCALE, canvas_size - margin - 18 * SCALE, margin + 21 * SCALE),
        radius=2 * SCALE,
        fill=(77, 141, 255, 210),
    )
    image.alpha_composite(accent)

    brace_font = load_font("consola.ttf", 170 * SCALE)
    word_font = load_font("consolasb.ttf", 102 * SCALE)
    tag_font = load_font("consola.ttf", 34 * SCALE)

    draw = ImageDraw.Draw(image)
    brace_color = (82, 139, 224, 225)
    draw.text((43 * SCALE, 53 * SCALE), "{", font=brace_font, fill=brace_color)
    draw.text((150 * SCALE, 53 * SCALE), "}", font=brace_font, fill=brace_color)

    word = "SO"
    word_box = draw.textbbox((0, 0), word, font=word_font)
    word_width = word_box[2] - word_box[0]
    word_height = word_box[3] - word_box[1]
    draw.text(
        ((canvas_size - word_width) / 2, (canvas_size - word_height) / 2 - 10 * SCALE),
        word,
        font=word_font,
        fill=(242, 247, 255, 255),
    )

    tag = "</>"
    tag_box = draw.textbbox((0, 0), tag, font=tag_font)
    tag_width = tag_box[2] - tag_box[0]
    draw.text(
        ((canvas_size - tag_width) / 2, 180 * SCALE),
        tag,
        font=tag_font,
        fill=(57, 210, 192, 255),
    )

    return image.resize((SIZE, SIZE), Image.Resampling.LANCZOS)


def main() -> None:
    OUTPUT.parent.mkdir(parents=True, exist_ok=True)
    icon = draw_icon()
    icon.save(
        OUTPUT,
        format="ICO",
        sizes=[(16, 16), (24, 24), (32, 32), (48, 48), (64, 64), (128, 128), (256, 256)],
    )
    print(OUTPUT)


if __name__ == "__main__":
    main()
