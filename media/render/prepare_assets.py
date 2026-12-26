#!/usr/bin/env python3
"""Build small standalone vector crops from the designer SVG sheets.

The designer files are read-only inputs. All generated crops go to an external
work directory, never into the repository.
"""
import argparse
import os
import re


def load_sheet(path):
    text = open(path, encoding="utf-8").read()
    style = re.search(r"<style>(.*?)</style>", text, re.S).group(1)
    defs = re.search(r"<defs>(.*?)</defs>", text, re.S).group(1)
    return style, defs


def build_svg(sheet, theme, width, height, body):
    style, defs = sheet
    error = "#ad292e" if theme == "day" else "#ffaaa6"
    return (
        f'<svg xmlns="http://www.w3.org/2000/svg" xmlns:xlink="http://www.w3.org/1999/xlink" '
        f'width="{width * 2}" height="{height * 2}" viewBox="0 0 {width} {height}">'
        f"<style>{style}</style><defs>{defs}</defs>"
        f'<g class="{theme}" style="--error:{error}">{body}</g></svg>'
    )


def use(group):
    return f'<use xlink:href="#{group}"/>'


def overlay(group, x, y, w, h):
    return (
        f'<svg x="{x}" y="{y}" width="{w}" height="{h}" viewBox="{x} {y} {w} {h}" overflow="hidden">'
        f'<use xlink:href="#{group}"/></svg>'
    )


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--design", required=True)
    ap.add_argument("--media", required=True)
    ap.add_argument("--out", required=True)
    args = ap.parse_args()

    os.makedirs(args.out, exist_ok=True)
    sheets = {
        "en": load_sheet(os.path.join(args.design, "FancyADBMirror-en.svg")),
        "ru": load_sheet(os.path.join(args.design, "FancyADBMirror-ru.svg")),
    }

    assets = {}

    def emit(name, lang, theme, w, h, body):
        svg = build_svg(sheets[lang], theme, w, h, body)
        with open(os.path.join(args.out, name), "w", encoding="utf-8", newline="\n") as f:
            f.write(svg)
        assets[name] = {"w": w * 2, "h": h * 2}

    # Main window M: 648 x 456 DIP.
    for lang in ("en", "ru"):
        emit(f"m-{lang}-empty-day.svg", lang, "day", 648, 456, use("empty"))
        emit(f"m-{lang}-empty-night.svg", lang, "night", 648, 456, use("empty"))
        emit(f"m-{lang}-language-day.svg", lang, "day", 648, 456, use("language"))

    # Connected/live montage from the EN sheet.
    emit("m-en-wifi-ready-control-day.svg", "en", "day", 648, 456, use("wifi-ready"))
    emit(
        "m-en-wifi-ready-view-day.svg",
        "en",
        "day",
        648,
        456,
        use("wifi-ready") + overlay("view-ready", 22, 323, 332, 40),
    )
    battery = overlay("wifi-ready", 400, 144, 208, 25)
    emit("m-en-wifi-live-control-day.svg", "en", "day", 648, 456, use("wifi-live") + battery)
    emit(
        "m-en-wifi-live-view-day.svg",
        "en",
        "day",
        648,
        456,
        use("wifi-live") + battery + overlay("view-ready", 22, 323, 332, 40),
    )

    # Settings S: 552 x 448 DIP. Field overrides change the visible value only.
    dark_field = (
        '<rect x="78" y="393" width="134" height="26" fill="var(--panel)"/>'
        '<text x="84" y="411">Dark</text>'
    )
    emit("s-quality-day-system.svg", "en", "day", 552, 448, use("quality"))
    emit("s-quality-day-dark.svg", "en", "day", 552, 448, use("quality") + dark_field)
    emit("s-quality-night-dark.svg", "en", "night", 552, 448, use("quality") + dark_field)
    emit("s-quality-night-system.svg", "en", "night", 552, 448, use("quality"))
    emit("s-tools-day.svg", "en", "day", 552, 448, use("tools"))
    emit("s-theme-open-day.svg", "en", "day", 552, 448, use("theme-open"))
    menu_dark_selected = (
        use("quality")
        + dark_field
        + '<rect x="69" y="385" width="178" height="42" rx="7" class="focus"/>'
        + '<rect x="72.5" y="239.5" width="171" height="141" rx="7" class="field"/>'
        + '<rect x="77" y="332" width="162" height="44" rx="4" class="sel"/>'
        + '<use xlink:href="#tick" x="87" y="346" class="accent"/>'
        + '<text x="115" y="271">System</text>'
        + '<text x="115" y="315">Light</text>'
        + '<text x="115" y="359" class="bold">Dark</text>'
    )
    emit("s-theme-open-night-dark.svg", "en", "night", 552, 448, menu_dark_selected)

    # Wi-Fi dialog W: 504 x 420 DIP.
    emit("w-pair-day.svg", "en", "day", 504, 420, use("pair"))
    emit("w-connect-day.svg", "en", "day", 504, 420, use("connect"))

    # Dark title bar + contour of the main window (stage.svg geometry, 2x).
    titlebar_dark = (
        '<svg xmlns="http://www.w3.org/2000/svg" width="1298" height="986" viewBox="0 0 649 493">'
        '<path d="M9 0.5 H640 A8.5 8.5 0 0 1 648.5 9 V484 A8.5 8.5 0 0 1 640 492.5 H9 '
        'A8.5 8.5 0 0 1 0.5 484 V9 A8.5 8.5 0 0 1 9 0.5 Z" fill="none" stroke="#404B4E" stroke-width="1"/>'
        '<path d="M0.5 9 A8.5 8.5 0 0 1 9 0.5 H640 A8.5 8.5 0 0 1 648.5 9 V36.5 H0.5 Z" fill="#191E20"/>'
        '<g transform="translate(12.5 9.5) scale(.56)" fill="none" stroke-width="2.8" stroke-linecap="round">'
        '<path stroke="#71DED0" d="M6 3h6q3 0 3 3v16q0 3-3 3H6q-3 0-3-3V6q0-3 3-3ZM7 7h4"/>'
        '<path stroke="#B7C6C7" d="M20 7h6q3 0 3 3v16q0 3-3 3h-6q-3 0-3-3V10q0-3 3-3ZM21 25h4"/></g>'
        '<text x="37.5" y="23.5" fill="#F1F6F5" font-family="Segoe UI" font-size="13" font-weight="600">FancyADBMirror</text>'
        '<path fill="none" stroke="#F1F6F5" stroke-width="1" d="M528.5 19h10M575 14h9v9h-9ZM621 14l9 9m-9 0 9-9"/>'
        '</svg>'
    )
    with open(os.path.join(args.out, "m-titlebar-dark.svg"), "w", encoding="utf-8", newline="\n") as f:
        f.write(titlebar_dark)
    assets["m-titlebar-dark.svg"] = {"w": 1298, "h": 986}

    import json

    with open(os.path.join(args.out, "assets.json"), "w", encoding="utf-8") as f:
        json.dump(assets, f, indent=2)
    print(f"prepared {len(assets)} vector assets in {args.out}")


if __name__ == "__main__":
    main()
