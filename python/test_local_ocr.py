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
