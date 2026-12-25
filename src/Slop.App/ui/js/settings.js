import { html, useState } from '../vendor/preact.js';
import { call } from './bridge.js';
import { pictureStyle } from './chat.js';
import { SpeechModels } from './setup.js';
import { attempt, loadApp, savePreferences as save, useStore } from './store.js';
import { Icon } from './ui.js';

const THEMES = { auto: 'Как в Windows', light: 'Светлая', dark: 'Тёмная' };
const CACHE_TYPES = {
  f16: 'Без сжатия (f16)',
  q8: 'Вдвое меньше памяти (q8_0), почти без потерь',
  q4: 'Вчетверо меньше (q4_0), возможны ошибки в длинных чатах',
};
const POLICIES = { ask: 'Спрашивать', allow: 'Разрешать', deny: 'Запретить' };

const SECTIONS = [
  { id: 'general', icon: 'settings', text: 'Общие', View: General },
  { id: 'look', icon: 'image', text: 'Оформление', View: Look },
  { id: 'memory', icon: 'system', text: 'Память', View: Memory },
  { id: 'speech', icon: 'sound', text: 'Распознавание речи', View: Speech },
  { id: 'tools', icon: 'agent', text: 'Что можно моделям', View: Tools },
  { id: 'server', icon: 'terminal', text: 'Сервер Ollama', View: Server },
];

export function SettingsPage() {
  const { app } = useStore();
  const [opened, setOpened] = useState(SECTIONS[0].id);
  const { text, View } = SECTIONS.find((section) => section.id === opened);
  return html`<main class="page">
    <header class="page-header"><h1>Настройки</h1></header>
    <div class="settings-body">
      <nav class="nav" aria-label="Разделы настроек">${SECTIONS.map((section) => html`<button type="button" key=${section.id} aria-current=${section.id === opened}
        onClick=${() => setOpened(section.id)}><${Icon} name=${section.icon} />${section.text}</button>`)}</nav>
      <section><h2>${text}</h2><${View} app=${app} preferences=${app.preferences} /></section>
    </div>
  </main>`;
}

function General({ app, preferences }) {
  return html`
    <${Row} title="Выключать модели при закрытии" hint="Освобождает видеопамять, занятую моделями из этого приложения">
      <input type="checkbox" class="check" aria-label="Выключать модели при закрытии" checked=${preferences.unloadOnExit} onChange=${(event) => save({ unloadOnExit: event.target.checked })} /></${Row}>
    <${Row} title="Указания для всех чатов" hint="Например: отвечай по-русски и кратко" isWide>
      <textarea class="field" rows="4" aria-label="Указания для всех чатов" value=${preferences.systemPrompt} onChange=${(event) => save({ systemPrompt: event.target.value })}></textarea></${Row}>
    <${Row} title="Чаты и настройки" hint=${`Хранятся в ${app.dataFolder}`} />`;
}

function Look({ preferences }) {
  const [visibility, setVisibility] = useState(preferences.backgroundVisibility);
  const hasPicture = preferences.backgroundImage !== '';
  const change = (method) => attempt(async () => {
    await call(method);
    await loadApp();
  });
  return html`
    <${Row} title="Тема"><${Select} value=${preferences.theme} options=${THEMES} label="Тема" onChange=${(theme) => save({ theme })} /></${Row}>
    <${Row} title="Рисунок на фоне чата" hint="JPG, PNG, BMP, GIF или WebP. Приложение хранит свою копию, рисунок никуда не отправляется" isWide=${hasPicture}>
      ${hasPicture && html`<div class="picture-preview" style=${pictureStyle({ ...preferences, backgroundVisibility: visibility })}><span>Так будет выглядеть ответ</span></div>`}
      <div class="row">
        <button type="button" class="button" onClick=${() => change('background.pick')}><${Icon} name="image" />${hasPicture ? 'Заменить' : 'Выбрать рисунок'}</button>
        ${hasPicture && html`<button type="button" class="button" onClick=${() => change('background.clear')}>Убрать</button>`}</div></${Row}>
    ${hasPicture && html`<${Row} title="Заметность рисунка" hint="Меньше: рисунок бледнее и не отвлекает">
      <label class="range-line"><input type="range" min="10" max="100" step="5" aria-label="Заметность рисунка" value=${visibility}
        onInput=${(event) => setVisibility(Number(event.target.value))} onChange=${() => save({ backgroundVisibility: visibility })} /><span class="number">${visibility}%</span></label></${Row}>`}`;
}

function Memory({ preferences }) {
  const [isRestartNeeded, setRestartNeeded] = useState(false);
  const saveCache = async (kvCacheType) => {
    await save({ kvCacheType });
    setRestartNeeded(true);
  };
  return html`
    <${Row} title="Сжатие контекста" hint="Позволяет открыть более длинное окно. Действует, когда сервер запущен этим приложением">
      <${Select} value=${preferences.kvCacheType} options=${CACHE_TYPES} label="Сжатие контекста" onChange=${saveCache} /></${Row}>
    ${isRestartNeeded && html`<p class="notice">Чтобы сжатие заработало, перезапустите сервер на странице «Система».</p>`}`;
}

function Speech() {
  return html`<p class="muted small">Модель Whisper превращает речь из аудио и видео в текст. Работает на этом компьютере. Если скачаны обе, используется точная.</p>
    <${SpeechModels} />`;
}

function Tools({ app, preferences }) {
  const { ides, tools } = app;
  return html`
    <p class="muted small">О каждой команде консоли приложение спрашивает вас, разрешить их все заранее нельзя. Другие действия можно разрешить здесь: агенту внутри рабочей папки, остальным внутри базы знаний. Базу знаний модель видит только в тех чатах, где вы её включили.</p>
    ${tools.map((tool) => {
      const options = tool.canAlwaysAllow ? POLICIES : { ask: POLICIES.ask, deny: POLICIES.deny };
      return html`<${Row} key=${tool.name} title=${tool.title}><${Select} value=${preferences.toolPolicies[tool.name] ?? tool.defaultPolicy} options=${options} label=${tool.title}
        onChange=${(policy) => save({ toolPolicies: { ...preferences.toolPolicies, [tool.name]: policy } })} /></${Row}>`;
    })}
    <${Row} title="Редактор кода" hint=${ides.length === 0 ? 'Не найден ни один поддерживаемый редактор' : 'В нём открываются файлы'}>
      ${ides.length > 0 && html`<${Select} value=${preferences.preferredIde || ides[0].id} options=${Object.fromEntries(ides.map((ide) => [ide.id, ide.name]))}
        label="Редактор кода" onChange=${(preferredIde) => save({ preferredIde })} />`}</${Row}>`;
}

function Server({ app, preferences }) {
  return html`
    <${Row} title="Адрес" hint="Только этот компьютер"><input class="field" aria-label="Адрес сервера" value=${preferences.ollamaUrl} onChange=${(event) => save({ ollamaUrl: event.target.value.trim() })} /></${Row}>
    <${Row} title="Путь к ollama.exe" hint=${app.server.executablePath || 'Не найден'}><input class="field" aria-label="Путь к ollama.exe" placeholder="найти автоматически" value=${preferences.ollamaPath}
      onChange=${(event) => save({ ollamaPath: event.target.value.trim() })} /></${Row}>`;
}

function Row({ title, hint, isWide, children }) {
  return html`<div class="setting" data-wide=${isWide}><div><span>${title}</span>${hint && html`<small class="muted">${hint}</small>`}</div>${children}</div>`;
}

function Select({ value, options, label, onChange }) {
  return html`<select class="field" aria-label=${label} value=${value} onChange=${(event) => onChange(event.target.value)}>
    ${Object.entries(options).map(([id, text]) => html`<option key=${id} value=${id}>${text}</option>`)}</select>`;
}
