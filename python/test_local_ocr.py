# -*- coding: utf-8 -*-
"""Offline unit tests for python/local_ocr.py."""

import base64
import io
import json
import subprocess
import sys
import unittest
from pathlib import Path

from PIL import Image, ImageDraw, ImageFont

sys.path.insert(0, str(Path(__file__).resolve().parent))
import local_ocr

CJK_FONTS = [
    "C:/Windows/Fonts/msyh.ttc",
    "C:/Windows/Fonts/msyhl.ttc",
    "C:/Windows/Fonts/simhei.ttf",
    "C:/Windows/Fonts/simsun.ttc",
    "C:/Windows/Fonts/Deng.ttf",
    "C:/Windows/Fonts/msjh.ttc",
]
EN_FONTS = [
    "C:/Windows/Fonts/segoeui.ttf",
    "C:/Windows/Fonts/arial.ttf",
    "C:/Windows/Fonts/calibri.ttf",
    "C:/Windows/Fonts/tahoma.ttf",
]
MONO_FONTS = [
    "C:/Windows/Fonts/consola.ttf",
    "C:/Windows/Fonts/cour.ttf",
    "C:/Windows/Fonts/lucon.ttf",
]


def _find_font(candidates, size):
    for path in candidates:
        if Path(path).is_file():
            return ImageFont.truetype(path, size), True
    try:
        return ImageFont.load_default(size=size), False
    except TypeError:
        return ImageFont.load_default(), False


def _make_png_bytes(image: Image.Image) -> bytes:
    buf = io.BytesIO()
    image.save(buf, format="PNG")
    return buf.getvalue()


class LocalOcrTests(unittest.TestCase):
    def test_mixed_light_and_confusable_characters(self):
        img = Image.new("RGB", (740, 210), "white")
        draw = ImageDraw.Draw(img)
        zh_font, has_cjk = _find_font(CJK_FONTS, 26)
        en_header_font, _ = _find_font(EN_FONTS, 26)
        en_font, _ = _find_font(EN_FONTS, 24)
        header_text = "霜铃 Personal Agent" if has_cjk else "Shuangling Personal Agent"
        draw.text((24, 24), header_text, fill="black", font=zh_font if has_cjk else en_header_font)
        draw.text((24, 84), "Build Bill Ball Bell Illegal Intel", fill="black", font=en_font)
        draw.text((24, 140), "B8 O0 HelloWorld_2026", fill="black", font=en_font)

        words = local_ocr.recognize_png_bytes(_make_png_bytes(img))
        self.assertGreater(len(words), 0)
        for w in words:
            self.assertGreaterEqual(w["x"], 0.0)
            self.assertGreaterEqual(w["y"], 0.0)
            self.assertLessEqual(w["x"] + w["w"], img.width + 0.5)
            self.assertLessEqual(w["y"] + w["h"], img.height + 0.5)

        line0 = " ".join(w["text"] for w in words if w["line"] == 0)
        line1 = " ".join(w["text"] for w in words if w["line"] == 1)
        line2 = " ".join(w["text"] for w in words if w["line"] == 2)
        if has_cjk:
            self.assertIn("霜", line0)
            self.assertIn("铃", line0)
        else:
            self.assertIn("Shuangling", line0)
        self.assertIn("Personal", line0)
        self.assertIn("Agent", line0)
        for expected in ("Build", "Bill", "Ball", "Bell", "Illegal", "Intel"):
            self.assertIn(expected, line1)
        self.assertIn("B8", line2)
        self.assertIn("O0", line2)
        self.assertIn("HelloWorld_2026", line2)

    def test_dark_background_code_reading_order(self):
        img = Image.new("RGB", (760, 180), (28, 30, 40))
        draw = ImageDraw.Draw(img)
        mono_font, _ = _find_font(MONO_FONTS, 24)
        draw.text((24, 24), "var B8 = InvalidInput + O0;", fill=(235, 240, 248), font=mono_font)
        draw.text((24, 92), "return LocalImageOcr.JoinSelection();", fill=(235, 240, 248), font=mono_font)

        words = local_ocr.recognize_png_bytes(_make_png_bytes(img))
        line0 = " ".join(w["text"] for w in words if w["line"] == 0)
        line1 = "".join(w["text"] for w in words if w["line"] == 1)
        self.assertTrue(line0.startswith("var"), f"Expected line0 to start with var, got: {line0}")
        self.assertIn("B8", line0)
        self.assertIn("InvalidInput", line0)
        self.assertIn("LocalImageOcr", line1)
        self.assertIn("JoinSelection", line1)

    def test_dark_json_standalone_braces_and_spaces(self):
        img = Image.new("RGB", (540, 220), (30, 30, 30))
        draw = ImageDraw.Draw(img)
        zh_font, has_cjk = _find_font(CJK_FONTS, 15)
        mono_font, _ = _find_font(MONO_FONTS, 15)
        font = zh_font if has_cjk else mono_font
        name_val = "霜铃 Agent" if has_cjk else "Shuangling Agent"
        sample_lines = [
            "{",
            f'    "name": "{name_val}",',
            '    "items": [',
            '        { "id": 1, "ok": true }',
            "    ],",
            '    "port": 8080',
            "}",
        ]
        for idx, text in enumerate(sample_lines):
            draw.text((20, 14 + idx * 24), text, fill=(216, 220, 228), font=font)

        words = local_ocr.recognize_png_bytes(_make_png_bytes(img))
        by_line = {}
        for w in words:
            by_line.setdefault(w["line"], []).append(w)
        line_ids = sorted(by_line.keys())
        self.assertEqual(len(line_ids), 7, f"Expected 7 lines, got: {by_line}")
        self.assertEqual(by_line[line_ids[0]][0]["text"], "{")
        self.assertEqual(by_line[line_ids[-1]][0]["text"], "}")
        self.assertEqual("".join(w["text"] for w in by_line[line_ids[4]]), "],")
        # Indented lines must sit further right than outer braces
        brace_x = by_line[line_ids[0]][0]["x"]
        level1_x = by_line[line_ids[1]][0]["x"]
        level2_x = by_line[line_ids[3]][0]["x"]
        self.assertGreater(level1_x, brace_x + 8.0)
        self.assertGreater(level2_x, level1_x + 8.0)

    def test_clipped_edge_lines_filtered_while_complete_tight_preserved(self):
        zh_font, has_cjk = _find_font(CJK_FONTS, 15)
        en_font, _ = _find_font(EN_FONTS, 15)
        font = zh_font if has_cjk else en_font
        sample_lines = (
            [
                "第一行完整正文：测试顶部刚好零留白",
                "第二行完整正文：中间没有被任何裁剪",
                "第三行完整正文：测试底部刚好零留白",
            ]
            if has_cjk
            else [
                "FirstLine Complete Top Boundary Check",
                "MiddleLine Complete Body Must Survive",
                "ThirdLine Complete Bottom Boundary Check",
            ]
        )
        canvas = Image.new("RGB", (680, 140), (24, 24, 28))
        draw = ImageDraw.Draw(canvas)
        for idx, text in enumerate(sample_lines):
            draw.text((16, 12 + idx * 24), text, fill=(230, 232, 238), font=font)

        # Tight 0px-padding complete crop: all 3 lines must survive
        gray = canvas.convert("L")
        ys = [y for y in range(canvas.height) if any(abs(gray.getpixel((x, y)) - 24) > 25 for x in range(canvas.width))]
        tight = canvas.crop((0, ys[0], canvas.width, ys[-1] + 1))
        tight_words = local_ocr.recognize_png_bytes(_make_png_bytes(tight))
        tight_lines = sorted({w["line"] for w in tight_words})
        self.assertEqual(len(tight_lines), 3, f"Tight complete 3 lines lost rows: {tight_words}")

        # Slice 5px into both top and bottom lines: clipped top/bottom stubs must be dropped, keeping only middle line
        clipped = tight.crop((0, 5, tight.width, tight.height - 5))
        clip_words = local_ocr.recognize_png_bytes(_make_png_bytes(clipped))
        clip_by_line = {}
        for w in clip_words:
            clip_by_line.setdefault(w["line"], []).append(w["text"])
        self.assertEqual(len(clip_by_line), 1, f"Expected only middle line after edge clip, got: {clip_by_line}")
        middle_joined = "".join(next(iter(clip_by_line.values())))
        self.assertIn("第二行完整正文" if has_cjk else "MiddleLine", middle_joined)

    def test_em_dash_preserved_not_turned_into_space(self):
        zh_font, has_cjk = _find_font(CJK_FONTS, 16)
        en_font, _ = _find_font(EN_FONTS, 16)
        font = zh_font if has_cjk else en_font
        lines = (
            ["中文破折号——测试连接效果", "计划——审核——落地"]
            if has_cjk
            else ["Alpha——Beta", "Plan——Review——Ship"]
        )
        for bg, fg in (((255, 255, 255), (20, 20, 20)), ((24, 24, 28), (225, 228, 235))):
            img = Image.new("RGB", (680, 92), bg)
            draw = ImageDraw.Draw(img)
            for idx, text in enumerate(lines):
                draw.text((20, 14 + idx * 28), text, fill=fg, font=font)
            words = local_ocr.recognize_png_bytes(_make_png_bytes(img))
            by_line = {}
            for w in words:
                by_line.setdefault(w["line"], []).append(w)
            self.assertEqual(len(by_line), 2, f"Expected 2 em-dash lines, got: {by_line}")
            for lid in sorted(by_line):
                joined = "".join((" " if (k > 0 and w["sp"]) else "") + w["text"] for k, w in enumerate(by_line[lid]))
                self.assertIn("——", joined, f"Em-dash lost in {joined!r} (bg={bg})")

    def test_tight_uppercase_strips_and_underscore_constants(self):
        font, _ = _find_font(EN_FONTS + MONO_FONTS, 14)
        samples = [
            "ABCDEFGHIJKLMNOPQRSTUVWXYZ",
            "QWERTYUIOP",
            "HTTP_STATUS_CODE",
            "OUTBOUND_POLICY",
            "USER_AGENT",
            "MAX_SIDE_LEN",
            "SEARCH_TEXT_FILES",
        ]
        for text in samples:
            tmp = Image.new("RGB", (700, 60), (24, 24, 28))
            bbox = ImageDraw.Draw(tmp).textbbox((10, 10), text, font=font)
            w_img = max(16, bbox[2] - bbox[0] + 12)
            h_img = max(14, bbox[3] - bbox[1] + 8)
            im = Image.new("RGB", (w_img, h_img), (24, 24, 28))
            ImageDraw.Draw(im).text((6 - (bbox[0] - 10), 4 - (bbox[1] - 10)), text, fill=(228, 232, 240), font=font)
            words = local_ocr.recognize_png_bytes(_make_png_bytes(im))
            joined = "".join((" " if (k > 0 and w["sp"]) else "") + w["text"] for k, w in enumerate(words))
            self.assertEqual(joined, text, f"Tight uppercase strip failed for {text!r}: got {joined!r}")

    def test_worker_stdio_protocol(self):
        img = Image.new("RGB", (440, 100), "white")
        draw = ImageDraw.Draw(img)
        zh_font, has_cjk = _find_font(CJK_FONTS, 26)
        en_font, _ = _find_font(EN_FONTS, 26)
        sample_text = "霜铃测试 B8" if has_cjk else "Shuangling Test B8"
        draw.text((24, 28), sample_text, fill="black", font=zh_font if has_cjk else en_font)
        b64 = base64.b64encode(_make_png_bytes(img)).decode("ascii")

        script = Path(__file__).resolve().parent / "local_ocr.py"
        proc = subprocess.Popen(
            [sys.executable, "-I", "-B", "-X", "utf8", str(script)],
            stdin=subprocess.PIPE,
            stdout=subprocess.PIPE,
            stderr=subprocess.PIPE,
            text=True,
            encoding="utf-8",
        )
        try:
            stdout, stderr = proc.communicate(
                json.dumps({"cmd": "ping"}) + "\n"
                + json.dumps({"png_base64": b64}) + "\n"
                + json.dumps({"cmd": "quit"}) + "\n",
                timeout=30,
            )
            self.assertEqual(proc.returncode, 0, stderr)
            lines = [json.loads(line) for line in stdout.strip().splitlines() if line.strip()]
            self.assertEqual(len(lines), 3)
            self.assertTrue(lines[0]["ok"] and lines[0]["pong"])
            self.assertTrue(lines[1]["ok"])
            self.assertIn("rapidocr", lines[1]["engine"])
            joined = "".join(w["text"] for w in lines[1]["words"])
            if has_cjk:
                self.assertIn("霜铃", joined)
            else:
                self.assertIn("Shuangling", joined)
            self.assertIn("B8", joined)
            self.assertTrue(lines[2]["quit"])
        finally:
            if proc.poll() is None:
                proc.kill()


if __name__ == "__main__":
    unittest.main()
