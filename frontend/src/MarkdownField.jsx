import { clipboardToMarkdown, insertText } from "./htmlToMarkdown.js";

export default function MarkdownField({
  value,
  onChange,
  rows,
  placeholder,
  disabled
}) {
  function onPaste(event) {
    const data = event.clipboardData;
    if (!data) {
      return;
    }

    const html = data.getData("text/html");
    const plain = data.getData("text/plain");
    const md = clipboardToMarkdown(html, plain);
    if (md == null) {
      return;
    }

    event.preventDefault();
    const el = event.target;
    const start = el.selectionStart ?? value.length;
    const end = el.selectionEnd ?? value.length;
    const { next, caret } = insertText(value, start, end, md);
    onChange(next);
    requestAnimationFrame(() => {
      el.selectionStart = caret;
      el.selectionEnd = caret;
    });
  }

  return (
    <textarea
      rows={rows}
      value={value}
      onChange={(e) => onChange(e.target.value)}
      onPaste={onPaste}
      placeholder={placeholder}
      disabled={disabled}
      spellCheck={false}
    />
  );
}
