'use strict';

(() => {
  const $ = selector => document.querySelector(selector);
  const bootState = $('#bootState');
  const loginView = $('#loginView');
  const disabledView = $('#disabledView');
  const editorView = $('#editorView');
  const loginForm = $('#loginForm');
  const loginMessage = $('#loginMessage');
  const adminKey = $('#adminKey');
  const loginSubmit = $('#loginSubmit');
  const logoutButton = $('#logoutButton');
  const saveButton = $('#saveButton');
  const saveState = $('#saveState');
  const saveStateText = $('#saveStateText');
  const saveError = $('#saveError');
  const toast = $('#toast');
  const conflictNotice = $('#conflictNotice');
  const reloadButton = $('#reloadButton');
  const conflictReloadButton = $('#conflictReloadButton');
  const repositoryList = $('#repositoryList');
  const greetingList = $('#greetingList');
  const imageUrl = $('#backgroundImageUrl');
  const preview = $('#backgroundPreview');
  const previewButton = $('#previewImageButton');
  const previewStatus = $('#previewStatus');
  const previewImage = $('#backgroundPreviewImage');
  const panels = [...editorView.querySelectorAll('.panel')];
  const dayNames = ['日', '一', '二', '三', '四', '五', '六'];

  let config = null;
  let etag = '';
  let dirty = false;
  let busy = false;
  let pendingRemovals = 0;
  let toastTimer = 0;

  const requestOptions = {
    mode: 'same-origin',
    credentials: 'same-origin',
    cache: 'no-store',
    redirect: 'error',
  };

  function setView(view) {
    const enteringEditor = editorView.hidden && view === 'editor';
    bootState.hidden = view !== 'boot';
    loginView.hidden = view !== 'login';
    disabledView.hidden = view !== 'disabled';
    editorView.hidden = view !== 'editor';
    logoutButton.hidden = view !== 'editor';
    if (view === 'login') adminKey.focus();
    if (enteringEditor) $('#pageTitle').focus({ preventScroll: true });
  }

  function setStatus(state, message) {
    saveState.dataset.state = state;
    saveStateText.textContent = message;
  }

  function markDirty() {
    dirty = true;
    if (conflictNotice.hidden) setStatus('dirty', '尚有更改未保存');
    saveError.hidden = true;
    updateActions();
  }

  function updateActions() {
    const locked = busy || pendingRemovals > 0;
    for (const button of [reloadButton, conflictReloadButton, logoutButton]) button.disabled = locked;
    saveButton.disabled = locked || !dirty || !conflictNotice.hidden;
  }

  function setBusy(value) {
    busy = value;
    for (const panel of panels) panel.inert = value;
    updateActions();
  }

  function showLoginMessage(message) {
    loginMessage.textContent = message;
    loginMessage.hidden = !message;
  }

  function clearEditor() {
    config = null;
    etag = '';
    dirty = false;
    conflictNotice.hidden = true;
    saveError.hidden = true;
    repositoryList.replaceChildren();
    greetingList.replaceChildren();
    $('#backgroundColor').value = '#FFF7FA';
    imageUrl.value = '';
    renderColor();
    resetImagePreview();
  }

  function showToast(message, tone = 'success') {
    window.clearTimeout(toastTimer);
    toast.textContent = message;
    toast.dataset.tone = tone;
    toast.classList.remove('is-visible');
    requestAnimationFrame(() => toast.classList.add('is-visible'));
    toastTimer = window.setTimeout(() => toast.classList.remove('is-visible'), 3200);
  }

  async function responseJson(response) {
    return response.json().catch(() => ({}));
  }

  async function fetchSession() {
    const response = await fetch('/api/launcher/admin/session', {
      ...requestOptions,
      headers: { Accept: 'application/json' },
    });
    const body = await responseJson(response);
    if (!response.ok) throw new Error(body.message || '无法连接管理服务。');
    if (!body.enabled) {
      setView('disabled');
      return;
    }
    if (!body.authenticated) {
      setView('login');
      return;
    }
    await loadConfig();
  }

  async function loadConfig() {
    const response = await fetch('/api/launcher/admin/config', {
      ...requestOptions,
      headers: { Accept: 'application/json' },
    });
    const body = await responseJson(response);
    if (response.status === 401 || response.status === 503 && body.error === 'management_disabled') {
      endSession(response.status);
      return false;
    }
    if (!response.ok) throw new Error(body.message || '无法读取配置。');
    config = body;
    etag = response.headers.get('ETag') || '';
    dirty = false;
    conflictNotice.hidden = true;
    saveError.hidden = true;
    renderAll();
    setStatus('saved', '配置已同步');
    updateActions();
    setView('editor');
    return true;
  }

  function endSession(status) {
    clearEditor();
    setView(status === 503 ? 'disabled' : 'login');
    if (status === 401) showLoginMessage('登录已过期，请重新登录。');
  }

  function makeButton(icon, className, label, action) {
    const ns = 'http://www.w3.org/2000/svg';
    const button = document.createElement('button');
    button.type = 'button';
    button.className = className;
    button.setAttribute('aria-label', label);
    button.title = label;
    const svg = document.createElementNS(ns, 'svg');
    const use = document.createElementNS(ns, 'use');
    svg.setAttribute('class', `tool-icon${icon === 'up' ? ' up' : ''}`);
    svg.setAttribute('viewBox', '0 0 24 24');
    svg.setAttribute('aria-hidden', 'true');
    use.setAttribute('href', `/console/fluent.svg#${icon === 'up' ? 'arrow-down' : icon}`);
    svg.append(use);
    button.append(svg);
    button.addEventListener('click', action);
    return button;
  }

  function makeInput(labelText, value, onInput, options = {}) {
    const field = document.createElement('label');
    field.className = 'field';
    const label = document.createElement('span');
    label.className = 'field-label';
    label.textContent = labelText;
    const input = document.createElement('input');
    input.type = options.type || 'text';
    input.value = value;
    input.maxLength = options.maxLength || 240;
    input.autocomplete = 'off';
    input.spellcheck = options.spellcheck === true;
    if (options.placeholder) input.placeholder = options.placeholder;
    if (options.inputMode) input.inputMode = options.inputMode;
    if (options.lang) input.lang = options.lang;
    if (options.title) input.title = options.title;
    input.addEventListener('input', () => onInput(input.value));
    field.append(label, input);
    return field;
  }

  function updateListVisibility() {
    $('#repositoryEmpty').hidden = config.repositories.length > 0;
    $('#greetingEmpty').hidden = config.greetings.length > 0;
    $('#addRepositoryButton').disabled = config.repositories.length >= 200;
    $('#addGreetingButton').disabled = config.greetings.length >= 200;
  }

  function reorderItem(items, id, direction) {
    const index = items.findIndex(item => item.id === id);
    const target = index + direction;
    if (index < 0 || target < 0 || target >= items.length) return;
    [items[index], items[target]] = [items[target], items[index]];
    markDirty();
  }

  function removeWithAnimation(button, kind, id) {
    const card = button.closest('.entry-card');
    if (!card || busy || pendingRemovals) return;
    const list = card.parentElement;
    pendingRemovals += 1;
    markDirty();
    card.inert = true;
    function finishRemoval() {
      const items = kind === 'repository' ? config.repositories : config.greetings;
      const index = items.findIndex(item => item.id === id);
      if (index >= 0) items.splice(index, 1);
      pendingRemovals -= 1;
      if (kind === 'repository') renderRepositories();
      else renderGreetings();
      markDirty();
      if (document.activeElement === document.body) {
        const adjacent = list.children[Math.min(index, list.children.length - 1)];
        const target = adjacent?.querySelector('summary, .fields-grid input')
          ?? $(kind === 'repository' ? '#addRepositoryButton' : '#addGreetingButton');
        target.focus();
      }
    }
    if (matchMedia('(prefers-reduced-motion: reduce)').matches) finishRemoval();
    else {
      card.classList.add('is-leaving');
      window.setTimeout(finishRemoval, 185);
    }
  }

  function renderEntryControls(card, kind, item, index, total) {
    const top = document.createElement('div');
    top.className = 'entry-topline';
    const priority = document.createElement('span');
    priority.className = 'priority-badge';
    priority.textContent = `${kind === 'repository' ? '顺序' : '优先级'} ${String(index + 1).padStart(2, '0')}`;
    top.append(priority);

    const toggleLabel = document.createElement('label');
    toggleLabel.className = 'toggle-label';
    const toggle = document.createElement('input');
    toggle.type = 'checkbox';
    toggle.checked = item.enabled;
    toggle.setAttribute('aria-label', kind === 'repository' ? '仓库上架' : '问候语启用');
    toggle.addEventListener('change', () => {
      item.enabled = toggle.checked;
      markDirty();
    });
    const toggleText = document.createElement('span');
    toggleText.textContent = kind === 'repository' ? '上架' : '启用';
    toggleLabel.append(toggle, toggleText);
    top.append(toggleLabel);

    const actions = document.createElement('div');
    actions.className = 'entry-actions';
    const name = kind === 'repository' ? '仓库' : '问候语';
    const list = kind === 'repository' ? repositoryList : greetingList;
    const move = direction => {
      if (pendingRemovals) return;
      reorderItem(kind === 'repository' ? config.repositories : config.greetings, item.id, direction);
      if (kind === 'repository') renderRepositories();
      else renderGreetings();
      const moved = list.children[index + direction];
      const buttons = moved?.querySelectorAll('.entry-actions button');
      const same = direction < 0 ? 0 : 1;
      (buttons?.[same]?.disabled ? buttons[1 - same] : buttons?.[same])?.focus();
    };
    actions.append(
      makeButton('up', 'icon-button', `上移${name}`, () => move(-1)),
      makeButton('arrow-down', 'icon-button', `下移${name}`, () => move(1)),
      makeButton('dismiss', 'icon-button danger', `删除${name}`, event => removeWithAnimation(event.currentTarget, kind, item.id)),
    );
    actions.children[0].disabled = index === 0;
    actions.children[1].disabled = index === total - 1;
    top.append(actions);
    card.append(top);
  }

  function renderRepositories() {
    repositoryList.replaceChildren();
    config.repositories.forEach((item, index) => {
      const card = document.createElement('article');
      card.className = 'entry-card repository-card';
      card.dataset.id = item.id;
      renderEntryControls(card, 'repository', item, index, config.repositories.length);
      const fields = document.createElement('div');
      fields.className = 'fields-grid';
      fields.append(
        makeInput('仓库名称', item.name, value => { item.name = value; markDirty(); }, { maxLength: 80, placeholder: '例如：Rockstar Games' }),
        makeInput('仓库网址', item.url, value => { item.url = value; markDirty(); }, { maxLength: 2048, inputMode: 'url', placeholder: 'https://github.com/owner/repository' }),
      );
      card.append(fields);
      repositoryList.append(card);
    });
    updateListVisibility();
  }

  function renderGreetings() {
    const openItems = new Set([...greetingList.querySelectorAll('details[open]')].map(details => details.parentElement.dataset.id));
    greetingList.replaceChildren();
    config.greetings.forEach((item, index) => {
      const card = document.createElement('article');
      card.className = 'entry-card greeting-card';
      card.dataset.id = item.id;
      renderEntryControls(card, 'greeting', item, index, config.greetings.length);

      const details = document.createElement('details');
      details.className = 'greeting-details';
      details.open = openItems.has(item.id);
      const summary = document.createElement('summary');
      const summaryRow = document.createElement('span');
      summaryRow.className = 'greeting-summary';
      const summaryText = document.createElement('span');
      summaryText.className = 'greeting-title';
      const scheduleText = document.createElement('span');
      scheduleText.className = 'greeting-time';
      const updateSummary = () => {
        summaryText.textContent = item.text.trim() || '未命名问候语';
        const days = item.days.length ? item.days.map(day => `周${dayNames[day]}`).join('、') : '每天';
        const interval = item.start && item.end ? `${item.start}–${item.end}${item.start > item.end ? '（次日）' : ''}` : '全天';
        scheduleText.textContent = `${days} · ${interval}`;
      };
      updateSummary();
      summaryRow.append(summaryText, scheduleText);
      summary.append(summaryRow);
      details.append(summary);

      const fields = document.createElement('div');
      fields.className = 'greeting-fields';
      fields.append(makeInput('简体中文', item.text, value => { item.text = value; updateSummary(); markDirty(); }, { placeholder: '早安吗？', lang: 'zh-CN', spellcheck: true }));
      const translations = document.createElement('div');
      translations.className = 'translation-grid';
      translations.append(
        makeInput('English', item.translations.en, value => { item.translations.en = value; markDirty(); }, { placeholder: 'Good morning!', lang: 'en' }),
        makeInput('日本語', item.translations.ja, value => { item.translations.ja = value; markDirty(); }, { placeholder: 'おはよう。', lang: 'ja' }),
      );
      fields.append(translations);

      const schedule = document.createElement('div');
      schedule.className = 'schedule-controls';
      const daysField = document.createElement('div');
      daysField.className = 'days-field';
      const daysLabel = document.createElement('span');
      daysLabel.className = 'field-label';
      daysLabel.textContent = '显示星期';
      const days = document.createElement('div');
      days.className = 'day-options';
      days.setAttribute('role', 'group');
      days.setAttribute('aria-label', '显示星期（全不选为每天）');
      dayNames.forEach((dayName, dayIndex) => {
        const label = document.createElement('label');
        label.className = 'day-chip';
        const input = document.createElement('input');
        input.type = 'checkbox';
        input.checked = item.days.includes(dayIndex);
        input.setAttribute('aria-label', `星期${dayName}`);
        const text = document.createElement('span');
        text.textContent = `周${dayName}`;
        input.addEventListener('change', () => {
          item.days = input.checked
            ? [...new Set([...item.days, dayIndex])].sort((left, right) => left - right)
            : item.days.filter(day => day !== dayIndex);
          updateSummary();
          markDirty();
        });
        label.append(input, text);
        days.append(label);
      });
      daysField.append(daysLabel, days);

      const times = document.createElement('div');
      times.className = 'time-fields';
      times.append(
        makeInput('开始时间', item.start, value => { item.start = value; updateSummary(); markDirty(); }, { type: 'time', title: '含开始；与结束同时留空为全天' }),
        makeInput('结束时间', item.end, value => { item.end = value; updateSummary(); markDirty(); }, { type: 'time', title: '不含结束；跨午夜按开始日计算' }),
      );
      schedule.append(daysField, times);
      fields.append(schedule);
      details.append(fields);
      card.append(details);
      greetingList.append(card);
    });
    updateListVisibility();
  }

  function renderColor() {
    const color = $('#backgroundColor').value.trim();
    const validColor = /^#[0-9a-fA-F]{6}$/u.test(color) ? color : '#FFF7FA';
    $('#backgroundColorPicker').value = validColor.toLowerCase();
    $('#colorSwatch').style.backgroundColor = validColor;
    preview.style.backgroundColor = validColor;
  }

  function resetImagePreview() {
    previewButton.disabled = !imageUrl.value.trim();
    previewStatus.textContent = '';
    previewImage.onload = null;
    previewImage.onerror = null;
    previewImage.removeAttribute('src');
    previewImage.hidden = true;
    preview.classList.remove('has-image');
  }

  function loadImagePreview() {
    resetImagePreview();
    const raw = imageUrl.value.trim();
    let url;
    try {
      url = new URL(raw);
    } catch { /* invalid URL below */ }
    if (!/^https:\/\/[^/]/iu.test(raw) || /[\s\\]/u.test(raw)
      || url?.protocol !== 'https:' || url.username || url.password) {
      previewStatus.textContent = '请输入无账号信息的 HTTPS 图片地址。';
      return;
    }
    previewStatus.textContent = '正在加载…';
    previewImage.onload = () => {
      previewImage.hidden = false;
      preview.classList.add('has-image');
      previewStatus.textContent = '';
    };
    previewImage.onerror = () => { previewStatus.textContent = '图片无法加载。'; };
    previewImage.src = url.href;
  }

  function renderBackground() {
    $('#backgroundColor').value = config.background.color;
    if (imageUrl.value !== config.background.imageUrl) {
      imageUrl.value = config.background.imageUrl;
      resetImagePreview();
    }
    renderColor();
  }

  function renderAll() {
    renderRepositories();
    renderGreetings();
    renderBackground();
  }

  $('#addRepositoryButton').addEventListener('click', () => {
    if (pendingRemovals) return;
    const item = { id: `repo-${crypto.randomUUID()}`, name: '新仓库', url: '', enabled: true };
    config.repositories.push(item);
    renderRepositories();
    markDirty();
    repositoryList.lastElementChild?.querySelector('input:not([type="checkbox"])')?.focus();
  });

  $('#addGreetingButton').addEventListener('click', () => {
    if (pendingRemovals) return;
    const item = {
      id: `greeting-${crypto.randomUUID()}`,
      text: '新问候语',
      translations: { en: '', ja: '' },
      days: [],
      start: '',
      end: '',
      enabled: false,
    };
    config.greetings.push(item);
    renderGreetings();
    markDirty();
    const details = greetingList.lastElementChild.querySelector('details');
    details.open = true;
    details.querySelector('input:not([type="checkbox"])').focus();
  });

  $('#backgroundColor').addEventListener('input', event => {
    config.background.color = event.currentTarget.value;
    renderColor();
    markDirty();
  });
  $('#backgroundColorPicker').addEventListener('input', event => {
    config.background.color = event.currentTarget.value.toUpperCase();
    $('#backgroundColor').value = config.background.color;
    renderColor();
    markDirty();
  });
  imageUrl.addEventListener('input', () => {
    config.background.imageUrl = imageUrl.value.trim();
    resetImagePreview();
    markDirty();
  });
  previewButton.addEventListener('click', loadImagePreview);

  async function saveConfig() {
    if (!dirty || busy || pendingRemovals > 0 || !conflictNotice.hidden) return;
    setBusy(true);
    saveError.hidden = true;
    setStatus('saving', '正在保存配置…');
    try {
      const response = await fetch('/api/launcher/admin/config', {
        ...requestOptions,
        method: 'PUT',
        headers: {
          Accept: 'application/json',
          'Content-Type': 'application/json',
          'If-Match': etag,
        },
        body: JSON.stringify(config),
      });
      const body = await responseJson(response);
      if (response.status === 401 || response.status === 503 && body.error === 'management_disabled') {
        endSession(response.status);
        return;
      }
      if (response.status === 412) {
        conflictNotice.hidden = false;
        setStatus('error', '检测到版本冲突');
        return;
      }
      if (!response.ok) {
        const detail = Array.isArray(body.issues) ? body.issues.join('；') : body.message;
        throw new Error(detail || '保存失败，请检查字段后重试。');
      }
      config = body;
      etag = response.headers.get('ETag') || '';
      dirty = false;
      conflictNotice.hidden = true;
      renderAll();
      setStatus('saved', '配置已同步');
      showToast('配置已保存。');
    } catch (error) {
      if (!conflictNotice.hidden) setStatus('error', '检测到版本冲突');
      else if (dirty) setStatus('error', '保存未完成');
      saveError.textContent = error.message || '保存失败，请检查网络连接。';
      saveError.hidden = false;
    } finally {
      setBusy(false);
    }
  }

  saveButton.addEventListener('click', saveConfig);
  async function reloadConfig() {
    if (busy || pendingRemovals || dirty && !window.confirm('重新载入将丢弃未保存的更改，继续吗？')) return;
    setBusy(true);
    try {
      if (await loadConfig()) showToast('已载入服务器版本。');
    } catch (error) {
      showToast(error.message, 'error');
    } finally {
      setBusy(false);
    }
  }
  reloadButton.addEventListener('click', reloadConfig);
  conflictReloadButton.addEventListener('click', reloadConfig);

  loginForm.addEventListener('submit', async event => {
    event.preventDefault();
    if (busy) return;
    const key = adminKey.value;
    adminKey.value = '';
    showLoginMessage('');
    loginSubmit.disabled = true;
    busy = true;
    try {
      const response = await fetch('/api/launcher/admin/session', {
        ...requestOptions,
        method: 'POST',
        headers: { Accept: 'application/json', 'Content-Type': 'application/json' },
        body: JSON.stringify({ key }),
      });
      const body = await responseJson(response);
      if (!response.ok) throw new Error(body.message || '登录失败。');
      if (await loadConfig()) showToast('登录成功。');
    } catch (error) {
      showLoginMessage(error.message || '无法连接管理服务。');
    } finally {
      setBusy(false);
      loginSubmit.disabled = false;
    }
  });

  logoutButton.addEventListener('click', async () => {
    if (busy || pendingRemovals) return;
    if (dirty && !window.confirm('当前有未保存的更改，退出后会丢失。仍要退出吗？')) return;
    setBusy(true);
    try {
      const response = await fetch('/api/launcher/admin/session', { ...requestOptions, method: 'DELETE' });
      if (!response.ok) throw new Error('退出未完成，请重试。');
      clearEditor();
      setView('login');
      showLoginMessage('已退出登录。');
    } catch (error) {
      showToast(error.message, 'error');
    } finally {
      setBusy(false);
    }
  });

  window.addEventListener('beforeunload', event => {
    if (!dirty) return;
    event.preventDefault();
    event.returnValue = '';
  });

  fetchSession().catch(error => {
    setView('login');
    showLoginMessage(error.message || '无法连接管理服务。');
  });
})();
