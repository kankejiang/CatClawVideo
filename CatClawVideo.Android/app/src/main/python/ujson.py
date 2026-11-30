"""ujson 兼容层：Chaquopy 的 Python 3.11 仓库没有 ujson 轮子。

drpy 的 base/htmlParser.py 只用 loads/dumps，直接用标准库 json 顶替即可。
"""

from json import *  # noqa: F401,F403
from json import loads, dumps, load, dump  # noqa: F401
