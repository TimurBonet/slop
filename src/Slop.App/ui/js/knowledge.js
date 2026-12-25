import { html, useEffect, useState } from '../vendor/preact.js';
import { call } from './bridge.js';
import { bytes, plural } from './format.js';
import { attempt, loadApp, loadKnowledge, toast, useStore } from './store.js';
import { Icon, IconButton } from './ui.js';

export function KnowledgePage() {
  const { knowledge } = useStore();
  const [isDragging, setDragging] = useState(false);
  useEffect(() => {
    attempt(async () => {
      await loadKnowledge();
      await call('knowledge.refresh');
    });
  }, []);
  if (!knowledge) {
    return html`<main class="page"><p class="muted">Открываю базу знаний…</p></main>`;
  }
  const { files, folder, activity, indexBytes } = knowledge;
  const run = (method) => attempt(async () => {
    await call(method);
    await loadKnowledge();
    await loadApp();
  });
  const onDrop = (event) => {
    event.preventDefault();
    setDragging(false);
    const dropped = [...event.dataTransfer.files];
    if (dropped.length > 0) {
      attempt(async () => {
        await call('knowledge.add', {}, dropped);
        toast(`Добавлено: ${plural(dropped.length, 'файл', 'файла', 'файлов')}`);
      });
    }
  };
  return html`<main class="page knowledge" data-dragging=${isDragging} onDragOver=${(event) => { event.preventDefault(); setDragging(true); }}
      onDragLeave=${() => setDragging(false)} onDrop=${onDrop}>
    <header class="page-header"><h1>База знаний</h1></header>
    <p class="muted lead">Общая папка с документами и заметками для всех моделей. Включите в чате кнопку «База знаний», и модель получит подходящие отрывки. Что сохранила одна модель, найдёт другая.</p>
    <div class="card folder-line"><${Icon} name="folder" /><code>${folder}</code>
      <span class="row">
        <button type="button" class="button primary" onClick=${() => run('knowledge.pickFiles')}><${Icon} name="plus" />Добавить файлы</button>
        <button type="button" class="button" onClick=${() => attempt(() => call('knowledge.show', { file: '' }))}>Открыть папку</button>
        <button type="button" class="button" onClick=${() => run('knowledge.pickFolder')}>Сменить</button></span></div>
    ${activity && html`<p class="waiting"><span class="pulse"></span>${activity}</p>`}
    ${files.length > 0 && html`<${Search} />`}
    <section>
      <div class="row between"><h2>${files.length > 0 ? plural(files.length, 'файл', 'файла', 'файлов') : 'Папка пока пустая'}</h2>
        ${files.length > 0 && html`<span class="row muted small">Индекс на SSD: ${bytes(indexBytes)}
          <${IconButton} icon="refresh" label="Проверить папку заново" onClick=${() => run('knowledge.refresh')} /></span>`}</div>
      ${files.length === 0 && html`<p class="muted">Перетащите сюда документы или положите их в папку. Читаются текст, код, PDF и сканы, DOCX, XLSX, PPTX, изображения с текстом, аудио и видео.</p>`}
      ${files.length > 0 && html`<ul class="card knowledge-list">${files.map((file) => html`<li key=${file.path}>
        <b>${file.path}</b><span class="muted small number">${file.error ? 'не прочитан' : plural(file.fragments, 'отрывок', 'отрывка', 'отрывков')}, ${bytes(file.sizeBytes)}</span>
        <${IconButton} icon="folder" label="Показать в папке" onClick=${() => attempt(() => call('knowledge.show', { file: file.path }))} />
        ${file.error && html`<p class="notice"><${Icon} name="warning" />${file.error}</p>`}</li>`)}</ul>`}
    </section>
  </main>`;
}

// Shows what a model would get for a question.
function Search() {
  const [text, setText] = useState('');
  const [found, setFound] = useState(null);
  const search = (event) => {
    event.preventDefault();
    attempt(async () => setFound(text.trim() ? await call('knowledge.search', { search: text }) : null));
  };
  return html`<section>
    <form class="search-row" onSubmit=${search}><label class="search"><${Icon} name="search" /><input type="search" placeholder="Проверить: что модель найдёт по вопросу" aria-label="Поиск в базе знаний"
      value=${text} onInput=${(event) => setText(event.target.value)} /></label><button class="button">Найти</button></form>
    ${found?.length === 0 && html`<p class="muted">По этим словам ничего нет. Поиск идёт по словам, а не по смыслу: попробуйте слова из самого документа.</p>`}
    ${found?.map((fragment, index) => html`<${Fragment} key=${index} fragment=${fragment} />`)}
  </section>`;
}

export function Fragment({ fragment }) {
  return html`<div class="fragment"><b>${fragment.file}</b>${fragment.heading && html`<span class="muted"> · ${fragment.heading}</span>`}<p>${fragment.text}</p></div>`;
}
