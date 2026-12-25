import { html, useEffect, useState } from '../vendor/preact.js';
import { call } from './bridge.js';
import { context, plural } from './format.js';
import { attempt, loadProviders, refreshServer, savePreferences, selectModel, set, toast, useStore } from './store.js';
import { Capabilities, Icon, IconButton } from './ui.js';

// Free clouds and other programs that run models on this computer.
export function Providers() {
  const { providers } = useStore();
  const [presets, setPresets] = useState([]);
  const [programs, setPrograms] = useState(null);
  const connected = providers ?? [];
  const look = () => attempt(async () => setPrograms(await call('providers.findLocal')));
  useEffect(() => {
    attempt(async () => setPresets(await call('providers.presets')));
    look();
  }, []);
  const clouds = presets.filter((preset) => !preset.isLocal && !connected.some((provider) => provider.id === preset.id));
  const local = (programs ?? []).filter(({ preset }) => !connected.some((provider) => provider.id === preset.id));
  return html`<div class="sections">
    ${connected.length > 0 && html`<section><div class="row between"><h2>Подключены</h2>
      <${IconButton} icon="refresh" label="Обновить списки моделей" onClick=${() => attempt(() => loadProviders(true))} /></div>
      ${connected.map((provider) => html`<${Connected} key=${provider.id} provider=${provider} />`)}</section>
      <${Advisor} connected=${connected} />`}
    ${clouds.length > 0 && html`<section><h2>Бесплатные облачные модели</h2>
      <p class="muted">Большие модели, которые не поместятся на домашний компьютер. Сообщения, файлы и отрывки из базы знаний при этом уходят в интернет: не отправляйте туда секретное.</p>
      ${clouds.map((preset) => html`<${Cloud} key=${preset.id} preset=${preset} />`)}</section>`}
    <section><div class="row between"><h2>Другие программы на этом компьютере</h2>
      <${IconButton} icon="refresh" label="Поискать снова" onClick=${look} /></div>
      ${programs === null && html`<p class="muted small">Ищу программы…</p>`}
      ${local.map((program) => html`<${Program} key=${program.preset.id} program=${program} />`)}
      <${Custom} />
    </section>
  </div>`;
}

// A small local model asks a stronger one how to do the task and does it itself.
function Advisor({ connected }) {
  const { app } = useStore();
  const { advisorModel } = app.preferences;
  const isListed = connected.some((provider) => provider.models.some((model) => model.name === advisorModel));
  return html`<section class="advisor"><h2>Советчик агента</h2>
    <p class="muted">Подскажет агенту, как выполнить задачу, а сделает её локальная модель на этом компьютере, как обычно с вашего разрешения. В чате с агентом появится кнопка «Советчик»: с ней вопрос задаётся всегда, без неё решает сама модель. Текст вы увидите до отправки.</p>
    <select class="field" aria-label="Советчик агента" value=${advisorModel} onChange=${(event) => savePreferences({ advisorModel: event.target.value })}>
      <option value="">Не спрашивать никого</option>
      ${advisorModel && !isListed && html`<option value=${advisorModel}>${advisorModel.split('::')[1]} (сейчас недоступна)</option>`}
      ${connected.map((provider) => html`<optgroup key=${provider.id} label=${provider.name}>${provider.models.map((model) => html`<option key=${model.name} value=${model.name}>${model.id}</option>`)}</optgroup>`)}
    </select></section>`;
}

const connect = async (input) => {
  await call('providers.connect', input);
  await loadProviders();
  toast('Подключено. Модели появились в списке под полем ввода.');
};

function Cloud({ preset }) {
  const [key, setKey] = useState('');
  const [isBusy, setBusy] = useState(false);
  const submit = async (event) => {
    event.preventDefault();
    setBusy(true);
    await attempt(() => connect({ id: preset.id, key }));
    setBusy(false);
  };
  return html`<article class="card provider"><h3>${preset.name}</h3>
    <p>${preset.terms}</p><p class="muted">${preset.privacy}</p>
    <form onSubmit=${submit}>
      <button type="button" class="button" onClick=${() => attempt(() => call('app.openLink', { url: preset.keyPage }))}><${Icon} name="open" />Получить ключ</button>
      <input class="field" type="password" autocomplete="off" placeholder="Вставьте ключ" aria-label=${`Ключ ${preset.name}`} value=${key} onInput=${(event) => setKey(event.target.value)} />
      <button class="button primary" disabled=${isBusy || !key.trim()}>${isBusy ? 'Проверяю…' : 'Подключить'}</button></form>
  </article>`;
}

const STATUS = { running: 'Работает', installed: 'Установлена, но сервер не отвечает', notFound: 'Не найдена' };

function Program({ program }) {
  const { preset, status } = program;
  return html`<div class="choice"><div><b>${preset.name}</b><small class="muted">${STATUS[status]}.${status === 'installed' ? ` ${preset.hint}` : ''}</small></div>
    ${status === 'running' && html`<button type="button" class="button primary" onClick=${() => attempt(() => connect({ id: preset.id }))}>Подключить</button>`}</div>`;
}

function Custom() {
  const [input, setInput] = useState({ name: '', baseUrl: '', key: '' });
  const field = (name) => ({ value: input[name], onInput: (event) => setInput({ ...input, [name]: event.target.value }) });
  const submit = (event) => {
    event.preventDefault();
    attempt(async () => {
      await connect({ id: '', ...input });
      setInput({ name: '', baseUrl: '', key: '' });
    });
  };
  return html`<details class="card provider"><summary>Другой адрес с протоколом OpenAI</summary>
    <form onSubmit=${submit}>
      <input class="field" placeholder="Название" aria-label="Название" ...${field('name')} />
      <input class="field" placeholder="https://адрес/v1" aria-label="Адрес" ...${field('baseUrl')} />
      <input class="field" type="password" autocomplete="off" placeholder="Ключ, если нужен" aria-label="Ключ" ...${field('key')} />
      <button class="button primary" disabled=${!input.baseUrl.trim()}>Подключить</button></form>
    <p class="muted small">Здесь приложение не знает цен: если сервис платный, запросы могут стоить денег.</p>
  </details>`;
}

function Connected({ provider }) {
  const { selectedModel } = useStore();
  const disconnect = () => attempt(async () => {
    await call('providers.disconnect', { id: provider.id });
    await Promise.all([loadProviders(), refreshServer()]);
  });
  const open = (name) => attempt(async () => {
    set({ chat: null, page: 'chat' });
    await selectModel(name);
  });
  return html`<article class="card provider"><div class="row between"><h3>${provider.name}</h3>
      <span class="row"><span class="muted small">${provider.isLocal ? 'на этом компьютере' : 'облако'}, ${plural(provider.models.length, 'модель', 'модели', 'моделей')}</span>
        <button type="button" class="button small" onClick=${disconnect}>Отключить</button></span></div>
    ${provider.error && html`<p class="notice bad"><${Icon} name="warning" />${provider.error}</p>`}
    <div class="provider-models">${provider.models.map((model) => html`<button type="button" key=${model.name} title="Начать новый чат с этой моделью" aria-pressed=${model.name === selectedModel} onClick=${() => open(model.name)}>
      <span>${model.id}</span><${Capabilities} list=${model.capabilities} /><span class="number">${model.contextLength > 0 ? `окно ${context(model.contextLength)}` : ''}</span></button>`)}</div>
  </article>`;
}
