"""Optional local screenshot contact sheet. Requires Pillow, not used by the app."""
from pathlib import Path
from PIL import Image, ImageDraw, ImageFont

root = Path(__file__).resolve().parents[2]
tools = root / '.tools'
font = ImageFont.truetype('msyh.ttc', 18)
sheet = Image.new('RGB', (1120, 4*174+12), '#101722')
draw = ImageDraw.Draw(sheet)
for n, (name, title) in enumerate([
    ('input', '原图 · 游戏截图'),
    ('before', '旧版 · 整框覆盖'),
    ('erased', '新版 · 只消除原文，检查背景'),
    ('after', '新版 · 字形匹配与原位重绘（固定测试译文）'),
]):
    y = n*174 + 8
    draw.text((18,y), title, fill='#B9E8F5', font=font)
    with Image.open(tools / f'glyph-{name}.png') as im:
        sheet.paste(im.crop((165,686,1249,759)), (18,y+31))
        sheet.paste(im.crop((165,893,1249,949)), (18,y+105))
sheet.save(root / 'glyph-comparison.png')
