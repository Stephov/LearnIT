import { common } from "lowlight";
import csharp from "highlight.js/lib/languages/csharp";
import ReactMarkdown from "react-markdown";
import remarkGfm from "remark-gfm";
import rehypeHighlight from "rehype-highlight";
import "highlight.js/styles/github-dark.min.css";

const languages = { ...common, csharp };

function normalizeMarkdown(source) {
  let text = String(source ?? "").replace(/\r\n/g, "\n");
  text = text.replace(/```(?:c#|cs|csharp)\b/gi, "```csharp");
  const fences = text.match(/```/g)?.length ?? 0;
  if (fences % 2 === 1) {
    text += "\n```\n";
  }
  return text;
}

export default function MarkdownView({ children }) {
  if (!children) {
    return null;
  }

  return (
    <div className="md">
      <ReactMarkdown
        remarkPlugins={[remarkGfm]}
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
