(function () {
  'use strict';

  var TAB_NAMES = ['source', 'video', 'search', 'config'];
  var TAB_TITLES = {
    source: '站点推送',
    video: '遥控推片',
    search: '搜索片名',
    config: '直播与接口'
  };
  var URL_HINT = '支持 TVBox、影视仓订阅与 MacCMS 接口；地址只发送到这台电视。';
  var ICON_ARROW = '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="m9 5 7 7-7 7"/></svg>';

  var state = {
    tab: 'source',
    online: false,
    status: null,
    media: null,
    sourceBusy: false
  };
  var toastTimer = 0;

  function $(id) {
    return document.getElementById(id);
  }

  function all(selector) {
    return Array.prototype.slice.call(document.querySelectorAll(selector));
  }

  function text(value, fallback) {
    var result = value === undefined || value === null ? '' : String(value);
    return result || (fallback || '');
  }

  function escapeHtml(value) {
    return text(value)
      .replace(/&/g, '&amp;')
      .replace(/</g, '&lt;')
      .replace(/>/g, '&gt;')
      .replace(/"/g, '&quot;')
      .replace(/'/g, '&#39;');
  }

  function toast(message, tone) {
    var el = $('toast');
    if (!el) return;
    el.textContent = text(message);
    el.setAttribute('data-tone', tone || 'info');
    el.classList.add('is-visible');
    window.clearTimeout(toastTimer);
    toastTimer = window.setTimeout(function () {
      el.classList.remove('is-visible');
    }, 3400);
  }

  // ── 标签切换 ─────────────────────────────────────────────────

  function setTab(name, options) {
    if (TAB_NAMES.indexOf(name) < 0) name = 'source';
    state.tab = name;
    all('[data-panel]').forEach(function (panel) {
      var active = panel.getAttribute('data-panel') === name;
      panel.hidden = !active;
      panel.classList.toggle('is-active', active);
    });
    all('[data-tab]').forEach(function (button) {
      var active = button.getAttribute('data-tab') === name;
      button.classList.toggle('is-active', active);
      if (active) button.setAttribute('aria-current', 'page');
      else button.removeAttribute('aria-current');
    });
    document.title = TAB_TITLES[name] + ' · 猫爪影视';

    if (!options || options.updateUrl !== false) {
      try {
        var url = new URL(window.location.href);
        if (name === 'source') url.searchParams.delete('tab');
        else url.searchParams.set('tab', name);
        url.hash = '';
        window.history.replaceState(null, '', url.pathname + url.search);
      } catch (ignore) {}
    }
    if (options && options.scroll) {
      window.scrollTo(0, 0);
    }
    if (name === 'video') loadMedia();
  }

  all('[data-tab]').forEach(function (button) {
    button.addEventListener('click', function () {
      setTab(button.getAttribute('data-tab'), { scroll: true });
    });
  });

  // ── 通用请求 ─────────────────────────────────────────────────

  function postForm(path, payload, timeoutMs) {
    var body = new URLSearchParams();
    Object.keys(payload || {}).forEach(function (key) {
      var value = payload[key];
      if (value !== undefined && value !== null) body.append(key, String(value));
    });
    var controller = typeof AbortController !== 'undefined' ? new AbortController() : null;
    var timer = 0;
    if (controller) {
      timer = window.setTimeout(function () {
        controller.abort();
      }, timeoutMs || 20000);
    }
    return window.fetch(path, {
      method: 'POST',
      headers: { 'Content-Type': 'application/x-www-form-urlencoded;charset=UTF-8' },
      body: body.toString(),
      cache: 'no-store',
      signal: controller ? controller.signal : undefined
    }).then(function (response) {
      var contentType = response.headers.get('content-type') || '';
      if (contentType.indexOf('application/json') >= 0) {
        return response.json().then(function (data) {
          return { ok: response.ok, status: response.status, data: data, text: '' };
        }, function () {
          return { ok: response.ok, status: response.status, data: null, text: '' };
        });
      }
      return response.text().then(function (raw) {
        return { ok: response.ok, status: response.status, data: null, text: raw };
      }, function () {
        return { ok: response.ok, status: response.status, data: null, text: '' };
      });
    }, function (error) {
      if (error && error.name === 'AbortError') {
        throw new Error('请求超时了，请检查手机和电视是否在同一个 Wi-Fi，然后重试。');
      }
      throw new Error('连接不到电视，请确认推送页仍然打开，且手机和电视在同一个 Wi-Fi。');
    }).then(function (result) {
      if (timer) window.clearTimeout(timer);
      return result;
    }, function (error) {
      if (timer) window.clearTimeout(timer);
      throw error;
    });
  }

  function getJson(path, timeoutMs) {
    var controller = typeof AbortController !== 'undefined' ? new AbortController() : null;
    var timer = 0;
    if (controller) {
      timer = window.setTimeout(function () {
        controller.abort();
      }, timeoutMs || 5000);
    }
    return window.fetch(path, {
      cache: 'no-store',
      signal: controller ? controller.signal : undefined
    }).then(function (response) {
      if (timer) window.clearTimeout(timer);
      if (!response.ok) throw new Error('HTTP ' + response.status);
      return response.json();
    }, function (error) {
      if (timer) window.clearTimeout(timer);
      throw error;
    });
  }

  function setFormBusy(form, busy) {
    if (!form) return;
    var button = form.querySelector('button[type="submit"]');
    if (button) {
      button.disabled = !!busy;
      button.classList.toggle('is-loading', !!busy);
    }
    form.setAttribute('aria-busy', busy ? 'true' : 'false');
  }

  // ── 地址校验 ─────────────────────────────────────────────────

  function validateHttpUrl(raw) {
    var value = text(raw).trim();
    if (!value) return { ok: false, message: '请先粘贴订阅地址。' };
    var parsed;
    try {
      parsed = new URL(value);
    } catch (error) {
      return { ok: false, message: '链接格式不太对，请检查是否以 http:// 或 https:// 开头。' };
    }
    if (parsed.protocol !== 'http:' && parsed.protocol !== 'https:') {
      return { ok: false, message: '只支持 http:// 或 https:// 开头的订阅地址。' };
    }
    if (!parsed.hostname) {
      return { ok: false, message: '链接里缺少域名或 IP 地址，请检查后重试。' };
    }
    return { ok: true, url: value };
  }

  function markInvalid(input, invalid) {
    if (!input) return;
    if (invalid) input.setAttribute('aria-invalid', 'true');
    else input.removeAttribute('aria-invalid');
  }

  function requireHttpInput(input, emptyMessage) {
    var check = validateHttpUrl(input ? input.value : '');
    if (!check.ok) {
      markInvalid(input, true);
      if (input) input.focus();
      toast(emptyMessage || check.message, 'error');
      return null;
    }
    markInvalid(input, false);
    return check.url;
  }

  // ── 站点推送（核心） ─────────────────────────────────────────

  var sourceForm = $('sourceForm');
  var subUrl = $('subUrl');
  var subName = $('subName');
  var urlHint = $('urlHint');
  var sourceResult = $('sourceResult');
  var sourceSubmit = $('sourceSubmit');
  var sourceSubmitText = $('sourceSubmitText');
  var pasteBtn = $('pasteBtn');

  function clearUrlError() {
    if (!subUrl || !urlHint) return;
    subUrl.removeAttribute('aria-invalid');
    urlHint.classList.remove('is-error');
    urlHint.textContent = URL_HINT;
  }

  function showUrlError(message) {
    if (!subUrl || !urlHint) return;
    subUrl.setAttribute('aria-invalid', 'true');
    urlHint.classList.add('is-error');
    urlHint.textContent = message;
    subUrl.focus();
  }

  function setSourceBusy(busy, loadingText) {
    state.sourceBusy = !!busy;
    sourceSubmit.disabled = !!busy;
    sourceSubmit.classList.toggle('is-loading', !!busy);
    sourceForm.setAttribute('aria-busy', busy ? 'true' : 'false');
    if (loadingText) sourceSubmitText.textContent = loadingText;
  }

  function renderSourcePending(message) {
    sourceResult.innerHTML = '<div class="result-pending" role="status">' +
      '<span class="spinner" aria-hidden="true"></span><span>' + escapeHtml(message) + '</span></div>';
  }

  /** 小屏上结果卡可能落在键盘 / 首屏外，插入后把它带到固定顶栏下方。 */
  function revealSourceResult() {
    window.requestAnimationFrame(function () {
      if (!sourceResult || !sourceResult.firstChild) return;
      var rect = sourceResult.getBoundingClientRect();
      var header = document.querySelector('.site-header');
      var topLimit = (header ? header.getBoundingClientRect().height : 0) + 16;
      var safeBottom = window.innerHeight - 20;
      if (rect.top >= topLimit && rect.bottom <= safeBottom) return;
      sourceResult.style.scrollMarginTop = Math.round(topLimit) + 'px';
      try {
        var reduced = window.matchMedia && window.matchMedia('(prefers-reduced-motion: reduce)').matches;
        sourceResult.scrollIntoView({ behavior: reduced ? 'auto' : 'smooth', block: 'start' });
      } catch (ignore) {
        sourceResult.scrollIntoView();
      }
    });
  }

  function renderSourceSuccess(data) {
    var subscription = data.subscription || {};
    var stats = data.stats || {};
    var name = text(subscription.name, '新订阅');
    var total = Number(stats.total) || 0;
    var playable = Number(stats.playable) || 0;
    var activeSite = text(data.activeSite);
    var lineIndex = Number(subscription.lineIndex) || 0;
    var preview = Array.isArray(data.sites) ? data.sites.slice(0, 6) : [];
    var chips = preview.map(function (site) {
      return '<span>' + escapeHtml(site) + '</span>';
    }).join('');
    if (playable > preview.length) {
      chips += '<span class="more">+' + (playable - preview.length) + ' 个可用站点</span>';
    }
    var summary = '已载入 ' + total + ' 个站点';
    summary += playable === total ? '，全部可用' : '，其中 ' + playable + ' 个可用';
    if (lineIndex > 0) summary += ' · 线路 ' + (lineIndex + 1);
    summary += '。';
    if (activeSite) summary += '电视当前切到「' + escapeHtml(activeSite) + '」。';
    else summary += '电视已完成切换。';
    sourceResult.innerHTML = '<div class="result-card result-success" role="status">' +
      '<div class="result-body">' +
      '<span class="result-kicker">已同步</span>' +
      '<h3>' + escapeHtml(name) + ' 已同步到电视</h3>' +
      '<p>' + summary + '</p>' +
      (chips ? '<div class="result-sites">' + chips + '</div>' : '') +
      '</div></div>';
    revealSourceResult();
  }

  function renderSourceError(message) {
    sourceResult.innerHTML = '<div class="result-card result-error" role="alert">' +
      '<div class="result-body">' +
      '<span class="result-kicker">推送失败</span>' +
      '<h3>没能推送到电视</h3>' +
      '<p>' + escapeHtml(message || '请检查地址是否可以访问，或稍后再试。') + '</p>' +
      '</div></div>';
    revealSourceResult();
  }

  function renderLineChooser(data) {
    var lines = Array.isArray(data.lines) ? data.lines : [];
    var items = lines.map(function (line, position) {
      var index = Number(line.index);
      if (!isFinite(index) || index < 0) index = position;
      var number = String(index + 1);
      if (number.length < 2) number = '0' + number;
      return '<button type="button" class="line-option" data-line="' + index + '">' +
        '<span class="line-num">' + escapeHtml(number) + '</span>' +
        '<span class="line-copy"><b>' + escapeHtml(text(line.name, '线路 ' + (index + 1))) + '</b></span>' +
        ICON_ARROW + '</button>';
    }).join('');
    sourceResult.innerHTML = '<div class="result-card result-lines">' +
      '<div class="result-head">' +
      '<div class="result-body">' +
      '<span class="result-kicker">选择线路</span>' +
      '<h3>发现 ' + lines.length + ' 条线路，请选择一条推送到电视</h3>' +
      '<p>电视会通过所选线路读取站点，之后仍可在「源配置」里管理。</p>' +
      '</div></div>' +
      '<div class="line-list" role="group" aria-label="可选线路">' + items + '</div></div>';
    all('.line-option').forEach(function (option) {
      option.addEventListener('click', function () {
        submitSubscription(Number(option.getAttribute('data-line')));
      });
    });
    revealSourceResult();
  }

  function submitSubscription(lineIndex) {
    if (state.sourceBusy) return;
    clearUrlError();
    var url = text(subUrl.value).trim();
    if (!url) {
      showUrlError('请先粘贴订阅地址。');
      renderSourceError('还没有填写订阅地址。把订阅链接粘贴到上面的输入框，再推送到电视。');
      return;
    }
    var check = validateHttpUrl(url);
    if (!check.ok) {
      showUrlError(check.message);
      renderSourceError(check.message);
      return;
    }
    var payload = { url: check.url };
    var name = text(subName.value).trim();
    if (name) payload.name = name;
    var choosingLine = typeof lineIndex === 'number' && isFinite(lineIndex);
    if (choosingLine) payload.line = String(lineIndex);

    subUrl.blur();
    subName.blur();
    setSourceBusy(true, choosingLine ? '正在读取所选线路…' : '正在读取订阅…');
    renderSourcePending(choosingLine
      ? '正在通过线路 ' + (lineIndex + 1) + ' 读取订阅并加载站点，请稍候…'
      : '正在读取订阅配置并加载站点，请稍候…');
    revealSourceResult();

    postForm('/api/subscription', payload, 120000).then(function (response) {
      var data = response.data;
      if (!data) {
        renderSourceError(response.ok
          ? '电视返回了无法识别的内容，请刷新页面后再试。'
          : text(response.text, '推送失败，请稍后重试。').slice(0, 180));
        return;
      }
      if (data.ok && data.code === 'loaded') {
        renderSourceSuccess(data);
        toast('订阅已推送到电视。', 'success');
        refreshStatus();
        return;
      }
      if (data.code === 'choose_line' && Array.isArray(data.lines) && data.lines.length) {
        renderLineChooser(data);
        return;
      }
      renderSourceError(text(data.message, '订阅加载失败，请检查地址后重试。'));
    }, function (error) {
      renderSourceError(text(error && error.message, '推送失败，请稍后重试。'));
    }).then(function () {
      setSourceBusy(false);
    });
  }

  if (sourceForm) {
    sourceForm.addEventListener('submit', function (event) {
      event.preventDefault();
      submitSubscription(null);
    });
  }

  if (subUrl) {
    subUrl.addEventListener('input', function () {
      clearUrlError();
      if (!state.sourceBusy && sourceResult) sourceResult.innerHTML = '';
    });
  }

  if (pasteBtn) {
    pasteBtn.addEventListener('click', function () {
      var canReadClipboard = !!(navigator.clipboard && navigator.clipboard.readText);
      if (!canReadClipboard) {
        focusForManualPaste();
        return;
      }
      navigator.clipboard.readText().then(function (clipboardText) {
        var value = text(clipboardText).trim();
        if (!value) {
          toast('剪贴板里还没有文字。', 'info');
          subUrl.focus();
          return;
        }
        subUrl.value = value;
        clearUrlError();
        sourceResult.innerHTML = '';
        markInvalid(subUrl, false);
        subUrl.focus();
        try {
          subUrl.setSelectionRange(subUrl.value.length, subUrl.value.length);
        } catch (ignore) {}
        toast('已粘贴订阅地址。', 'success');
      }, function () {
        focusForManualPaste();
      });
    });
  }

  function focusForManualPaste() {
    subUrl.focus();
    try {
      subUrl.select();
    } catch (ignore) {}
    if (urlHint) {
      urlHint.classList.remove('is-error');
      urlHint.textContent = '当前浏览器限制一键读取剪贴板：请长按输入框，选择「粘贴」。';
    }
    toast('请长按输入框，选择「粘贴」。', 'info');
  }

  // ── 电视状态同步 ─────────────────────────────────────────────

  function setOfflineUi() {
    state.online = false;
    document.body.classList.add('is-offline');
    document.body.classList.remove('is-synced');
    $('sideConnTitle').textContent = '电视连接已断开';
    $('sideConnSub').textContent = '请确认电视仍停留在推送页';
    $('connPillText').textContent = '连接已断开';
    $('tvPreviewChip').textContent = '连接中断';
    $('tvStatusLabel').textContent = '保持同一 Wi-Fi 后自动重连';
  }

  function applyStatus(data) {
    state.online = true;
    state.status = data;
    var configured = !!(data.subscriptionConfigured || (Number(data.siteTotal) || 0) > 0);
    document.body.classList.remove('is-offline');
    document.body.classList.toggle('is-synced', configured);
    $('sideConnTitle').textContent = '已连接电视';
    $('sideConnSub').textContent = '局域网 · ' + text(window.location.host, '直连');
    $('connPillText').textContent = '已连接';
    $('tvPreviewChip').textContent = configured ? '已同步' : '局域网已连接';
    $('tvStatusLabel').textContent = configured ? '订阅已同步到电视' : '等待第一次推送';
    if (configured) {
      $('tvSubName').textContent = text(data.subscription, '当前订阅');
      $('tvPlayable').textContent = String(Number(data.sitePlayable) || 0);
      $('tvTotal').textContent = String(Number(data.siteTotal) || 0);
      $('tvActiveSite').textContent = text(data.activeSite, '—');
    } else {
      $('tvSubName').textContent = '尚未读取订阅';
      $('tvPlayable').textContent = '—';
      $('tvTotal').textContent = '—';
      $('tvActiveSite').textContent = '—';
    }
  }

  function refreshStatus() {
    return getJson('/api/status', 5000).then(function (data) {
      if (!data || data.running !== true) throw new Error('status unavailable');
      applyStatus(data);
      return true;
    }, function () {
      setOfflineUi();
      return false;
    });
  }

  // ── 当前播放 ─────────────────────────────────────────────────

  var mediaTitle = $('mediaTitle');
  var mediaSub = $('mediaSub');
  var mediaState = $('mediaState');
  var mediaProgress = $('mediaProgress');
  var mediaProgressBar = $('mediaProgressBar');
  var mediaPosition = $('mediaPosition');
  var mediaDuration = $('mediaDuration');
  var nowCard = document.querySelector('.now-card');

  function formatTime(ms) {
    var total = Math.max(0, Math.floor((Number(ms) || 0) / 1000));
    var hours = Math.floor(total / 3600);
    var minutes = Math.floor((total % 3600) / 60);
    var seconds = total % 60;
    function pad(value) {
      return value < 10 ? '0' + value : String(value);
    }
    if (hours > 0) return hours + ':' + pad(minutes) + ':' + pad(seconds);
    return pad(minutes) + ':' + pad(seconds);
  }

  function renderMedia(media) {
    if (!mediaTitle || !mediaSub || !mediaState) return;
    var hasTitle = !!(media && media.title);
    var mediaNumber = hasTitle ? Number(media.state) : -1;
    var label = '未播放';
    if (mediaNumber === 3) label = '播放中';
    else if (mediaNumber === 1) label = '缓冲中';
    else if (mediaNumber === 2) label = '已暂停';
    else if (hasTitle) label = '已停止';
    var active = mediaNumber === 3 || mediaNumber === 1;
    mediaState.classList.toggle('is-playing', active);
    mediaState.innerHTML = '<i></i>' + escapeHtml(label);
    if (nowCard) nowCard.classList.toggle('is-playing', active);

    if (!hasTitle) {
      mediaTitle.textContent = '电视现在没有播放内容';
      mediaSub.textContent = '推送一个视频地址，马上开播。';
      mediaProgress.style.width = '0%';
      mediaProgressBar.setAttribute('aria-valuenow', '0');
      mediaPosition.textContent = '00:00';
      mediaDuration.textContent = '00:00';
      return;
    }
    var duration = Math.max(0, Number(media.duration) || 0);
    var position = Math.max(0, Number(media.position) || 0);
    var percent = duration > 0 ? Math.max(0, Math.min(100, position / duration * 100)) : 0;
    mediaTitle.textContent = text(media.title);
    var subline = label;
    if (media.artist) subline += ' · ' + media.artist;
    var speed = Number(media.speed);
    if (isFinite(speed) && speed > 0 && Math.abs(speed - 1) > 0.01) subline += ' · ' + speed + 'x';
    mediaSub.textContent = subline;
    mediaProgress.style.width = percent.toFixed(2) + '%';
    mediaProgressBar.setAttribute('aria-valuenow', String(Math.round(percent)));
    mediaPosition.textContent = formatTime(position);
    mediaDuration.textContent = formatTime(duration);
  }

  function loadMedia() {
    return getJson('/media', 5000).then(function (media) {
      state.media = media;
      renderMedia(media);
    }, function () {
      renderMedia(null);
    });
  }

  // ── 遥控推片 / 搜索 / 接口卡片 ───────────────────────────────

  var videoForm = $('videoForm');
  var videoUrl = $('videoUrl');
  var videoTitleInput = $('videoTitleInput');
  if (videoUrl) {
    videoUrl.addEventListener('input', function () {
      markInvalid(videoUrl, false);
    });
  }
  if (videoForm) {
    videoForm.addEventListener('submit', function (event) {
      event.preventDefault();
      if (videoForm.getAttribute('aria-busy') === 'true') return;
      var url = requireHttpInput(videoUrl, '请先填写视频地址。');
      if (!url) return;
      setFormBusy(videoForm, true);
      postForm('/api/push', { url: url, title: text(videoTitleInput.value).trim() }, 15000).then(function (response) {
        if (!response.ok) throw new Error(text(response.text, '推送失败，请稍后再试。').slice(0, 180));
        toast(text(response.text, '已推送到电视。'), 'success');
        videoUrl.value = '';
        videoTitleInput.value = '';
        window.setTimeout(loadMedia, 700);
      }, function (error) {
        toast(text(error && error.message, '推送失败，请稍后再试。'), 'error');
      }).then(function () {
        setFormBusy(videoForm, false);
      });
    });
  }

  var searchForm = $('searchForm');
  var searchKeyword = $('searchKeyword');
  if (searchKeyword) {
    searchKeyword.addEventListener('input', function () {
      markInvalid(searchKeyword, false);
    });
  }
  if (searchForm) {
    searchForm.addEventListener('submit', function (event) {
      event.preventDefault();
      if (searchForm.getAttribute('aria-busy') === 'true') return;
      var keyword = text(searchKeyword.value).trim();
      if (!keyword) {
        markInvalid(searchKeyword, true);
        searchKeyword.focus();
        toast('请先输入片名。', 'error');
        return;
      }
      markInvalid(searchKeyword, false);
      setFormBusy(searchForm, true);
      postForm('/api/search', { title: keyword }, 15000).then(function (response) {
        if (!response.ok) throw new Error(text(response.text, '搜索请求发送失败。').slice(0, 180));
        toast(text(response.text, '已在电视上开始搜索。'), 'success');
        searchKeyword.value = '';
        searchKeyword.blur();
      }, function (error) {
        toast(text(error && error.message, '搜索请求发送失败。'), 'error');
      }).then(function () {
        setFormBusy(searchForm, false);
      });
    });
  }

  // 站点推送页里的「添加直播源订阅」：和配置页的直播源切换共用 /action?do=liveApi。
  var liveSourceForm = $('liveSourceForm');
  var liveSourceUrl = $('liveSourceUrl');
  if (liveSourceUrl) {
    liveSourceUrl.addEventListener('input', function () {
      markInvalid(liveSourceUrl, false);
    });
  }
  if (liveSourceForm) {
    liveSourceForm.addEventListener('submit', function (event) {
      event.preventDefault();
      if (liveSourceForm.getAttribute('aria-busy') === 'true') return;
      var url = requireHttpInput(liveSourceUrl, '请先填写直播源地址。');
      if (!url) return;
      setFormBusy(liveSourceForm, true);
      postForm('/action', { do: 'liveApi', url: url }, 15000).then(function (response) {
        if (!response.ok) throw new Error(text(response.text, '直播源保存失败。').slice(0, 180));
        toast('直播源已添加，电视端立即切换。', 'success');
        liveSourceUrl.value = '';
      }, function (error) {
        toast(text(error && error.message, '直播源保存失败。'), 'error');
      }).then(function () {
        setFormBusy(liveSourceForm, false);
      });
    });
  }

  var liveForm = $('liveForm');
  var liveUrl = $('liveUrl');
  if (liveUrl) {
    liveUrl.addEventListener('input', function () {
      markInvalid(liveUrl, false);
    });
  }
  if (liveForm) {
    liveForm.addEventListener('submit', function (event) {
      event.preventDefault();
      if (liveForm.getAttribute('aria-busy') === 'true') return;
      var url = requireHttpInput(liveUrl, '请先填写直播源地址。');
      if (!url) return;
      setFormBusy(liveForm, true);
      postForm('/action', { do: 'liveApi', url: url }, 15000).then(function (response) {
        if (!response.ok) throw new Error(text(response.text, '直播源保存失败。').slice(0, 180));
        toast('直播源已切换，电视端立即生效。', 'success');
        liveUrl.value = '';
      }, function (error) {
        toast(text(error && error.message, '直播源保存失败。'), 'error');
      }).then(function () {
        setFormBusy(liveForm, false);
      });
    });
  }

  var danmuForm = $('danmuForm');
  var danmuUrl = $('danmuUrl');
  if (danmuUrl) {
    danmuUrl.addEventListener('input', function () {
      markInvalid(danmuUrl, false);
    });
  }
  if (danmuForm) {
    danmuForm.addEventListener('submit', function (event) {
      event.preventDefault();
      if (danmuForm.getAttribute('aria-busy') === 'true') return;
      var value = text(danmuUrl.value).trim();
      if (value) {
        var check = validateHttpUrl(value);
        if (!check.ok) {
          markInvalid(danmuUrl, true);
          danmuUrl.focus();
          toast(check.message, 'error');
          return;
        }
      }
      markInvalid(danmuUrl, false);
      setFormBusy(danmuForm, true);
      postForm('/action', { do: 'danmuApi', url: value }, 15000).then(function (response) {
        if (!response.ok) throw new Error(text(response.text, '弹幕接口保存失败。').slice(0, 180));
        toast(value ? '弹幕接口已保存。' : '已恢复默认弹幕接口。', 'success');
        danmuUrl.value = '';
      }, function (error) {
        toast(text(error && error.message, '弹幕接口保存失败。'), 'error');
      }).then(function () {
        setFormBusy(danmuForm, false);
      });
    });
  }

  // ── 启动 ─────────────────────────────────────────────────────

  var initialTab = 'source';
  try {
    var initialParams = new URLSearchParams(window.location.search);
    var requested = initialParams.get('tab');
    if (!requested && window.location.hash) requested = window.location.hash.slice(1);
    if (requested && TAB_NAMES.indexOf(requested) >= 0) initialTab = requested;
  } catch (ignore) {}
  setTab(initialTab, { updateUrl: false });
  refreshStatus();
  loadMedia();

  window.setInterval(function () {
    if (!document.hidden) refreshStatus();
  }, 4000);
  window.setInterval(function () {
    if (!document.hidden && state.tab === 'video') loadMedia();
  }, 3000);
  document.addEventListener('visibilitychange', function () {
    if (!document.hidden) {
      refreshStatus();
      loadMedia();
    }
  });
})();
