"""Builds the TesVoice data files: speaker icon textures, a billboard NIF and TesVoice.esp.

Output layout (drop into a data folder, e.g. C:\\Games\\TES3MP\\data):
  TesVoice.esp
  meshes/tesvoice/speaking.nif
  textures/tesvoice_speaking.tga
  icons/tesvoice/speaking.tga
"""
import math, os, struct, sys
from PIL import Image, ImageDraw

OUT = sys.argv[1]
EFFECT_INDEX = 126           # "Extra Spell": unused by vanilla content, no effect when applied this way
STATIC_ID = "tesvoice_speaking_vfx"
ICON_HEIGHT = 150.0          # units above the actor's feet
ICON_SIZE = 26.0             # quad width/height in units
# OpenMW forces fixed flags per vanilla effect, so our effect's visual can't loop. Instead the
# icon carries a short timeline (VFX_LENGTH seconds) and the server re-sends it while you talk.
VFX_LENGTH = 0.6

# ---------------------------------------------------------------- textures
def draw_icon(size):
    s = size * 4  # supersample
    img = Image.new("RGBA", (s, s), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    cy = s / 2
    def speaker(col, grow):
        # box + cone, vertically symmetric
        d.rectangle([s*0.14-grow, cy-s*0.12-grow, s*0.30+grow, cy+s*0.12+grow], fill=col)
        d.polygon([(s*0.28-grow, cy-s*0.12-grow), (s*0.50+grow, cy-s*0.30-grow),
                   (s*0.50+grow, cy+s*0.30+grow), (s*0.28-grow, cy+s*0.12+grow)], fill=col)
        for r, w in ((s*0.16, s*0.055), (s*0.29, s*0.055)):
            box = [s*0.50 - r, cy - r, s*0.50 + r, cy + r]
            d.arc([box[0]-grow, box[1]-grow, box[2]+grow, box[3]+grow], -50, 50, fill=col, width=int(w + 2*grow))
    speaker((20, 20, 20, 220), s*0.035)   # dark outline
    speaker((255, 255, 255, 255), 0)      # white glyph
    return img.resize((size, size), Image.LANCZOS)

os.makedirs(f"{OUT}/textures", exist_ok=True)
os.makedirs(f"{OUT}/icons/tesvoice", exist_ok=True)
os.makedirs(f"{OUT}/meshes/tesvoice", exist_ok=True)
draw_icon(128).save(f"{OUT}/textures/tesvoice_speaking.tga")
draw_icon(32).save(f"{OUT}/icons/tesvoice/speaking.tga")
draw_icon(256).save(f"{OUT}/preview.png")

# ---------------------------------------------------------------- NIF 4.0.0.2
def u8(v): return struct.pack("<B", v)
def u16(v): return struct.pack("<H", v)
def u32(v): return struct.pack("<I", v)
def i32(v): return struct.pack("<i", v)
def f32(*v): return struct.pack("<%df" % len(v), *v)
def sstr(s): b = s.encode("ascii"); return u32(len(b)) + b

def obj_net(name, extra=-1, ctrl=-1): return sstr(name) + i32(extra) + i32(ctrl)
IDENT = f32(1,0,0, 0,1,0, 0,0,1)
def av_object(name, flags, trans, props, ctrl=-1):
    return (obj_net(name, ctrl=ctrl) + u16(flags) + f32(*trans) + IDENT + f32(1.0) + f32(0,0,0)
            + u32(len(props)) + b"".join(i32(p) for p in props) + u32(0))  # no bounding box

blocks = []
def add(type_name, data): blocks.append((type_name, data)); return len(blocks) - 1

# indices are fixed by order
ROOT, BILL, SHAPE, DATA, TEX, SRC, ALPHA, MAT, VISCTRL, VISDATA = range(10)
add("NiNode", av_object("TesVoiceSpeaking", 0x0C, (0, 0, 0), [], ctrl=VISCTRL) + u32(1) + i32(BILL) + u32(0))
add("NiBillboardNode", av_object("Billboard", 0x0C, (0, 0, ICON_HEIGHT), []) + u32(1) + i32(SHAPE) + u32(0))
add("NiTriShape", av_object("Icon", 0x0C, (0, 0, 0), [TEX, ALPHA, MAT]) + i32(DATA) + i32(-1))
h = ICON_SIZE / 2
verts = [(-h, -h, 0), (h, -h, 0), (h, h, 0), (-h, h, 0)]
uvs = [(0, 1), (1, 1), (1, 0), (0, 0)]
tris = [(0, 1, 2), (0, 2, 3), (0, 2, 1), (0, 3, 2)]  # both windings: visible from either side
geo = (u16(4) + u32(1) + b"".join(f32(*v) for v in verts)
       + u32(1) + b"".join(f32(0, 0, 1) for _ in verts)
       + f32(0, 0, 0) + f32(h * 1.5)
       + u32(0)                       # no vertex colours
       + u16(1) + u32(1) + b"".join(f32(*uv) for uv in uvs))
geo += u16(len(tris)) + u32(len(tris) * 3) + b"".join(u16(a) + u16(b) + u16(c) for a, b, c in tris) + u16(0)
add("NiTriShapeData", geo)
def texdesc(src): return u32(1) + i32(src) + u32(3) + u32(2) + u32(0) + b"\0" * 6
tex = obj_net("") + u16(0) + u32(2) + u32(7) + texdesc(SRC) + u32(0) * 6
add("NiTexturingProperty", tex)
add("NiSourceTexture", obj_net("") + u8(1) + sstr("tesvoice_speaking.tga") + u32(5) + u32(2) + u32(3) + u8(1))
add("NiAlphaProperty", obj_net("") + u16(0x00ED) + u8(0))
add("NiMaterialProperty", obj_net("") + u16(0) + f32(1,1,1, 1,1,1, 0,0,0, 1,1,1) + f32(10.0) + f32(1.0))
# NiVisController: next ctrl, flags (active | clamp), frequency, phase, start, stop, target, data
add("NiVisController", i32(-1) + u16(0x0C) + f32(1.0, 0.0, 0.0, VFX_LENGTH) + i32(ROOT) + i32(VISDATA))
add("NiVisData", i32(2) + f32(0.0) + u8(1) + f32(VFX_LENGTH) + u8(1))

nif = b"NetImmerse File Format, Version 4.0.0.2\n" + u32(0x04000002) + u32(len(blocks))
for t, d in blocks: nif += sstr(t) + d
nif += u32(1) + i32(ROOT)
open(f"{OUT}/meshes/tesvoice/speaking.nif", "wb").write(nif)

# ---------------------------------------------------------------- ESP
def sub(name, data): return name.encode() + u32(len(data)) + data
def zstr(s): return s.encode("ascii") + b"\0"
def record(name, subs): body = b"".join(subs); return name.encode() + u32(len(body)) + u32(0) + u32(0) + body

author = b"TesVoice".ljust(32, b"\0")
desc = b"Speaker icon over players talking on TesVoice proximity chat.".ljust(256, b"\0")
records = [
    record("STAT", [sub("NAME", zstr(STATIC_ID)), sub("MODL", zstr("tesvoice\\speaking.nif"))]),
    record("MGEF", [
        sub("INDX", i32(EFFECT_INDEX)),
        # school (Mysticism), base cost, flags (ContinuousVfx | CastSelf), RGB, speed, size, size cap
        sub("MEDT", i32(5) + f32(0.0) + i32(0x20 | 0x40) + i32(255) + i32(255) + i32(255) + f32(1.0, 1.0, 1.0)),
        sub("ITEX", zstr("tesvoice\\speaking.tga")),
        sub("HVFX", zstr(sys.argv[2] if len(sys.argv) > 2 else STATIC_ID)),
        sub("DESC", zstr("Speaking on voice chat.")),
    ]),
]
hedr = f32(1.3) + i32(0) + author + desc + i32(len(records))
header = record("TES3", [sub("HEDR", hedr), sub("MAST", zstr("Morrowind.esm")), sub("DATA", struct.pack("<Q", 0))])
open(f"{OUT}/TesVoice.esp", "wb").write(header + b"".join(records))
print("built", OUT)
