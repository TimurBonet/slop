import { html, useEffect, useState } from '../vendor/preact.js';
import { call } from './bridge.js';
import { bytes } from './format.js';
import { attempt, cancelInstall, downloadSpeech, installOllama, loadProviders, set, useStore } from './store.js';
import { Dialog, Icon, Progress } from './ui.js';

// Shown at the start when there is nothing to run models with.
export function SetupDialog() {
  const { app, providers, isInstalling } = useStore();
  const [isClosed, setClosed] = useState(false);
  const [programs, setPrograms] = useState([]);
  const isNeeded = app.server.status === 'notInstalled' && providers !== null && providers.length === 0;
  const look = async () => setPrograms(await call('providers.findLocal'));

  useEffect(() => {
    if (isNeeded) {
      attempt(look);
      if (app.isSetupRequested) {
        installOllama();
      }
    }
  }, [isNeeded]);

  if (isClosed || !(isNeeded || isInstalling)) {
    return null;
  }
  const found = programs.filter((program) => program.status !== 'notFound');
  const close = () => setClosed(true);
  const useCloud = () => {
    close();
    set({ page: 'models', modelsTab: 'providers' });
  };
  const connect = (preset) => attempt(async () => {
    await call('providers.connect', { id: preset.id });
    await loadProviders();
  });
  return html`<${Dialog} title="Нужна программа, которая запускает модели" onClose=${close}>
    <p>Это приложение показывает чат и управляет моделями, а сами вычисления выполняет отдельная программа. Лучше всего подходит Ollama: она бесплатная, с открытым кодом, сама распределяет модель между видеокартой и ОЗУ.</p>
    ${found.length === 0 && html`<p>На этом компьютере не нашлось ни Ollama, ни похожих программ: LM Studio, Jan, GPT4All, KoboldCpp, llama.cpp.</p>`}
    ${found.map(({ preset, status }) => html`<div class="choice" key=${preset.id}>
      <div><b>Найдена программа ${preset.name}</b><small class="muted">${status === 'running' ? 'Она работает, её можно подключить вместо Ollama.' : preset.hint}</small></div>
      ${status === 'running'
        ? html`<button type="button" class="button" onClick=${() => connect(preset)}>Подключить</button>`
        : html`<button type="button" class="button" onClick=${() => attempt(look)}>Проверить снова</button>`}</div>`)}
    <p class="muted small">Установщик займёт около 2 ГБ загрузки с ollama.com. Приложение проверит его подпись. Права администратора не нужны. Ollama будет запускаться вместе с Windows, это можно отключить в её настройках.</p>
    ${isInstalling && html`<${InstallProgress} />`}
    <div class="dialog-actions">
      ${isInstalling
        ? html`<button type="button" class="button" onClick=${() => attempt(cancelInstall)}>Отменить установку</button>`
        : html`<button type="button" class="button" onClick=${close}>Не сейчас</button>
          <button type="button" class="button" onClick=${useCloud}><${Icon} name="cloud" />Бесплатное облако</button>
          <button type="button" class="button primary" onClick=${installOllama}><${Icon} name="download" />Установить Ollama</button>`}
    </div>
  </${Dialog}>`;
}

export function InstallProgress() {
  const { install } = useStore();
  const hasSize = install?.totalBytes > 0;
  const size = hasSize ? `: ${bytes(install.completedBytes)} из ${bytes(install.totalBytes)}` : '';
  return html`<${Progress} text=${`${install?.stage ?? 'Подготовка'}${size}`} value=${hasSize ? (100 * install.completedBytes) / install.totalBytes : null} />`;
}

// Where Windows keeps the setting, and what it costs.
export function PageFileDialog({ advised, onClose }) {
  const { system } = useStore();
  const current = system?.pageFileMaximum ?? 0;
  return html`<${Dialog} title="Как увеличить файл подкачки" onClose=${onClose}>
    <p>Windows обещает программам память только в пределах ОЗУ и файла подкачки вместе. Модель в видеопамяти тоже расходует этот лимит. Сейчас файл может вырасти до ${bytes(current)}${advised ? `, а нужно ${advised}` : ''}.</p>
    <ol class="steps">
      <li>Нажмите «Открыть настройку Windows». Нужны права администратора.</li>
      <li>Вкладка «Дополнительно», раздел «Виртуальная память», кнопка «Изменить».</li>
      <li>Снимите галочку «Автоматически», выберите диск, отметьте «Указать размер» и впишите максимальный размер${advised ? ` ${Number(advised.replace(/\D/g, '')) * 1024} МБ` : ''}.</li>
      <li>Нажмите «Задать», затем «ОК». Если Windows попросит перезагрузку, она нужна.</li>
    </ol>
    <p><b>Чем это грозит.</b> Файл займёт место на диске: оставьте свободными хотя бы 15%. Сам по себе большой предел ничего не замедляет. Но если программам правда не хватит ОЗУ, Windows начнёт писать на SSD: компьютер станет заметно тормозить, а ресурс SSD расходоваться быстрее. Совсем отключать файл подкачки не стоит.</p>
    <div class="dialog-actions"><button type="button" class="button" onClick=${onClose}>Закрыть</button>
      <button type="button" class="button primary" onClick=${() => attempt(() => call('app.openPageFileSettings'))}><${Icon} name="open" />Открыть настройку Windows</button></div>
  </${Dialog}>`;
}

// Choice of the model that turns speech into text.
export function SpeechModels({ onReady }) {
  const { app, speechProgress } = useStore();
  const download = async (id) => (await downloadSpeech(id)) && onReady?.();
  const remove = (id) => attempt(async () => {
    await call('speech.delete', { id });
    set({ app: { ...app, speech: app.speech.map((item) => (item.model.id === id ? { ...item, isInstalled: false } : item)) } });
  });
  return html`<div>${app.speech.map(({ model, isInstalled }) => {
    const isLoading = speechProgress?.id === model.id;
    const percent = isLoading && speechProgress.totalBytes > 0 ? (100 * speechProgress.completedBytes) / speechProgress.totalBytes : null;
    return html`<div key=${model.id}><div class="choice">
        <div><b>${model.name}, ${bytes(model.sizeBytes)}</b><small class="muted">${model.description}</small></div>
        ${isInstalled && html`<button type="button" class="button small" onClick=${() => remove(model.id)}>Удалить</button>`}
        ${isLoading && html`<button type="button" class="button small" onClick=${() => attempt(() => call('app.cancel', { operationId: `speech-${model.id}` }))}>Отменить</button>`}
        ${!isInstalled && !isLoading && html`<button type="button" class="button small" disabled=${speechProgress !== null} onClick=${() => download(model.id)}><${Icon} name="download" size=${15} />Скачать</button>`}
      </div>
      ${isLoading && html`<${Progress} text=${percent === null ? 'Подключаюсь' : `Скачиваю: ${bytes(speechProgress.completedBytes)}`} value=${percent} />`}</div>`;
  })}</div>`;
}

export function SpeechDialog({ onReady, onClose }) {
  return html`<${Dialog} title="Чтобы читать звук, нужна модель распознавания речи" onClose=${onClose}>
    <p>Языковая модель не слышит записи. Речь в текст превратит отдельная модель Whisper: она работает на этом компьютере, запись никуда не отправляется.</p>
    <${SpeechModels} onReady=${() => { onClose(); onReady(); }} />
    <div class="dialog-actions"><button type="button" class="button" onClick=${onClose}>Не сейчас</button></div>
  </${Dialog}>`;
}
