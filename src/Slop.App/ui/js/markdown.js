import { Marked } from '../vendor/marked.js';
import DOMPurify from '../vendor/purify.js';
import hljs from '../vendor/highlight.js';

const escapeHtml = (text) =>
  text.replace(/[&<>"]/g, (symbol) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' })[symbol]);

const marked = new Marked({
  gfm: true,
  breaks: true,
  renderer: {
    code({ text, lang }) {
      const language = (lang ?? '').split(/\s/)[0];
      const isKnown = hljs.getLanguage(language);
      const body = isKnown ? hljs.highlight(text, { language }).value : escapeHtml(text);
      return `<div class="code"><div class="code-head"><span>${escapeHtml(language || 'текст')}</span>`
        + `<button type="button" data-copy>Копировать</button></div><pre><code>${body}</code></pre></div>`;
    },
  },
});

// The answer is not trusted: scripts, forms and remote pictures are removed.
DOMPurify.addHook('uponSanitizeAttribute', (node, data) => {
  if (data.attrName === 'src' && !data.attrValue.startsWith('data:image/')) {
    data.keepAttr = false;
  }
});

export function toHtml(text) {
  return DOMPurify.sanitize(marked.parse(text), {
    FORBID_TAGS: ['style', 'form', 'input', 'textarea', 'select', 'iframe', 'svg', 'math'],
    FORBID_ATTR: ['style', 'id', 'name'],
    ADD_ATTR: ['data-copy'],
  });
}

export function highlight(text, language) {
  return hljs.highlight(text, { language }).value;
}

// One handler for all copy buttons, because answers are plain HTML without components.
export function handleCopy(event) {
  const button = event.target.closest('[data-copy]');
  if (!button) {
    return;
  }
  navigator.clipboard.writeText(button.closest('.code').querySelector('code').textContent);
  button.textContent = 'Скопировано';
  setTimeout(() => {
    button.textContent = 'Копировать';
  }, 1500);
}
