import math, sys
import cairocffi as cairo

def draw(path, W=960, H=540):
    s = cairo.ImageSurface(cairo.FORMAT_ARGB32, W, H)
    c = cairo.Context(s)
    # background
    g = cairo.LinearGradient(0, 0, W, H)
    g.add_color_stop_rgb(0, 0.04, 0.07, 0.15)
    g.add_color_stop_rgb(1, 0.07, 0.20, 0.36)
    c.set_source(g); c.paint()
    # soft glow behind the icon
    rg = cairo.RadialGradient(W*0.30, H*0.52, 10, W*0.30, H*0.52, H*0.62)
    rg.add_color_stop_rgba(0, 0.20, 0.65, 0.95, 0.28)
    rg.add_color_stop_rgba(1, 0.20, 0.65, 0.95, 0.0)
    c.set_source(rg); c.paint()

    cx, cy = W*0.30, H*0.58
    sw, sh = 250, 160
    # screen
    def rrect(x, y, w, h, r):
        c.new_sub_path()
        c.arc(x+w-r, y+r, r, -math.pi/2, 0)
        c.arc(x+w-r, y+h-r, r, 0, math.pi/2)
        c.arc(x+r, y+h-r, r, math.pi/2, math.pi)
        c.arc(x+r, y+r, r, math.pi, 1.5*math.pi)
        c.close_path()
    x0, y0 = cx - sw/2, cy - sh/2
    rrect(x0, y0, sw, sh, 22)
    sg = cairo.LinearGradient(0, y0, 0, y0+sh)
    sg.add_color_stop_rgb(0, 0.10, 0.22, 0.40)
    sg.add_color_stop_rgb(1, 0.05, 0.11, 0.22)
    c.set_source(sg); c.fill_preserve()
    c.set_source_rgb(0.93, 0.96, 1.0); c.set_line_width(12); c.stroke()
    # stand
    c.set_line_cap(cairo.LINE_CAP_ROUND)
    c.move_to(cx, y0+sh+6); c.line_to(cx, y0+sh+30); c.set_line_width(12); c.stroke()
    c.move_to(cx-62, y0+sh+34); c.line_to(cx+62, y0+sh+34); c.stroke()
    # play triangle
    t = 46
    c.move_to(cx - t*0.55, cy - t*0.75); c.line_to(cx - t*0.55, cy + t*0.75); c.line_to(cx + t*0.85, cy); c.close_path()
    pg = cairo.LinearGradient(cx - t, cy - t, cx + t, cy + t)
    pg.add_color_stop_rgb(0, 0.40, 0.85, 1.0)
    pg.add_color_stop_rgb(1, 0.18, 0.55, 0.98)
    c.set_source(pg); c.set_line_join(cairo.LINE_JOIN_ROUND); c.set_line_width(8); c.fill_preserve(); c.stroke()
    # signal arcs above the screen (multicast)
    ax, ay = cx, y0 - 10
    for i, (r, a) in enumerate([(34, 1.0), (62, 0.75), (90, 0.5)]):
        c.set_source_rgba(0.40, 0.85, 1.0, a)
        c.set_line_width(11)
        c.arc(ax, ay, r, math.pi*1.18, math.pi*1.82)
        c.stroke()
    c.set_source_rgb(0.40, 0.85, 1.0)
    c.arc(ax, ay, 9, 0, 2*math.pi); c.fill()

    # text
    tx = W*0.55
    c.select_font_face("Inter", cairo.FONT_SLANT_NORMAL, cairo.FONT_WEIGHT_BOLD)
    c.set_source_rgb(1, 1, 1)
    c.set_font_size(108)
    c.move_to(tx, H*0.50); c.show_text("TV7")
    c.select_font_face("Inter", cairo.FONT_SLANT_NORMAL, cairo.FONT_WEIGHT_NORMAL)
    c.set_font_size(38)
    c.set_source_rgb(0.80, 0.90, 1.0)
    c.move_to(tx + 4, H*0.62); c.show_text("Init7 Live-TV")
    c.set_font_size(26)
    c.set_source_rgba(0.80, 0.90, 1.0, 0.75)
    c.move_to(tx + 4, H*0.71); c.show_text("Multicast · Programm · Aufnahmen")
    s.write_to_png(path)

draw(sys.argv[1])
