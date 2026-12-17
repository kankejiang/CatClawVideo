# -*- coding: utf-8 -*-
"""
直播页改版 HTML demo 自测脚本（Playwright + 本机 Edge）。
运行：
    python prototype/live-redesign/selftest.py
会实际点击/输入/键盘操作页面，校验状态变化与截图输出到 shots/。
"""
import sys
import time
from pathlib import Path

from playwright.sync_api import sync_playwright

ROOT = Path(__file__).resolve().parent
URL = (ROOT / "index.html").as_uri()
SHOTS = ROOT / "shots"
SHOTS.mkdir(exist_ok=True)
EDGE = r"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe"

passed = 0
failed = []


def check(name, cond, extra=""):
    global passed
    if cond:
        passed += 1
        print(f"  PASS  {name}")
    else:
        failed.append(name + (f" :: {extra}" if extra else ""))
        print(f"  FAIL  {name}  {extra}")


def run():
    console_errors = []
    page_errors = []
    with sync_playwright() as p:
        browser = p.chromium.launch(executable_path=EDGE, headless=True, args=["--hide-scrollbars"])
        page = browser.new_page(viewport={"width": 560, "height": 1080})
        page.on("console", lambda m: console_errors.append(m.text) if m.type == "error" else None)
        page.on("pageerror", lambda e: page_errors.append(str(e)))
        page.goto(URL)
        page.wait_for_timeout(600)

        print("== 竖屏：初始状态 ==")
        check("页面标题", page.title() == "猫爪影视 · 直播页改版原型", page.title())
        check("竖屏可见", page.locator("#devicePortrait").is_visible())
        check("横屏隐藏", not page.locator("#deviceLandscape").is_visible())
        check("频道统计 57", page.locator("#pMeta").inner_text() == "57 个频道 · 3 个分组", page.locator("#pMeta").inner_text())
        check("竖屏频道卡 57 张", page.locator("#pGrid .ch-tile").count() == 57, str(page.locator("#pGrid .ch-tile").count()))
        check("横屏频道行 57 行(已渲染)", page.locator("#lList .l-row").count() == 57)
        check("默认选中 CCTV-1", page.locator("#pStage .stage-name").inner_text() == "CCTV-1 综合")
        check("收藏初始 3 个", page.locator("#pFavCount").inner_text() == "3", page.locator("#pFavCount").inner_text())
        check("分组标签 4 个", page.locator("#pTabs .tab").count() == 4, str(page.locator("#pTabs .tab").count()))
        page.screenshot(path=str(SHOTS / "portrait.png"))
        page.locator("#devicePortrait .p-nav .nav-item").first.click()
        page.wait_for_timeout(150)
        check("底部导航非直播项给出反馈", "只做直播页" in page.locator("#toast").inner_text(), page.locator("#toast").inner_text())

        print("== 竖屏：点频道 / 播放 / 收藏 ==")
        page.locator('#pGrid .ch-tile[data-num="25"]').click()
        page.wait_for_timeout(150)
        check("点湖南卫视 → 舞台切换", page.locator("#pStage .stage-name").inner_text() == "湖南卫视", page.locator("#pStage .stage-name").inner_text())
        check("选中的卡片高亮", page.locator('#pGrid .ch-tile.on[data-num="25"]').count() == 1)
        check("选中后未在播放", page.locator("#pStage.is-playing").count() == 0)
        page.locator("#pStage .stage-name").click()
        page.wait_for_timeout(150)
        check("点直播舞台也能起播", page.locator("#pStage.is-playing").count() == 1)
        page.locator("#pStage .stage-name").click()
        page.wait_for_timeout(150)
        check("再点舞台暂停", page.locator("#pStage.is-playing").count() == 0)
        page.locator('#pActions [data-act="toggle-play"]').click()
        page.wait_for_timeout(150)
        check("点观看直播 → 播放态", page.locator("#pStage.is-playing").count() == 1)
        check("按钮变暂停", "暂停播放" in page.locator("#pActions").inner_text(), page.locator("#pActions").inner_text())
        check("toast 提示正在播放", "正在播放：湖南卫视" in page.locator("#toast").inner_text(), page.locator("#toast").inner_text())
        page.screenshot(path=str(SHOTS / "portrait-playing.png"))
        page.locator('#pActions [data-act="toggle-play"]').click()
        page.wait_for_timeout(150)
        check("再点 → 暂停", page.locator("#pStage.is-playing").count() == 0 and "观看直播" in page.locator("#pActions").inner_text())

        page.locator('#pGrid .ch-tile[data-num="26"] .ch-star').click()
        page.wait_for_timeout(150)
        check("收藏 CCTV-4? 计数 +1", page.locator("#pFavCount").inner_text() == "4", page.locator("#pFavCount").inner_text())
        check("收藏后舞台未变", page.locator("#pStage .stage-name").inner_text() == "湖南卫视")
        check("toast 已收藏", "已收藏" in page.locator("#toast").inner_text(), page.locator("#toast").inner_text())
        page.locator("#pFavBtn").click()
        page.wait_for_timeout(150)
        check("收藏筛选 → 4 张", page.locator("#pGrid .ch-tile").count() == 4, str(page.locator("#pGrid .ch-tile").count()))
        check("收藏筛选标题", page.locator("#pSecTitle").inner_text() == "我的收藏", page.locator("#pSecTitle").inner_text())
        page.locator("#pFavBtn").click()
        page.wait_for_timeout(150)
        check("取消收藏筛选 → 57 张", page.locator("#pGrid .ch-tile").count() == 57)

        print("== 竖屏：分组 / 搜索 ==")
        page.locator('#pTabs .tab[data-group="央视"]').click()
        page.wait_for_timeout(150)
        check("央视分组 24", page.locator("#pGrid .ch-tile").count() == 24, str(page.locator("#pGrid .ch-tile").count()))
        check("标题 央视频道", page.locator("#pSecTitle").inner_text() == "央视频道", page.locator("#pSecTitle").inner_text())
        page.locator('#pTabs .tab[data-group=""]').click()
        page.wait_for_timeout(150)
        check("回到全部 57", page.locator("#pGrid .ch-tile").count() == 57)

        page.fill("#pSearch", "湖南")
        page.wait_for_timeout(150)
        check("搜索湖南 → 1 张", page.locator("#pGrid .ch-tile").count() == 1, str(page.locator("#pGrid .ch-tile").count()))
        check("搜索标题", page.locator("#pSecTitle").inner_text() == "搜索结果")
        check("清空按钮出现", page.locator("#devicePortrait .search-clear").is_visible())
        page.fill("#pSearch", "不存在")
        page.wait_for_timeout(150)
        check("无结果空态", page.locator("#pGrid .grid-empty").count() == 1 and "没有匹配的频道" in page.locator("#pGrid .grid-empty").inner_text())
        page.locator('#pGrid [data-act="clear-filters"]').click()
        page.wait_for_timeout(150)
        check("清除筛选恢复 57", page.locator("#pGrid .ch-tile").count() == 57 and page.locator("#pSearch").input_value() == "")

        page.locator("#pScroll").evaluate("el => el.scrollTop = 640")
        page.wait_for_timeout(250)
        page.screenshot(path=str(SHOTS / "portrait-list.png"))

        print("== 竖屏：节目单 ==")
        page.locator("#pScroll").evaluate("el => el.scrollTop = 0")
        page.locator('#pActions [data-act="open-epg"]').click()
        page.wait_for_timeout(250)
        sheet = page.locator(".device:not(.hidden) .modal-sheet")
        check("节目单弹出", sheet.count() == 1)
        check("节目单标题含湖南卫视", "湖南卫视" in sheet.inner_text())
        check("今天有 LIVE 行", page.locator(".device:not(.hidden) .efull.live").count() == 1)
        check("节目单条目 > 6", page.locator(".device:not(.hidden) .efull").count() > 6, str(page.locator(".device:not(.hidden) .efull").count()))
        page.screenshot(path=str(SHOTS / "portrait-epg.png"))
        page.locator('.device:not(.hidden) [data-act="epg-day"][data-day="-1"]').click()
        page.wait_for_timeout(200)
        check("切到昨天无 LIVE", page.locator(".device:not(.hidden) .efull.live").count() == 0)
        check("昨天有回看按钮", page.locator(".device:not(.hidden) .ereplay").count() > 0)
        check("meta 显示历史节目", "历史节目" in page.locator(".device:not(.hidden) .epg-modal-meta").inner_text())
        page.locator(".device:not(.hidden) .ereplay").first.click()
        page.wait_for_timeout(200)
        check("点回看 toast", "回看：湖南卫视" in page.locator("#toast").inner_text(), page.locator("#toast").inner_text())
        page.locator('.device:not(.hidden) .sheet-head [data-act="close-modal"]').click()
        page.wait_for_timeout(200)
        check("节目单关闭", page.locator(".modal-sheet").count() == 0)

        print("== 竖屏：直播源管理 / 新增 / 删除 / 空态 ==")
        page.locator('#devicePortrait .p-head [data-act="open-sources"]').click()
        page.wait_for_timeout(250)
        check("直播源弹层", page.locator(".device:not(.hidden) .modal-sheet").count() == 1 and "直播源" in page.locator(".device:not(.hidden) .modal-sheet h2").inner_text())
        check("源行 5 行(合并+4源)", page.locator(".device:not(.hidden) .src-row").count() == 5, str(page.locator(".device:not(.hidden) .src-row").count()))
        page.screenshot(path=str(SHOTS / "portrait-sources.png"))
        page.fill("#newSourceUrl", "ftp://bad-url")
        page.locator('.device:not(.hidden) [data-act="add-source"]').click()
        page.wait_for_timeout(200)
        check("非法地址报错", page.locator("#addSrcErr").is_visible() and "http" in page.locator("#addSrcErr").inner_text(), page.locator("#addSrcErr").inner_text())
        page.fill("#newSourceUrl", "https://demo.example.com/live.m3u")
        page.locator("#newSourceUrl").press("Enter")
        page.wait_for_timeout(250)
        check("新增源成功关闭弹层", page.locator(".modal-sheet").count() == 0)
        check("新增源成为当前源", "demo.example.com" in page.locator("#pSources .src-chip.on").inner_text(), page.locator("#pSources .src-chip.on").inner_text())
        check("新增源 toast", "已添加直播源：demo.example.com" in page.locator("#toast").inner_text(), page.locator("#toast").inner_text())

        page.locator("#pSources .src-chip[data-source='s2']").click()
        page.wait_for_timeout(200)
        check("切源 s2 → 37 个频道 2 个分组", page.locator("#pMeta").inner_text() == "37 个频道 · 2 个分组", page.locator("#pMeta").inner_text())
        check("切源 s2 → 37 张卡", page.locator("#pGrid .ch-tile").count() == 37, str(page.locator("#pGrid .ch-tile").count()))
        page.locator("#pSources .src-chip[data-source='all']").click()
        page.wait_for_timeout(200)
        check("全部源 → 57", page.locator("#pMeta").inner_text() == "57 个频道 · 3 个分组", page.locator("#pMeta").inner_text())

        # 删除全部源 → 空态
        page.locator('#devicePortrait .p-head [data-act="open-sources"]').click()
        page.wait_for_timeout(250)
        for _ in range(10):
            dels = page.locator(".device:not(.hidden) .src-del")
            if dels.count() == 0:
                break
            dels.first.click()
            page.wait_for_timeout(180)
        check("删空后空态出现", page.locator("#pEmpty").is_visible() and not page.locator("#pLive").is_visible())
        page.screenshot(path=str(SHOTS / "portrait-empty.png"))
        page.fill("#pEmptyUrl", "https://new.example.com/tv.m3u")
        page.locator('#pEmpty [data-act="empty-add"]').click()
        page.wait_for_timeout(250)
        check("空态添加源后恢复", page.locator("#pLive").is_visible() and not page.locator("#pEmpty").is_visible())
        check("空态添加后 57 频道", page.locator("#pMeta").inner_text() == "57 个频道 · 3 个分组", page.locator("#pMeta").inner_text())

        print("== 横屏 ==")
        page.set_viewport_size({"width": 1140, "height": 740})
        page.goto(URL + "?orient=landscape")
        page.wait_for_timeout(600)
        check("横屏可见", page.locator("#deviceLandscape").is_visible() and not page.locator("#devicePortrait").is_visible())
        check("横屏频道行 57", page.locator("#lList .l-row").count() == 57, str(page.locator("#lList .l-row").count()))
        check("横屏舞台 CCTV-1", page.locator("#lStage .stage-name").inner_text() == "CCTV-1 综合")
        check("右侧节目单 7 行", page.locator("#lEpg .epg-row").count() == 7, str(page.locator("#lEpg .epg-row").count()))
        check("右侧节目单 1 行 LIVE", page.locator("#lEpg .epg-row.live").count() == 1)
        check("右侧时间列", page.locator("#lEpgDate").inner_text() != "")
        page.screenshot(path=str(SHOTS / "landscape.png"))

        page.locator('#lList .l-row[data-num="25"]').click()
        page.wait_for_timeout(250)
        check("横屏点湖南卫视", page.locator("#lStage .stage-name").inner_text() == "湖南卫视")
        check("行选中高亮", page.locator('#lList .l-row.on[data-num="25"]').count() == 1)
        check("右侧节目单联动", "乘风破浪" in page.locator("#lEpg").inner_text())
        check("侧栏 meta CH 25", "CH 25" in page.locator("#lSideMeta").inner_text())
        page.locator("#lList").evaluate("el => el.scrollTop = 0")

        print("== 横屏：键盘 ==")
        page.keyboard.press("ArrowDown")
        page.wait_for_timeout(200)
        check("↓ 换台到 26", page.locator("#lStage .stage-name").inner_text() == "浙江卫视", page.locator("#lStage .stage-name").inner_text())
        page.keyboard.press("ArrowUp")
        page.wait_for_timeout(200)
        check("↑ 换回 25", page.locator("#lStage .stage-name").inner_text() == "湖南卫视")
        page.keyboard.press("f")
        page.wait_for_timeout(200)
        check("F 取消收藏(已收藏的湖南)", page.locator("#lFavCount").inner_text() == "2", page.locator("#lFavCount").inner_text())
        page.keyboard.press("f")
        page.wait_for_timeout(200)
        check("F 再收藏", page.locator("#lFavCount").inner_text() == "3", page.locator("#lFavCount").inner_text())
        page.keyboard.press("Enter")
        page.wait_for_timeout(200)
        check("Enter 起播", page.locator("#lStage.is-playing").count() == 1 and "暂停播放" in page.locator("#lActions").inner_text())
        page.screenshot(path=str(SHOTS / "landscape-playing.png"))
        page.keyboard.press("Enter")
        page.wait_for_timeout(200)
        check("Enter 暂停", page.locator("#lStage.is-playing").count() == 0)
        page.keyboard.press("e")
        page.wait_for_timeout(250)
        check("E 打开节目单", page.locator(".device:not(.hidden) .modal-sheet").count() == 1)
        page.screenshot(path=str(SHOTS / "landscape-epg.png"))
        page.keyboard.press("Escape")
        page.wait_for_timeout(200)
        check("Esc 关闭节目单", page.locator(".modal-sheet").count() == 0)

        print("== 横屏：右侧节目单 / 直播源 ==")
        page.locator("#lEpg .epg-row:not(.live) .epg-tag.replay").first.click()
        page.wait_for_timeout(200)
        check("横屏回看 toast", "回看：湖南卫视" in page.locator("#toast").inner_text(), page.locator("#toast").inner_text())
        page.locator("#lEpg .epg-row:not(.live)").first.click()
        page.wait_for_timeout(250)
        check("点节目单行 → 弹层", page.locator(".device:not(.hidden) .modal-sheet").count() == 1)
        page.locator(".device:not(.hidden) .modal-backdrop").click(position={"x": 10, "y": 10})
        page.wait_for_timeout(200)
        check("点遮罩关闭", page.locator(".modal-sheet").count() == 0)

        page.locator("#deviceLandscape .source-btn").click()
        page.wait_for_timeout(250)
        check("横屏直播源弹层", page.locator(".device:not(.hidden) .modal-sheet").count() == 1 and "直播源" in page.locator(".device:not(.hidden) .modal-sheet h2").inner_text())
        page.screenshot(path=str(SHOTS / "landscape-sources.png"))
        page.locator(".device:not(.hidden) .modal-backdrop").click(position={"x": 10, "y": 10})
        page.wait_for_timeout(200)

        page.locator('.seg button[data-orient="portrait"]').click()
        page.wait_for_timeout(300)
        check("切回竖屏", page.locator("#devicePortrait").is_visible() and not page.locator("#deviceLandscape").is_visible())
        check("切回竖屏保留选中 湖南", page.locator("#pStage .stage-name").inner_text() == "湖南卫视")
        check("切回竖屏保留收藏 3", page.locator("#pFavCount").inner_text() == "3")

        page.screenshot(path=str(SHOTS / "portrait-final.png"))

        print("== 控制台 ==")
        check("无 pageerror", len(page_errors) == 0, "; ".join(page_errors))
        check("无 console error", len(console_errors) == 0, "; ".join(console_errors))
        browser.close()

    print(f"\n结果：{passed} passed, {len(failed)} failed")
    if failed:
        print("失败项：")
        for f in failed:
            print("  -", f)
        sys.exit(1)


if __name__ == "__main__":
    run()
