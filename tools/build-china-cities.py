"""Build the offline mainland city index from the UTF-8 GeoNames CN snapshot."""
import ctypes
import re
import sys
import zipfile
from pathlib import Path

PROVINCES = dict(zip(
    "01 02 03 04 05 06 07 08 09 10 11 12 13 14 15 16 18 19 20 21 22 23 24 25 26 28 29 30 31 32 33".split(),
    "安徽 浙江 江西 江苏 吉林 青海 福建 黑龙江 河南 河北 湖南 湖北 新疆 西藏 甘肃 广西 贵州 辽宁 内蒙古 宁夏 北京 上海 山西 山东 陕西 天津 云南 广东 海南 四川 重庆".split(),
))
RANK = {"PPLC": 10, "PPLA": 9, "PPLA2": 8, "PPLA3": 7, "ADM2": 5, "ADM3": 4, "PPL": 3}
HAN = re.compile(r"^[\u3400-\u9fff·]+$")
_map = ctypes.windll.kernel32.LCMapStringW
_map.argtypes = (ctypes.c_uint, ctypes.c_uint, ctypes.c_wchar_p, ctypes.c_int, ctypes.c_wchar_p, ctypes.c_int)
_map.restype = ctypes.c_int


def simplify(value):
    result = ctypes.create_unicode_buffer(len(value) + 2)
    if _map(0x0804, 0x02000000, value, len(value), result, len(result)):
        return result.value
    return value


def build(source, output):
    entries = {}
    with zipfile.ZipFile(source) as archive, archive.open("CN.txt") as rows:
        for raw in rows:
            record = raw.decode("utf-8").rstrip("\r\n").split("\t")
            if len(record) != 19:
                continue
            place_id, name, ascii_name, alt, latitude, longitude, _, code, country, _, province = record[:11]
            if country != "CN" or province not in PROVINCES or code not in RANK:
                continue
            population = int(record[14] or "0")
            if code == "PPL" and population < 100000:
                continue
            candidates = list(dict.fromkeys(simplify(x) for x in [name] + alt.split(",") if HAN.fullmatch(x)))
            if not candidates:
                continue
            suffixes = "市" if code in {"PPLC", "PPLA", "PPLA2", "ADM2"} else "市县区旗"
            title = next((s for s in candidates if s[-1] in suffixes and len(s) > 1), candidates[0])
            if code in {"PPLC", "PPLA"} and province in {"22", "23", "28", "33"}:
                title = PROVINCES[province] + "市"
            aliases = sorted(set(candidates + [name, ascii_name]) - {"", title})
            district = PROVINCES[province]
            score = RANK[code] * 100000000 + min(population, 99999999)
            row = (title, district, str(round(float(latitude), 4)), str(round(float(longitude), 4)), str(score), ",".join(aliases), place_id)
            key = (district, title)
            if key not in entries or int(entries[key][4]) < score:
                entries[key] = row
    ordered = sorted(entries.values(), key=lambda row: (-int(row[4]), row[0], row[1]))
    output.write_text("".join("\t".join(row) + "\n" for row in ordered), encoding="utf-8")
    print(f"{len(ordered)} places; {len({row[1] for row in ordered})} mainland regions")


if __name__ == "__main__":
    build(Path(sys.argv[1]), Path(sys.argv[2]))
