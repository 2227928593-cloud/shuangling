# 中国大陆城市索引

`ChinaCities.tsv` 使用 [GeoNames](https://www.geonames.org/) 的 [CN 地名数据](https://download.geonames.org/export/dump/CN.zip)，下载于 2026 年 12 月 1 日。GeoNames 数据依据 [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/) 提供。

本索引筛选了城市、县区及部分行政中心，保留坐标、GeoNames ID 和搜索别名，整理了省级地区名称，并将用于搜索的部分汉字转成简体。可用 `tools/build-china-cities.py` 和公开的 `CN.zip` 重新生成。地名数据用于天气城市搜索。原始数据的字段与许可见 [GeoNames 说明](https://download.geonames.org/export/dump/readme.txt)。
