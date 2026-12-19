#!/usr/bin/env python3
"""Draws the plugin logo (960x540 PNG).

Usage: python3 scripts/draw_logo.py [output.png]   (default: images/logo.png)
Needs cairocffi and the font Inter.
"""

import math
import os
import sys

import cairocffi as cairo

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))

BLUE = (0.40, 0.85, 1.0)
LIGHT = (0.80, 0.90, 1.0)


def rounded_rect(c, x, y, w, h, r):
    c.new_sub_path()
    c.arc(x + w - r, y + r, r, -math.pi / 2, 0)
    c.arc(x + w - r, y + h - r, r, 0, math.pi / 2)
    c.arc(x + r, y + h - r, r, math.pi / 2, math.pi)
    c.arc(x + r, y + r, r, math.pi, 1.5 * math.pi)
    c.close_path()


def draw(path, width=960, height=540):
    surface = cairo.ImageSurface(cairo.FORMAT_ARGB32, width, height)
    c = cairo.Context(surface)

    # Background with a soft glow behind the screen.
    background = cairo.LinearGradient(0, 0, width, height)
    background.add_color_stop_rgb(0, 0.04, 0.07, 0.15)
    background.add_color_stop_rgb(1, 0.07, 0.20, 0.36)
    c.set_source(background)
    c.paint()

    cx, cy = width * 0.3317, height * 0.58
    glow = cairo.RadialGradient(cx, height * 0.52, 10, cx, height * 0.52, height * 0.62)
    glow.add_color_stop_rgba(0, 0.20, 0.65, 0.95, 0.28)
    glow.add_color_stop_rgba(1, 0.20, 0.65, 0.95, 0.0)
    c.set_source(glow)
    c.paint()

    # Screen with stand.
    sw, sh = 250, 160
    x0, y0 = cx - sw / 2, cy - sh / 2
    rounded_rect(c, x0, y0, sw, sh, 22)
    screen = cairo.LinearGradient(0, y0, 0, y0 + sh)
    screen.add_color_stop_rgb(0, 0.10, 0.22, 0.40)
    screen.add_color_stop_rgb(1, 0.05, 0.11, 0.22)
    c.set_source(screen)
    c.fill_preserve()
    c.set_source_rgb(0.93, 0.96, 1.0)
    c.set_line_width(12)
    c.stroke()
    c.set_line_cap(cairo.LINE_CAP_ROUND)
    c.move_to(cx, y0 + sh + 6)
    c.line_to(cx, y0 + sh + 30)
    c.stroke()
    c.move_to(cx - 62, y0 + sh + 34)
    c.line_to(cx + 62, y0 + sh + 34)
    c.stroke()

    # Play symbol.
    t = 46
    c.move_to(cx - t * 0.55, cy - t * 0.75)
    c.line_to(cx - t * 0.55, cy + t * 0.75)
    c.line_to(cx + t * 0.85, cy)
    c.close_path()
    play = cairo.LinearGradient(cx - t, cy - t, cx + t, cy + t)
    play.add_color_stop_rgb(0, *BLUE)
    play.add_color_stop_rgb(1, 0.18, 0.55, 0.98)
    c.set_source(play)
    c.set_line_join(cairo.LINE_JOIN_ROUND)
    c.set_line_width(8)
    c.fill_preserve()
    c.stroke()

    # Signal arcs above the screen.
    ax, ay = cx, y0 - 10
    for radius, alpha in ((34, 1.0), (62, 0.75), (90, 0.5)):
        c.set_source_rgba(*BLUE, alpha)
        c.set_line_width(11)
        c.arc(ax, ay, radius, math.pi * 1.18, math.pi * 1.82)
        c.stroke()
    c.set_source_rgb(*BLUE)
    c.arc(ax, ay, 9, 0, 2 * math.pi)
    c.fill()

    # Text.
    tx = width * 0.5617
    c.select_font_face("Inter", cairo.FONT_SLANT_NORMAL, cairo.FONT_WEIGHT_BOLD)
    c.set_source_rgb(1, 1, 1)
    c.set_font_size(108)
    c.move_to(tx, height * 0.52)
    c.show_text("TV7")
    c.select_font_face("Inter", cairo.FONT_SLANT_NORMAL, cairo.FONT_WEIGHT_NORMAL)
    c.set_source_rgb(*LIGHT)
    c.set_font_size(38)
    c.move_to(tx + 4, height * 0.63)
    c.show_text("Init7 Live-TV")
    c.set_source_rgba(*LIGHT, 0.75)
    c.set_font_size(30)
    c.move_to(tx + 4, height * 0.71)
    c.show_text("für Jellyfin")

    surface.write_to_png(path)


if __name__ == "__main__":
    draw(sys.argv[1] if len(sys.argv) > 1 else os.path.join(ROOT, "images", "logo.png"))
