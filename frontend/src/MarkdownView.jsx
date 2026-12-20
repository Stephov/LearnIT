import { common } from "lowlight";
import csharp from "highlight.js/lib/languages/csharp";
import ReactMarkdown from "react-markdown";
import remarkBreaks from "remark-breaks";
import remarkGfm from "remark-gfm";
import rehypeHighlight from "rehype-highlight";
import { normalizeGfmTables } from "./htmlToMarkdown.js";
import "highlight.js/styles/github-dark.min.css";

const languages = { ...common, csharp };

const CODE_ONLY = /^\s*`([^`\n]+)`\s*$/;

function normalizeMarkdown(source) {
  let text = String(source ?? "").replace(/\r\n/g, "\n");
  text = text.replace(/```(?:c#|cs|csharp)\b/gi, "```csharp");
  const fences = text.match(/```/g)?.length ?? 0;
  if (fences % 2 === 1) {
    text += "\n```\n";
  }
  text = preserveInlineCodeBreaks(text);
  return normalizeGfmTables(text);
}

function preserveInlineCodeBreaks(text) {
  const lines = text.split("\n");
  const out = [];
  let inFence = false;
  let i = 0;
  while (i < lines.length) {
    const line = lines[i];
    if (line.trimStart().startsWith("```")) {
      inFence = !inFence;
      out.push(line);
      i += 1;
      continue;
    }

    if (!inFence && CODE_ONLY.test(line)) {
      const start = i;
      i += 1;
      while (i < lines.length && CODE_ONLY.test(lines[i])) {
        i += 1;
      }
      const group = lines.slice(start, i);
      if (group.length >= 2) {
        const inner = group.map((item) => item.match(CODE_ONLY)[1]);
        const lang = fenceLanguage(inner);
        out.push("```" + lang, ...inner, "```");
      } else {
        const next = lines[i];
        if (next && next.trim()) {
          out.push(line.replace(/\s+$/, "") + "  ");
        } else {
          out.push(line);
        }
      }
      continue;
    }

    out.push(line);
    i += 1;
  }
  return out.join("\n");
}

function fenceLanguage(values) {
  const blob = values.join("\n");
  if (/[{};]|public |class |void |new |using /.test(blob)) {
    return "csharp";
  }
  return "text";
}

export default function MarkdownView({ children }) {
  if (!children) {
    return null;
  }

  return (
    <div className="md">
      <ReactMarkdown
        remarkPlugins={[remarkGfm, remarkBreaks]}
        rehypePlugins={[
          [
            rehypeHighlight,
            {
              languages,
              aliases: { csharp: ["cs", "c#"] }
            }
          ]
        ]}
      >
        {normalizeMarkdown(children)}
      </ReactMarkdown>
    </div>
  );
}
