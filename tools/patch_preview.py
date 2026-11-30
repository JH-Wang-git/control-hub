# -*- coding: utf-8 -*-
"""renderGrid 预览：按本页 layout 横排、按本页按钮颜色着色。"""
import io, sys

P = r"D:\DSH\Software\control-hub\wwwroot\admin.html"
raw = io.open(P, encoding="utf-8-sig").read()
src = raw.replace("\r\n", "\n")


def sub(old, new, tag):
    global src
    n = src.count(old)
    if n != 1:
        print("FAIL %s: count=%d" % (tag, n)); sys.exit(1)
    src = src.replace(old, new); print("ok %s" % tag)


sub(
    "    g.className = 'wgrid on';",
    "    g.className = 'wgrid on' + (p.layout === 'left' ? ' left' : '');",
    "A grid class",
)

sub(
    "      if (b.color) el.style.borderColor = b.color;",
    "      const btCol = b.color || p.buttonColor;\n"
    "      if (btCol) el.style.borderColor = btCol;",
    "B preview color",
)

io.open(P, "w", encoding="utf-8", newline="\n").write(src)
print("done")

C = r"D:\DSH\Software\control-hub\wwwroot\style.css"
css = io.open(C, encoding="utf-8-sig").read()
add = """
#grid.layout-left .tile:not(.empty){flex-direction:row;justify-content:flex-start;gap:12px;padding-left:14px}
#grid.layout-left .tile:not(.empty) .ico{flex:0 0 auto;margin:0}
#grid.layout-left .tile:not(.empty) .lbl,
#grid.layout-left .tile:not(.empty) .sub{text-align:left}
"""
if "layout-left" not in css:
    anchor = ".tile.pressed"
    i = css.find(anchor)
    if i < 0:
        print("CSS anchor missing"); sys.exit(1)
    j = css.find("}", i) + 1
    css = css[:j] + "\n" + add + css[j:]
    io.open(C, "w", encoding="utf-8", newline="\n").write(css)
    print("css added")
else:
    print("css already has layout-left")
